using Authenticator.Crypto;
using Authenticator.Data;
using Authenticator.Data.Models;
using Authenticator.Logging;
using Authenticator.Services;
using Microsoft.EntityFrameworkCore;

namespace Authenticator.Services.Providers;

public sealed partial class VaultImportService
{
    public async Task ClearMismatchesForItemAsync(Guid itemId, CancellationToken ct = default)
    {
        if (!ConnectionConfig.IsOfflineMode)
        {
            await using var db = new AuthenticatorDbContext();
            var links = await db.ExternalLinks.Where(l => l.ItemId == itemId && l.IsMismatch).ToListAsync(ct);
            foreach (var link in links)
            {
                link.IsMismatch = false;
                link.LastSyncedAt = DateTime.UtcNow;
            }

            await db.SaveChangesAsync(ct);
        }

        try
        {
            await using var offline = new OfflineVaultDbContext();
            var links = await offline.ExternalLinks.Where(l => l.ItemId == itemId && l.IsMismatch).ToListAsync(ct);
            foreach (var link in links)
            {
                link.IsMismatch = false;
                link.LastSyncedAt = DateTime.UtcNow;
            }

            await offline.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, "Offline clear-mismatch failed.", nameof(VaultImportService));
        }
    }

    /// <summary>
    /// Drop all ExternalLinks flagged as mismatch (clears Conflicts without a full vault purge).
    /// Vault items stay; next Sync re-imports unlinked provider entries with current match rules.
    /// </summary>
    public async Task<int> ClearAllConflictLinksAsync(CancellationToken ct = default)
    {
        var removed = 0;
        if (!ConnectionConfig.IsOfflineMode)
        {
            await using var db = new AuthenticatorDbContext();
            removed = await db.ExternalLinks.Where(l => l.IsMismatch).ExecuteDeleteAsync(ct);
        }

        try
        {
            await using var offline = new OfflineVaultDbContext();
            var offlineRemoved = await offline.ExternalLinks.Where(l => l.IsMismatch).ExecuteDeleteAsync(ct);
            if (ConnectionConfig.IsOfflineMode)
                removed = offlineRemoved;
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, "Offline conflict-link clear failed.", nameof(VaultImportService));
        }

        ProviderSessionService.Instance.ClearRemoteCache();
        LoggingConfiguration.LogInfo($"Cleared {removed} conflict link(s).", nameof(VaultImportService));
        return removed;
    }

    private static async Task RemoveLinkAsync(Guid itemId, string providerId, CancellationToken ct)
    {
        if (!ConnectionConfig.IsOfflineMode)
        {
            await using var db = new AuthenticatorDbContext();
            await db.ExternalLinks
                .Where(l => l.ItemId == itemId && l.Provider == providerId)
                .ExecuteDeleteAsync(ct);
        }

        try
        {
            await using var offline = new OfflineVaultDbContext();
            await offline.ExternalLinks
                .Where(l => l.ItemId == itemId && l.Provider == providerId)
                .ExecuteDeleteAsync(ct);
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, "Offline unlink failed.", nameof(VaultImportService));
        }
    }

    /// <summary>
    /// After Shared edit: push to every linked provider that is connected and supports write-back,
    /// keyed by each link's origin <see cref="ExternalLink.ExternalId"/>.
    /// </summary>
    public Task<VaultPushResult> PushToLinkedProvidersAsync(VaultItem item, CancellationToken ct = default) =>
        PushToLinkedProvidersAsync(item, canonicalPath: null, ct);

    public async Task<VaultPushResult> PushToLinkedProvidersAsync(
        VaultItem item,
        string? canonicalPath,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        var result = new VaultPushResult();
        var links = await GetLinksForItemAsync(item.Id, ct);
        result.LinkCount = links.Count;
        if (links.Count == 0)
            return result;

        var path = canonicalPath
                   ?? VaultConsolidateHints.NormalizeCanonicalPath(item.Folder?.Name)
                   ?? VaultConsolidateHints.RichestProviderPath(item);

        // Resolve Folder name when navigation wasn't loaded.
        if (path is null && item.FolderId is int fid && fid != 0)
        {
            var folders = await _items.GetFoldersAsync(ct);
            path = VaultConsolidateHints.NormalizeCanonicalPath(
                folders.FirstOrDefault(f => f.Id == fid)?.Name);
        }

        var hash = VaultItemService.ContentHash(item);
        foreach (var link in links)
        {
            ct.ThrowIfCancellationRequested();
            var originId = link.ExternalId?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(originId))
            {
                result.Skipped++;
                result.Messages.Add($"{link.Provider}: missing origin store id.");
                continue;
            }

            // Skip non-provider bookkeeping rows if any were stored as "Shared".
            if (string.Equals(link.Provider, "Shared", StringComparison.OrdinalIgnoreCase))
            {
                result.Skipped++;
                continue;
            }

            IVaultProvider provider;
            try
            {
                provider = await ProviderSessionService.Instance.EnsureConnectedAsync(link.Provider, ct);
            }
            catch (Exception ex)
            {
                result.Skipped++;
                result.Messages.Add($"{link.Provider}: not connected ({ex.Message}).");
                await UpsertLinkAsync(item.Id, link.Provider, originId, hash, mismatch: true, ct);
                continue;
            }

            if (!provider.Capabilities.SupportsWriteBack)
            {
                result.Skipped++;
                result.Messages.Add($"{provider.DisplayName}: write-back not supported.");
                await UpsertLinkAsync(item.Id, link.Provider, originId, hash, mismatch: true, ct);
                continue;
            }

            try
            {
                var pushed = ToProviderEntry(item, originId, path, link.Provider);
                await provider.UpdateEntryAsync(pushed, ct);
                // Keep Diff/scan cache aligned so a post-Apply reload does not re-flag this row.
                ProviderSessionService.Instance.CacheRemoteEntry(link.Provider, pushed);
                await UpsertLinkAsync(item.Id, link.Provider, originId, hash, mismatch: false, ct);
                result.Updated++;
                LoggingConfiguration.LogInfo(
                    $"Pushed Shared→{link.Provider} for {item.Id} (origin id {originId}, path='{path}').",
                    nameof(VaultImportService));
            }
            catch (Exception ex)
            {
                LoggingConfiguration.LogException(ex, $"Push to {link.Provider} failed for {item.Id}.", nameof(VaultImportService));
                result.Failed++;
                result.Messages.Add($"{provider.DisplayName}: {ex.Message}");
                await UpsertLinkAsync(item.Id, link.Provider, originId, hash, mismatch: true, ct);
            }
        }

        return result;
    }

    private static ProviderEntry ToProviderEntry(
        VaultItem item,
        string externalId,
        string? path = null,
        string? providerId = null)
    {
        var fields = VaultSecureNotePayload.DeserializeFields(item.PayloadJson);
        var isLastPass = string.Equals(providerId, "LastPass", StringComparison.OrdinalIgnoreCase);
        var typed = item.ItemType != VaultItemType.Login;

        // Typed items: rebuild Key:Value note body so LastPass (and KeePass notes) keep structure.
        var notes = typed
            ? VaultSecureNotePayload.BuildLastPassNoteBody(item) ?? item.Notes
            : item.Notes;

        // LastPass requires http://sn for secure notes; Shared never stores that sentinel.
        var url = isLastPass && typed
            ? VaultSecureNotePayload.UrlForLastPassWriteBack(item)
            : item.Url;

        return new ProviderEntry
        {
            ExternalId = externalId,
            Title = item.Title ?? "",
            Username = item.Username,
            Password = item.Password,
            Url = url,
            Notes = notes,
            Totp = item.TotpSecret,
            Path = path,
            IsFavorite = item.IsFavorite,
            ItemType = item.ItemType,
            Fields = fields
        };
    }
}

