using System.Security.Cryptography;

namespace Authenticator.Services;

/// <summary>Related data to load with <see cref="VaultItemService.GetByIdAsync"/>.</summary>
[Flags]
public enum VaultItemLoad
{
    None = 0,
    Folder = 1,
    CustomFields = 2,
    ExternalLinks = 4,
    /// <summary>Folder + custom fields + external links (edit / Diff / merge).</summary>
    All = Folder | CustomFields | ExternalLinks,
}

public sealed class VaultItemService
{
    private readonly ISecretProtector _secrets;
    private readonly OfflineVaultService _offline;

    private static readonly object FolderCacheGate = new();
    private static List<VaultFolder>? _folderCache;
    private static string? _folderCacheKey;

    public VaultItemService(ISecretProtector? secrets = null, OfflineVaultService? offline = null)
    {
        _secrets = secrets ?? new SecretProtector();
        _offline = offline ?? new OfflineVaultService();
    }

    /// <param name="revealSecrets">
    /// When false (list UI), strip secret fields from memory — filter/tab switches stay cheap.
    /// Call <see cref="GetByIdAsync"/> before copy/edit.
    /// </param>
    public async Task<List<VaultItem>> GetItemsAsync(
        bool favoritesOnly = false,
        bool includeDeleted = false,
        bool revealSecrets = true,
        CancellationToken ct = default)
    {
        List<VaultItem> items;
        if (ConnectionConfig.IsOfflineMode)
        {
            items = await _offline.GetItemsAsync(favoritesOnly, includeDeleted, ct);
        }
        else
        {
            await using var db = new AuthenticatorDbContext();
            IQueryable<VaultItem> q = db.VaultItems.AsNoTracking().Include(i => i.ExternalLinks);
            if (revealSecrets)
            {
                // SplitQuery avoids the Include cartesian explosion that dominated consolidate load CPU.
                q = q.Include(i => i.Folder).Include(i => i.CustomFields).AsSplitQuery();
            }

            if (!includeDeleted) q = q.Where(i => !i.IsDeleted);
            if (favoritesOnly) q = q.Where(i => i.IsFavorite);
            items = await q.OrderBy(i => i.Title).ToListAsync(ct);
        }

        // Decrypt / clear off the UI thread — consolidate + large lists were burning WPF CPU here.
        await Task.Run(() =>
        {
            foreach (var item in items)
            {
                if (revealSecrets)
                    Reveal(item, includePassword: true);
                else
                    ClearSecrets(item);
                item.HasMismatch = item.ExternalLinks.Any(l => l.IsMismatch);
            }
        }, ct);
        return items;
    }

    public Task<VaultItem?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        GetByIdAsync(id, revealSecrets: true, revealPassword: true, VaultItemLoad.All, ct);

    /// <param name="revealPassword">
    /// When false, decrypt notes/TOTP/etc. but leave <see cref="VaultItem.Password"/> encrypted
    /// until <see cref="GetPasswordAsync"/> or a full reveal.
    /// </param>
    public Task<VaultItem?> GetByIdAsync(
        Guid id,
        bool revealSecrets,
        bool revealPassword,
        CancellationToken ct = default) =>
        GetByIdAsync(id, revealSecrets, revealPassword, VaultItemLoad.All, ct);

