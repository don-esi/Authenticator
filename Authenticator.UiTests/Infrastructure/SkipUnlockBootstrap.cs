using System.Text.Json;
using System.Text.Json.Nodes;

namespace Authenticator.UiTests.Infrastructure;

/// <summary>
/// Prepares LocalAppData prefs for Debug UI runs: SkipUnlock, expanded dock, dock pinned.
/// Restores previous files when disposed.
/// </summary>
public sealed class SkipUnlockBootstrap : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly PrefFile _debugPrefs;
    private readonly PrefFile _codesUiPrefs;
    private readonly string _hooksMarkerPath;
    private readonly bool _hadHooksMarker;
    private bool _disposed;

    public SkipUnlockBootstrap()
    {
        var folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Authenticator");
        Directory.CreateDirectory(folder);

        _debugPrefs = PrefFile.Open(Path.Combine(folder, "debug-preferences.json"));
        _debugPrefs.Set("SkipUnlock", true);

        _codesUiPrefs = PrefFile.Open(Path.Combine(folder, "codes-ui-preferences.json"));
        // Undocked + pinned: avoids dock expand/collapse "pulsing" under FlaUI.
        _codesUiPrefs.SetString("WindowDockPosition", "None");
        _codesUiPrefs.Set("IsWindowCollapsed", false);
        _codesUiPrefs.Set("DockPinned", true);

        // Env vars often do not reach WinExe via FlaUI Launch — use a marker file instead.
        _hooksMarkerPath = Path.Combine(folder, "ui-test-hooks.on");
        _hadHooksMarker = File.Exists(_hooksMarkerPath);
        File.WriteAllText(_hooksMarkerPath, "1");
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _debugPrefs.Restore();
        _codesUiPrefs.Restore();
        try
        {
            if (!_hadHooksMarker && File.Exists(_hooksMarkerPath))
                File.Delete(_hooksMarkerPath);
        }
        catch
        {
            // best-effort
        }
    }

    private sealed class PrefFile
    {
        private readonly string _path;
        private readonly string? _previous;
        private readonly bool _hadFile;
        private readonly JsonObject _root;

        private PrefFile(string path, string? previous, bool hadFile, JsonObject root)
        {
            _path = path;
            _previous = previous;
            _hadFile = hadFile;
            _root = root;
        }

        public static PrefFile Open(string path)
        {
            var had = File.Exists(path);
            string? previous = had ? File.ReadAllText(path) : null;
            JsonObject root;
            try
            {
                root = previous is null
                    ? new JsonObject()
                    : JsonNode.Parse(previous) as JsonObject ?? new JsonObject();
            }
            catch
            {
                root = new JsonObject();
            }

            return new PrefFile(path, previous, had, root);
        }

        public string? GetString(string name) => _root[name]?.GetValue<string>();

        public void Set(string name, bool value)
        {
            _root[name] = value;
            Flush();
        }

        public void SetString(string name, string value)
        {
            _root[name] = value;
            Flush();
        }

        private void Flush() => File.WriteAllText(_path, _root.ToJsonString(JsonOptions));

        public void Restore()
        {
            try
            {
                if (_hadFile && _previous is not null)
                    File.WriteAllText(_path, _previous);
                else if (File.Exists(_path) && !_hadFile)
                    File.Delete(_path);
            }
            catch
            {
                // best-effort
            }
        }
    }
}
