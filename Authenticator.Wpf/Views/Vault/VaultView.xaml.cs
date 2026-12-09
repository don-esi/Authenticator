using System.Windows.Controls.Primitives;

namespace Authenticator;

public partial class VaultView
{
    private enum VaultFilterMode
    {
        Relevant,
        All,
        Favorites,
        Recents,
        Conflicts
    }

    private readonly VaultItemService _vault = new();
    private readonly VaultUiPreferences _uiPrefs = new();
    private ObservableCollection<VaultRow> _rows = new();
    private ObservableCollection<VaultRow> _allRowsView = new();
    private List<VaultItem> _all = new();
    private Dictionary<Guid, VaultRow> _rowById = new();
    private Dictionary<Guid, string>? _passwordIndex;
    private VaultFilterMode _filter = VaultFilterMode.All;
    private VaultSortMode _sortMode = VaultSortMode.TitleAsc;
    private VaultGroupMode _groupMode = VaultGroupMode.None;
    /// <summary>Groups start collapsed; only keys the user expands are kept here.</summary>
    private readonly HashSet<string> _expandedGroups = new(StringComparer.OrdinalIgnoreCase);
    private string? _autoFilter;
    private IReadOnlyList<string> _autoMatchTerms = Array.Empty<string>();
    private string? _capturedHost;
    private DomainEquivalenceSnapshot? _domainEquivalence;
    private IntPtr _foregroundHwnd;
    private bool _autoFillInFlight;
    private bool _chipSync;
    private bool _conflictScanRunning;
    private bool _skipConflictScanOnReload;
    private CancellationTokenSource? _conflictScanCts;
    private readonly DispatcherTimer _searchDebounce;
    private readonly DispatcherTimer _toastTimer;

    private readonly VaultRowSlideController _slide;
    private Guid? _lastRowClickId;
    private DateTime _lastRowClickUtc;

