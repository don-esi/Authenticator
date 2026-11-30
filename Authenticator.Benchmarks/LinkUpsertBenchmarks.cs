using Authenticator.Data;
using Authenticator.Data.Models;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Order;
using Microsoft.EntityFrameworkCore;

namespace Authenticator.Benchmarks;

/// <summary>
/// Per-item vs batched ExternalLink upsert (Priority-2 import batching).
/// </summary>
[MemoryDiagnoser]
[Orderer(SummaryOrderPolicy.FastestToSlowest)]
public class LinkUpsertBenchmarks : IDisposable
{
    private string _dir = null!;
    private string _dbPath = null!;
    private List<(Guid ItemId, string ExternalId)> _links = null!;

    [Params(50, 200)]
    public int LinkCount { get; set; }

    [GlobalSetup]
    public async Task GlobalSetup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "Authenticator.Benchmarks", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _dbPath = Path.Combine(_dir, "offline-vault.db");

        await using (var db = new OfflineVaultDbContext(_dbPath))
        {
            await db.Database.EnsureCreatedAsync();
            for (var i = 0; i < LinkCount; i++)
            {
                db.VaultItems.Add(new VaultItem
                {
                    Id = Guid.NewGuid(),
                    Title = $"Item {i}",
                    ItemType = VaultItemType.Login,
                    CreatedAt = DateTime.UtcNow
                });
            }

            await db.SaveChangesAsync();
            _links = await db.VaultItems.AsNoTracking()
                .Select(i => new ValueTuple<Guid, string>(i.Id, i.Id.ToString("N")))
                .ToListAsync();
        }
    }

    [Benchmark(Baseline = true, Description = "Per-item UpsertLink (legacy import pattern)")]
    public async Task UpsertLinks_PerItem()
    {
        foreach (var (itemId, externalId) in _links)
        {
            await UpsertLinkInDbAsync(
                new OfflineVaultDbContext(_dbPath),
                itemId,
                "KeePass",
                externalId,
                hash: "deadbeef",
                mismatch: false,
                CancellationToken.None);
        }
    }

    [Benchmark(Description = "Batched UpsertLink (one query + one SaveChanges)")]
    public async Task UpsertLinks_Batched()
    {
        var pending = _links
            .Select(l => (l.ItemId, Provider: "KeePass", l.ExternalId, Hash: "deadbeef", Mismatch: false))
            .ToList();
        await UpsertLinksInDbBatchAsync(new OfflineVaultDbContext(_dbPath), pending, CancellationToken.None);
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
                if (!string.IsNullOrWhiteSpace(externalId))
                    link.ExternalId = externalId;
                link.ContentHash = hash;
                link.IsMismatch = mismatch;
                link.LastSyncedAt = DateTime.UtcNow;
            }

            await db.SaveChangesAsync(ct);
        }
    }

    private static async Task UpsertLinksInDbBatchAsync(
        DbContext db,
        IReadOnlyList<(Guid ItemId, string Provider, string ExternalId, string Hash, bool Mismatch)> pending,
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

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, recursive: true);
        }
        catch
        {
            // best-effort cleanup
        }
    }
}
