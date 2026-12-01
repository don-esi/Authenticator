using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.UIA3;
using Application = FlaUI.Core.Application;
using FlaKeyboard = FlaUI.Core.Input.Keyboard;
using VKey = FlaUI.Core.WindowsAPI.VirtualKeyShort;

namespace Authenticator.UiTests.Infrastructure;

/// <summary>
/// Owns a live Authenticator.Wpf process for FlaUI (launch or attach via AUTHN_UI_ATTACH_PID).
/// </summary>
public sealed class AppSession : IDisposable
{
    public const string AttachPidEnv = "AUTHN_UI_ATTACH_PID";
    public const string ExePathEnv = "AUTHN_UI_EXE";

    private readonly bool _ownsProcess;
    private readonly int _pid;
    private SkipUnlockBootstrap? _skipUnlock;
    private bool _disposed;

    public Application App { get; }
    public UIA3Automation Automation { get; }
    public Window MainWindow { get; private set; } = null!;
    public int ProcessId => _pid;

    private AppSession(
        Application app,
        UIA3Automation automation,
        bool ownsProcess,
        int pid,
        SkipUnlockBootstrap? skipUnlock)
    {
        App = app;
        Automation = automation;
        _ownsProcess = ownsProcess;
        _pid = pid;
        _skipUnlock = skipUnlock;
    }

    public static AppSession Start(TimeSpan? readyTimeout = null)
    {
        var timeout = readyTimeout ?? TimeSpan.FromSeconds(90);
        var automation = new UIA3Automation();

        var attachRaw = Environment.GetEnvironmentVariable(AttachPidEnv);
        if (!string.IsNullOrWhiteSpace(attachRaw) && int.TryParse(attachRaw, out var pid) && pid > 0)
        {
            var attached = Application.Attach(pid);
            var session = new AppSession(attached, automation, ownsProcess: false, pid, skipUnlock: null);
            session.PrepareForUi(timeout);
            return session;
        }

        var skip = new SkipUnlockBootstrap();
        try
        {
            var exe = ResolveExePath();
            if (!File.Exists(exe))
                throw new FileNotFoundException(
                    $"Authenticator.Wpf Debug build not found at '{exe}'. Build Debug first, or set {ExePathEnv}.",
                    exe);

            // Enable DEBUG vault hooks (Consolidate / Reconnect providers) for FlaUI.
            var startInfo = new ProcessStartInfo(exe)
            {
                UseShellExecute = false
            };
            startInfo.Environment["AUTHN_UI_TEST_HOOKS"] = "1";
            var launched = Application.Launch(startInfo);
            var session = new AppSession(launched, automation, ownsProcess: true, launched.ProcessId, skip);
            session.PrepareForUi(timeout);
            return session;
        }
        catch
        {
            skip.Dispose();
            automation.Dispose();
            throw;
        }
    }

    public ConditionFactory Cf => Automation.ConditionFactory;

    /// <summary>
    /// Expand dock-collapsed shell if needed, then wait until unlock chrome is interactive.
    /// </summary>
    public void PrepareForUi(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            ExpandDockIfCollapsed();
            try
            {
                MainWindow = WaitForMainWindow(App, Automation, TimeSpan.FromSeconds(5));
                if (!IsUnlocked(MainWindow))
                {
                    Thread.Sleep(400);
                    continue;
                }

                // Pin so dock auto-hide does not collapse mid-tour.
                TryPinDock(MainWindow);
                Thread.Sleep(300);
                MainWindow = WaitForMainWindow(App, Automation, TimeSpan.FromSeconds(5));
                if (IsUnlocked(MainWindow))
                    return;
            }
            catch
            {
                // keep trying until overall timeout
            }

            Thread.Sleep(400);
        }