    /// <param name="load">
    /// Trim Includes for hot paths that only need scalars (or password via <see cref="GetPasswordAsync"/>).
    /// Mismatch is computed in SQL when <see cref="VaultItemLoad.ExternalLinks"/> is omitted.
    /// </param>
    public async Task<VaultItem?> GetByIdAsync(
        Guid id,
        bool revealSecrets,
        bool revealPassword,
        VaultItemLoad load,
        CancellationToken ct = default)
    {
        VaultItem? item;
        var includeLinks = (load & VaultItemLoad.ExternalLinks) != 0;
        var mismatchKnown = false;
        if (ConnectionConfig.IsOfflineMode)
        {
            item = await _offline.GetByIdAsync(id, ct);
            if (item is not null && !includeLinks)
            {
                item.HasMismatch = item.ExternalLinks.Any(l => l.IsMismatch);
                mismatchKnown = true;
                item.ExternalLinks = new List<ExternalLink>();
            }
        }
        else
        {
            await using var db = new AuthenticatorDbContext();
            IQueryable<VaultItem> q = db.VaultItems.AsNoTracking();
            if ((load & VaultItemLoad.Folder) != 0)
                q = q.Include(i => i.Folder);
            if ((load & VaultItemLoad.CustomFields) != 0)
                q = q.Include(i => i.CustomFields);
            if (includeLinks)
                q = q.Include(i => i.ExternalLinks);

            // Multiple Includes → split to avoid a wide join product.
            if (load != VaultItemLoad.None && load != VaultItemLoad.ExternalLinks)
                q = q.AsSplitQuery();

            item = await q.FirstOrDefaultAsync(i => i.Id == id, ct);
            if (item is not null && !includeLinks)
            {
                item.HasMismatch = await db.ExternalLinks.AsNoTracking()
                    .AnyAsync(l => l.ItemId == id && l.IsMismatch, ct);
                mismatchKnown = true;
            }
        }

        if (item is not null)
        {
            if (revealSecrets)
                Reveal(item, revealPassword);
            if (!mismatchKnown)
                item.HasMismatch = item.ExternalLinks.Any(l => l.IsMismatch);
        }
        return item;
    }

    /// <summary>Decrypts and returns the password only — used by copy / editor Reveal.</summary>
    public async Task<string?> GetPasswordAsync(Guid id, CancellationToken ct = default)
    {
        if (ConnectionConfig.IsOfflineMode)
        {
            var item = await _offline.GetByIdAsync(id, ct);
            if (item is null || string.IsNullOrEmpty(item.Password))
                return item?.Password;
            return _secrets.IsEncrypted(item.Password) ? _secrets.Unprotect(item.Password) : item.Password;
        }

        await using var db = new AuthenticatorDbContext();
        var encrypted = await db.VaultItems.AsNoTracking()
            .Where(i => i.Id == id)
            .Select(i => i.Password)
            .FirstOrDefaultAsync(ct);
        if (string.IsNullOrEmpty(encrypted))
            return encrypted;
        return _secrets.IsEncrypted(encrypted) ? _secrets.Unprotect(encrypted) : encrypted;
    }

    /// <summary>
    /// Builds an id→plaintext password map for search. Loaded on demand when the user types a query.
    /// </summary>
    public async Task<Dictionary<Guid, string>> GetPasswordIndexAsync(CancellationToken ct = default)
    {
        List<(Guid Id, string? Password)> rows;
        if (ConnectionConfig.IsOfflineMode)
        {
            var offlineItems = await _offline.GetItemsAsync(favoritesOnly: false, includeDeleted: false, ct);
            rows = offlineItems.Select(i => (i.Id, i.Password)).ToList();
        }
        else
        {
            await using var db = new AuthenticatorDbContext();
            rows = await db.VaultItems.AsNoTracking()
                .Where(i => !i.IsDeleted)
                .Select(i => new ValueTuple<Guid, string?>(i.Id, i.Password))
                .ToListAsync(ct);
        }

        var index = new Dictionary<Guid, string>(rows.Count);
        foreach (var (id, password) in rows)
        {
            if (string.IsNullOrEmpty(password))
                continue;
            try
            {
                index[id] = _secrets.IsEncrypted(password) ? _secrets.Unprotect(password) : password;
            }
            catch (Exception ex)
            {
                LoggingConfiguration.LogException(ex, $"Failed to decrypt password for search index ({id}).", nameof(VaultItemService));
            }
        }

        return index;
    }

