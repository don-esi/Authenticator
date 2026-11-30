namespace Authenticator.Services.Providers;

public sealed partial class VaultImportService
{
    private static async Task<ExternalLink?> GetLinkAsync(Guid itemId, string provider, CancellationToken ct)
    {
        if (ConnectionConfig.IsOfflineMode)
        {
            await using var offline = new OfflineVaultDbContext();
            return await offline.ExternalLinks.AsNoTracking()
                .FirstOrDefaultAsync(l => l.ItemId == itemId && l.Provider == provider, ct);
        }

        await using var db = new AuthenticatorDbContext();
        return await db.ExternalLinks.AsNoTracking()
            .FirstOrDefaultAsync(l => l.ItemId == itemId && l.Provider == provider, ct);
    }

    private static async Task<List<ExternalLink>> GetLinksForItemAsync(Guid itemId, CancellationToken ct)
    {
        if (ConnectionConfig.IsOfflineMode)
        {
            await using var offline = new OfflineVaultDbContext();
            return await offline.ExternalLinks.AsNoTracking()
                .Where(l => l.ItemId == itemId)
                .ToListAsync(ct);
        }

        await using var db = new AuthenticatorDbContext();
        return await db.ExternalLinks.AsNoTracking()
            .Where(l => l.ItemId == itemId)
            .ToListAsync(ct);
    }

    /// <summary>
    /// Normalized external-id → live vault item for one provider (single query for bulk import/sync).
    /// </summary>
    private sealed class OriginIndex
    {
        public Dictionary<string, Guid> ByExternalId { get; } = new(StringComparer.Ordinal);

        public void Set(string? externalId, Guid itemId)
        {
            var norm = ProviderSessionService.NormalizeExternalId(externalId);
            if (!string.IsNullOrEmpty(norm))
                ByExternalId[norm] = itemId;
        }

        public void Remove(string? externalId)
        {
            var norm = ProviderSessionService.NormalizeExternalId(externalId);
            if (!string.IsNullOrEmpty(norm))
                ByExternalId.Remove(norm);
        }

        public bool TryGet(string? externalId, out Guid itemId)
        {
            var norm = ProviderSessionService.NormalizeExternalId(externalId);
            if (string.IsNullOrEmpty(norm))
            {
                itemId = default;
                return false;
            }

            return ByExternalId.TryGetValue(norm, out itemId);
        }
    }

    private static async Task<OriginIndex> LoadOriginIndexAsync(string provider, CancellationToken ct)
    {
        async Task<OriginIndex> Load(DbContext db)
        {
            var index = new OriginIndex();
            var rows = await (
                from link in db.Set<ExternalLink>().AsNoTracking()
                join item in db.Set<VaultItem>().AsNoTracking() on link.ItemId equals item.Id
                where link.Provider == provider && !item.IsDeleted
                select new { link.ExternalId, link.ItemId }
            ).ToListAsync(ct);

            foreach (var row in rows)
                index.Set(row.ExternalId, row.ItemId);
            return index;
        }

        if (ConnectionConfig.IsOfflineMode)
        {
            await using var offline = new OfflineVaultDbContext();
            return await Load(offline);
        }

        await using var shared = new AuthenticatorDbContext();
        return await Load(shared);
    }

    private readonly record struct PendingLinkUpsert(
        Guid ItemId,
        string Provider,
        string ExternalId,
        string Hash,
        bool Mismatch);

