using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Authenticator.Data.Models;
using Authenticator.Logging;
using Authenticator.Services;
using Authenticator.Services.Providers;

namespace Authenticator;

public partial class ConsolidateWindow
{
    private readonly VaultItemService _vault = new();
    private readonly VaultImportService _import = new();
    private readonly VaultUiPreferences _uiPrefs = new();
    private List<VaultItem> _items = new();
    private VaultConsolidateMode _mode = VaultConsolidateMode.Suggested;
    private bool _suppressModeToggle;
    private bool _changedAny;
    private bool _closing;
    private Guid? _dragSourceId;
    private bool _showPasswords;
    private readonly HashSet<string> _providerFilter = new(StringComparer.OrdinalIgnoreCase);
    private string _sortField = "Title";
    private ListSortDirection _sortDir = ListSortDirection.Ascending;
    private List<SelectRow> _selectRows = new();
    private int _loadGeneration;
    private int _surfaceGeneration;
    private const int CardBuildBatchSize = 8;

    public bool MergedAny => _changedAny;

    public ConsolidateWindow()
    {
        InitializeComponent();
        SyncfusionBootstrap.ApplyTo(this);
        Closing += Window_Closing;
        PreviewKeyDown += Window_PreviewKeyDown;
        SuggestedHost.ScrollChanged += (_, _) => ApplyPasswordRevealToVisible();
        BoardHost.ScrollChanged += (_, _) => ApplyPasswordRevealToVisible();
        SelectList.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => ApplyPasswordRevealToVisible()));
        Loaded += async (_, _) =>
        {
            try
            {
                await ReloadAsync();
            }
            catch (Exception ex)
            {
                LoggingConfiguration.LogException(ex, "Consolidate reload failed.", nameof(ConsolidateWindow));
                if (!_closing && IsLoaded)
                    StatusText.Text = "Failed to load vault items.";
            }
        };
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _closing)
            return;
        e.Handled = true;
        Close_Click(sender, new RoutedEventArgs());
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        // Stop focus-save / rebuild work before the dialog tears down — otherwise
        // LostKeyboardFocus → SaveAsync (or AppDialog) during ShowDialog unwind freezes the UI.
        _closing = true;
        _loadGeneration++;
        _surfaceGeneration++;
        try
        {
            Keyboard.ClearFocus();
        }
        catch
        {
            // ignore
        }
    }

    private async Task ReloadAsync()
    {
        if (_closing)
            return;

        var gen = ++_loadGeneration;
        StatusText.Text = "Loading…";
        SetBusy(true, "Loading vault…");
        try
        {
            var items = await _vault.GetItemsAsync(favoritesOnly: false, revealSecrets: true);
            if (_closing || gen != _loadGeneration || !IsLoaded)
                return;

            _items = items;
            RebuildProviderFilters();
            var prefs = _uiPrefs.Load();
            SetMode(prefs.ConsolidateMode, persist: false);
            // Let the busy spinner paint before building hundreds of cards on the UI thread.
            BusyOverlay.UpdateLayout();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            if (_closing || gen != _loadGeneration || !IsLoaded)
                return;

            SetBusy(true, "Building cards…");
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            if (_closing || gen != _loadGeneration || !IsLoaded)
                return;

            var surfaceGen = ++_surfaceGeneration;
            await RebuildSurfaceAsync(surfaceGen);
            if (_closing || gen != _loadGeneration || surfaceGen != _surfaceGeneration || !IsLoaded)
                return;

            // Group counts off UI thread — same work BuildSuggested already did for Suggested mode,
            // but cheap enough to recompute for the title when Select/Board is active.
            var groupCount = await Task.Run(() => VaultImportService.BuildSuggestedGroups(_items).Count);
            if (_closing || gen != _loadGeneration || !IsLoaded)
                return;

            TitleText.Text = groupCount > 0
                ? $"Consolidate duplicates ({_items.Count} items · {groupCount} groups)"
                : "Consolidate duplicates";
            StatusText.Text = groupCount > 0
                ? $"{groupCount} suggested group(s). Edit fields · drag onto survivor · Delete."
                : "No username+host duplicates — try Board or Select.";
        }
        finally
        {
            if (!_closing && IsLoaded && gen == _loadGeneration)
                SetBusy(false);
        }
    }

    private void RebuildProviderFilters()
    {
        var providers = _items
            .SelectMany(i => i.ExternalLinks ?? Array.Empty<ExternalLink>())
            .Where(l => !string.IsNullOrWhiteSpace(l.Provider) &&
                        !string.Equals(l.Provider, "Shared", StringComparison.OrdinalIgnoreCase))
            .Select(l => l.Provider)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        ProviderFilterPanel.Children.Clear();
        if (providers.Count == 0)
        {
            ProviderFilterPanel.Children.Add(new TextBlock
            {
                Text = "None linked",
                Foreground = (Brush)FindResource("SecondaryTextBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 6)
            });
            return;
        }

        foreach (var provider in providers)
        {
            var chip = new ToggleButton
            {
                Content = provider,
                Style = (Style)FindResource("ProviderFilterChip"),
                IsChecked = _providerFilter.Count == 0 || _providerFilter.Contains(provider),
                Tag = provider,
                ToolTip = "Filter by provider (multi-select). All on = no filter."
            };
            chip.Checked += ProviderFilter_Changed;
            chip.Unchecked += ProviderFilter_Changed;
            ProviderFilterPanel.Children.Add(chip);
        }

        SyncProviderFilterFromChips();
    }

    private void ProviderFilter_Changed(object sender, RoutedEventArgs e)
    {
        SyncProviderFilterFromChips();
        _ = RebuildSurfaceAsync(++_surfaceGeneration);
    }

    private void SyncProviderFilterFromChips()
    {
        _providerFilter.Clear();
        var chips = ProviderFilterPanel.Children.OfType<ToggleButton>().ToList();
        if (chips.Count == 0) return;
        var checkedChips = chips.Where(c => c.IsChecked == true).ToList();
        if (checkedChips.Count == 0 || checkedChips.Count == chips.Count) return;
        foreach (var chip in checkedChips)
            if (chip.Tag is string p) _providerFilter.Add(p);
    }

    private void RevealAll_Click(object sender, RoutedEventArgs e)
    {
        _showPasswords = !_showPasswords;
        RevealAllButton.Content = _showPasswords ? "Hide passwords" : "Reveal passwords";
        // In-place on viewport only — do not rebuild hundreds of cards (freezes the UI).
        ApplyPasswordRevealToVisible();
    }

    private void SetBusy(bool busy, string? header = null)
    {
        if (!IsLoaded)
            return;
        if (header is not null)
            BusyIndicator.Header = header;
        BusyOverlay.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        BusyIndicator.IsBusy = busy;
    }

    /// <summary>
    /// Toggle password display for cards currently in the scroll viewport.
    /// Off-screen cards stay masked until scrolled into view.
    /// </summary>
    private void ApplyPasswordRevealToVisible()
    {
        if (_closing || !IsLoaded)
            return;

        if (_mode == VaultConsolidateMode.Select)
        {
            ApplySelectPasswordReveal();
            return;
        }

        var scroll = _mode == VaultConsolidateMode.Board ? BoardHost : SuggestedHost;
        var root = _mode == VaultConsolidateMode.Board
            ? (DependencyObject)BoardPanel
            : SuggestedPanel;
        foreach (var box in FindPasswordBoxes(root))
        {
            if (!IsInViewport(box, scroll))
                continue;
            ApplyPasswordBoxDisplay(box);
        }
    }

    private void ApplySelectPasswordReveal()
    {
        var scroll = FindScrollViewer(SelectList);
        for (var i = 0; i < _selectRows.Count; i++)
        {
            var row = _selectRows[i];
            var plain = row.PasswordPlain;
            var masked = string.IsNullOrEmpty(plain) ? ""
                : new string('•', Math.Min(12, Math.Max(4, plain.Length)));

            // Keep off-screen rows masked; only realized+visible rows show plain when revealing.
            var container = SelectList.ItemContainerGenerator.ContainerFromIndex(i) as ListViewItem;
            var visible = container is not null &&
                          (scroll is null || IsInViewport(container, scroll));
            row.PasswordDisplay = _showPasswords && visible ? plain : masked;
        }

        SelectList.Items.Refresh();
    }

    private void ApplyPasswordBoxDisplay(TextBox box)
    {
        if (box.Tag is not PasswordFieldState state)
            return;
        // Leave the focused editor alone — GotFocus already shows plain text.
        if (box.IsKeyboardFocusWithin)
            return;

        var plain = state.Plain ?? "";
        var next = !_showPasswords && plain.Length > 0
            ? new string('•', Math.Min(12, Math.Max(4, plain.Length)))
            : plain;
        if (!string.Equals(box.Text, next, StringComparison.Ordinal))
            box.Text = next;
    }

    private static IEnumerable<TextBox> FindPasswordBoxes(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBox box && box.Tag is PasswordFieldState)
                yield return box;
            foreach (var nested in FindPasswordBoxes(child))
                yield return nested;
        }
    }

    private static bool IsInViewport(FrameworkElement element, FrameworkElement viewportHost)
    {
        if (!element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0)
            return false;
        try
        {
            var transform = element.TransformToAncestor(viewportHost);
            var bounds = transform.TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            var view = new Rect(0, 0, viewportHost.ActualWidth, viewportHost.ActualHeight);
            return view.IntersectsWith(bounds);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer sv)
            return sv;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (found is not null)
                return found;
        }
        return null;
    }

    private sealed class PasswordFieldState
    {
        public string Plain { get; set; } = "";
    }

    private void SetMode(VaultConsolidateMode mode, bool persist)
    {
        _mode = mode;
        _suppressModeToggle = true;
        ModeSuggested.IsChecked = mode == VaultConsolidateMode.Suggested;
        ModeBoard.IsChecked = mode == VaultConsolidateMode.Board;
        ModeSelect.IsChecked = mode == VaultConsolidateMode.Select;
        _suppressModeToggle = false;
        SuggestedHost.Visibility = mode == VaultConsolidateMode.Suggested ? Visibility.Visible : Visibility.Collapsed;
        BoardHost.Visibility = mode == VaultConsolidateMode.Board ? Visibility.Visible : Visibility.Collapsed;
        SelectHost.Visibility = mode == VaultConsolidateMode.Select ? Visibility.Visible : Visibility.Collapsed;
        HintText.Text = mode switch
        {
            VaultConsolidateMode.Suggested => "Edit · drag onto survivor · Delete",
            VaultConsolidateMode.Board => "Edit · drag any onto survivor · Delete",
            _ => "Sort columns · multi-select Merge/Edit/Delete"
        };
        if (persist)
        {
            var prefs = _uiPrefs.Load();
            prefs.ConsolidateMode = mode;
            _uiPrefs.Save(prefs);
        }
    }

    private void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressModeToggle) return;
        if (sender is not ToggleButton { IsChecked: true } tb) return;
        var mode = tb == ModeBoard ? VaultConsolidateMode.Board
            : tb == ModeSelect ? VaultConsolidateMode.Select
            : VaultConsolidateMode.Suggested;
        SetMode(mode, persist: true);
        _ = RebuildSurfaceAsync(++_surfaceGeneration);
    }

    private void Mode_Unchecked(object sender, RoutedEventArgs e)
    {
        if (_suppressModeToggle) return;
        if (ModeSuggested.IsChecked != true && ModeBoard.IsChecked != true && ModeSelect.IsChecked != true)
        {
            _suppressModeToggle = true;
            if (sender is ToggleButton tb) tb.IsChecked = true;
            _suppressModeToggle = false;
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) =>
        _ = RebuildSurfaceAsync(++_surfaceGeneration);

    private List<VaultItem> CurrentFiltered()
    {
        var q = (SearchBox.Text ?? "").Trim();
        IEnumerable<VaultItem> filtered = _items;
        if (!string.IsNullOrEmpty(q))
            filtered = filtered.Where(i => MatchesSearch(i, q));
        if (_providerFilter.Count > 0)
            filtered = filtered.Where(i =>
                (i.ExternalLinks ?? Array.Empty<ExternalLink>()).Any(l =>
                    !string.IsNullOrWhiteSpace(l.Provider) && _providerFilter.Contains(l.Provider)));
        return filtered.ToList();
    }

    private bool IsSurfaceStale(int gen) =>
        _closing || !IsLoaded || gen != _surfaceGeneration;

    /// <summary>Yield so SfBusyIndicator / input can pump while cards are created.</summary>
    private async Task YieldUiAsync()
    {
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        await Task.Delay(1);
    }

    private async Task RebuildSurfaceAsync(int gen)
    {
        if (IsSurfaceStale(gen))
            return;

        var filtered = CurrentFiltered();
        switch (_mode)
        {
            case VaultConsolidateMode.Suggested:
                await BuildSuggestedAsync(filtered, gen);
                break;
            case VaultConsolidateMode.Board:
                await BuildBoardAsync(filtered, gen);
                break;
            default:
                await BuildSelectAsync(filtered, gen);
                break;
        }

        if (IsSurfaceStale(gen))
            return;

        // Cards are built masked; reveal only what is currently on screen.
        if (_showPasswords)
            ApplyPasswordRevealToVisible();
    }

    private static bool MatchesSearch(VaultItem item, string q)
    {
        var host = VaultImportService.NormalizeDomain(item.Url) ?? "";
        return $"{item.Title}\n{item.Username}\n{item.Url}\n{host}\n{item.Password}"
            .Contains(q, StringComparison.OrdinalIgnoreCase);
    }

}