        throw new TimeoutException(
            "Timed out preparing UI (dock expand + unlock). Ensure Debug SkipUnlock can unwrap the DEK, "
            + "or expand the docked window manually and set AUTHN_UI_ATTACH_PID.");
    }

    private void TryPinDock(Window main)
    {
        try
        {
            var pin = main.FindFirstDescendant(Cf.ByName("Pin window open"))
                      ?? main.FindFirstDescendant(Cf.ByAutomationId("PinDockButton"));
            if (pin is null || pin.IsOffscreen)
                return;

            var toggle = pin.AsToggleButton();
            if (toggle is not null)
            {
                if (toggle.ToggleState != FlaUI.Core.Definitions.ToggleState.On)
                    toggle.Toggle();
            }
            else
            {
                pin.Click();
            }
        }
        catch
        {
            // optional
        }
    }

    public void ExpandDockIfCollapsed()
    {
        foreach (var win in SafeTopWindows())
        {
            var title = win.Title ?? "";
            if (!title.Contains("dock", StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                win.Click();
                Thread.Sleep(800);
            }
            catch
            {
                try
                {
                    var bounds = win.BoundingRectangle;
                    FlaUI.Core.Input.Mouse.Click(
                        new System.Drawing.Point(
                            (int)(bounds.Left + bounds.Width / 2),
                            (int)(bounds.Top + bounds.Height / 2)));
                    Thread.Sleep(800);
                }
                catch
                {
                    // ignore
                }
            }

            return;
        }
    }

    /// <summary>Best-effort refresh; keeps the previous MainWindow if lookup fails briefly.</summary>
    public void RefreshMainWindow(bool throwOnFailure = false)
    {
        try
        {
            MainWindow = WaitForMainWindow(App, Automation, TimeSpan.FromSeconds(8));
        }
        catch when (!throwOnFailure)
        {
            // keep cached MainWindow
        }
    }

    public Window? FindOwnedWindow(string titleContains, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(15));
        while (DateTime.UtcNow < deadline)
        {
            foreach (var win in SafeTopWindows())
            {
                var title = win.Title ?? "";
                if (title.Contains(titleContains, StringComparison.OrdinalIgnoreCase))
                    return win;
            }

            Thread.Sleep(200);
        }

        return null;
    }

    public IReadOnlyList<Window> SafeTopWindows()
    {
        try
        {
            return App.GetAllTopLevelWindows(Automation);
        }
        catch
        {
            return Array.Empty<Window>();
        }
    }

    public AutomationElement? FindByName(AutomationElement root, string name, bool includeDescendants = true)
    {
        try
        {
            var cf = Cf;
            if (includeDescendants)
                return root.FindFirstDescendant(cf.ByName(name));
            return root.FindFirstChild(cf.ByName(name));
        }
        catch
        {
            return null;
        }
    }

    public AutomationElement RequireByName(AutomationElement root, string name, string? context = null)
    {
        var el = FindByName(root, name)
                 ?? throw new InvalidOperationException(
                     $"UI element '{name}' not found{(context is null ? "" : $" ({context})")}.");
        return el;
    }

    public void ClickName(AutomationElement root, string name)
    {
        var el = RequireByName(root, name);
        el.Click();
        Thread.Sleep(150);
    }

    /// <summary>
    /// Types into an editable field via click + keyboard (WPF/Syncfusion ValuePattern often
    /// reports success without updating the visible TextBox). Prefer AutomationId (x:Name).
    /// </summary>
    public void TypeInto(AutomationElement root, string name, string text, string? automationId = null)
    {
        var el = FindEditable(root, name, automationId)
                 ?? throw new InvalidOperationException(
                     $"Editable field '{name}' (id={automationId ?? "-"}) not found for typing.");

        FocusAndClick(el);
        Thread.Sleep(60);
        FlaKeyboard.TypeSimultaneously(VKey.CONTROL, VKey.KEY_A);
        Thread.Sleep(40);
        FlaKeyboard.Press(VKey.DELETE);
        FlaKeyboard.Release(VKey.DELETE);
        Thread.Sleep(40);
        FlaKeyboard.Type(text);
        Thread.Sleep(100);

        // Password / Syncfusion often won't round-trip Value — best-effort verify for plain Edit.
        try
        {
            if (el.ControlType == FlaUI.Core.Definitions.ControlType.Edit
                && el.Patterns.Value.IsSupported
                && el.Patterns.Value.Pattern.IsReadOnly == false)
            {
                var actual = el.Patterns.Value.Pattern.Value ?? "";
                if (!actual.Contains(text, StringComparison.Ordinal)
                    && !text.Contains('\r')
                    && !text.Contains('\n')
                    && !text.Contains('{', StringComparison.Ordinal))
                {
                    // Retry once with slower keystrokes.
                    FocusAndClick(el);
                    FlaKeyboard.TypeSimultaneously(VKey.CONTROL, VKey.KEY_A);
                    Thread.Sleep(40);
                    foreach (var ch in text)
                    {
                        FlaKeyboard.Type(ch.ToString());
                        Thread.Sleep(8);
                    }

                    Thread.Sleep(80);
                    actual = el.Patterns.Value.Pattern.Value ?? "";
                    if (!actual.Contains(text, StringComparison.Ordinal))
                        throw new InvalidOperationException(
                            $"Typed '{text}' into '{name}' but Value is '{actual}'.");
                }
            }
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch
        {
            // Value peer unavailable — keyboard path already ran.
        }
    }

    public bool TryTypeInto(AutomationElement root, string name, string text, string? automationId = null)
    {
        try
        {
            TypeInto(root, name, text, automationId);
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"TryTypeInto '{name}': {ex.Message}");
            return false;
        }
    }

    private static void FocusAndClick(AutomationElement el)
    {
        try
        {
            var rect = el.BoundingRectangle;
            if (rect.Width > 1 && rect.Height > 1
                && (!el.Properties.IsOffscreen.TryGetValue(out var off) || !off))
            {
                FlaUI.Core.Input.Mouse.Click(new System.Drawing.Point(
                    (int)(rect.Left + Math.Min(Math.Max(rect.Width / 2, 8), 64)),
                    (int)(rect.Top + rect.Height / 2)));
                return;
            }
        }
        catch
        {
            // fall through
        }

        try
        {
            el.Focus();
            el.Click();
        }
        catch
        {
            try { el.Focus(); } catch { /* ignore */ }
        }
    }

    public AutomationElement? FindEditable(AutomationElement root, string name, string? automationId = null)
    {
        AutomationElement? candidate = null;
        if (!string.IsNullOrEmpty(automationId))
        {
            try
            {
                candidate = root.FindFirstDescendant(Cf.ByAutomationId(automationId));
            }
            catch
            {
                // ignore
            }
        }

        if (candidate is null)
        {
            try
            {
                var matches = root.FindAllDescendants(Cf.ByName(name));
                foreach (var m in matches)
                {
                    try
                    {
                        var ct = m.ControlType;
                        if (ct == FlaUI.Core.Definitions.ControlType.Edit
                            || ct == FlaUI.Core.Definitions.ControlType.Document
                            || ct == FlaUI.Core.Definitions.ControlType.ComboBox
                            || ct == FlaUI.Core.Definitions.ControlType.Spinner)
                        {
                            candidate = m;
                            break;
                        }
                    }
                    catch
                    {
                        // ignore
                    }
                }

                if (candidate is null)
                {
                    foreach (var m in matches)
                    {
                        try
                        {
                            if (m.ControlType != FlaUI.Core.Definitions.ControlType.Text
                                && m.ControlType != FlaUI.Core.Definitions.ControlType.Button)
                            {
                                candidate = m;
                                break;
                            }
                        }
                        catch
                        {
                            // ignore
                        }
                    }
                }
            }
            catch
            {
                // ignore
            }
        }

        if (candidate is null)
            return null;

        // Syncfusion SfTextBoxExt is often Custom with a nested Edit — type into the inner peer.
        return PreferInnerEdit(candidate);
    }

    private AutomationElement PreferInnerEdit(AutomationElement el)
    {
        try
        {
            if (el.ControlType == FlaUI.Core.Definitions.ControlType.Edit
                || el.ControlType == FlaUI.Core.Definitions.ControlType.Document)
                return el;

            var nested = el.FindFirstDescendant(Cf.ByControlType(FlaUI.Core.Definitions.ControlType.Edit))
                         ?? el.FindFirstDescendant(Cf.ByControlType(FlaUI.Core.Definitions.ControlType.Document));
            if (nested is not null)
                return nested;
        }
        catch
        {
            // ignore
        }

        return el;
    }

    public void PressEscape()
    {
        FlaKeyboard.Press(VKey.ESCAPE);
        FlaKeyboard.Release(VKey.ESCAPE);
        Thread.Sleep(150);
    }

    public bool ProcessAlive()
    {
        try
        {
            using var p = Process.GetProcessById(_pid);
            return !p.HasExited;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        try
        {
            if (_ownsProcess && ProcessAlive())
            {
                try { App.Close(); } catch { /* ignore */ }

                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
                while (DateTime.UtcNow < deadline && ProcessAlive())
                    Thread.Sleep(100);

                if (ProcessAlive())
                {
                    try
                    {
                        using var p = Process.GetProcessById(_pid);
                        p.Kill(entireProcessTree: true);
                        p.WaitForExit(5000);
                    }
                    catch
                    {
                        try { App.Kill(); } catch { /* ignore */ }
                    }
                }
            }
        }
        finally
        {
            try { Automation.Dispose(); } catch { /* ignore */ }
            _skipUnlock?.Dispose();
            _skipUnlock = null;
        }
    }

    private static string ResolveExePath()
    {
        var overridePath = Environment.GetEnvironmentVariable(ExePathEnv);
        if (!string.IsNullOrWhiteSpace(overridePath))
            return overridePath;

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && dir is not null; i++)
        {
            var candidate = Path.Combine(
                dir.FullName,
                "Authenticator.Wpf",
                "bin",
                "Debug",
                "net11.0-windows10.0.19041.0",
                "Authenticator.Wpf.exe");
            if (File.Exists(candidate))
                return candidate;

            var debugRoot = Path.Combine(dir.FullName, "Authenticator.Wpf", "bin", "Debug");
            if (Directory.Exists(debugRoot))
            {
                foreach (var exe in Directory.EnumerateFiles(debugRoot, "Authenticator.Wpf.exe", SearchOption.AllDirectories))
                    return exe;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException(
            $"Could not locate Authenticator.Wpf.exe from '{AppContext.BaseDirectory}'. Set {ExePathEnv}.");
    }

    private static Window WaitForMainWindow(Application app, UIA3Automation automation, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        Exception? last = null;
        var cf = automation.ConditionFactory;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                try
                {
                    if (app.HasExited)
                        throw new InvalidOperationException("Authenticator.Wpf exited before the main window appeared.");
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("exited", StringComparison.Ordinal))
                {
                    throw;
                }
                catch
                {
                    // HasExited can throw when the process handle is gone.
                }

                foreach (var win in app.GetAllTopLevelWindows(automation))
                {
                    if (IsMainShell(win, cf))
                        return win;
                }

                var main = app.GetMainWindow(automation, TimeSpan.FromMilliseconds(500));
                if (main is not null && IsMainShell(main, cf))
                    return main;
            }
            catch (Exception ex)
            {
                last = ex;
            }

            Thread.Sleep(250);
        }

        throw new TimeoutException(
            $"Timed out waiting for Authenticator main window ({timeout.TotalSeconds:F0}s).",
            last);
    }

    private static bool IsMainShell(Window win, ConditionFactory cf)
    {
        var title = win.Title ?? "";
        if (title.Contains("dock", StringComparison.OrdinalIgnoreCase))
            return false;
        if (title.Contains("Consolidate", StringComparison.OrdinalIgnoreCase)
            || title.Contains("Reconcile", StringComparison.OrdinalIgnoreCase)
            || title.Contains("Password manager", StringComparison.OrdinalIgnoreCase)
            || title.Contains("Vault item", StringComparison.OrdinalIgnoreCase)
            || title.Contains("Add account", StringComparison.OrdinalIgnoreCase)
            || title.Contains("Create Folder", StringComparison.OrdinalIgnoreCase)
            || title.Contains("Setup", StringComparison.OrdinalIgnoreCase))
            return false;

        // Require shell chrome — title alone is not enough (UIA can expose a shell
        // HWND before the tree is populated, or after a dialog steals the match).
        try
        {
            return win.FindFirstDescendant(cf.ByName("2FA Codes")) is not null
                   || win.FindFirstDescendant(cf.ByName("Codes")) is not null
                   || win.FindFirstDescendant(cf.ByName("Vault")) is not null;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsUnlocked(Window main)
    {
        try
        {
            var cf = main.Automation.ConditionFactory;
            var codes = main.FindFirstDescendant(cf.ByName("2FA Codes"))
                        ?? main.FindFirstDescendant(cf.ByName("Codes"));
            var pin = main.FindFirstDescendant(cf.ByName("PIN"));
            var pinVisible = pin is not null && !pin.IsOffscreen && pin.IsEnabled;
            return codes is not null && !pinVisible;
        }
        catch
        {
            return false;
        }
    }
}
