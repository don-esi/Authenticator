namespace Authenticator.Services.Providers;

public sealed partial class VaultImportService
{
    private readonly VaultItemService _items = new();
    private static readonly ISecretProtector Secrets = new SecretProtector();

    /// <summary>
    /// First-time / explicit import — soft-merges into vault by username+domain (password conflict → mismatch).
    /// </summary>
    public async Task<int> BulkImportAsync(IVaultProvider provider, CancellationToken ct = default)
    {
        if (!provider.IsConnected)
            throw new InvalidOperationException($"{provider.DisplayName} is not connected.");

        var entries = ExcludeDeletedItemsFolders(await provider.ListEntriesAsync(ct), provider.ProviderId);
        var indexes = await BuildIdentityIndexesAsync(ct);
        var origins = await LoadOriginIndexAsync(provider.ProviderId, ct);
        var pendingLinks = new List<PendingLinkUpsert>();
        var pendingProviderOnItem = new HashSet<(Guid ItemId, string Provider)>();
        var imported = 0;
        var linkedExisting = 0;
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (await IsOriginSuppressedAsync(provider.ProviderId, entry.ExternalId, ct))
                continue;

            if (origins.TryGet(entry.ExternalId, out var originId))
            {
                var item = await _items.GetByIdAsync(originId, ct);
                if (item is null || item.IsDeleted)
                {
                    // Stale link on a soft-deleted / missing row — do not resurrect; fall through.
                    await RemoveLinkAsync(originId, provider.ProviderId, ct);
                    origins.Remove(entry.ExternalId);
                }
                else
                {
                    var mismatch = SoftMerge(item, entry, provider.ProviderId, provider.Capabilities.SupportsFavorites);
                    await _items.SaveAsync(item, ct, touchModifiedAt: false);
                    QueueLinkUpsert(
                        pendingLinks, pendingProviderOnItem,
                        item.Id, provider.ProviderId, entry.ExternalId, LinkHash(item), mismatch);
                    origins.Set(entry.ExternalId, item.Id);
                    IndexItem(indexes, item);
                    imported++;
                    continue;
                }
            }

            if (TryFindIdentity(indexes, entry, out var vaultId))
            {
                var existing = await _items.GetByIdAsync(vaultId, ct);
                var providerLinked = existing is not null &&
                    (HasProviderLink(existing, provider.ProviderId) ||
                     pendingProviderOnItem.Contains((vaultId, provider.ProviderId)));
                // Same provider already linked under another origin = distinct store rows; don't collapse
                // (that overwrote ExternalId and false-flagged password conflicts on clean imports).
                if (existing is not null && !existing.IsDeleted && !providerLinked)
                {
                    var mismatch = SoftMerge(existing, entry, provider.ProviderId, provider.Capabilities.SupportsFavorites);
                    await _items.SaveAsync(existing, ct, touchModifiedAt: false);
                    QueueLinkUpsert(
                        pendingLinks, pendingProviderOnItem,
                        vaultId, provider.ProviderId, entry.ExternalId, LinkHash(existing), mismatch);
                    origins.Set(entry.ExternalId, vaultId);
                    IndexItem(indexes, existing);
                    linkedExisting++;
                    continue;
                }

                if (existing is not null && !existing.IsDeleted && providerLinked)
                {
                    await SuppressOriginAsync(provider.ProviderId, entry.ExternalId, existing.Id, ct);
                    continue;
                }
            }

            var created = new VaultItem { Id = Guid.NewGuid() };
            ApplyEntry(created, entry, provider.ProviderId, provider.Capabilities.SupportsFavorites);
            created.IsDeleted = false;
            await _items.SaveAsync(created, ct, touchModifiedAt: false);
            QueueLinkUpsert(
                pendingLinks, pendingProviderOnItem,
                created.Id, provider.ProviderId, entry.ExternalId, LinkHash(created), mismatch: false);
            origins.Set(entry.ExternalId, created.Id);
            IndexItem(indexes, created);
            imported++;
        }

        await UpsertLinksBatchAsync(pendingLinks, ct);