    private static async Task SuppressOriginAsync(
        string provider,
        string? externalId,
        Guid mergedIntoItemId,
        CancellationToken ct)
    {
        var raw = (externalId ?? "").Trim();
        var norm = ProviderSessionService.NormalizeExternalId(raw);
        if (string.IsNullOrWhiteSpace(provider) || string.IsNullOrEmpty(norm))
            return;

        async Task Upsert(DbContext db)
        {
            var set = db.Set<SuppressedExternalOrigin>();
            var existing = await set.FirstOrDefaultAsync(
                s => s.Provider == provider && s.ExternalIdNormalized == norm, ct);
            if (existing is null)
            {
                set.Add(new SuppressedExternalOrigin
                {
                    Provider = provider,
                    ExternalIdNormalized = norm,
                    ExternalIdRaw = raw,
                    MergedIntoItemId = mergedIntoItemId,
                    CreatedAtUtc = DateTime.UtcNow
                });
            }
            else
            {
                existing.MergedIntoItemId = mergedIntoItemId;
                existing.ExternalIdRaw = raw;
                existing.CreatedAtUtc = DateTime.UtcNow;
            }

            await db.SaveChangesAsync(ct);
        }

        if (!ConnectionConfig.IsOfflineMode)
        {
            await new VaultMigrationService().EnsureSchemaOnlyAsync(ct);
            await using var db = new AuthenticatorDbContext();
            await Upsert(db);
        }

        try
        {
            await new OfflineVaultService().EnsureCreatedAsync(ct);
            await using var offline = new OfflineVaultDbContext();
            await Upsert(offline);
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, "Offline suppress origin failed.", nameof(VaultImportService));
        }
    }

    private static async Task<bool> IsOriginSuppressedAsync(
        string provider,
        string? externalId,
        CancellationToken ct)
    {
        var norm = ProviderSessionService.NormalizeExternalId(externalId);
        if (string.IsNullOrWhiteSpace(provider) || string.IsNullOrEmpty(norm))
            return false;

        async Task<bool> Exists(DbContext db) =>
            await db.Set<SuppressedExternalOrigin>().AsNoTracking()
                .AnyAsync(s => s.Provider == provider && s.ExternalIdNormalized == norm, ct);

        try
        {
            if (ConnectionConfig.IsOfflineMode)
            {
                await new OfflineVaultService().EnsureCreatedAsync(ct);
                await using var offline = new OfflineVaultDbContext();
                return await Exists(offline);
            }

            await new VaultMigrationService().EnsureSchemaOnlyAsync(ct);
            await using var db = new AuthenticatorDbContext();
            return await Exists(db);
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, "Suppress origin lookup failed.", nameof(VaultImportService));
            return false;
        }
    }

    private static async Task RemoveAllLinksForItemAsync(Guid itemId, CancellationToken ct)
    {
        async Task Wipe(DbContext db)
        {
            await db.Set<ExternalLink>().Where(l => l.ItemId == itemId).ExecuteDeleteAsync(ct);
        }

        if (!ConnectionConfig.IsOfflineMode)
        {
            await using var db = new AuthenticatorDbContext();
            await Wipe(db);
        }

        try
        {
            await using var offline = new OfflineVaultDbContext();
            await Wipe(offline);
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, "Offline remove-all links failed.", nameof(VaultImportService));
        }
    }

    private sealed class IdentityIndexes
    {
        public Dictionary<string, Guid> ByUserDomain { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Guid> ByTitleUser { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<Guid, string?> Titles { get; } = new();
    }

    private static async Task<IdentityIndexes> BuildIdentityIndexesAsync(CancellationToken ct)
    {
        List<(Guid Id, string? Title, string? Username, string? Url)> rows;
        if (ConnectionConfig.IsOfflineMode)
        {
            await using var offline = new OfflineVaultDbContext();
            rows = await offline.VaultItems.AsNoTracking()
                .Where(i => !i.IsDeleted)
                .Select(i => new ValueTuple<Guid, string?, string?, string?>(i.Id, i.Title, i.Username, i.Url))
                .ToListAsync(ct);
        }
        else
        {
            await using var db = new AuthenticatorDbContext();
            rows = await db.VaultItems.AsNoTracking()
                .Where(i => !i.IsDeleted)
                .Select(i => new ValueTuple<Guid, string?, string?, string?>(i.Id, i.Title, i.Username, i.Url))
                .ToListAsync(ct);
        }

        var indexes = new IdentityIndexes();
        foreach (var (id, title, username, url) in rows)
            IndexKeys(indexes, id, title, username, url);
        return indexes;
    }

    private static void IndexItem(IdentityIndexes indexes, VaultItem item) =>
        IndexKeys(indexes, item.Id, item.Title, item.Username, item.Url);

    private static void IndexKeys(
        IdentityIndexes indexes,
        Guid id,
        string? title,
        string? username,
        string? url)
    {
        indexes.Titles[id] = title;

        var primary = UserDomainKey(username, url);
        if (primary is not null)
            indexes.ByUserDomain.TryAdd(primary, id);

        var secondary = TitleUserKey(title, username);
        if (secondary is not null)
            indexes.ByTitleUser.TryAdd(secondary, id);
    }

    private static bool TryFindIdentity(IdentityIndexes indexes, ProviderEntry entry, out Guid id)
    {
        id = default;
        var primary = UserDomainKey(entry.Username, entry.Url);
        if (primary is not null &&
            indexes.ByUserDomain.TryGetValue(primary, out id) &&
            indexes.Titles.TryGetValue(id, out var vaultTitle) &&
            TitlesCompatible(vaultTitle, entry.Title))
            return true;

        // Username+host hit with incompatible titles (e.g. Media vs HomeAssistant) → not a match.
        id = default;

        var secondary = TitleUserKey(entry.Title, entry.Username);
        return secondary is not null && indexes.ByTitleUser.TryGetValue(secondary, out id);
    }

    private static string? UserDomainKey(string? username, string? url)
    {
        var user = (username ?? "").Trim();
        if (string.IsNullOrEmpty(user))
            return null;
        var domain = NormalizeDomain(url);
        if (string.IsNullOrEmpty(domain))
            return null;
        return $"{user}\n{domain}";
    }

    private static string? TitleUserKey(string? title, string? username)
    {
        var t = (title ?? "").Trim();
        if (string.IsNullOrEmpty(t))
            return null;
        return $"{t}\n{(username ?? "").Trim()}";
    }

    /// <summary>
    /// Same login across stores often renames slightly; unrelated services on the same host must not merge
    /// when titles are clearly different (Media vs HomeAssistant).
    /// </summary>
    private static bool TitlesCompatible(string? vaultTitle, string? providerTitle)
    {
        var a = NormalizeTitle(vaultTitle);
        var b = NormalizeTitle(providerTitle);
        // Missing title on either side — allow soft-merge to fill.
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
            return true;
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
            return true;
        if (a.Contains(b, StringComparison.OrdinalIgnoreCase) ||
            b.Contains(a, StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    private static string NormalizeTitle(string? title)
    {
        var t = (title ?? "").Trim().ToLowerInvariant();
        if (t.StartsWith("http://", StringComparison.Ordinal) || t.StartsWith("https://", StringComparison.Ordinal))
        {
            var host = NormalizeDomain(t);
            if (!string.IsNullOrEmpty(host))
                t = host;
        }

        return t;
    }

    /// <summary>
    /// Identity host key: lowercase host, strip leading www., ignore path/query/fragment.
    /// Includes non-default port (e.g. media.zog.one:5000 vs :8123) so self-hosted apps don't collide.
    /// </summary>
    public static string? NormalizeDomain(string? url) => VaultDomain.NormalizeDomain(url);

    private static async Task UpsertLinkAsync(
        Guid itemId,
        string provider,
        string externalId,
        string hash,
        bool mismatch,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(externalId);
        await UpsertLinksBatchAsync(
            [new PendingLinkUpsert(itemId, provider, externalId, hash, mismatch)],
            ct);
    }

    private static async Task UpsertLinksBatchAsync(
        IReadOnlyList<PendingLinkUpsert> pending,
        CancellationToken ct)
    {
        if (pending.Count == 0)
            return;

        foreach (var p in pending)
            ArgumentException.ThrowIfNullOrWhiteSpace(p.ExternalId);

        if (ConnectionConfig.IsOfflineMode)
        {
            await UpsertLinksInDbBatchAsync(new OfflineVaultDbContext(), pending, ct);
            return;
        }

        await UpsertLinksInDbBatchAsync(new AuthenticatorDbContext(), pending, ct);

        try
        {
            await UpsertLinksInDbBatchAsync(new OfflineVaultDbContext(), pending, ct);
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, "Mirror ExternalLink batch to offline failed.", nameof(VaultImportService));
        }
    }

    private static async Task UpsertLinksInDbBatchAsync(
        DbContext db,
        IReadOnlyList<PendingLinkUpsert> pending,
        CancellationToken ct)
    {
        await using (db)
        {
            var itemIds = pending.Select(p => p.ItemId).Distinct().ToList();
            var providers = pending.Select(p => p.Provider).Distinct().ToList();
            var links = db.Set<ExternalLink>();
            var existing = await links
                .Where(l => itemIds.Contains(l.ItemId) && providers.Contains(l.Provider))
                .ToListAsync(ct);

            var byKey = existing.ToDictionary(l => (l.ItemId, l.Provider));
            var now = DateTime.UtcNow;

            foreach (var p in pending)
            {
                var key = (p.ItemId, p.Provider);
                if (byKey.TryGetValue(key, out var link))
                {
                    // Never replace a real origin id with a placeholder.
                    if (!string.IsNullOrWhiteSpace(p.ExternalId))
                        link.ExternalId = p.ExternalId;
                    link.ContentHash = p.Hash;
                    link.IsMismatch = p.Mismatch;
                    link.LastSyncedAt = now;
                }
                else
                {
                    var created = new ExternalLink
                    {
                        ItemId = p.ItemId,
                        Provider = p.Provider,
                        ExternalId = p.ExternalId,
                        ContentHash = p.Hash,
                        IsMismatch = p.Mismatch,
                        LastSyncedAt = now
                    };
                    links.Add(created);
                    byKey[key] = created;
                }
            }

            await db.SaveChangesAsync(ct);
        }
    }
}

