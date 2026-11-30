using System.Collections.Concurrent;

namespace Authenticator.Data;

/// <summary>
/// Local marker so offline EnsureCreated / ALTER / OriginProvider backfill skip on every call.
/// Bump <see cref="CurrentVersion"/> when offline schema ensure scripts change.
/// </summary>
public static class OfflineSchemaCheckpoint
{
    /// <summary>
    /// 1: LastUsedAt, AllowAutoFill/Login, EquivalentDomains, OriginProvider (+backfill),
    /// DomainEquivalenceGroups, ReconcileHistory, SuppressedExternalOrigins.
    /// </summary>
    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly ConcurrentDictionary<string, int> MemoryCache =
        new(StringComparer.OrdinalIgnoreCase);

    public static bool IsCurrent(string dbPath)
    {
        try
        {
            var fullPath = Path.GetFullPath(dbPath);
            if (MemoryCache.TryGetValue(fullPath, out var cached) && cached == CurrentVersion)
                return true;

            var marker = GetMarkerPath(dbPath);
            if (!File.Exists(marker))
                return false;

            var state = JsonSerializer.Deserialize<State>(File.ReadAllText(marker), JsonOptions);
            var current = state?.Version == CurrentVersion
                          && string.Equals(state.DbPath, fullPath, StringComparison.OrdinalIgnoreCase);
            if (current)
                MemoryCache[fullPath] = CurrentVersion;
            return current;
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, "Failed to read offline schema checkpoint.", nameof(OfflineSchemaCheckpoint));
            return false;
        }
    }

    public static void MarkCurrent(string dbPath)
    {
        try
        {
            var fullPath = Path.GetFullPath(dbPath);
            var state = new State
            {
                Version = CurrentVersion,
                DbPath = fullPath,
                UpdatedAtUtc = DateTime.UtcNow
            };
            File.WriteAllText(GetMarkerPath(dbPath), JsonSerializer.Serialize(state, JsonOptions));
            MemoryCache[fullPath] = CurrentVersion;
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, "Failed to write offline schema checkpoint.", nameof(OfflineSchemaCheckpoint));
        }
    }

    /// <summary>Deletes the marker so the next EnsureCreated runs full schema work.</summary>
    public static void Clear(string dbPath)
    {
        try
        {
            var fullPath = Path.GetFullPath(dbPath);
            MemoryCache.TryRemove(fullPath, out _);
            var marker = GetMarkerPath(dbPath);
            if (File.Exists(marker))
                File.Delete(marker);
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, "Failed to clear offline schema checkpoint.", nameof(OfflineSchemaCheckpoint));
        }
    }

    private static string GetMarkerPath(string dbPath) =>
        Path.GetFullPath(dbPath) + ".schema-checkpoint.json";

    private sealed class State
    {
        public int Version { get; set; }
        public string DbPath { get; set; } = "";
        public DateTime UpdatedAtUtc { get; set; }
    }
}