        LoggingConfiguration.LogInfo(
            $"Imported {imported} entries from {provider.ProviderId} (linked existing={linkedExisting}).",
            nameof(VaultImportService));
        return imported + linkedExisting;
    }

    /// <summary>
    /// Full reconcile (import missing + conflict scan). Prefer splitting for UI: import first, scan in background.
    /// </summary>
    public async Task<VaultSyncResult> ReconcileAsync(IVaultProvider provider, CancellationToken ct = default)
    {
        var imported = await ImportMissingAsync(provider, ct);
        var scanned = await ScanConflictsAsync(provider, ct);
        return new VaultSyncResult
        {
            Imported = imported,
            Unchanged = scanned.Unchanged,
            Conflicts = scanned.Conflicts
        };
    }

    /// <summary>Fast path: add/link provider entries not yet linked (soft-merge on username+domain).</summary>
    public async Task<int> ImportMissingAsync(IVaultProvider provider, CancellationToken ct = default)
    {
        if (!provider.IsConnected)
            throw new InvalidOperationException($"{provider.DisplayName} is not connected.");

        var entries = ExcludeDeletedItemsFolders(await provider.ListEntriesAsync(ct), provider.ProviderId);
        ProviderSessionService.Instance.CacheRemoteEntries(provider.ProviderId, entries);

        var indexes = await BuildIdentityIndexesAsync(ct);
        var origins = await LoadOriginIndexAsync(provider.ProviderId, ct);
        var pendingLinks = new List<PendingLinkUpsert>();
        var pendingProviderOnItem = new HashSet<(Guid ItemId, string Provider)>();
        var imported = 0;
        var linkedExisting = 0;
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (await IsOriginSuppressedAsync(provider.ProviderId, entry.ExternalId, ct))
                continue;

            if (origins.TryGet(entry.ExternalId, out var linkedId))
            {
                var linked = await _items.GetByIdAsync(linkedId, ct);
                if (linked is not null && !linked.IsDeleted)
                    continue;

                // Link pointed at soft-deleted / missing item — strip and continue as unlinked.
                await RemoveLinkAsync(linkedId, provider.ProviderId, ct);
                origins.Remove(entry.ExternalId);
            }

            if (TryFindIdentity(indexes, entry, out var vaultId))
            {
                var existing = await _items.GetByIdAsync(vaultId, ct);
                var providerLinked = existing is not null &&
                    (HasProviderLink(existing, provider.ProviderId) ||
                     pendingProviderOnItem.Contains((vaultId, provider.ProviderId)));
                // Same provider already linked under another origin = distinct store rows; don't collapse.
                if (existing is not null && !existing.IsDeleted && !providerLinked)
                {
                    var mismatch = SoftMerge(existing, entry, provider.ProviderId, provider.Capabilities.SupportsFavorites);
                    await _items.SaveAsync(existing, ct, touchModifiedAt: false);
                    QueueLinkUpsert(
                        pendingLinks, pendingProviderOnItem,
                        vaultId, provider.ProviderId, entry.ExternalId, LinkHash(existing), mismatch);
                    origins.Set(entry.ExternalId, vaultId);
                    IndexItem(indexes, existing);
                    linkedExisting++;
                    continue;
                }

                // Survivor already has this provider (typical after consolidate dropped a 2nd origin).
                // Do not spawn a duplicate vault row — suppress and skip.
                if (existing is not null && !existing.IsDeleted && providerLinked)
                {
                    await SuppressOriginAsync(provider.ProviderId, entry.ExternalId, existing.Id, ct);
                    LoggingConfiguration.LogInfo(
                        $"Skipped re-import of {provider.ProviderId}:{entry.ExternalId} — identity matches {existing.Id} which already has that provider (post-consolidate).",
                        nameof(VaultImportService));
                    continue;
                }
            }

            var item = new VaultItem { Id = Guid.NewGuid() };
            ApplyEntry(item, entry, provider.ProviderId, provider.Capabilities.SupportsFavorites);
            item.IsDeleted = false;
            await _items.SaveAsync(item, ct, touchModifiedAt: false);
            QueueLinkUpsert(
                pendingLinks, pendingProviderOnItem,
                item.Id, provider.ProviderId, entry.ExternalId, LinkHash(item), mismatch: false);
            origins.Set(entry.ExternalId, item.Id);
            IndexItem(indexes, item);
            imported++;
        }

        await UpsertLinksBatchAsync(pendingLinks, ct);

        LoggingConfiguration.LogInfo(
            $"Imported {imported} missing from {provider.ProviderId} (linked existing={linkedExisting}).",
            nameof(VaultImportService));
        return imported + linkedExisting;
    }

    /// <summary>
    /// Flag password mismatches on linked items (do not overwrite vault). Soft-fills empty vault fields.
    /// </summary>
    public async Task<VaultSyncResult> ScanConflictsAsync(IVaultProvider provider, CancellationToken ct = default)
    {
        if (!provider.IsConnected)
            throw new InvalidOperationException($"{provider.DisplayName} is not connected.");

        var entries = ExcludeDeletedItemsFolders(await provider.ListEntriesAsync(ct), provider.ProviderId);
        ProviderSessionService.Instance.CacheRemoteEntries(provider.ProviderId, entries);

        var origins = await LoadOriginIndexAsync(provider.ProviderId, ct);
        var pendingLinks = new List<PendingLinkUpsert>();
        var result = new VaultSyncResult();
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (!origins.TryGet(entry.ExternalId, out var existingId))
                continue;

            var local = await _items.GetByIdAsync(existingId, ct);
            if (local is null || local.IsDeleted)
            {
                if (local?.IsDeleted == true)
                {
                    await RemoveLinkAsync(local.Id, provider.ProviderId, ct);
                    origins.Remove(entry.ExternalId);
                }

                continue;
            }

            // Ensure plaintext before SoftMerge — encrypted vault vs provider plaintext false-flags every row.
            var plain = await _items.GetPasswordAsync(local.Id, ct);
            if (plain is not null)
                local.Password = plain;

            var mismatch = SoftMerge(local, entry, provider.ProviderId, provider.Capabilities.SupportsFavorites);
            // Keep origin Created/Updated — do not stamp import/scan time (breaks Diff "newer").
            await _items.SaveAsync(local, ct, touchModifiedAt: false);

            if (mismatch)
            {
                ProviderSessionService.Instance.CacheRemoteEntry(provider.ProviderId, entry);
                pendingLinks.Add(new PendingLinkUpsert(
                    local.Id, provider.ProviderId, entry.ExternalId, LinkHash(local), Mismatch: true));
                result.Conflicts++;
            }
            else
            {
                pendingLinks.Add(new PendingLinkUpsert(
                    local.Id, provider.ProviderId, entry.ExternalId, LinkHash(local), Mismatch: false));
                result.Unchanged++;
            }
        }

        await UpsertLinksBatchAsync(pendingLinks, ct);

        LoggingConfiguration.LogInfo(
            $"Conflict scan {provider.ProviderId}: unchanged={result.Unchanged}, conflicts={result.Conflicts}.",
            nameof(VaultImportService));
        return result;
    }

    /// <summary>
    /// Drop provider entries whose Path sits under recycle/trash/deleted-items folders.
    /// </summary>
    private static IReadOnlyList<ProviderEntry> ExcludeDeletedItemsFolders(
        IReadOnlyList<ProviderEntry> entries,
        string providerId)
    {
        var kept = new List<ProviderEntry>(entries.Count);
        var skipped = 0;
        foreach (var entry in entries)
        {
            if (VaultConsolidateHints.IsDeletedItemsFolderPath(entry.Path))
            {
                skipped++;
                continue;
            }

            kept.Add(entry);
        }

        if (skipped > 0)
        {
            LoggingConfiguration.LogInfo(
                $"Skipped {skipped} {providerId} entr{(skipped == 1 ? "y" : "ies")} under recycle/trash/deleted folders.",
                nameof(VaultImportService));
        }

        return kept;
    }

    private static void ApplyEntry(VaultItem item, ProviderEntry entry, string providerId, bool syncFavorites)
    {
        item.Title = entry.Title;
        item.ItemType = entry.ItemType;
        item.Username = entry.Username;
        item.Password = entry.Password;
        item.Url = VaultSecureNotePayload.IsSentinelUrl(entry.Url) ? null : entry.Url;
        item.Notes = entry.Notes;
        if (entry.Fields.Count > 0)
            VaultSecureNotePayload.ApplyFieldsToItem(item, entry.Fields);
        else
            VaultSecureNotePayload.NormalizeVaultItem(item);
        item.TotpSecret = string.IsNullOrWhiteSpace(entry.Totp) ? item.TotpSecret : entry.Totp;
        if (syncFavorites)
            item.IsFavorite = entry.IsFavorite;
        EnsureOriginProvider(item, providerId);
        ApplyOriginTimestamps(item, entry, force: true);
    }

    /// <summary>Set first-import provenance once; never overwrite a later soft-merge.</summary>
    private static void EnsureOriginProvider(VaultItem item, string providerId)
    {
        if (string.IsNullOrWhiteSpace(providerId))
            return;
        if (string.Equals(providerId, "Shared", StringComparison.OrdinalIgnoreCase))
            return;
        if (!string.IsNullOrWhiteSpace(item.OriginProvider))
            return;
        item.OriginProvider = providerId.Trim();
    }

    /// <summary>
    /// True when this vault row already has an origin link for <paramref name="providerId"/>.
    /// Same-store duplicates must stay as separate vault rows (one ExternalLink per provider).
    /// </summary>
    private static bool HasProviderLink(VaultItem item, string providerId) =>
        item.ExternalLinks?.Any(l =>
            string.Equals(l.Provider, providerId, StringComparison.OrdinalIgnoreCase)) == true;

    private static void QueueLinkUpsert(
        List<PendingLinkUpsert> pendingLinks,
        HashSet<(Guid ItemId, string Provider)> pendingProviderOnItem,
        Guid itemId,
        string provider,
        string externalId,
        string hash,
        bool mismatch)
    {
        pendingLinks.Add(new PendingLinkUpsert(itemId, provider, externalId, hash, mismatch));
        pendingProviderOnItem.Add((itemId, provider));
    }

    /// <summary>
    /// Soft-merge provider into vault. Returns true when both sides have non-empty differing passwords (Diff needed).
    /// </summary>
    private static bool SoftMerge(VaultItem vault, ProviderEntry entry, string providerId, bool syncFavorites)
    {
        if (string.IsNullOrWhiteSpace(vault.Title))
            vault.Title = entry.Title;
        if (string.IsNullOrWhiteSpace(vault.Username))
            vault.Username = entry.Username;
        if (VaultSecureNotePayload.IsSentinelUrl(vault.Url))
            vault.Url = null;
        if (string.IsNullOrWhiteSpace(vault.Url) &&
            !VaultSecureNotePayload.IsSentinelUrl(entry.Url) &&
            !string.IsNullOrWhiteSpace(entry.Url))
            vault.Url = entry.Url;
        if (string.IsNullOrWhiteSpace(vault.PayloadJson) && entry.Fields.Count > 0)
        {
            VaultSecureNotePayload.ApplyFieldsToItem(vault, entry.Fields);
            // Replace collapsed LastPass Key:Value Notes with free-text from the provider.
            if (VaultSecureNotePayload.HasLastPassNoteTypeMarker(vault.Notes) ||
                string.IsNullOrWhiteSpace(vault.Notes))
                vault.Notes = entry.Notes;
        }
        else
            VaultSecureNotePayload.NormalizeVaultItem(vault);

        if (string.IsNullOrWhiteSpace(vault.Notes))
            vault.Notes = entry.Notes;
        if (string.IsNullOrWhiteSpace(vault.TotpSecret) && !string.IsNullOrWhiteSpace(entry.Totp))
            vault.TotpSecret = entry.Totp;
        // Adopt provider type when Shared still has the default Login from a prior blind import.
        if (vault.ItemType == VaultItemType.Login && entry.ItemType != VaultItemType.Login)
            vault.ItemType = entry.ItemType;
        if (syncFavorites && !vault.IsFavorite && entry.IsFavorite)
            vault.IsFavorite = true;

        EnsureOriginProvider(vault, providerId);

        // Repair import-stamped vault times so Diff "newer" can compare real origin dates.
        ApplyOriginTimestamps(vault, entry, force: false);

        var vaultPwd = PlainPassword(vault.Password);
        var remotePwd = PlainPassword(entry.Password);
        if (string.IsNullOrEmpty(vaultPwd) && !string.IsNullOrEmpty(remotePwd))
        {
            vault.Password = entry.Password;
            return false;
        }

        if (string.IsNullOrEmpty(remotePwd) || string.IsNullOrEmpty(vaultPwd))
            return false;

        return !string.Equals(vaultPwd, remotePwd, StringComparison.Ordinal);
    }

    /// <summary>
    /// Copy provider Created/Updated onto the vault row.
    /// <paramref name="force"/> (new import) always prefers provider times when present.
    /// Otherwise only rewrite when vault times look like an import stamp (Created≈Modified, after provider).
    /// </summary>
    private static void ApplyOriginTimestamps(VaultItem vault, ProviderEntry entry, bool force)
    {
        var providerCreated = ToUtc(entry.CreatedAt);
        var providerModified = ToUtc(entry.ModifiedAt) ?? providerCreated;

        if (providerCreated is DateTime pc &&
            (force || vault.CreatedAt == default || vault.CreatedAt > pc))
            vault.CreatedAt = pc;

        if (providerModified is null)
            return;

        var pm = providerModified.Value;
        if (force || vault.ModifiedAt is null || vault.ModifiedAt == default)
        {
            vault.ModifiedAt = pm;
            return;
        }

        if (!LooksLikeImportStamp(vault, pm))
            return;

        vault.ModifiedAt = pm;
        if (providerCreated is DateTime created && vault.CreatedAt > created)
            vault.CreatedAt = created;
    }

    /// <summary>
    /// Vault Created≈Modified and both clearly after the provider content time → import stamp, not a real edit.
    /// </summary>
    private static bool LooksLikeImportStamp(VaultItem vault, DateTime providerModifiedUtc)
    {
        if (vault.ModifiedAt is not DateTime vaultMod)
            return false;
        var created = vault.CreatedAt;
        if (created == default)
            return false;
        if (Math.Abs((vaultMod - created).TotalSeconds) > 5)
            return false;
        return vaultMod > providerModifiedUtc.AddMinutes(1);
    }

    private static DateTime? ToUtc(DateTime? value)
    {
        if (value is null || value == default)
            return null;
        return value.Value.Kind switch
        {
            DateTimeKind.Utc => value.Value,
            DateTimeKind.Local => value.Value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value.Value, DateTimeKind.Utc)
        };
    }

    private static string PlainPassword(string? stored)
    {
        var raw = (stored ?? "").Trim();
        if (string.IsNullOrEmpty(raw))
            return "";
        if (!Secrets.IsEncrypted(raw))
            return raw;
        try
        {
            return Secrets.Unprotect(raw).Trim();
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, "Failed to decrypt password for merge/compare.", nameof(VaultImportService));
            return raw;
        }
    }

    private static string LinkHash(VaultItem item) => VaultItemService.ContentHash(item);

    /// <summary>Keep vault password; clear mismatch; push vault → all linked write-back providers.</summary>
    public async Task<VaultPushResult> UseVaultPasswordAsync(Guid itemId, string providerId, CancellationToken ct = default)
    {
        var item = await _items.GetByIdAsync(itemId, ct) ?? throw new InvalidOperationException("Item not found.");
        var link = await GetLinkAsync(itemId, providerId, ct);
        if (link is not null && !string.IsNullOrWhiteSpace(link.ExternalId))
            await UpsertLinkAsync(itemId, providerId, link.ExternalId, LinkHash(item), mismatch: false, ct);

        return await PushToLinkedProvidersAsync(item, ct);
    }

    /// <summary>Take provider password into vault (soft-merge other empties); clear mismatch; push out.</summary>
    public async Task<VaultPushResult> UseProviderPasswordAsync(
        Guid itemId,
        ProviderEntry remote,
        string providerId,
        CancellationToken ct = default)
    {
        var item = await _items.GetByIdAsync(itemId, ct)
                   ?? new VaultItem { Id = itemId == Guid.Empty ? Guid.NewGuid() : itemId };
        SoftMerge(item, remote, providerId, syncFavorites: true);
        // Explicit: adopt provider password even when vault had a different non-empty value.
        item.Password = remote.Password;
        await _items.SaveAsync(item, ct);
        await UpsertLinkAsync(item.Id, providerId, remote.ExternalId, LinkHash(item), mismatch: false, ct);
        return await PushToLinkedProvidersAsync(item, ct);
    }

    public async Task SyncEntryToProviderAsync(Guid itemId, string providerId, CancellationToken ct = default)
    {
        await UseVaultPasswordAsync(itemId, providerId, ct);
    }

    public async Task SyncEntryToSharedAsync(Guid itemId, ProviderEntry remote, string providerId, CancellationToken ct = default)
    {
        await UseProviderPasswordAsync(itemId, remote, providerId, ct);
    }

    /// <summary>
    /// Remove a provider origin link from a vault item (false match / not the same entry).
    /// Next Sync can import that provider entry as its own vault row.
    /// </summary>
    public async Task UnlinkProviderAsync(Guid itemId, string providerId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        await RemoveLinkAsync(itemId, providerId, ct);
        LoggingConfiguration.LogInfo(
            $"Unlinked {providerId} from vault item {itemId}.",
            nameof(VaultImportService));
    }

    /// <summary>
    /// Delete this Shared vault row and every linked provider origin (remote delete when supported).
    /// Suppresses origins that cannot be deleted so Sync will not resurrect them.
    /// </summary>
    public Task<VaultDeleteEverywhereResult> DeleteEverywhereAsync(
        Guid itemId,
        CancellationToken ct = default) =>
        DeleteSelectedAsync(itemId, providerIds: null, deleteVault: true, ct);

    /// <summary>
    /// Soft-delete the Shared row and/or selected linked provider origins.
    /// <paramref name="providerIds"/> null means every linked provider. Unselected origins stay linked
    /// so Sync can still see them; deleted origins are suppressed when remote delete is unavailable.
    /// </summary>
    public async Task<VaultDeleteEverywhereResult> DeleteSelectedAsync(
        Guid itemId,
        IReadOnlyCollection<string>? providerIds,
        bool deleteVault,
        CancellationToken ct = default)
    {
        var result = new VaultDeleteEverywhereResult();
        var item = await _items.GetByIdAsync(itemId, ct)
                   ?? throw new InvalidOperationException("Vault item not found.");
        if (item.IsDeleted)
            throw new InvalidOperationException("Vault item is already deleted.");

        var links = (await GetLinksForItemAsync(itemId, ct))
            .Where(l => !string.IsNullOrWhiteSpace(l.Provider) &&
                        !string.Equals(l.Provider, "Shared", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(l.ExternalId))
            .Where(l => providerIds is null ||
                        providerIds.Contains(l.Provider, StringComparer.OrdinalIgnoreCase))
            .ToList();

        if (!deleteVault && links.Count == 0)
            throw new InvalidOperationException("Select the vault entry and/or at least one provider.");

        foreach (var link in links)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var provider = await ProviderSessionService.Instance.EnsureConnectedAsync(link.Provider, ct);
                if (!provider.Capabilities.SupportsDelete)
                {
                    await SuppressOriginAsync(link.Provider, link.ExternalId, itemId, ct);
                    result.ProvidersSkipped++;
                    result.Messages.Add(
                        $"{provider.DisplayName}: delete not supported — suppressed from re-import.");
                    continue;
                }

                await provider.DeleteEntryAsync(link.ExternalId, ct);
                result.ProvidersDeleted++;
                result.Messages.Add($"Deleted {provider.DisplayName} origin ({link.ExternalId}).");
            }
            catch (Exception ex)
            {
                LoggingConfiguration.LogException(ex,
                    $"DeleteEverywhere {link.Provider}:{link.ExternalId} failed.",
                    nameof(VaultImportService));
                await SuppressOriginAsync(link.Provider, link.ExternalId, itemId, ct);
                result.ProvidersFailed++;
                result.Messages.Add(
                    $"{link.Provider}: delete failed ({ex.Message}) — suppressed so Sync won't resurrect.");
            }
        }

        if (deleteVault)
        {
            await RemoveAllLinksForItemAsync(itemId, ct);
            await _items.DeleteAsync(itemId, softDelete: true, ct);
            result.VaultDeleted = true;
        }
        else
        {
            foreach (var link in links)
                await RemoveLinkAsync(itemId, link.Provider, ct);
        }

        LoggingConfiguration.LogInfo(
            $"DeleteSelected {itemId}: vault={(result.VaultDeleted ? "soft-deleted" : "kept")}; remotes del={result.ProvidersDeleted} fail={result.ProvidersFailed} skip={result.ProvidersSkipped}.",
            nameof(VaultImportService));
        return result;
    }

    public static List<ConsolidateSuggestGroup> BuildSuggestedGroups(IEnumerable<VaultItem> items) =>
        VaultConsolidateHints.BuildSuggestedGroups(items);

    public static bool MergeNeedsFieldResolve(VaultItem survivor, IReadOnlyList<VaultItem> donors) =>
        VaultConsolidateHints.MergeNeedsFieldResolve(survivor, donors);

    public static string? PublicUserDomainKey(string? username, string? url) =>
        VaultConsolidateHints.UserDomainKey(username, url);
}

