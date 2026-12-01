using System.Diagnostics;
using Authenticator.UiTests.Infrastructure;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace Authenticator.UiTests.Scenarios;

/// <summary>
/// Full day-to-day UI tour. Destructive paths open chrome and cancel/close only.
/// </summary>
public sealed class DayTour
{
    private readonly AppSession _session;
    private readonly ITestOutputHelper _output;
    private readonly Dictionary<string, TimeSpan> _timings = new(StringComparer.Ordinal);

    public DayTour(AppSession session, ITestOutputHelper output)
    {
        _session = session;
        _output = output;
    }

    public IReadOnlyDictionary<string, TimeSpan> Timings => _timings;

    public TimeSpan RunAll()
    {
        var sw = Stopwatch.StartNew();
        Step("Ready", WaitReady);
        Step("CodesChrome", CodesChrome);
        Step("BackupTab", BackupTab);
        Step("Settings", Settings);
        Step("VaultChrome", VaultChrome);
        Step("ProvidersMenu", ProvidersMenu);
        Step("Diff", DiffOptional);
        Step("Consolidate", Consolidate);
        sw.Stop();
        _timings["Total"] = sw.Elapsed;
        UiTiming.Report(_output, "Total", sw.Elapsed);
        return sw.Elapsed;
    }

    private void Step(string name, Action action)
    {
        var elapsed = UiTiming.Measure(action);
        _timings[name] = elapsed;
        UiTiming.Report(_output, name, elapsed);
    }

    private Window Shell()
    {
        // Do not re-expand dock on every lookup — that pulses the window.
        _session.RefreshMainWindow();
        return _session.MainWindow;
    }

