namespace Authenticator.Data;

/// <summary>
/// Local marker so we skip expensive EnsureCreated/ALTER/schema probes on every launch.
/// Bump <see cref="CurrentVersion"/> when schema ensure scripts change.
/// </summary>
public static class SchemaCheckpoint
{
    /// <summary>Bump when DatabaseInitializer / vault table ensures change.</summary>
    public const int CurrentVersion = 10; // 10: VaultItems.OriginProvider (import provenance trail)

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly string Path = CreatePath();
    private static readonly object Gate = new();
    private static string? _memoryKey;
    private static bool _memoryCurrent;

    private static string CreatePath()
    {
        var folder = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Authenticator");
        Directory.CreateDirectory(folder);
        return System.IO.Path.Combine(folder, "schema-checkpoint.json");
    }

    public static bool IsCurrent()
    {
        var key = MemoryKey();
        lock (Gate)
        {
            if (string.Equals(_memoryKey, key, StringComparison.OrdinalIgnoreCase))
                return _memoryCurrent;
        }

        try
        {
            if (!File.Exists(Path))
            {
                Cache(key, current: false);
                return false;
            }

            var state = JsonSerializer.Deserialize<State>(File.ReadAllText(Path), JsonOptions);
            var current = state?.Version == CurrentVersion
                   && string.Equals(state.Server, ConnectionConfig.Server, StringComparison.OrdinalIgnoreCase)
                   && string.Equals(state.Database, ConnectionConfig.Database, StringComparison.OrdinalIgnoreCase);
            Cache(key, current);
            return current;
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, "Failed to read schema checkpoint.", nameof(SchemaCheckpoint));
            Cache(key, current: false);
            return false;
        }
    }

    public static void MarkCurrent()
    {
        try
        {
            var state = new State
            {
                Version = CurrentVersion,
                Server = ConnectionConfig.Server,
                Database = ConnectionConfig.Database,
                UpdatedAtUtc = DateTime.UtcNow
            };
            File.WriteAllText(Path, JsonSerializer.Serialize(state, JsonOptions));
            Cache(MemoryKey(), current: true);
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, "Failed to write schema checkpoint.", nameof(SchemaCheckpoint));
        }
    }

    private static string MemoryKey() =>
        $"{ConnectionConfig.Server}|{ConnectionConfig.Database}|{CurrentVersion}";

    private static void Cache(string key, bool current)
    {
        lock (Gate)
        {
            _memoryKey = key;
            _memoryCurrent = current;
        }
    }

    private sealed class State
    {
        public int Version { get; set; }
        public string Server { get; set; } = "";
        public string Database { get; set; } = "";
        public DateTime UpdatedAtUtc { get; set; }
    }
}
