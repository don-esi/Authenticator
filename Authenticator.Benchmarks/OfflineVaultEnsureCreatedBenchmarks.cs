using Authenticator.Data;
using Authenticator.Services;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Order;

namespace Authenticator.Benchmarks;

/// <summary>
/// Offline vault EnsureCreated against a pre-existing SQLite file.
/// Cold = no schema checkpoint (historical every-call cost).
/// Warm = checkpoint current (optimized fast path).
/// </summary>
[MemoryDiagnoser]
[Orderer(SummaryOrderPolicy.FastestToSlowest)]
public class OfflineVaultEnsureCreatedBenchmarks : IDisposable
{
    private string _dir = null!;
    private string _dbPath = null!;
    private OfflineVaultService _service = null!;

    [GlobalSetup]
    public async Task GlobalSetup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "Authenticator.Benchmarks", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _dbPath = Path.Combine(_dir, "offline-vault.db");
        _service = new OfflineVaultService(dbPath: _dbPath);

        // Provision once so both benchmarks hit an existing database.
        OfflineSchemaCheckpoint.Clear(_dbPath);
        await _service.EnsureCreatedAsync();
        OfflineSchemaCheckpoint.MarkCurrent(_dbPath);
    }

    [IterationSetup(Target = nameof(EnsureCreated_ExistingDb_Cold))]
    public void SetupCold() => OfflineSchemaCheckpoint.Clear(_dbPath);

    [IterationSetup(Target = nameof(EnsureCreated_ExistingDb_Warm))]
    public void SetupWarm() => OfflineSchemaCheckpoint.MarkCurrent(_dbPath);

    [Benchmark(Baseline = true, Description = "EnsureCreated cold (full schema probes + backfill)")]
    public async Task EnsureCreated_ExistingDb_Cold() => await _service.EnsureCreatedAsync();

    [Benchmark(Description = "EnsureCreated warm (schema checkpoint current)")]
    public async Task EnsureCreated_ExistingDb_Warm() => await _service.EnsureCreatedAsync();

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