    private void WaitReady()
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            var main = _session.MainWindow;
            if (_session.FindByName(main, "2FA Codes") is not null
                || _session.FindByName(main, "Codes") is not null)
                return;
            _session.RefreshMainWindow();
            Thread.Sleep(250);
        }

        var titles = string.Join(", ", _session.SafeTopWindows().Select(w => $"'{w.Title}'"));
        throw new TimeoutException(
            $"Main shell chrome (2FA Codes / Codes) not found after unlock. Top windows: [{titles}]");
    }

    private void CodesChrome()
    {
        ClickShell("2FA Codes");
        ClickShell("Codes");

        TryTypeSearch(Shell(), "Search", "ui-tour-seed");
        TryClick(Shell(), "Clear search");

        ClickShell("Favorites");
        ClickShell("Codes");

        TryClick(Shell(), "View size");
        _session.PressEscape();

        TryClick(Shell(), "Sort accounts");
        _session.PressEscape();

        if (TryClick(Shell(), "Add folder"))
        {
            var folder = WaitDialog("Create Folder", TimeSpan.FromSeconds(12));
            if (folder is null)
            {
                _output.WriteLine("Create Folder dialog did not open.");
            }
            else
            {
                try { folder.SetForeground(); folder.Focus(); } catch { /* ignore */ }
                Thread.Sleep(250);
                // Debug vault — create a real folder so the dialog is exercised end-to-end.
                if (!FillAndHold(folder, "Folder name", "UI Tour Folder", holdMs: 300, automationId: "NameBox"))
                {
                    // NameBox defaults to "New Folder"; still attempt Save so we don't strand the modal.
                    _output.WriteLine("Folder name fill failed — saving default name if possible.");
                }

                if (!TryClick(folder, "Save"))
                    throw new InvalidOperationException("Create Folder: Save button not found.");
                WaitMainFocus();
                Thread.Sleep(400);
            }
        }

        if (TryClick(Shell(), "Add account"))
        {
            var add = WaitDialog("Add account", TimeSpan.FromSeconds(8));
            if (add is not null)
            {
                try { add.SetForeground(); add.Focus(); } catch { /* ignore */ }
                Thread.Sleep(200);
                // Invented test payload — Cancel so nothing is written to the live vault.
                FillAndHold(add, "Service name", "Acme Payroll", automationId: "ServiceNameBox");
                FillAndHold(add, "URL", "https://payroll.acme-tour.test", automationId: "ServiceUrlBox");
                FillAndHold(add, "Username", "jordan.lee@acme-tour.test", automationId: "UsernameBox");
                FillAndHold(add, "Secret key", "JBSWY3DPEHPK3PXP", automationId: "SecretKeyBox");
                FillAndHold(add, "Backup codes", "111111{ENTER}222222{ENTER}333333", automationId: "BackupCodesBox");
                Thread.Sleep(1200);
                TryClick(add, "Cancel");
                WaitMainFocus();
            }
            else
            {
                _output.WriteLine("Add account dialog did not open.");
            }
        }
    }

    private void BackupTab()
    {
        ClickShell("Backup");
        Thread.Sleep(400);
        ClickShell("Codes");
    }

    private void Settings()
    {
        ClickShell("Settings");
        Thread.Sleep(500);
        try
        {
            Shell().Focus();
            FlaUI.Core.Input.Keyboard.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.NEXT);
            FlaUI.Core.Input.Keyboard.Release(FlaUI.Core.WindowsAPI.VirtualKeyShort.NEXT);
            Thread.Sleep(200);
            FlaUI.Core.Input.Keyboard.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.PRIOR);
            FlaUI.Core.Input.Keyboard.Release(FlaUI.Core.WindowsAPI.VirtualKeyShort.PRIOR);
        }
        catch
        {
            // ignore
        }

        ClickShell("2FA Codes");
    }

    private void VaultChrome()
    {
        ClickShell("Vault");
        Thread.Sleep(400);

        TryClick(Shell(), "All");
        TryClick(Shell(), "Vault Favorites");
        TryClick(Shell(), "All");

        FillAndHold(Shell(), "Search vault", "ui-tour-seed", holdMs: 400, automationId: "VaultSearchBox");
        TryClick(Shell(), "Clear search");

        TryClick(Shell(), "Group vault items");
        _session.PressEscape();
        TryClick(Shell(), "Sort vault items");
        _session.PressEscape();

        if (TryClick(Shell(), "Add"))
        {
            var edit = WaitDialog("Vault item", TimeSpan.FromSeconds(10))
                       ?? FindDialogWithName("Cancel");
            if (edit is not null)
            {
                try { edit.SetForeground(); edit.Focus(); } catch { /* ignore */ }
                Thread.Sleep(200);
                FillAndHold(edit, "Title", "Acme VPN Gateway", automationId: "TitleBox");
                FillAndHold(edit, "Username", "jlee-vpn", automationId: "UserBox");
                TryClick(edit, "Reveal password");
                Thread.Sleep(150);
                if (!FillAndHold(edit, "Password (visible)", "Tour!Pass-48291", automationId: "PassPlain"))
                    FillAndHold(edit, "Password", "Tour!Pass-48291", automationId: "PassMasked");
                FillAndHold(edit, "URL", "https://vpn.acme-tour.test", automationId: "UrlBox");
                FillAndHold(edit, "Also match domains", "acme-tour.test{ENTER}vpn.acme-tour.test", automationId: "EquivalentDomainsBox");
                FillAndHold(edit, "Notes", "Synthetic UI-tour row — cancel without save.", automationId: "NotesBox");
                Thread.Sleep(1200);
                TryClick(edit, "Cancel");
                WaitMainFocus();
            }
            else
            {
                _output.WriteLine("Vault item edit dialog did not open.");
            }
        }
    }

    private void ProvidersMenu()
    {
        EnsureVault();
        var marker = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Authenticator",
            "ui-test-reconnect.done");
        try { File.Delete(marker); } catch { /* ignore */ }

        if (!InvokeHook("UiTestReconnectProviders", "UI Test Reconnect Providers"))
        {
            _output.WriteLine("Providers: reconnect hook missing — skipping.");
            return;
        }

        // Reconnect + SyncAllImport can take a while on real debug vaults.
        WaitVaultBusyClear(TimeSpan.FromMinutes(5), marker);
        WaitForAppDialogsCleared(TimeSpan.FromSeconds(15));
        WaitMainFocus();
    }

    private void DiffOptional()
    {
        // After reconnect, Diff may be available — still skip menu probe (expensive).
        _output.WriteLine("Diff skipped in automated tour (use Providers → Diff manually if needed).");
    }

    private void WaitVaultBusyClear(TimeSpan timeout, string markerPath)
    {
        var started = DateTime.UtcNow;
        var deadline = started + timeout;

        while (DateTime.UtcNow < deadline)
        {
            WaitForAppDialogsCleared(TimeSpan.FromSeconds(2));

            if (File.Exists(markerPath))
            {
                var body = "";
                try { body = File.ReadAllText(markerPath).Trim(); } catch { /* ignore */ }
                _output.WriteLine(
                    $"Providers: reconnect finished in {(DateTime.UtcNow - started).TotalSeconds:0.0}s ({body})");
                return;
            }

            Thread.Sleep(400);
        }

        _output.WriteLine("Providers: reconnect marker timed out — continuing.");
    }

    private AutomationElement? FindToastText(AutomationElement main)
    {
        try
        {
            foreach (var el in main.FindAll(TreeScope.Descendants, main.ConditionFactory.ByControlType(ControlType.Text)))
            {
                var name = el.Name ?? "";
                if (name.StartsWith("UI test reconnect", StringComparison.Ordinal)
                    || name.StartsWith("UI test: no saved providers", StringComparison.Ordinal))
                    return el;
            }
        }
        catch
        {
            // ignore UIA races
        }

        return null;
    }

    private static bool IsElementVisible(AutomationElement? el)
    {
        if (el is null)
            return false;
        try
        {
            return !el.Properties.IsOffscreen.TryGetValue(out var off) || !off;
        }
        catch
        {
            return true;
        }
    }

    private void WaitForAppDialogsCleared(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var dismissed = false;
            foreach (var win in _session.SafeTopWindows())
            {
                var title = win.Title ?? "";
                if (title.Equals("Authenticator", StringComparison.OrdinalIgnoreCase)
                    || title.Contains("Consolidate", StringComparison.OrdinalIgnoreCase)
                    || title.Contains("Password manager", StringComparison.OrdinalIgnoreCase)
                    || title.Contains("Vault item", StringComparison.OrdinalIgnoreCase)
                    || title.Contains("Add account", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (TryClick(win, "OK") || TryClick(win, "Close") || TryClick(win, "Not now"))
                {
                    dismissed = true;
                    Thread.Sleep(300);
                }
            }

            if (!dismissed)
                return;
            Thread.Sleep(200);
        }
    }

    private void Consolidate()
    {
        if (!_session.ProcessAlive())
            throw new InvalidOperationException("Authenticator.Wpf exited before Consolidate.");

        EnsureVault();
        if (!InvokeHook("UiTestConsolidate", "UI Test Consolidate"))
            throw new InvalidOperationException(
                "Consolidate hook not found. Rebuild Debug with AUTHN_UI_TEST_HOOKS=1.");

        var win = WaitDialog("Consolidate", TimeSpan.FromSeconds(30));
        if (win is null)
        {
            var titles = string.Join(", ", _session.SafeTopWindows().Select(w => $"'{w.Title}'"));
            throw new TimeoutException($"Consolidate window did not open. Windows: [{titles}]");
        }

        // Brief settle only — do not sit in mode-switch rebuild loops (busy overlay "pulses").
        WaitConsolidateIdle(win, TimeSpan.FromSeconds(20));
        TryTypeSearch(win, "Search vault items", "ui-tour");
        Thread.Sleep(300);
        if (!TryClick(win, "Close") && !TryClick(win, "Close consolidate"))
            _session.PressEscape();
        WaitMainFocus();
    }

    private void EnsureVault() => ClickShell("Vault");

    private void ClickShell(string name)
    {
        // Prefer AutomationId (x:Name) for shell buttons so nested TextBlocks aren't matched.
        var main = Shell();
        var byId = FindByAutomationId(main, MapAutomationId(name));
        if (byId is not null)
        {
            byId.Click();
            Thread.Sleep(200);
            return;
        }

        _session.ClickName(main, name);
        Thread.Sleep(200);
    }

    private static string? MapAutomationId(string name) => name switch
    {
        "2FA Codes" => "TopCodesTab",
        "Vault" => "TopVaultTab",
        "Codes" => "CodesNavButton",
        "Backup" => "BackupNavButton",
        "Favorites" => "CodesFavoritesButton",
        "Settings" => "SettingsNavButton",
        "Providers" => "VaultProvidersButton",
        "All" => "VaultAllButton",
        "Vault Favorites" => "VaultFavoritesButton",
        "Add" => "VaultAddButton",
        _ => null
    };

    private AutomationElement? FindByAutomationId(AutomationElement root, string? automationId)
    {
        if (string.IsNullOrEmpty(automationId))
            return null;
        try
        {
            return root.FindFirstDescendant(_session.Cf.ByAutomationId(automationId));
        }
        catch
        {
            return null;
        }
    }

    private void WaitConsolidateIdle(Window win, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (!_session.ProcessAlive())
                throw new InvalidOperationException("Authenticator.Wpf exited during Consolidate.");

            var close = _session.FindByName(win, "Close");
            var suggested = _session.FindByName(win, "Suggested");
            if (close is not null && close.IsEnabled && suggested is not null)
            {
                Thread.Sleep(500);
                return;
            }

            Thread.Sleep(250);
        }

        _output.WriteLine("Consolidate idle wait timed out — continuing anyway.");
    }

    private Window? WaitDialog(string titleContains, TimeSpan timeout)
        => _session.FindOwnedWindow(titleContains, timeout);

    private Window? FindDialogWithName(string name)
    {
        foreach (var win in _session.SafeTopWindows())
        {
            var title = win.Title ?? "";
            if (title.Equals("Authenticator", StringComparison.OrdinalIgnoreCase))
                continue;
            if (_session.FindByName(win, name) is not null)
                return win;
        }

        return null;
    }

    private void WaitMainFocus()
    {
        Thread.Sleep(400);
        try
        {
            var main = Shell();
            main.SetForeground();
            main.Focus();
        }
        catch
        {
            // ignore
        }
    }

    private bool InvokeHook(string automationId, string name)
    {
        var main = Shell();
        AutomationElement? el = null;
        try
        {
            el = main.FindFirstDescendant(_session.Cf.ByAutomationId(automationId))
                 ?? _session.FindByName(main, name);
        }
        catch
        {
            // ignore
        }

        if (el is null)
            return false;

        try
        {
            main.SetForeground();
            Thread.Sleep(100);
            // Prefer a real mouse click — UIA Invoke was returning success without firing WPF Click
            // (dialogs never appeared; only the main shell stayed open).
            var rect = el.BoundingRectangle;
            if (rect.Width > 1 && rect.Height > 1)
            {
                FlaUI.Core.Input.Mouse.Click(new System.Drawing.Point(
                    (int)(rect.Left + rect.Width / 2),
                    (int)(rect.Top + rect.Height / 2)));
            }
            else
            {
                el.Focus();
                Thread.Sleep(50);
                if (el.Patterns.Invoke.IsSupported)
                    el.Patterns.Invoke.Pattern.Invoke();
                else
                    el.Click();
            }

            Thread.Sleep(500);
            return true;
        }
        catch (Exception ex)
        {
            _output.WriteLine($"Invoke hook '{name}' failed: {ex.Message}");
            return false;
        }
    }

    private bool TryClick(AutomationElement root, string name)
    {
        var el = _session.FindByName(root, name);
        if (el is null || el.IsOffscreen)
            return false;
        try
        {
            if (el.Patterns.Invoke.IsSupported)
                el.Patterns.Invoke.Pattern.Invoke();
            else
                (el.AsButton() ?? el).Click();
            Thread.Sleep(150);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void TryTypeSearch(AutomationElement root, string name, string text)
        => FillAndHold(root, name, text, holdMs: 0);

    private bool FillAndHold(
        AutomationElement root,
        string name,
        string text,
        int holdMs = 150,
        string? automationId = null)
    {
        try
        {
            _session.TypeInto(root, name, text, automationId);
        }
        catch (Exception ex)
        {
            _output.WriteLine($"Could not fill '{name}' / id={automationId ?? "-"}: {ex.Message}");
            DumpEditables(root, name);
            return false;
        }

        if (holdMs > 0)
            Thread.Sleep(holdMs);
        return true;
    }

    private void DumpEditables(AutomationElement root, string context)
    {
        try
        {
            var edits = root.FindAll(TreeScope.Descendants, _session.Cf.ByControlType(ControlType.Edit));
            var sample = edits.Take(12).Select(e =>
            {
                try
                {
                    var id = e.Properties.AutomationId.TryGetValue(out var aid) ? aid : "-";
                    return $"[{e.ControlType}/{id}/{e.Name}]";
                }
                catch
                {
                    return "[?]";
                }
            });
            _output.WriteLine($"  editables near '{context}': {string.Join(" ", sample)}");
        }
        catch (Exception ex)
        {
            _output.WriteLine($"  editable dump failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Opens the Providers ContextMenu via the shell button, then activates a menu entry
    /// with keyboard (Down/Enter) so WPF MenuItem.Click + deferred ShowDialog run.
    /// </summary>
    private bool OpenProvidersMenuAndChoose(string namePrefix)
    {
        ClickShell("Providers");
        Thread.Sleep(400);

        if (!WaitForProviderMenu(TimeSpan.FromSeconds(8)))
            return false;

        // Walk items with Down until the target is focused, then Enter.
        for (var i = 0; i < 24; i++)
        {
            var focused = MenuItemsForApp().FirstOrDefault(IsFocusedMenuItem);
            var focusedName = "";
            try { focusedName = focused?.Name ?? ""; } catch { /* ignore */ }

            if (focusedName.Contains(namePrefix, StringComparison.OrdinalIgnoreCase)
                || focusedName.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase))
            {
                FlaUI.Core.Input.Keyboard.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.ENTER);
                FlaUI.Core.Input.Keyboard.Release(FlaUI.Core.WindowsAPI.VirtualKeyShort.ENTER);
                return true;
            }

            FlaUI.Core.Input.Keyboard.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.DOWN);
            FlaUI.Core.Input.Keyboard.Release(FlaUI.Core.WindowsAPI.VirtualKeyShort.DOWN);
            Thread.Sleep(80);
        }

        // Fallback: mouse the matching item in this process.
        return TryClickMenuItem(namePrefix, TimeSpan.FromSeconds(2));
    }

    private bool WaitForProviderMenu(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (MenuItemsForApp().Any(i =>
                {
                    try
                    {
                        var n = i.Name ?? "";
                        return n.Contains("Connect to", StringComparison.OrdinalIgnoreCase)
                               || n.Contains("Consolidate", StringComparison.OrdinalIgnoreCase);
                    }
                    catch { return false; }
                }))
                return true;
            Thread.Sleep(150);
        }

        return false;
    }

    private static bool IsFocusedMenuItem(AutomationElement item)
    {
        try
        {
            return item.Properties.HasKeyboardFocus.TryGetValue(out var focus) && focus;
        }
        catch
        {
            return false;
        }
    }

    private List<AutomationElement> MenuItemsForApp()
    {
        var result = new List<AutomationElement>();
        AutomationElement[] items;
        try
        {
            items = _session.Automation.GetDesktop()
                .FindAllDescendants(_session.Cf.ByControlType(ControlType.MenuItem));
        }
        catch
        {
            return result;
        }

        var pid = _session.ProcessId;
        foreach (var item in items)
        {
            try
            {
                if (item.Properties.ProcessId.TryGetValue(out var itemPid) && itemPid == pid)
                    result.Add(item);
            }
            catch
            {
                // ignore
            }
        }

        return result;
    }

    private bool TryClickMenuItem(string namePrefix, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            foreach (var item in MenuItemsForApp())
            {
                string n;
                try { n = item.Name ?? ""; }
                catch { continue; }

                if (n.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase)
                    || n.Contains(namePrefix, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var rect = item.BoundingRectangle;
                        if (rect.Width > 0 && rect.Height > 0)
                        {
                            FlaUI.Core.Input.Mouse.Click(new System.Drawing.Point(
                                (int)(rect.Left + rect.Width / 2),
                                (int)(rect.Top + rect.Height / 2)));
                        }
                        else
                        {
                            item.Focus();
                            Thread.Sleep(50);
                            FlaUI.Core.Input.Keyboard.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.ENTER);
                            FlaUI.Core.Input.Keyboard.Release(FlaUI.Core.WindowsAPI.VirtualKeyShort.ENTER);
                        }

                        return true;
                    }
                    catch
                    {
                        // keep looking
                    }
                }
            }

            Thread.Sleep(100);
        }

        return false;
    }

    private void WaitForContextMenuGone()
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        while (DateTime.UtcNow < deadline)
        {
            var providerMenus = MenuItemsForApp().Any(i =>
            {
                try
                {
                    var n = i.Name ?? "";
                    return n.Contains("Consolidate", StringComparison.OrdinalIgnoreCase)
                           || n.Contains("Connect to", StringComparison.OrdinalIgnoreCase)
                           || n.Contains("Import from", StringComparison.OrdinalIgnoreCase);
                }
                catch
                {
                    return false;
                }
            });

            if (!providerMenus)
            {
                Thread.Sleep(1500);
                return;
            }

            Thread.Sleep(100);
        }

        Thread.Sleep(1500);
    }
}
