using System.Windows.Controls.Primitives;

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
                $"Use automerge suggestion?\n\nSurvivor: \"{auto.Title}\"\nUpdated: {VaultConsolidateHints.FormatTimestampLocal(auto.ModifiedAt ?? auto.CreatedAt)}\nLinks: {VaultConsolidateHints.LinkCount(auto)}\n\nYes = review Accept/Edit. No = pick survivor manually.",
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

        if (ids.Count == 1)
        {
            var item = _items.FirstOrDefault(i => i.Id == ids[0]);
            var choice = VaultDeletePrompt.Show(
                this,
                item?.Title ?? "this item",
                VaultDeletePrompt.ProvidersFrom(item));
            if (choice is null) return;
            try
            {
                var result = await _import.DeleteSelectedAsync(ids[0], choice.ProviderIds, choice.DeleteVault);
                _changedAny = true;
                StatusText.Text = choice.DeleteVault
                    ? $"Deleted vault + {result.ProvidersDeleted} provider(s)."
                    : $"Deleted {result.ProvidersDeleted} provider origin(s); vault kept.";
                await ReloadAsync();
            }
            catch (Exception ex) { AppDialog.Alert(this, ex.Message, "Delete", AppDialogKind.Warning); }
            return;
        }

        var titles = ids.Select(id => _items.FirstOrDefault(i => i.Id == id)?.Title ?? id.ToString("N")[..8]).Take(5).ToList();
        var more = ids.Count > 5 ? $" (+{ids.Count - 5} more)" : "";
        if (!AppDialog.Confirm(
                this,
                $"Delete {ids.Count} vault item(s) everywhere (Shared + every linked provider)?\n\n{string.Join("\n", titles)}{more}",
                "Delete everywhere",
                confirmText: "Delete everywhere"))
            return;
        try
        {
            foreach (var id in ids)
                await _import.DeleteEverywhereAsync(id);
            _changedAny = true;
            StatusText.Text = $"Deleted {ids.Count} item(s) everywhere.";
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
        var choice = ConsolidateSuggestPreview.ShowDialog(
            this, survivor, donors, selection, _showPasswords, RegisterPasswordBox);
        if (choice == SuggestPreviewChoice.Accept)
        {
            await CommitMergeAsync(survivorId, donorIds, selection);
            return;
        }

        if (choice != SuggestPreviewChoice.Edit) return;
        await EditSuggestedMergeAsync(survivorId, donorIds, selection);
    }

    private async Task AcceptSuggestedMergeAsync(
        Guid survivorId,
        IReadOnlyList<Guid> donorIds,
        MergeFieldSelection selection)
    {
        if (_closing) return;
        await CommitMergeAsync(survivorId, donorIds, selection);
    }

    private async Task EditSuggestedMergeAsync(
        Guid survivorId,
        IReadOnlyList<Guid> donorIds,
        MergeFieldSelection selection)
    {
        if (_closing) return;
        var survivor = _items.FirstOrDefault(i => i.Id == survivorId);
        var donors = donorIds.Select(id => _items.FirstOrDefault(i => i.Id == id)).Where(i => i is not null).Cast<VaultItem>().ToList();
        if (survivor is null || donors.Count == 0) return;

        var picker = new ConsolidateFieldWindow(survivor, donors, selection)
        {
            Owner = this,
            Title = "Edit suggested merge"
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
        if (!TryResolveMergeLinkedChoice(out var updateLinked))
            return;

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
            SetBusy(false);
            ShowMergeStatusLog(result, updateLinked);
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

    /// <summary>
    /// One confirm max (Update all / Vault only + Don't ask again). Skipped when preference set.
    /// </summary>
    private bool TryResolveMergeLinkedChoice(out bool updateLinked)
    {
        var prefs = _uiPrefs.Load();
        if (prefs.ConsolidateSkipMergeConfirm)
        {
            updateLinked = prefs.ConsolidateMergeUpdateLinked;
            return true;
        }

        var remember = false;
        var choice = PromptMergeConfirm(ref remember);
        if (choice == AppDialogChoice.Cancel)
        {
            updateLinked = false;
            return false;
        }

        updateLinked = choice == AppDialogChoice.Primary;
        if (remember)
        {
            prefs.ConsolidateSkipMergeConfirm = true;
            prefs.ConsolidateMergeUpdateLinked = updateLinked;
            _uiPrefs.Save(prefs);
        }

        return true;
    }

    private AppDialogChoice PromptMergeConfirm(ref bool remember)
    {
        var choice = AppDialogChoice.Cancel;
        var win = new Window
        {
            Title = "Merge into vault",
            Owner = this,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
            Background = (Brush)FindResource("PageBackgroundBrush"),
            Foreground = (Brush)FindResource("PrimaryTextBrush")
        };
        SyncfusionBootstrap.ApplyTo(win);

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(new TextBlock
        {
            Text = "Apply merge so vaults match?\n\nUpdate all: push survivor fields/folder to linked providers, delete same-provider remote duplicates, create missing provider entries.\n\nVault only: Shared merge only (remote duplicates remain; dropped origins are suppressed from Sync).",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });
        var dontAsk = new CheckBox
        {
            Content = "Don't ask again",
            Margin = new Thickness(0, 0, 0, 14),
            ToolTip = "Remember Update all vs Vault only for future Accept/merge in Consolidate"
        };
        root.Children.Add(dontAsk);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancelBtn = new Button
        {
            Content = "Cancel",
            Style = (Style)FindResource("SecondaryButton"),
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true,
            Padding = new Thickness(12, 4, 12, 4)
        };
        var vaultBtn = new Button
        {
            Content = "Vault only",
            Style = (Style)FindResource("SecondaryButton"),
            Margin = new Thickness(0, 0, 8, 0),
            Padding = new Thickness(12, 4, 12, 4)
        };
        var updateBtn = new Button
        {
            Content = "Update all",
            Style = (Style)FindResource("PrimaryButton"),
            IsDefault = true,
            Padding = new Thickness(12, 4, 12, 4)
        };
        cancelBtn.Click += (_, _) => { choice = AppDialogChoice.Cancel; win.Close(); };
        vaultBtn.Click += (_, _) => { choice = AppDialogChoice.Secondary; win.Close(); };
        updateBtn.Click += (_, _) => { choice = AppDialogChoice.Primary; win.Close(); };
        buttons.Children.Add(cancelBtn);
        buttons.Children.Add(vaultBtn);
        buttons.Children.Add(updateBtn);
        root.Children.Add(buttons);
        win.Content = root;
        win.ShowDialog();
        remember = dontAsk.IsChecked == true && choice != AppDialogChoice.Cancel;
        return choice;
    }

    private void ShowMergeStatusLog(VaultMergeResult result, bool updateLinked)
    {
        if (_closing || !IsLoaded) return;

        var lines = new List<string>
        {
            updateLinked
                ? $"Merged · Update all · links+{result.LinksTransferred} drop{result.LinksDroppedSameProvider}"
                : $"Merged · Vault only · links+{result.LinksTransferred} drop{result.LinksDroppedSameProvider}",
            $"Remote deleted {result.OriginsDeleted} · created {result.OriginsCreated}"
        };
        if (!string.IsNullOrEmpty(result.CanonicalPath))
            lines.Add($"Folder: {result.CanonicalPath}");
        if (result.Push is { } push)
            lines.Add($"Providers: {push.Updated} updated, {push.Skipped} skipped, {push.Failed} failed");
        foreach (var m in result.Messages.Take(2))
            lines.Add(m);

        StatusText.Text = string.Join("\n", lines.Take(5));
        StatusText.ToolTip = string.Join("\n", lines);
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