    /// <param name="touchModifiedAt">
    /// When true (edits / Diff Apply), bump <see cref="VaultItem.ModifiedAt"/> to now.
    /// When false (import / soft-merge scan), keep provider origin timestamps on the item.
    /// </param>
    public async Task<VaultItem> SaveAsync(
        VaultItem item,
        CancellationToken ct = default,
        bool touchModifiedAt = true)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Id == Guid.Empty) item.Id = Guid.NewGuid();
        if (touchModifiedAt)
            item.ModifiedAt = DateTime.UtcNow;
        else if (item.ModifiedAt is null || item.ModifiedAt == default)
            item.ModifiedAt = item.CreatedAt == default ? DateTime.UtcNow : item.CreatedAt;

        if (ConnectionConfig.IsOfflineMode)
        {
            Seal(item);
            await _offline.SaveAsync(item, queueChange: true, ct);
            Reveal(item, includePassword: true);
            return item;
        }

        await using var db = new AuthenticatorDbContext();
        var existing = await db.VaultItems
            .Include(i => i.CustomFields)
            .FirstOrDefaultAsync(i => i.Id == item.Id, ct);

        Seal(item);
        if (existing is null)
        {
            if (item.CreatedAt == default) item.CreatedAt = DateTime.UtcNow;
            // Don't cascade-insert navigation collections that belong to other tables.
            item.ExternalLinks = new List<ExternalLink>();
            db.VaultItems.Add(item);
        }
        else
        {
            db.Entry(existing).CurrentValues.SetValues(item);
            existing.ModifiedAt = item.ModifiedAt;
            // Replace custom fields simply
            db.VaultCustomFields.RemoveRange(existing.CustomFields);
            foreach (var field in item.CustomFields)
            {
                field.ItemId = existing.Id;
                SealField(field);
                db.VaultCustomFields.Add(field);
            }
        }
        await db.SaveChangesAsync(ct);
        Reveal(item, includePassword: true);
        await _offline.MirrorItemAsync(item, ct);
        return item;
    }

    public async Task SetFavoriteAsync(Guid id, bool favorite, CancellationToken ct = default)
    {
        // Patch only — avoid GetById/Save decrypt+reseal of secrets just to flip a star.
        var now = DateTime.UtcNow;
        if (ConnectionConfig.IsOfflineMode)
        {
            await _offline.SetFavoriteAsync(id, favorite, now, ct);
            return;
        }

        await using var db = new AuthenticatorDbContext();
        var item = await db.VaultItems.FirstOrDefaultAsync(i => i.Id == id, ct)
            ?? throw new InvalidOperationException("Item not found.");
        item.IsFavorite = favorite;
        item.ModifiedAt = now;
        await db.SaveChangesAsync(ct);
        await _offline.SetFavoriteAsync(id, favorite, now, ct);
    }

    /// <summary>Records credential use for Recents without bumping <see cref="VaultItem.ModifiedAt"/>.</summary>
    public async Task TouchLastUsedAsync(Guid id, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        if (ConnectionConfig.IsOfflineMode)
        {
            await _offline.TouchLastUsedAsync(id, now, ct);
            return;
        }

        await using var db = new AuthenticatorDbContext();
        var item = await db.VaultItems.FirstOrDefaultAsync(i => i.Id == id, ct);
        if (item is null)
            return;

        item.LastUsedAt = now;
        await db.SaveChangesAsync(ct);
        await _offline.TouchLastUsedAsync(id, now, ct);
    }

    public async Task DeleteAsync(Guid id, bool softDelete = true, CancellationToken ct = default)
    {
        if (ConnectionConfig.IsOfflineMode)
        {
            await _offline.DeleteAsync(id, softDelete, ct);
            return;
        }

        await using var db = new AuthenticatorDbContext();
        var item = await db.VaultItems.FirstOrDefaultAsync(i => i.Id == id, ct);
        if (item is null) return;
        if (softDelete)
        {
            item.IsDeleted = true;
            item.ModifiedAt = DateTime.UtcNow;
        }
        else
            db.VaultItems.Remove(item);
        await db.SaveChangesAsync(ct);
        await _offline.DeleteAsync(id, softDelete, ct);
    }

    public sealed record VaultPurgeResult(int ItemsDeleted, int LinksDeleted, int RemainingItems, int RemainingLinks);

    /// <summary>
    /// Hard-delete all Shared vault items, custom fields, and external links (folders kept).
    /// Clears conflict links, offline mirror, offline change queue, and provider Diff cache.
    /// Verifies remaining row counts (SQL fallback if EF delete leaves rows).
    /// </summary>
    public async Task<VaultPurgeResult> PurgeAllVaultDataAsync(CancellationToken ct = default)
    {
        Providers.ProviderSessionService.Instance.ClearRemoteCache();
        InvalidateFolderCache();

        LoggingConfiguration.LogInfo(
            $"Developer purge starting — profile={ConnectionConfig.ActiveProfileName}, " +
            $"server={ConnectionConfig.Server}, db={ConnectionConfig.Database}, offline={ConnectionConfig.IsOfflineMode}.",
            nameof(VaultItemService));

        var itemsDeleted = 0;
        var linksDeleted = 0;
        var remainingItems = 0;
        var remainingLinks = 0;

        if (!ConnectionConfig.IsOfflineMode)
        {
            await using var db = new AuthenticatorDbContext();
            linksDeleted = await db.ExternalLinks.CountAsync(ct);
            itemsDeleted = await db.VaultItems.CountAsync(ct);
            await db.ReconcileHistory.ExecuteDeleteAsync(ct);
            await db.ExternalLinks.ExecuteDeleteAsync(ct);
            await db.VaultCustomFields.ExecuteDeleteAsync(ct);
            await db.VaultItems.ExecuteDeleteAsync(ct);
            await db.OfflineChangeQueue.ExecuteDeleteAsync(ct);

            remainingLinks = await db.ExternalLinks.CountAsync(ct);
            remainingItems = await db.VaultItems.CountAsync(ct);
            if (remainingItems > 0 || remainingLinks > 0)
            {
                LoggingConfiguration.LogInfo(
                    $"EF purge left remaining items={remainingItems}, links={remainingLinks}; trying raw SQL.",
                    nameof(VaultItemService));
                await db.Database.ExecuteSqlRawAsync(
                    "DELETE FROM ReconcileHistory; DELETE FROM ExternalLinks; DELETE FROM VaultCustomFields; DELETE FROM VaultItems; DELETE FROM OfflineChangeQueue;",
                    ct);
                remainingLinks = await db.ExternalLinks.CountAsync(ct);
                remainingItems = await db.VaultItems.CountAsync(ct);
            }
        }

        try
        {
            await using var offline = new OfflineVaultDbContext();
            if (ConnectionConfig.IsOfflineMode)
            {
                linksDeleted = await offline.ExternalLinks.CountAsync(ct);
                itemsDeleted = await offline.VaultItems.CountAsync(ct);
            }

            await offline.ReconcileHistory.ExecuteDeleteAsync(ct);
            await offline.ExternalLinks.ExecuteDeleteAsync(ct);
            await offline.VaultCustomFields.ExecuteDeleteAsync(ct);
            await offline.VaultItems.ExecuteDeleteAsync(ct);
            await offline.OfflineChangeQueue.ExecuteDeleteAsync(ct);

            if (ConnectionConfig.IsOfflineMode)
            {
                remainingLinks = await offline.ExternalLinks.CountAsync(ct);
                remainingItems = await offline.VaultItems.CountAsync(ct);
            }
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, "Offline vault purge failed.", nameof(VaultItemService));
        }

        Providers.ProviderSessionService.Instance.ClearRemoteCache();

        if (remainingItems > 0 || remainingLinks > 0)
        {
            LoggingConfiguration.LogInfo(
                $"Purge incomplete: remaining items={remainingItems}, links={remainingLinks}.",
                nameof(VaultItemService));
            throw new InvalidOperationException(
                $"Purge did not clear the vault (remaining items={remainingItems}, links={remainingLinks}). " +
                $"Check connection profile {ConnectionConfig.ActiveProfileName} → {ConnectionConfig.Server}/{ConnectionConfig.Database}.");
        }

        LoggingConfiguration.LogInfo(
            $"Purged vault data: deleted items={itemsDeleted}, links={linksDeleted}; remaining=0.",
            nameof(VaultItemService));
        return new VaultPurgeResult(itemsDeleted, linksDeleted, remainingItems, remainingLinks);
    }

    public async Task<List<VaultFolder>> GetFoldersAsync(CancellationToken ct = default)
    {
        var cacheKey = FolderCacheKey();
        lock (FolderCacheGate)
        {
            if (_folderCache is not null &&
                string.Equals(_folderCacheKey, cacheKey, StringComparison.Ordinal))
                return _folderCache.ToList();
        }

        List<VaultFolder> folders;
        if (ConnectionConfig.IsOfflineMode)
            folders = await _offline.GetFoldersAsync(ct);
        else
        {
            await using var db = new AuthenticatorDbContext();
            folders = await db.VaultFolders.AsNoTracking().OrderBy(f => f.Name).ToListAsync(ct);
        }

        lock (FolderCacheGate)
        {
            _folderCache = folders;
            _folderCacheKey = cacheKey;
        }

        return folders.ToList();
    }

    public async Task<VaultFolder> SaveFolderAsync(VaultFolder folder, CancellationToken ct = default)
    {
        VaultFolder saved;
        if (ConnectionConfig.IsOfflineMode)
            saved = await _offline.SaveFolderAsync(folder, ct);
        else
        {
            await using var db = new AuthenticatorDbContext();
            if (folder.Id == 0)
                db.VaultFolders.Add(folder);
            else
                db.VaultFolders.Update(folder);
            await db.SaveChangesAsync(ct);
            saved = folder;
        }

        InvalidateFolderCache();
        return saved;
    }

    private static string FolderCacheKey() =>
        ConnectionConfig.IsOfflineMode
            ? "offline"
            : $"{ConnectionConfig.Server}|{ConnectionConfig.Database}";

    private static void InvalidateFolderCache()
    {
        lock (FolderCacheGate)
        {
            _folderCache = null;
            _folderCacheKey = null;
        }
    }

    /// <summary>
    /// Find or create a flat Shared vault folder by name (case-insensitive).
    /// Empty / "(none)" returns null (root / no folder).
    /// </summary>
    public async Task<VaultFolder?> EnsureFolderByNameAsync(string? name, CancellationToken ct = default)
    {
        var trimmed = (name ?? "").Trim();
        if (string.IsNullOrEmpty(trimmed) ||
            string.Equals(trimmed, "(none)", StringComparison.OrdinalIgnoreCase))
            return null;

        var existing = (await GetFoldersAsync(ct))
            .FirstOrDefault(f => string.Equals(f.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
            return existing;

        return await SaveFolderAsync(new VaultFolder { Name = trimmed }, ct);
    }

    public static string ContentHash(VaultItem item)
    {
        var payload = $"{item.Title}|{item.Username}|{item.Password}|{item.Url}|{item.EquivalentDomains}|{item.Notes}|{item.PayloadJson}|{item.IsFavorite}|{item.ItemType}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private void Seal(VaultItem item)
    {
        if (!string.IsNullOrEmpty(item.Password) && !_secrets.IsEncrypted(item.Password))
            item.Password = _secrets.Protect(item.Password);
        if (!string.IsNullOrEmpty(item.TotpSecret) && !_secrets.IsEncrypted(item.TotpSecret))
            item.TotpSecret = _secrets.Protect(item.TotpSecret);
        if (!string.IsNullOrEmpty(item.Notes) && !_secrets.IsEncrypted(item.Notes))
            item.Notes = _secrets.Protect(item.Notes);
        if (!string.IsNullOrEmpty(item.PayloadJson) && !_secrets.IsEncrypted(item.PayloadJson))
            item.PayloadJson = _secrets.Protect(item.PayloadJson);
        foreach (var f in item.CustomFields)
            SealField(f);
    }

    private void SealField(VaultCustomField field)
    {
        if (field.IsSecret && !string.IsNullOrEmpty(field.Value) && !_secrets.IsEncrypted(field.Value))
            field.Value = _secrets.Protect(field.Value);
    }

    private void Reveal(VaultItem item, bool includePassword)
    {
        try
        {
            if (includePassword && !string.IsNullOrEmpty(item.Password) && _secrets.IsEncrypted(item.Password))
                item.Password = _secrets.Unprotect(item.Password);
            if (!string.IsNullOrEmpty(item.TotpSecret) && _secrets.IsEncrypted(item.TotpSecret))
                item.TotpSecret = _secrets.Unprotect(item.TotpSecret);
            if (!string.IsNullOrEmpty(item.Notes) && _secrets.IsEncrypted(item.Notes))
                item.Notes = _secrets.Unprotect(item.Notes);
            if (!string.IsNullOrEmpty(item.PayloadJson) && _secrets.IsEncrypted(item.PayloadJson))
                item.PayloadJson = _secrets.Unprotect(item.PayloadJson);
            foreach (var f in item.CustomFields)
            {
                if (f.IsSecret && !string.IsNullOrEmpty(f.Value) && _secrets.IsEncrypted(f.Value))
                    f.Value = _secrets.Unprotect(f.Value);
            }
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, $"Failed to reveal vault item {item.Id}.", nameof(VaultItemService));
        }
    }

    private static void ClearSecrets(VaultItem item)
    {
        item.Password = null;
        item.TotpSecret = null;
        item.Notes = null;
        item.PayloadJson = null;
        foreach (var f in item.CustomFields)
        {
            if (f.IsSecret)
                f.Value = null;
        }
    }
}
