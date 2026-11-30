using Authenticator.Crypto;
using Authenticator.Data;
using Authenticator.Data.Models;
using Authenticator.Logging;
using Authenticator.Services;
using Microsoft.EntityFrameworkCore;

namespace Authenticator.Services.Providers;

public sealed partial class VaultImportService
{
    public async Task<VaultMergeResult> MergeVaultItemsAsync(
        Guid survivorId,
        IReadOnlyList<Guid> donorIds,
        MergeFieldSelection selection,
        bool updateLinkedSources,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(donorIds);

        var donors = donorIds
            .Where(id => id != Guid.Empty && id != survivorId)
            .Distinct()
            .ToList();
        if (donors.Count == 0)
            throw new InvalidOperationException("Select at least one other vault item to merge.");

        var survivor = await _items.GetByIdAsync(survivorId, ct)
                       ?? throw new InvalidOperationException("Survivor vault item not found.");
        var donorItems = new List<VaultItem>();
        foreach (var id in donors)
        {
            var donor = await _items.GetByIdAsync(id, ct)
                        ?? throw new InvalidOperationException($"Donor vault item {id} not found.");
            if (donor.IsDeleted)
                throw new InvalidOperationException($"Donor '{donor.Title}' is already deleted.");
            donorItems.Add(donor);
        }

        var byId = new Dictionary<Guid, VaultItem> { [survivor.Id] = survivor };
        foreach (var d in donorItems)
            byId[d.Id] = d;

        var survivorLinksBefore = await GetLinksForItemAsync(survivorId, ct);
        var fieldsBefore = ReconcileHistoryService.CaptureSnapshot(survivor);
        fieldsBefore.Links = survivorLinksBefore
            .Where(l => !string.IsNullOrWhiteSpace(l.Provider))
            .Select(l => new ReconcileHistoryService.LinkSnapshot
            {
                Provider = l.Provider,
                ExternalId = l.ExternalId ?? "",
                IsMismatch = l.IsMismatch,
                ContentHash = l.ContentHash
            })
            .ToList();
        fieldsBefore.MergedDonors = donorItems.Select(ReconcileHistoryService.CaptureSnapshot).ToList();

        ApplyMergeFields(survivor, byId, selection);
        var canonicalPath = await ApplyMergeFolderAsync(survivor, byId, selection, ct);
        await _items.SaveAsync(survivor, ct, touchModifiedAt: true);

        var history = new ReconcileHistoryService();

        var result = new VaultMergeResult
        {
            SurvivorId = survivorId,
            DonorsDeleted = donorItems.Count,
            CanonicalPath = canonicalPath
        };

        var survivorProviders = new HashSet<string>(
            survivorLinksBefore
                .Where(l => !string.IsNullOrWhiteSpace(l.Provider))
                .Select(l => l.Provider),
            StringComparer.OrdinalIgnoreCase);

        // Providers that appeared anywhere in the merge set (for create-if-missing).
        var mergeProviders = new HashSet<string>(survivorProviders, StringComparer.OrdinalIgnoreCase);
        var droppedOrigins = new List<(string Provider, string ExternalId, string DonorTitle)>();

        foreach (var donor in donorItems)
        {
            var links = await GetLinksForItemAsync(donor.Id, ct);
            foreach (var link in links)
            {
                if (string.IsNullOrWhiteSpace(link.Provider) ||
                    string.Equals(link.Provider, "Shared", StringComparison.OrdinalIgnoreCase))
                {
                    await RemoveLinkAsync(donor.Id, link.Provider, ct);
                    continue;
                }

                mergeProviders.Add(link.Provider);

                if (survivorProviders.Contains(link.Provider))
                {
                    var originId = link.ExternalId?.Trim() ?? "";
                    if (!string.IsNullOrEmpty(originId))
                        droppedOrigins.Add((link.Provider, originId, donor.Title ?? ""));
                    await RemoveLinkAsync(donor.Id, link.Provider, ct);
                    result.LinksDroppedSameProvider++;
                    continue;
                }

                await MoveLinkAsync(donor.Id, survivorId, link.Provider, ct);
                survivorProviders.Add(link.Provider);
                result.LinksTransferred++;
            }

            // Never leave ExternalLinks on a soft-deleted donor — sync FindLinked would resurrect it.
            await RemoveAllLinksForItemAsync(donor.Id, ct);
            await _items.DeleteAsync(donor.Id, softDelete: true, ct);
        }

        await ClearMismatchesForItemAsync(survivorId, ct);

        var fieldSources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (field, id) in selection.Sources)
            fieldSources[field] = id == survivorId ? "survivor" : ShortTitle(byId.GetValueOrDefault(id));
        foreach (var (field, ids) in selection.MultiSources)
            fieldSources[field] = "merge:" + string.Join("+", ids.Select(id =>
                id == survivorId ? "survivor" : ShortTitle(byId.GetValueOrDefault(id))));
        foreach (var field in selection.Overrides.Keys)
            fieldSources[field] = "edit";

