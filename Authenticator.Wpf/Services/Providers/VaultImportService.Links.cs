using Authenticator.Crypto;
using Authenticator.Data;
using Authenticator.Data.Models;
using Authenticator.Logging;
using Authenticator.Services;
using Microsoft.EntityFrameworkCore;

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

    private static async Task<Guid?> FindLinkedItemIdAsync(string provider, string externalId, CancellationToken ct)
    {
        var norm = ProviderSessionService.NormalizeExternalId(externalId);
        if (string.IsNullOrEmpty(norm))
            return null;

        // Prefer a live (non-deleted) vault row. Soft-deleted donors must not win origin lookup.
        async Task<Guid?> FindInDb(DbContext db)
        {
            var links = await db.Set<ExternalLink>().AsNoTracking()
                .Where(l => l.Provider == provider)
                .ToListAsync(ct);
            var match = links.FirstOrDefault(l =>
                string.Equals(
                    ProviderSessionService.NormalizeExternalId(l.ExternalId),
                    norm,
                    StringComparison.Ordinal));
            if (match is null)
                return null;

            var live = await db.Set<VaultItem>().AsNoTracking()
                .Where(i => i.Id == match.ItemId && !i.IsDeleted)
                .Select(i => (Guid?)i.Id)
                .FirstOrDefaultAsync(ct);
            return live;
        }

        if (ConnectionConfig.IsOfflineMode)
        {
            await using var offline = new OfflineVaultDbContext();
            return await FindInDb(offline);
        }

        await using var shared = new AuthenticatorDbContext();
        return await FindInDb(shared);
    }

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

        if (ConnectionConfig.IsOfflineMode)
        {
            await UpsertLinkInDbAsync(new OfflineVaultDbContext(), itemId, provider, externalId, hash, mismatch, ct);
            return;
        }

        await UpsertLinkInDbAsync(new AuthenticatorDbContext(), itemId, provider, externalId, hash, mismatch, ct);

        try
        {
            await UpsertLinkInDbAsync(new OfflineVaultDbContext(), itemId, provider, externalId, hash, mismatch, ct);
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, "Mirror ExternalLink to offline failed.", nameof(VaultImportService));
        }
    }

    private static async Task UpsertLinkInDbAsync(
        DbContext db,
        Guid itemId,
        string provider,
        string externalId,
        string hash,
        bool mismatch,
        CancellationToken ct)
    {
        await using (db)
        {
            var links = db.Set<ExternalLink>();
            var link = await links.FirstOrDefaultAsync(
                l => l.ItemId == itemId && l.Provider == provider, ct);
            if (link is null)
            {
                links.Add(new ExternalLink
                {
                    ItemId = itemId,
                    Provider = provider,
                    ExternalId = externalId,
                    ContentHash = hash,
                    IsMismatch = mismatch,
                    LastSyncedAt = DateTime.UtcNow
                });
            }
            else
            {
                // Never replace a real origin id with a placeholder.
                if (!string.IsNullOrWhiteSpace(externalId))
                    link.ExternalId = externalId;
                link.ContentHash = hash;
                link.IsMismatch = mismatch;
                link.LastSyncedAt = DateTime.UtcNow;
            }

            await db.SaveChangesAsync(ct);
        }
    }
}

