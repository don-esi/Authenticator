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
    private void SelectList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var count = SelectList.SelectedItems.Count;
        SelectHint.Text = count == 0 ? "Select 2+ to Merge · double-click Edit · Del Delete"
            : count == 1 ? "1 selected — Edit or Delete"
            : $"{count} selected — Merge / Delete";
    }

    private async void SelectMerge_Click(object sender, RoutedEventArgs e)
    {
        var selected = SelectList.SelectedItems.Cast<SelectRow>().ToList();
        if (selected.Count < 2)
        {
            AppDialog.Alert(this, "Select at least two vault items.", "Merge");
            return;
        }

        var items = selected
            .Select(r => _items.FirstOrDefault(i => i.Id == r.Id))
            .Where(i => i is not null)
            .Cast<VaultItem>()
            .ToList();
        var auto = VaultConsolidateHints.SuggestSurvivor(items);
        if (auto is not null &&
            AppDialog.Confirm(
                this,
                $"Use automerge suggestion?\n\nSurvivor: \"{auto.Title}\"\nUpdated: {VaultConsolidateHints.FormatTimestampLocal(auto.ModifiedAt ?? auto.CreatedAt)}\nLinks: {VaultConsolidateHints.LinkCount(auto)}\n\nYes = suggested survivor + newest fields. No = pick survivor manually.",
                "Automerge suggestion",
                confirmText: "Use suggestion",
                cancelText: "Pick survivor…"))
        {
            await RunAutomergeAsync(
                auto.Id,
                selected.Where(r => r.Id != auto.Id).Select(r => r.Id).ToList());
            return;
        }

        var survivor = PickSurvivor(selected);
        if (survivor is null) return;
        await RunMergeAsync(survivor.Id, selected.Where(r => r.Id != survivor.Id).Select(r => r.Id).ToList());
    }

    private async void SelectEdit_Click(object sender, RoutedEventArgs e)
    {
        var row = SelectList.SelectedItems.Cast<SelectRow>().FirstOrDefault();
        if (row is null) { AppDialog.Alert(this, "Select one item to edit.", "Edit"); return; }
        await EditItemAsync(row.Id);
    }

    private async void SelectDelete_Click(object sender, RoutedEventArgs e)
    {
        var ids = SelectList.SelectedItems.Cast<SelectRow>().Select(r => r.Id).ToList();
        if (ids.Count == 0) { AppDialog.Alert(this, "Select one or more items to delete.", "Delete"); return; }
        await DeleteItemsAsync(ids);
    }

    private async void SelectList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SelectList.SelectedItem is SelectRow row) await EditItemAsync(row.Id);
    }

    private async void SelectList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete) return;
        var ids = SelectList.SelectedItems.Cast<SelectRow>().Select(r => r.Id).ToList();
        if (ids.Count == 0) return;
        e.Handled = true;
        await DeleteItemsAsync(ids);
    }

    private async Task EditItemAsync(Guid id)
    {
        var item = _items.FirstOrDefault(i => i.Id == id) ?? await _vault.GetByIdAsync(id);
        if (item is null) return;
        var win = new VaultItemEditWindow(item, isNew: false) { Owner = this };
        if (win.ShowDialog() == true) { _changedAny = true; await ReloadAsync(); }
    }

    private async Task DeleteItemsAsync(IReadOnlyList<Guid> ids)
    {
        if (ids.Count == 0) return;
        var titles = ids.Select(id => _items.FirstOrDefault(i => i.Id == id)?.Title ?? id.ToString("N")[..8]).Take(5).ToList();
        var more = ids.Count > 5 ? $" (+{ids.Count - 5} more)" : "";
        if (!AppDialog.Confirm(this, $"Soft-delete {ids.Count} vault item(s)?\n\n{string.Join("\n", titles)}{more}", "Delete", confirmText: "Delete"))
            return;
        try
        {
            foreach (var id in ids) await _vault.DeleteAsync(id, softDelete: true);
            _changedAny = true;
            StatusText.Text = $"Deleted {ids.Count} item(s).";
            await ReloadAsync();
        }
        catch (Exception ex) { AppDialog.Alert(this, ex.Message, "Delete", AppDialogKind.Warning); }
    }

    private SelectRow? PickSurvivor(List<SelectRow> selected)
    {
        var ordered = selected.OrderByDescending(r => r.LinkCount).ThenByDescending(r => r.ModifiedAt ?? r.CreatedAt).ToList();
        var list = new ListBox { Margin = new Thickness(16, 0, 16, 8), DisplayMemberPath = "Label" };
        foreach (var row in ordered) list.Items.Add(row);
        list.SelectedItem = ordered[0];
        var hint = new TextBlock
        {
            Text = "Keep this vault row; others become donors.",
            Margin = new Thickness(16, 16, 16, 8),
            Foreground = (Brush)FindResource("SecondaryTextBrush")
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(16, 0, 16, 16) };
        var cancelBtn = new Button { Content = "Cancel", Style = (Style)FindResource("SecondaryButton"), Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        var okBtn = new Button { Content = "Use as survivor", Style = (Style)FindResource("PrimaryButton"), IsDefault = true };
        buttons.Children.Add(cancelBtn); buttons.Children.Add(okBtn);
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(hint, 0); Grid.SetRow(list, 1); Grid.SetRow(buttons, 2);
        grid.Children.Add(hint); grid.Children.Add(list); grid.Children.Add(buttons);
        var win = new Window
        {
            Title = "Choose survivor", Owner = this, Width = 420, Height = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            Background = (Brush)FindResource("PageBackgroundBrush"),
            Foreground = (Brush)FindResource("PrimaryTextBrush"), Content = grid
        };
        SyncfusionBootstrap.ApplyTo(win);
        var ok = false;
        cancelBtn.Click += (_, _) => win.Close();
        okBtn.Click += (_, _) => { ok = true; win.Close(); };
        win.ShowDialog();
        return ok ? list.SelectedItem as SelectRow : null;
    }

    private async Task RunAutomergeAsync(Guid survivorId, IReadOnlyList<Guid> donorIds)
    {
        var survivor = _items.FirstOrDefault(i => i.Id == survivorId);
        var donors = donorIds.Select(id => _items.FirstOrDefault(i => i.Id == id)).Where(i => i is not null).Cast<VaultItem>().ToList();
        if (survivor is null || donors.Count == 0) return;

        var selection = VaultConsolidateHints.BuildAutomergeSelection(survivor, donors);
        var picker = new ConsolidateFieldWindow(survivor, donors, selection)
        {
            Owner = this,
            Title = "Automerge suggestion"
        };
        if (picker.ShowDialog() != true || picker.Selection is null) return;
        await CommitMergeAsync(survivorId, donorIds, picker.Selection);
    }

    private async Task RunMergeAsync(Guid survivorId, IReadOnlyList<Guid> donorIds)
    {
        var survivor = _items.FirstOrDefault(i => i.Id == survivorId);
        var donors = donorIds.Select(id => _items.FirstOrDefault(i => i.Id == id)).Where(i => i is not null).Cast<VaultItem>().ToList();
        if (survivor is null || donors.Count == 0) return;
        if (!AppDialog.Confirm(this,
                $"Merge {donors.Count} item(s) into \"{survivor.Title}\"?\n\nDonors are soft-deleted in Shared. Update all will align linked vaults (same fields/folder), delete same-provider duplicates remotely, and create missing provider entries.",
                "Consolidate", confirmText: "Continue"))
            return;

        var suggested = VaultConsolidateHints.BuildAutomergeSelection(survivor, donors);
        var picker = new ConsolidateFieldWindow(survivor, donors, suggested) { Owner = this };
        if (picker.ShowDialog() != true || picker.Selection is null) return;
        await CommitMergeAsync(survivorId, donorIds, picker.Selection);
    }

    private async Task CommitMergeAsync(
        Guid survivorId,
        IReadOnlyList<Guid> donorIds,
        MergeFieldSelection selection)
    {
        var choice = AppDialog.Choose(this,
            "Apply merge so vaults match?\n\nUpdate all: push survivor fields/folder to linked providers, delete same-provider remote duplicates, create missing provider entries.\n\nVault only: Shared merge only (remote duplicates remain; dropped origins are suppressed from Sync).",
            "Merge into vault", primaryText: "Update all", secondaryText: "Vault only", cancelText: "Cancel");
        if (choice == AppDialogChoice.Cancel) return;

        var updateLinked = choice == AppDialogChoice.Primary;
        SetBusy(true, updateLinked ? "Connecting providers…" : "Merging…");
        StatusText.Text = updateLinked ? "Connecting providers and updating linked vaults…" : "Merging…";
        try
        {
            // Paint spinner before merge work (KeePass Save/Delete are sync Task.CompletedTask).
            BusyOverlay.UpdateLayout();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            await Task.Delay(50);
            if (_closing) return;

            // Off UI thread so SfBusyIndicator can animate — same pattern as Connect/Import.
            // Provider + EF work must not resume on the dispatcher between sync KeePass disk writes.
            var result = await Task.Run(
                async () => await _import.MergeVaultItemsAsync(
                    survivorId, donorIds, selection,
                    updateLinkedSources: updateLinked).ConfigureAwait(false)).ConfigureAwait(true);
            if (_closing) return;

            _changedAny = true;
            var msg =
                $"Merged into survivor. Links transferred: {result.LinksTransferred}. Same-provider dropped: {result.LinksDroppedSameProvider}." +
                $"\nRemote deleted: {result.OriginsDeleted}. Created: {result.OriginsCreated}." +
                (string.IsNullOrEmpty(result.CanonicalPath) ? "" : $"\nFolder: {result.CanonicalPath}");
            if (result.Messages.Count > 0) msg += "\n" + string.Join("\n", result.Messages.Take(8));
            if (result.Push is { } push && (push.Failed > 0 || push.Updated > 0 || push.Messages.Count > 0))
                msg += $"\nProviders: {push.Updated} updated, {push.Skipped} skipped, {push.Failed} failed.";
            var warn = result.Push is { Failed: > 0 } ||
                       result.Messages.Any(m => m.Contains("failed", StringComparison.OrdinalIgnoreCase));
            SetBusy(false);
            AppDialog.Alert(this, msg, "Consolidate",
                warn ? AppDialogKind.Warning : AppDialogKind.Info);
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, "Consolidate merge failed.", nameof(ConsolidateWindow));
            if (!_closing && IsLoaded)
                AppDialog.Alert(this, ex.Message, "Consolidate", AppDialogKind.Warning);
            if (!_closing && IsLoaded)
                StatusText.Text = "Merge failed.";
        }
        finally
        {
            if (!_closing && IsLoaded)
                SetBusy(false);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        // Do not call Close() after setting DialogResult — ShowDialog already ends.
        // Do not use IsCancel alone: we need DialogResult == MergedAny for the caller.
        if (_closing)
            return;
        _closing = true;
        try
        {
            Keyboard.ClearFocus();
        }
        catch
        {
            // ignore
        }

        try
        {
            // Only set once; a second assign (e.g. IsCancel) throws and can wedge the dispatcher.
            if (DialogResult is null)
                DialogResult = _changedAny;
        }
        catch (InvalidOperationException)
        {
            try
            {
                Close();
            }
            catch
            {
                // ignore
            }
        }

        e.Handled = true;
    }

    private sealed class SelectRow
    {
        public Guid Id { get; init; }
        public string Title { get; init; } = "";
        public string Username { get; init; } = "";
        public string PasswordPlain { get; init; } = "";
        public string PasswordDisplay { get; set; } = "";
        public string Host { get; init; } = "";
        public string Providers { get; init; } = "";
        public string CreatedDisplay { get; init; } = "";
        public string UpdatedDisplay { get; init; } = "";
        public string Suggestion { get; set; } = "";
        public bool IsSuggestedSurvivor { get; set; }
        public int LinkCount { get; init; }
        public DateTime CreatedAt { get; init; }
        public DateTime? ModifiedAt { get; init; }
        public string Label => $"{Title}  ·  {Username}  ·  {Host}  ({LinkCount} link{(LinkCount == 1 ? "" : "s")})";

        public static SelectRow From(VaultItem item, bool showPasswords)
        {
            var links = (item.ExternalLinks ?? Array.Empty<ExternalLink>())
                .Where(l => !string.IsNullOrWhiteSpace(l.Provider) &&
                            !string.Equals(l.Provider, "Shared", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var plain = item.Password ?? "";
            var trail = VaultConsolidateHints.FormatProviderTrail(item);
            return new SelectRow
            {
                Id = item.Id,
                Title = item.Title ?? "",
                Username = item.Username ?? "",
                PasswordPlain = plain,
                PasswordDisplay = string.IsNullOrEmpty(plain) ? ""
                    : showPasswords ? plain : new string('•', Math.Min(12, Math.Max(4, plain.Length))),
                Host = VaultImportService.NormalizeDomain(item.Url) ?? "",
                Providers = string.IsNullOrEmpty(trail)
                    ? string.Join(", ", links.Select(l => l.Provider).Distinct(StringComparer.OrdinalIgnoreCase))
                    : trail,
                CreatedDisplay = VaultConsolidateHints.FormatTimestampLocal(item.CreatedAt),
                UpdatedDisplay = VaultConsolidateHints.FormatTimestampLocal(item.ModifiedAt ?? item.CreatedAt),
                LinkCount = links.Count,
                CreatedAt = item.CreatedAt,
                ModifiedAt = item.ModifiedAt
            };
        }
    }
}
