using Authenticator.Data;
using Authenticator.Data.Models;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Order;
using Microsoft.EntityFrameworkCore;

namespace Authenticator.Benchmarks;

/// <summary>
/// Mirrors VaultImportService.UpsertLinkInDbAsync: per-item lookup + SaveChanges.
/// Baseline for Priority-2 batching work.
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

    [Benchmark(Description = "Per-item UpsertLink (current import pattern)")]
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

    /// <summary>Copy of VaultImportService.UpsertLinkInDbAsync for isolated measurement.</summary>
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