    public VaultView()
    {
        InitializeComponent();
        _slide = new VaultRowSlideController(this, HandleRowClick);
        LoadUiPrefs();
        ItemsList.ItemsSource = _rows;
        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _searchDebounce.Tick += (_, _) =>
        {
            _searchDebounce.Stop();
            _ = ApplyFilterAsync();
        };
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
        _toastTimer.Tick += (_, _) => HideStatusToast();
        ForegroundWindowMonitor.Instance.ForegroundChanged += (_, info) =>
        {
            // Extension tab host wins when present; UIA capture is fallback for Relevant only.
            if (string.IsNullOrWhiteSpace(VaultNativePipeServer.Instance.LastExtensionHost))
            {
                _autoFilter = info.UrlHint;
                _capturedHost = info.CapturedHost;
            }

            _foregroundHwnd = info.Hwnd;
            _autoMatchTerms = info.MatchTerms.Count > 0
                ? info.MatchTerms
                : string.IsNullOrWhiteSpace(info.UrlHint)
                    ? Array.Empty<string>()
                    : new[] { info.UrlHint };

            UpdateFilterHint();
            // Auto-filter only drives the Relevant chip — never All/Favorites/Recents.
            // Browser autofill is handled by the extension (not UIA AutoFillService).
            if (_filter == VaultFilterMode.Relevant)
                ApplyFilter();
        };

        VaultNativePipeServer.Instance.TabHostChanged += (_, host) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                _capturedHost = host;
                _autoFilter = host;
                if (!string.IsNullOrWhiteSpace(host))
                    _autoMatchTerms = new[] { host };
                UpdateFilterHint();
                if (_filter == VaultFilterMode.Relevant)
                    ApplyFilter();
            });
        };
    }

    private void LoadUiPrefs()
    {
        var prefs = _uiPrefs.Load();
        _sortMode = prefs.SortMode;
        _groupMode = prefs.GroupMode;
    }

    private void PersistUiPrefs()
    {
        var prefs = _uiPrefs.Load();
        prefs.SortMode = _sortMode;
        prefs.GroupMode = _groupMode;
        _uiPrefs.Save(prefs);
    }

    public async Task ReloadAsync(bool favoritesOnly = false)
    {
        if (favoritesOnly)
            SelectFilter(VaultFilterMode.Favorites, reload: false);

        CloseOpenSlide();
        _conflictScanCts?.Cancel();
        try
        {
            LoadUiPrefs();
            _passwordIndex = null;
            _domainEquivalence = await DomainEquivalenceService.LoadSnapshotAsync();
            // List path: no secret decrypt — filter/tab switches must stay cheap.
            _all = await _vault.GetItemsAsync(favoritesOnly: false, revealSecrets: false);
            var rows = _all.Select(VaultRow.From).ToList();
            _rowById = rows.ToDictionary(r => r.Id);
            _allRowsView = new ObservableCollection<VaultRow>(rows);
            await ApplyFilterAsync();
            // Conflict hash compare is expensive — kick a lazy background scan when providers are live.
            // Skip when vault is empty or only one provider is linked (clean single-store import).
            if (!_skipConflictScanOnReload && _all.Count > 0 && GetSyncedProviderIds().Count > 1)
                ScheduleConflictScan(announce: false);
        }
        catch (Exception ex)
        {
            AppDialog.Alert(Window.GetWindow(this), $"Could not load vault: {ex.Message}", "Vault", AppDialogKind.Warning);
        }
    }

    /// <summary>
    /// After Settings developer purge: wipe in-memory vault + Conflicts chip, skip conflict re-scan, reload from DB.
    /// </summary>
    public async Task ReloadAfterDeveloperPurgeAsync()
    {
        _conflictScanCts?.Cancel();
        _skipConflictScanOnReload = true;
        try
        {
            CloseOpenSlide();
            _passwordIndex = null;
            _all = new List<VaultItem>();
            _rowById = new Dictionary<Guid, VaultRow>();
            _allRowsView = new ObservableCollection<VaultRow>();
            SelectFilter(VaultFilterMode.All, reload: false);
            UpdateConflictsChip();
            ItemsList.ItemsSource = Array.Empty<object>();
            await ReloadAsync();
        }
        finally
        {
            _skipConflictScanOnReload = false;
        }
    }

    private void ScheduleConflictScan(string? providerId = null, bool announce = true)
    {
        if (ProviderSessionService.Instance.LiveConnected.Count == 0 &&
            string.IsNullOrWhiteSpace(providerId))
            return;

        _conflictScanCts?.Cancel();
        _conflictScanCts = new CancellationTokenSource();
        var ct = _conflictScanCts.Token;
        _ = RunConflictScanAsync(providerId, announce, ct);
    }

    private async Task RunConflictScanAsync(string? providerId, bool announce, CancellationToken ct)
    {
        if (_conflictScanRunning)
            return;

        _conflictScanRunning = true;
        try
        {
            if (announce)
                await Dispatcher.InvokeAsync(() => ShowStatusToast("Checking for conflicts…"));

            var scanProviderId = providerId;
            var result = await Task.Run(async () =>
            {
                if (!string.IsNullOrWhiteSpace(scanProviderId))
                    return await ProviderSessionService.Instance.ScanConflictsAsync(scanProviderId, ct);
                return await ProviderSessionService.Instance.ScanAllConflictsAsync(ct);
            }, ct);

            ct.ThrowIfCancellationRequested();

            _skipConflictScanOnReload = true;
            try
            {
                await ReloadAsync();
            }
            finally
            {
                _skipConflictScanOnReload = false;
            }

            if (announce || result.Conflicts > 0)
            {
                await Dispatcher.InvokeAsync(() =>
                    ShowStatusToast(result.Conflicts > 0
                        ? $"{result.Conflicts} conflict(s) found"
                        : "No conflicts"));
            }
        }
        catch (OperationCanceledException)
        {
            // superseded by a newer scan
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, "Background conflict scan failed.", nameof(VaultView));
        }
        finally
        {
            _conflictScanRunning = false;
        }
    }

    public void ShowAllItems()
    {
        SelectFilter(VaultFilterMode.All, reload: false);
        ApplyFilter();
    }

    public void ShowFavorites()
    {
        SelectFilter(VaultFilterMode.Favorites, reload: false);
        ApplyFilter();
    }

    public void SetFavoritesFilter(bool favoritesOnly)
    {
        if (favoritesOnly)
            ShowFavorites();
        else
            ShowAllItems();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchClearButton is not null)
            SearchClearButton.Visibility = string.IsNullOrEmpty(SearchBox.Text)
                ? Visibility.Collapsed
                : Visibility.Visible;
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    private void SearchClear_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";
        SearchBox.Focus();
        e.Handled = true;
    }

    private void SortButton_Click(object sender, RoutedEventArgs e)
        => OpenButtonMenu(SortButton);

    private void GroupButton_Click(object sender, RoutedEventArgs e)
        => OpenButtonMenu(GroupButton);

    private static void OpenButtonMenu(Button button)
    {
        if (button.ContextMenu is null)
            return;
        button.ContextMenu.PlacementTarget = button;
        button.ContextMenu.Placement = PlacementMode.Bottom;
        button.ContextMenu.IsOpen = true;
    }

    private void SortMenu_Opened(object sender, RoutedEventArgs e)
        => MarkCheckedMenuItems(sender, _sortMode.ToString());

    private void GroupMenu_Opened(object sender, RoutedEventArgs e)
        => MarkCheckedMenuItems(sender, _groupMode.ToString());

    private static void MarkCheckedMenuItems(object sender, string selectedTag)
    {
        if (sender is not ContextMenu menu)
            return;
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            var tag = item.Tag?.ToString();
            item.IsCheckable = tag is not null;
            item.IsChecked = string.Equals(tag, selectedTag, StringComparison.Ordinal);
        }
    }

    private void SortMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string tag }
            || !Enum.TryParse<VaultSortMode>(tag, out var mode)
            || mode == _sortMode)
            return;

        _sortMode = mode;
        PersistUiPrefs();
        ApplyFilter();
    }

    private void GroupMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string tag }
            || !Enum.TryParse<VaultGroupMode>(tag, out var mode)
            || mode == _groupMode)
            return;

        _groupMode = mode;
        _expandedGroups.Clear();
        PersistUiPrefs();
        ApplyFilter();
    }

    private void GroupHeader_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: VaultGroupHeader header })
            return;

        if (!_expandedGroups.Remove(header.Title))
            _expandedGroups.Add(header.Title);

        CloseOpenSlide();
        ItemsList.ItemsSource = BuildGroupedFlatList(_rows);
        e.Handled = true;
    }

    private void FilterChip_Checked(object sender, RoutedEventArgs e)
    {
        // IsChecked="True" in XAML fires before later chips exist — wait until loaded.
        if (_chipSync || !IsLoaded || sender is not ToggleButton chip)
            return;

        var mode = chip == ChipRelevant ? VaultFilterMode.Relevant
            : chip == ChipFavorites ? VaultFilterMode.Favorites
            : chip == ChipRecents ? VaultFilterMode.Recents
            : chip == ChipConflicts ? VaultFilterMode.Conflicts
            : VaultFilterMode.All;
        SelectFilter(mode, reload: false);
        ApplyFilter();
    }

    private void FilterChip_Unchecked(object sender, RoutedEventArgs e)
    {
        if (_chipSync || !IsLoaded)
            return;
        if (ChipRelevant?.IsChecked != true && ChipAll?.IsChecked != true &&
            ChipFavorites?.IsChecked != true && ChipRecents?.IsChecked != true &&
            ChipConflicts?.IsChecked != true)
            SelectFilter(_filter, reload: false);
    }

    private async Task<VaultItem?> LoadItemAsync(VaultRow? row)
    {
        if (row is null)
            return null;
        return await _vault.GetByIdAsync(row.Id);
    }

    private void VaultSlide_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is Border border)
            _slide.OnLoaded(border);
    }

    private void Slide_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border front)
            _slide.OnMouseLeftButtonDown(front, e);
    }

    private void Slide_MouseMove(object sender, MouseEventArgs e) =>
        _slide.OnMouseMove(sender, e);

    private void Slide_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) =>
        _slide.OnMouseLeftButtonUp(sender, e);

    private void Slide_LostMouseCapture(object sender, MouseEventArgs e) =>
        _slide.OnLostMouseCapture(sender, e);

    private void CloseOpenSlide() => _slide.CloseOpen();

    private async void SlideFill_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: VaultRow row })
            return;
        CloseOpenSlide();
        await FillRowAsync(row, forceLogin: false);
        e.Handled = true;
    }

    private async void SlideLogin_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: VaultRow row })
            return;
        CloseOpenSlide();
        await FillRowAsync(row, forceLogin: true);
        e.Handled = true;
    }

    private async void SlideEdit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: VaultRow row })
            return;
        CloseOpenSlide();
        // Load metadata/notes without decrypting password — Reveal in the editor fetches it.
        var item = await _vault.GetByIdAsync(row.Id, revealSecrets: true, revealPassword: false);
        if (item is null) return;
        await EditItemAsync(item);
        e.Handled = true;
    }

    private async Task FillRowAsync(VaultRow row, bool forceLogin, IntPtr? targetHwnd = null)
    {
        if (_autoFillInFlight)
            return;

        // Browser pages must use the extension — UIA only fills email and breaks two-step.
        var fg = ForegroundWindowMonitor.Instance.Current;
        var process = fg?.ProcessName ?? "";
        if (IsBrowserProcess(process))
        {
            ShowStatusToast("Use browser extension for web logins");
            AppDialog.Alert(
                Window.GetWindow(this),
                "Web autofill is handled by the Authenticator browser extension (Chrome / Edge / Firefox), not desktop typing.\n\n" +
                "Settings → Browser autofill → Open extension folder, then Load unpacked on chrome://extensions and pin the icon.",
                "Browser extension",
                AppDialogKind.Info);
            return;
        }

        _autoFillInFlight = true;
        try
        {
            var item = await _vault.GetByIdAsync(row.Id, revealSecrets: true, revealPassword: true);
            if (item is null)
            {
                ShowStatusToast("Item not found");
                return;
            }

            var hwnd = targetHwnd ?? _foregroundHwnd;
            if (hwnd == IntPtr.Zero && fg is not null)
                hwnd = fg.Hwnd;

            var autoLogin = forceLogin || item.AllowAutoLogin;
            await AutoFillService.Instance.FillLoginAsync(
                item,
                hwnd,
                autoLogin: autoLogin,
                includeTotp: autoLogin && (!string.IsNullOrWhiteSpace(item.TotpSecret) || item.LinkedAccountId is not null));

            if (_all.FirstOrDefault(i => i.Id == row.Id) is { } cached)
                cached.LastUsedAt = DateTime.UtcNow;

            ShowStatusToast(autoLogin ? "Auto-login sent" : "Credentials filled");
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, $"Autofill failed for vault item {row.Id}.", nameof(VaultView));
            AppDialog.Alert(Window.GetWindow(this), ex.Message, "Auto-fill", AppDialogKind.Warning);
        }
        finally
        {
            _autoFillInFlight = false;
        }
    }

    private static bool IsBrowserProcess(string processName) =>
        processName.Equals("chrome", StringComparison.OrdinalIgnoreCase) ||
        processName.Equals("msedge", StringComparison.OrdinalIgnoreCase) ||
        processName.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase) ||
        processName.Equals("firefox", StringComparison.OrdinalIgnoreCase) ||
        processName.Equals("brave", StringComparison.OrdinalIgnoreCase) ||
        processName.Equals("opera", StringComparison.OrdinalIgnoreCase) ||
        processName.Equals("vivaldi", StringComparison.OrdinalIgnoreCase);

    private async void SlideDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: VaultRow row })
            return;
        CloseOpenSlide();
        e.Handled = true;
        var item = _all.FirstOrDefault(i => i.Id == row.Id) ?? await _vault.GetByIdAsync(row.Id);
        var choice = VaultDeletePrompt.Show(
            Window.GetWindow(this),
            row.SortTitle,
            VaultDeletePrompt.ProvidersFrom(item));
        if (choice is null)
            return;

        try
        {
            var result = await new VaultImportService().DeleteSelectedAsync(
                row.Id,
                choice.ProviderIds,
                choice.DeleteVault);
            await ReloadAsync();
            var where = choice.DeleteVault ? "Shared" : "providers only";
            ShowStatusToast(
                $"Deleted ({where}): {result.ProvidersDeleted} provider(s), {result.ProvidersFailed} failed");
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, $"Delete failed for vault item {row.Id}.", nameof(VaultView));
            AppDialog.Alert(Window.GetWindow(this), ex.Message, "Delete", AppDialogKind.Warning);
        }
    }

    private async void Favorite_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: VaultRow row })
            return;

        e.Handled = true;
        CloseOpenSlide();

        var next = !row.IsFavorite;
        try
        {
            await _vault.SetFavoriteAsync(row.Id, next);
            row.IsFavorite = next;
            var cached = _all.FirstOrDefault(i => i.Id == row.Id);
            if (cached is not null)
                cached.IsFavorite = next;

            // Re-apply so Favorites chip drops unfavorited rows (and picks up new favorites).
            ApplyFilter();
            ShowStatusToast(next ? "Added to favorites" : "Removed from favorites");
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, $"Failed to update favorite for vault item {row.Id}.", nameof(VaultView));
            AppDialog.Alert(Window.GetWindow(this), ex.Message, "Favorite", AppDialogKind.Error);
        }
    }

    private void CopyPassword_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: VaultRow row })
            return;
        CopyPassword(row);
        e.Handled = true;
    }

    private void OpenCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: VaultRow row })
            return;
        e.Handled = true;
        CloseOpenSlide();
        _ = OpenCardAsync(row.Id);
    }

    private async Task OpenCardAsync(Guid itemId)
    {
        await VaultItemCardWindow.ShowForAsync(
            itemId,
            Window.GetWindow(this),
            onChanged: () => _ = ReloadAsync());
    }

    /// <summary>
    /// Single click copies username; rapid second click on the same row opens URL.
    /// Uses system double-click time — ClickCount is unreliable after CaptureMouse.
    /// </summary>
    private void HandleRowClick(VaultRow row)
    {
        var now = DateTime.UtcNow;
        var isDouble = _lastRowClickId == row.Id &&
                       (now - _lastRowClickUtc).TotalMilliseconds <= GetDoubleClickTime();
        _lastRowClickId = row.Id;
        _lastRowClickUtc = now;

        if (isDouble)
        {
            _lastRowClickId = null;
            LaunchItemUrl(row);
            return;
        }

        CopyUsername(row);
    }

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    private async void CopyUsername(VaultRow row)
    {
        // Username is on the list row — no secret decrypt.
        var cached = _all.FirstOrDefault(i => i.Id == row.Id);
        var username = cached?.Username;
        if (username is null)
        {
            var item = await _vault.GetByIdAsync(row.Id, revealSecrets: true, revealPassword: false);
            username = item?.Username;
        }
        ClipboardHelper.Copy(username);
        ShowStatusToast("Username copied");
        await MarkUsedAsync(row.Id);
    }

    private void LaunchItemUrl(VaultRow row)
    {
        var url = row.Url;
        if (string.IsNullOrWhiteSpace(url))
            url = _all.FirstOrDefault(i => i.Id == row.Id)?.Url;
        if (string.IsNullOrWhiteSpace(url) || !LooksLikeUrl(url))
        {
            ShowStatusToast("No URL");
            return;
        }

        try
        {
            var launch = url.Contains("://", StringComparison.Ordinal) ? url.Trim() : "https://" + url.Trim();
            Process.Start(new ProcessStartInfo { FileName = launch, UseShellExecute = true });
            ShowStatusToast("Opened site");
            _ = MarkUsedAsync(row.Id);
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, $"Failed to open URL for vault item {row.Id}.", nameof(VaultView));
            AppDialog.Alert(Window.GetWindow(this), ex.Message, "Open site", AppDialogKind.Warning);
        }
    }

    private static bool LooksLikeUrl(string? value)
    {
        var raw = (value ?? "").Trim();
        if (string.IsNullOrEmpty(raw))
            return false;
        if (raw.Contains("://", StringComparison.OrdinalIgnoreCase))
            return Uri.TryCreate(raw, UriKind.Absolute, out var abs) &&
                   (abs.Scheme == Uri.UriSchemeHttp || abs.Scheme == Uri.UriSchemeHttps);
        return raw.Contains('.', StringComparison.Ordinal) || raw.Contains('/', StringComparison.Ordinal);
    }

    private async void CopyPassword(VaultRow row)
    {
        var password = await _vault.GetPasswordAsync(row.Id);
        if (password is null) return;
        ClipboardHelper.Copy(password);
        ShowStatusToast("Password copied");
        await MarkUsedAsync(row.Id);
    }

    private void ShowStatusToast(string message)
    {
        ToastText.Text = message;
        AutomationProperties.SetName(ToastText, message);
        _toastTimer.Stop();
        StatusToast.Visibility = Visibility.Visible;
        _toastTimer.Start();
    }

    private void HideStatusToast()
    {
        _toastTimer.Stop();
        StatusToast.Visibility = Visibility.Collapsed;
    }

    private async Task MarkUsedAsync(Guid id)
    {
        try
        {
            await _vault.TouchLastUsedAsync(id);
            var cached = _all.FirstOrDefault(i => i.Id == id);
            if (cached is not null)
                cached.LastUsedAt = DateTime.UtcNow;
            if (_filter == VaultFilterMode.Recents)
                ApplyFilter();
        }
        catch
        {
            // Recents bookkeeping must not interrupt copy/fill.
        }
    }

    private async Task EditItemAsync(VaultItem item)
    {
        var win = new VaultItemEditWindow(item) { Owner = Window.GetWindow(this) };
        if (win.ShowDialog() == true)
            await ReloadAsync();
    }

    private void OpenReconcileHistory()
    {
        var win = new ReconcileHistoryWindow { Owner = Window.GetWindow(this) };
        if (win.ShowDialog() == true)
            _ = ReloadAfterReconcileAsync();
    }

    private async Task OpenConsolidateAsync()
    {
        var win = new ConsolidateWindow { Owner = Window.GetWindow(this) };
        // ShowDialog is modal; after it returns, reload without nesting awaits that can
        // re-enter while focus-save continuations from the closed dialog still run.
        var changed = win.ShowDialog() == true || win.MergedAny;
        if (!changed)
            return;
        await Dispatcher.Yield(DispatcherPriority.Background);
        await ReloadAfterReconcileAsync();
    }

    /// <summary>Called from MainWindow DEBUG hooks so FlaUI can open dialogs without ContextMenu.</summary>
    public void UiTestOpenConsolidate() => _ = OpenConsolidateAsync();

    /// <summary>
    /// DEBUG UI-tour: reconnect every saved provider with stored credentials (no MFA prompts beyond
    /// what ConnectAsync already needs), then import-sync. Quiet — no success AppDialogs.
    /// </summary>
    public void UiTestReconnectSavedProviders() => _ = UiTestReconnectSavedProvidersAsync();

    private async Task UiTestReconnectSavedProvidersAsync()
    {
        var marker = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Authenticator",
            "ui-test-reconnect.done");
        try { File.Delete(marker); } catch { /* ignore */ }

        var saved = ProviderSessionService.Instance.SavedConnections.ToList();
        if (saved.Count == 0)
        {
            ShowStatusToast("UI test: no saved providers");
            WriteUiTestMarker(marker, "none");
            return;
        }

        SetBusy(true, "Reconnecting providers…");
        var ok = 0;
        var failed = 0;
        try
        {
            foreach (var conn in saved)
            {
                try
                {
                    await ProviderSessionService.Instance.EnsureConnectedAsync(conn.ProviderId);
                    ok++;
                }
                catch (Exception ex)
                {
                    failed++;
                    LoggingConfiguration.LogException(
                        ex,
                        $"UI test reconnect failed for {conn.ProviderId}.",
                        nameof(VaultView));
                }
            }

            SetBusy(true, "Syncing providers…");
            try
            {
                await Task.Run(async () =>
                    await ProviderSessionService.Instance.SyncAllImportAsync().ConfigureAwait(false));
            }
            catch (Exception ex)
            {
                LoggingConfiguration.LogException(ex, "UI test SyncAllImport failed.", nameof(VaultView));
            }

            await ReloadAsync();
            ShowStatusToast($"UI test reconnect: {ok} ok · {failed} failed");
            WriteUiTestMarker(marker, $"{ok} ok · {failed} failed");
        }
        finally
        {
            SetBusy(false);
            if (!File.Exists(marker))
                WriteUiTestMarker(marker, $"incomplete · {ok} ok · {failed} failed");
        }
    }

    private static void WriteUiTestMarker(string path, string body)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, body);
        }
        catch
        {
            // ignore
        }
    }

    private static MenuItem MakeMenu(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        // Defer until the ContextMenu has closed — ShowDialog from a menu Click is a no-op.
        // Cap re-queues so a stuck IsOpen cannot spin ApplicationIdle forever (UI tests / FlaUI).
        item.Click += (_, _) =>
        {
            var dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
            var menu = FindParentContextMenu(item);
            var attempts = 0;
            void RunWhenClosed()
            {
                if (menu is { IsOpen: true } && attempts++ < 30)
                {
                    dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, RunWhenClosed);
                    return;
                }

                menu?.SetCurrentValue(ContextMenu.IsOpenProperty, false);
                action();
            }

            dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, RunWhenClosed);
        };
        return item;
    }

    private static ContextMenu? FindParentContextMenu(DependencyObject? node)
    {
        while (node is not null)
        {
            if (node is ContextMenu menu)
                return menu;
            node = LogicalTreeHelper.GetParent(node) ?? VisualTreeHelper.GetParent(node);
        }

        return null;
    }

    public async Task AddNewAsync()
    {
        var win = new VaultItemEditWindow(new VaultItem { ItemType = VaultItemType.Login }, isNew: true)
        {
            Owner = Window.GetWindow(this)
        };
        if (win.ShowDialog() == true)
            await ReloadAsync();
    }

    public async Task ImportFromProviderAsync()
    {
        var win = new ProviderConnectWindow(ProviderDialogMode.Import) { Owner = Window.GetWindow(this) };
        if (win.ShowDialog() != true || win.ResultProvider is null)
            return;

        AppDialog.Alert(
            Window.GetWindow(this),
            $"Imported {win.ImportedCount ?? 0} entries from {win.ResultProvider.DisplayName}.",
            "Import");
        await ReloadAsync();
    }

    public async Task ConnectToProviderAsync()
    {
        var win = new ProviderConnectWindow(ProviderDialogMode.Connect) { Owner = Window.GetWindow(this) };
        if (win.ShowDialog() != true || win.ResultProvider is null)
            return;

        var provider = win.ResultProvider;
        var owner = Window.GetWindow(this);
        AppDialog.Alert(owner, $"Connected to {provider.DisplayName}.", "Connect");

        var syncNow = AppDialog.Confirm(
            owner,
            $"Sync entries from {provider.DisplayName} into Shared now?\n\nThis can take a while for large vaults.",
            "Sync now?",
            confirmText: "Sync now",
            cancelText: "Not now");

        if (syncNow)
            await RunProviderSyncAsync(provider.ProviderId, bulkFirstSync: true);
        else
            await ReloadAsync();
    }

    public async Task SyncConnectedProviderAsync(string providerId) =>
        await RunProviderSyncAsync(providerId, bulkFirstSync: false);

    private async Task RunProviderSyncAsync(string providerId, bool bulkFirstSync)
    {
        SetBusy(true, "Syncing…");
        try
        {
            int imported;
            if (bulkFirstSync)
            {
                if (!ProviderSessionService.Instance.TryGetLive(providerId, out var live) || live is null)
                    throw new InvalidOperationException($"{providerId} is not connected.");

                // Full import on first sync after Connect; off UI thread for spinner.
                imported = await Task.Run(
                    async () => await new VaultImportService().BulkImportAsync(live).ConfigureAwait(false));
            }
            else
            {
                var result = await Task.Run(
                    async () => await ProviderSessionService.Instance
                        .SyncProviderImportAsync(providerId)
                        .ConfigureAwait(false));
                imported = result.Imported;
            }

            await ReloadAsync();
            ShowStatusToast(
                imported > 0
                    ? $"Imported {imported} from {providerId}"
                    : $"Synced {providerId}");
            // Clean slate + one provider: vault matches that store — skip auto conflict scan.
            // Diff/reconcile still available if an edge-case conflict exists. Scan when 2+ providers linked.
            MaybeScheduleConflictScanAfterSync(providerId);
        }
        catch (Exception ex)
        {
            AppDialog.Alert(Window.GetWindow(this), FormatSyncError(ex), "Sync failed", AppDialogKind.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void MaybeScheduleConflictScanAfterSync(string? providerId = null)
    {
        var synced = GetSyncedProviderIds();
        if (synced.Count <= 1)
            return;
        ScheduleConflictScan(providerId, announce: true);
    }

    private void SetBusy(bool busy, string? header = null)
    {
        if (header is not null)
            BusyIndicator.Header = header;
        BusyOverlay.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        BusyIndicator.IsBusy = busy;
        AutomationProperties.SetName(BusyOverlay, busy ? (header ?? "Vault busy") : "Vault idle");
    }

    private static string FormatSyncError(Exception ex)
    {
        var cur = ex;
        while (cur.InnerException is not null)
            cur = cur.InnerException;
        return string.IsNullOrWhiteSpace(cur.Message) ? ex.Message : cur.Message;
    }

    public async Task SyncAllConnectedAsync()
    {
        SetBusy(true, "Syncing…");
        try
        {
            var result = await Task.Run(
                async () => await ProviderSessionService.Instance.SyncAllImportAsync().ConfigureAwait(false));
            await ReloadAsync();
            ShowStatusToast(
                result.Imported > 0
                    ? $"Imported {result.Imported} new from connected providers"
                    : "Synced connected providers");
            MaybeScheduleConflictScanAfterSync();
        }
        catch (Exception ex)
        {
            AppDialog.Alert(Window.GetWindow(this), FormatSyncError(ex), "Sync failed", AppDialogKind.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>Import missing + conflict scan for every saved provider, then jump to Conflicts if any.</summary>
    public async Task ReconcileAllProvidersAsync()
    {
        if (ProviderSessionService.Instance.SavedConnections.Count == 0)
        {
            AppDialog.Alert(Window.GetWindow(this), "No providers are connected.", "Diff all");
            return;
        }

        SetBusy(true, "Reconciling…");
        try
        {
            // Reconnect on UI thread first (LastPass MFA needs a dialog if trust expired).
            foreach (var conn in ProviderSessionService.Instance.SavedConnections.ToList())
                await ProviderSessionService.Instance.EnsureConnectedAsync(conn.ProviderId);

            var result = await Task.Run(
                async () => await ProviderSessionService.Instance.SyncAllConnectedAsync().ConfigureAwait(false));

            _skipConflictScanOnReload = true;
            try
            {
                await ReloadAsync();
            }
            finally
            {
                _skipConflictScanOnReload = false;
            }

            var summary =
                $"Imported {result.Imported} new · {result.Unchanged} matched · {result.Conflicts} conflict(s).";
            ShowStatusToast(summary);

            if (result.Conflicts > 0)
            {
                AppDialog.Alert(Window.GetWindow(this), summary + "\n\nOpening the Conflicts filter.", "Diff all");
                await OpenFirstConflictForProviderAsync(null);
            }
            else
            {
                AppDialog.Alert(Window.GetWindow(this), summary, "Diff all");
            }
        }
        catch (Exception ex)
        {
            AppDialog.Alert(Window.GetWindow(this), FormatSyncError(ex), "Diff all failed", AppDialogKind.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    public async Task ReconcileProviderAsync(string providerId)
    {
        SetBusy(true, "Reconciling…");
        try
        {
            await ProviderSessionService.Instance.EnsureConnectedAsync(providerId);
            var result = await Task.Run(
                async () => await ProviderSessionService.Instance
                    .SyncProviderAsync(providerId)
                    .ConfigureAwait(false));

            _skipConflictScanOnReload = true;
            try
            {
                await ReloadAsync();
            }
            finally
            {
                _skipConflictScanOnReload = false;
            }

            ShowStatusToast(
                result.Conflicts > 0
                    ? $"{providerId}: {result.Conflicts} conflict(s)"
                    : $"{providerId}: reconciled ({result.Imported} new)");

            if (result.Conflicts > 0)
                await OpenFirstConflictForProviderAsync(providerId);
        }
        catch (Exception ex)
        {
            AppDialog.Alert(Window.GetWindow(this), FormatSyncError(ex), "Diff failed", AppDialogKind.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    public void DisconnectProvider(string providerId)
    {
        ProviderSessionService.Instance.Disconnect(providerId);
        AppDialog.Alert(Window.GetWindow(this), $"Disconnected {providerId}.", "Disconnect");
    }

    public void ShowProvidersMenu(FrameworkElement placementTarget)
    {
        var menu = new ContextMenu { PlacementTarget = placementTarget, Placement = PlacementMode.Top };
        menu.Items.Add(MakeMenu("Connect to…", () => _ = ConnectToProviderAsync()));
        menu.Items.Add(MakeMenu("Import from…", () => _ = ImportFromProviderAsync()));
        menu.Items.Add(MakeMenu("Reconcile history…", () => OpenReconcileHistory()));

        // Never run BuildSuggestedGroups here — large vaults froze the UI (and FlaUI) for minutes.
        menu.Items.Add(MakeMenu("Consolidate duplicates…", () => _ = OpenConsolidateAsync()));

        var conflictCount = _allRowsView.Count(r => r.HasMismatch);
        if (conflictCount > 0)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(MakeMenu($"Review conflicts ({conflictCount})…", () =>
                _ = OpenFirstConflictForProviderAsync(null)));
            menu.Items.Add(MakeMenu($"Clear conflict links ({conflictCount})…", () =>
                _ = ClearConflictLinksAsync()));
        }

        var saved = ProviderSessionService.Instance.SavedConnections.ToList();
        var liveIds = new HashSet<string>(
            ProviderSessionService.Instance.LiveConnected.Select(p => p.ProviderId),
            StringComparer.OrdinalIgnoreCase);
        // Synced = vault already has ExternalLink rows from this provider (empty after debug purge).
        var syncedIds = GetSyncedProviderIds();

        if (saved.Count > 0)
        {
            menu.Items.Add(new Separator());
            var liveSynced = liveIds.Where(syncedIds.Contains).ToList();
            if (liveIds.Count > 0)
                menu.Items.Add(MakeMenu("Sync all connected", () => _ = SyncAllConnectedAsync()));
            // Diff/reconcile needs prior sync data in the vault — not after a purge.
            if (liveSynced.Count > 0)
                menu.Items.Add(MakeMenu("Diff / reconcile all…", () => _ = ReconcileAllProvidersAsync()));

            foreach (var conn in saved)
            {
                var providerId = conn.ProviderId;
                var name = string.IsNullOrWhiteSpace(conn.DisplayName) ? providerId : conn.DisplayName;
                var live = liveIds.Contains(providerId);
                var synced = syncedIds.Contains(providerId);
                var sub = new MenuItem { Header = ProviderMenuHeader(name, live, synced) };

                if (live)
                {
                    // First sync after connect/purge — or incremental sync when already linked.
                    sub.Items.Add(MakeMenu(
                        synced ? "Sync now" : "Sync now (import)…",
                        () => _ = SyncConnectedProviderAsync(providerId)));

                    if (synced)
                    {
                        sub.Items.Add(MakeMenu("Diff / reconcile…", () => _ = ReconcileProviderAsync(providerId)));
                        var providerConflicts = _allRowsView.Count(r =>
                            r.HasMismatch && r.HasMismatchFor(providerId));
                        if (providerConflicts > 0)
                        {
                            sub.Items.Add(MakeMenu(
                                $"Review conflicts ({providerConflicts})…",
                                () => _ = OpenFirstConflictForProviderAsync(providerId)));
                        }
                    }
                }
                else
                {
                    sub.Items.Add(MakeMenu("Reconnect…", () => _ = ReconnectProviderAsync(providerId)));
                }

                sub.Items.Add(MakeMenu("Disconnect", () => DisconnectProvider(providerId)));
                menu.Items.Add(sub);
            }
        }

        menu.IsOpen = true;
    }

    private HashSet<string> GetSyncedProviderIds()
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in _all)
        {
            if (item.ExternalLinks is null)
                continue;
            foreach (var link in item.ExternalLinks)
            {
                if (string.IsNullOrWhiteSpace(link.Provider) ||
                    string.Equals(link.Provider, "Shared", StringComparison.OrdinalIgnoreCase))
                    continue;
                ids.Add(link.Provider);
            }
        }

        return ids;
    }

    private static string ProviderMenuHeader(string name, bool live, bool synced)
    {
        if (!live)
            return synced ? $"{name} (not connected)" : $"{name} (not connected · not synced)";
        return synced ? name : $"{name} (not synced)";
    }

    private async Task ReconnectProviderAsync(string providerId)
    {
        SetBusy(true, $"Connecting {providerId}…");
        try
        {
            await ProviderSessionService.Instance.EnsureConnectedAsync(providerId);
            AppDialog.Alert(Window.GetWindow(this), $"{providerId} connected.", "Providers");
        }
        catch (Exception ex)
        {
            AppDialog.Alert(Window.GetWindow(this), FormatSyncError(ex), "Reconnect failed", AppDialogKind.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task ClearConflictLinksAsync()
    {
        var count = _allRowsView.Count(r => r.HasMismatch);
        if (count == 0)
            return;

        if (!AppDialog.Confirm(
                Window.GetWindow(this),
                $"Remove {count} conflicted provider link(s)?\n\n" +
                "Vault items stay. Conflicts clear immediately. " +
                "Next Sync can re-import those provider entries with current match rules — no full purge needed.",
                "Clear conflict links",
                confirmText: "Clear links",
                kind: AppDialogKind.Warning))
            return;

        SetBusy(true, "Clearing conflicts…");
        try
        {
            var removed = await new VaultImportService().ClearAllConflictLinksAsync();
            await ReloadAsync();
            ShowStatusToast(removed > 0 ? $"Cleared {removed} conflict link(s)" : "No conflict links found");
        }
        catch (Exception ex)
        {
            AppDialog.Alert(Window.GetWindow(this), ex.Message, "Clear conflicts", AppDialogKind.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void Badge_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: VaultRow row } || !row.HasMismatch)
            return;
        e.Handled = true;
        _ = OpenDiffAsync(row);
    }

    private void ConflictRow_Click(object sender, MouseButtonEventArgs e)
    {
        // Ignore clicks on the Sync button (it has its own handler).
        if (e.OriginalSource is DependencyObject source &&
            FindAncestor<Button>(source) is not null)
            return;

        if (sender is not FrameworkElement { Tag: VaultRow row })
            return;
        e.Handled = true;
        _ = OpenDiffAsync(row);
    }

    private void ConflictSync_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: VaultRow row })
            return;
        e.Handled = true;
        _ = OpenDiffAsync(row);
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
                return match;
            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private async Task OpenFirstConflictForProviderAsync(string? providerId)
    {
        SelectFilter(VaultFilterMode.Conflicts, reload: false);
        ApplyFilter();

        VaultRow? row = null;
        if (!string.IsNullOrWhiteSpace(providerId))
        {
            row = _allRowsView.FirstOrDefault(r => r.HasMismatch && r.HasMismatchFor(providerId));
            if (row is null)
            {
                AppDialog.Alert(
                    Window.GetWindow(this),
                    $"No conflicts for {providerId}. Run Sync now to compare Shared with the connected vault.",
                    "Conflicts");
                return;
            }
        }
        else
        {
            row = _allRowsView.FirstOrDefault(r => r.HasMismatch);
            if (row is null)
            {
                AppDialog.Alert(
                    Window.GetWindow(this),
                    "No conflicts right now. Sync a connected provider to detect mismatches.",
                    "Conflicts");
                return;
            }
        }

        await OpenDiffAsync(row, preferredProviderId: providerId);
    }

    private async Task OpenDiffAsync(VaultRow row, string? preferredProviderId = null)
    {
        try
        {
            var item = await _vault.GetByIdAsync(row.Id);
            if (item is null)
                return;

            var links = (item.ExternalLinks ?? Array.Empty<ExternalLink>())
                .Where(l => !string.IsNullOrWhiteSpace(l.Provider) &&
                            !string.Equals(l.Provider, "Shared", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(l => l.IsMismatch)
                .ThenByDescending(l => string.Equals(l.Provider, preferredProviderId, StringComparison.OrdinalIgnoreCase))
                .ThenBy(l => l.Provider, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (links.Count == 0)
            {
                AppDialog.Alert(Window.GetWindow(this), "This item has no linked provider.", "Diff");
                return;
            }

            var sources = new List<(string ProviderId, string DisplayName, ProviderEntry? Remote, bool IsMismatch)>();
            foreach (var link in links)
            {
                var remote = await ProviderSessionService.Instance.FindRemoteEntryAsync(
                    link.Provider,
                    link.ExternalId,
                    item.Title,
                    item.Username);
                var display = VaultProviderCatalog.CreateAll()
                    .FirstOrDefault(p => string.Equals(p.ProviderId, link.Provider, StringComparison.OrdinalIgnoreCase))
                    ?.DisplayName ?? link.Provider;
                sources.Add((link.Provider, display, remote, link.IsMismatch));
            }

            var win = new DiffMatchWindow(item, sources) { Owner = Window.GetWindow(this) };
            if (win.ShowDialog() == true)
                await ReloadAfterReconcileAsync();
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, $"Failed to open Diff for {row.Id}.", nameof(VaultView));
            AppDialog.Alert(Window.GetWindow(this), ex.Message, "Diff", AppDialogKind.Warning);
        }
    }

    /// <summary>
    /// After Diff Apply / history undo: refresh the list without immediately re-scanning
    /// providers (that would re-flag the just-cleared conflict when vault-only was chosen).
    /// </summary>
    private async Task ReloadAfterReconcileAsync()
    {
        _skipConflictScanOnReload = true;
        try
        {
            await ReloadAsync();
            var remaining = _allRowsView.Count(r => r.HasMismatch);
            ShowStatusToast(remaining > 0
                ? $"Reconcile applied · {remaining} conflict(s) left"
                : "Reconcile applied");
        }
        finally
        {
            _skipConflictScanOnReload = false;
        }
    }
}