        if (updateLinkedSources)
        {
            var reloaded = await _items.GetByIdAsync(survivorId, ct) ?? survivor;
            result.Push = await PushToLinkedProvidersAsync(reloaded, canonicalPath, ct);

            foreach (var dropped in droppedOrigins)
            {
                try
                {
                    var provider = await ProviderSessionService.Instance.EnsureConnectedAsync(dropped.Provider, ct);
                    if (!provider.Capabilities.SupportsDelete)
                    {
                        await SuppressOriginAsync(dropped.Provider, dropped.ExternalId, survivorId, ct);
                        result.Messages.Add(
                            $"{dropped.Provider}: delete not supported — suppressed origin from re-import.");
                        continue;
                    }

                    await provider.DeleteEntryAsync(dropped.ExternalId, ct);
                    result.OriginsDeleted++;
                    result.Messages.Add(
                        $"Deleted {dropped.Provider} duplicate from '{dropped.DonorTitle}' ({dropped.ExternalId}).");
                }
                catch (Exception ex)
                {
                    LoggingConfiguration.LogException(ex,
                        $"Delete dropped origin {dropped.Provider}:{dropped.ExternalId} failed.",
                        nameof(VaultImportService));
                    await SuppressOriginAsync(dropped.Provider, dropped.ExternalId, survivorId, ct);
                    result.Messages.Add(
                        $"{dropped.Provider}: delete failed ({ex.Message}) — suppressed so Sync won't resurrect.");
                }
            }

            // Create on connected write-back providers from the merge set that still lack a survivor link.
            var linksAfter = await GetLinksForItemAsync(survivorId, ct);
            var linkedProviders = new HashSet<string>(
                linksAfter.Where(l => !string.IsNullOrWhiteSpace(l.Provider)).Select(l => l.Provider),
                StringComparer.OrdinalIgnoreCase);

            foreach (var providerId in mergeProviders)
            {
                if (linkedProviders.Contains(providerId))
                    continue;
                try
                {
                    var provider = await ProviderSessionService.Instance.EnsureConnectedAsync(providerId, ct);
                    if (!provider.Capabilities.SupportsCreate || !provider.Capabilities.SupportsWriteBack)
                    {
                        result.Messages.Add($"{providerId}: create skipped (not supported or not write-capable).");
                        continue;
                    }

                    var created = ToProviderEntry(reloaded, externalId: "", canonicalPath, providerId);
                    var newId = await provider.CreateEntryAsync(created, ct);
                    var hash = VaultItemService.ContentHash(reloaded);
                    await UpsertLinkAsync(survivorId, providerId, newId, hash, mismatch: false, ct);
                    ProviderSessionService.Instance.CacheRemoteEntry(providerId, created);
                    linkedProviders.Add(providerId);
                    result.OriginsCreated++;
                    result.Messages.Add($"Created {provider.DisplayName} entry ({newId}) under '{canonicalPath ?? "(root)"}'.");
                }
                catch (Exception ex)
                {
                    LoggingConfiguration.LogException(ex, $"Create on {providerId} failed for {survivorId}.",
                        nameof(VaultImportService));
                    result.Messages.Add($"{providerId}: create failed ({ex.Message}).");
                }
            }
        }
        else
        {
            // Vault only — suppress dropped origins so Sync cannot recreate Shared rows.
            foreach (var dropped in droppedOrigins)
            {
                await SuppressOriginAsync(dropped.Provider, dropped.ExternalId, survivorId, ct);
                result.Messages.Add(
                    $"Vault only: suppressed {dropped.Provider} origin (remote duplicate still exists until Update all).");
            }
        }

        var summary =
            $"Merge ← {donorItems.Count} donor(s); links+{result.LinksTransferred}/drop{result.LinksDroppedSameProvider}" +
            $"; del{result.OriginsDeleted}/new{result.OriginsCreated}" +
            (updateLinkedSources ? "; push=yes" : "; push=no") +
            (string.IsNullOrEmpty(canonicalPath) ? "" : $"; folder={canonicalPath}");
        await history.RecordApplyAsync(
            survivorId,
            fieldsBefore,
            fieldSources,
            pushedToProviders: updateLinkedSources,
            providerIds: survivorProviders,
            summary: summary.Length <= 500 ? summary : summary[..497] + "…",
            ct: ct);

        ProviderSessionService.Instance.ClearRemoteCache();
        LoggingConfiguration.LogInfo(
            $"Merged {donorItems.Count} donor(s) into {survivorId} (links+{result.LinksTransferred}, drop={result.LinksDroppedSameProvider}, deleted={result.OriginsDeleted}, created={result.OriginsCreated}, path='{canonicalPath}').",
            nameof(VaultImportService));
        return result;
    }

    private static void ApplyMergeFields(
        VaultItem survivor,
        IReadOnlyDictionary<Guid, VaultItem> byId,
        MergeFieldSelection selection)
    {
        static string? Raw(string field, VaultItem src) => field switch
        {
            "Title" => src.Title,
            "Username" => src.Username,
            "Password" => src.Password,
            "URL" => src.Url,
            "Notes" => src.Notes,
            "TOTP" => src.TotpSecret,
            "Favorite" => src.IsFavorite.ToString(),
            "Folder" => VaultConsolidateHints.FolderDisplayName(src)
                        ?? VaultConsolidateHints.RichestProviderPath(src),
            _ => null
        };

        string? Pick(string field)
        {
            if (selection.TryGetOverride(field, out var edited) && edited is not null)
                return edited;

            if (selection.TryGetMulti(field, out var ids) && ids.Count > 0)
            {
                var parts = new List<string>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var id in ids)
                {
                    if (!byId.TryGetValue(id, out var src))
                        continue;
                    var raw = (Raw(field, src) ?? "").Trim();
                    if (string.IsNullOrEmpty(raw) || !seen.Add(raw))
                        continue;
                    parts.Add(raw);
                }

                if (parts.Count == 0)
                    return null;
                // Notes / multi-line friendly; single-line fields join with " | ".
                return field is "Notes"
                    ? string.Join(Environment.NewLine + Environment.NewLine, parts)
                    : string.Join(" | ", parts);
            }

            var pickId = selection.Get(field, survivor.Id);
            if (!byId.TryGetValue(pickId, out var one))
                one = survivor;
            return Raw(field, one);
        }

        survivor.Title = Pick("Title") ?? survivor.Title ?? "";
        survivor.Username = Pick("Username");
        survivor.Password = Pick("Password");
        survivor.Url = Pick("URL");
        survivor.Notes = Pick("Notes");
        var totp = Pick("TOTP");
        if (!string.IsNullOrWhiteSpace(totp))
            survivor.TotpSecret = totp;
        if (bool.TryParse(Pick("Favorite"), out var fav))
            survivor.IsFavorite = fav;
    }

    /// <summary>
    /// Resolve Folder selection onto survivor.FolderId and return the canonical path string for providers.
    /// </summary>
    private async Task<string?> ApplyMergeFolderAsync(
        VaultItem survivor,
        IReadOnlyDictionary<Guid, VaultItem> byId,
        MergeFieldSelection selection,
        CancellationToken ct)
    {
        string? folderName = null;
        if (selection.TryGetOverride("Folder", out var edited) && edited is not null)
            folderName = edited.Trim();
        else
        {
            var pickId = selection.Get("Folder", survivor.Id);
            if (byId.TryGetValue(pickId, out var src))
            {
                folderName = VaultConsolidateHints.FolderDisplayName(src)
                             ?? VaultConsolidateHints.RichestProviderPath(src);
                // If picking survivor/donor that only has FolderId without navigation loaded:
                if (string.IsNullOrWhiteSpace(folderName) && src.FolderId is int fid && fid != 0)
                {
                    var folders = await _items.GetFoldersAsync(ct);
                    folderName = folders.FirstOrDefault(f => f.Id == fid)?.Name;
                }
            }
        }

        folderName = VaultConsolidateHints.NormalizeCanonicalPath(folderName);
        var folder = await _items.EnsureFolderByNameAsync(folderName, ct);
        survivor.FolderId = folder?.Id;
        survivor.Folder = folder;
        return folderName ?? folder?.Name;
    }

    private static string ShortTitle(VaultItem? item)
    {
        var t = (item?.Title ?? "").Trim();
        return string.IsNullOrEmpty(t) ? "donor" : (t.Length <= 24 ? t : t[..21] + "…");
    }

    private static async Task MoveLinkAsync(
        Guid fromItemId,
        Guid toItemId,
        string provider,
        CancellationToken ct)
    {
        async Task Move(DbContext db)
        {
            var links = db.Set<ExternalLink>();
            var link = await links.FirstOrDefaultAsync(
                l => l.ItemId == fromItemId && l.Provider == provider, ct);
            if (link is null)
                return;

            var clash = await links.FirstOrDefaultAsync(
                l => l.ItemId == toItemId && l.Provider == provider, ct);
            if (clash is not null)
            {
                links.Remove(link);
            }
            else
            {
                link.ItemId = toItemId;
                link.LastSyncedAt = DateTime.UtcNow;
            }

            await db.SaveChangesAsync(ct);
        }

        if (!ConnectionConfig.IsOfflineMode)
        {
            await using var db = new AuthenticatorDbContext();
            await Move(db);
        }

        try
        {
            await using var offline = new OfflineVaultDbContext();
            await Move(offline);
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, "Offline move ExternalLink failed.", nameof(VaultImportService));
        }
    }
}
