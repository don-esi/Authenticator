namespace Authenticator;

public enum SuggestPreviewChoice
{
    Cancel,
    Accept,
    Edit
}

/// <summary>Shared Suggested-merge result card (inline Suggested tab + Board/Select dialog).</summary>
public static class ConsolidateSuggestPreview
{
    public static Border BuildResultCard(
        FrameworkElement resources,
        VaultItem survivor,
        IReadOnlyList<VaultItem> donors,
        MergeFieldSelection selection,
        bool showPasswords,
        Func<Task>? onAccept,
        Func<Task>? onEdit,
        Action<TextBox>? registerPasswordBox = null)
    {
        var hard = VaultConsolidateHints.HasHardMergeConflicts(survivor, donors);
        var hardReason = VaultConsolidateHints.HardMergeConflictReason(survivor, donors);
        var preview = VaultConsolidateHints.ResolveMergePreview(survivor, donors, selection);

        var card = new Border
        {
            Margin = new Thickness(0, 0, 0, 10),
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(8),
            Background = (Brush)resources.FindResource("SecondaryBackgroundBrush"),
            BorderBrush = (Brush)resources.FindResource("BrandBlueBrush"),
            BorderThickness = new Thickness(2),
            MinWidth = 240,
            MaxWidth = 300,
            VerticalAlignment = VerticalAlignment.Top
        };

        var body = new StackPanel { Width = 250 };
        var detailsHost = new StackPanel { Visibility = Visibility.Collapsed };

        body.Children.Add(new TextBlock
        {
            Text = "Suggested merge",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)resources.FindResource("BrandBlueBrush"),
            Margin = new Thickness(0, 0, 0, 2)
        });

        if (hard)
        {
            body.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x30, 0xF5, 0x9E, 0x0B)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x06)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(0, 0, 0, 6),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = new TextBlock
                {
                    Text = "Hard conflict",
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(0xB4, 0x53, 0x09))
                }
            });
        }

        body.Children.Add(new TextBlock
        {
            Text = preview.Caption,
            FontSize = 11,
            Foreground = hard
                ? new SolidColorBrush(Color.FromRgb(0xB4, 0x53, 0x09))
                : (Brush)resources.FindResource("SecondaryTextBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        });

        AddReadOnlyField(body, resources, "Title", preview.Title);
        AddReadOnlyField(body, resources, "Username", preview.Username);
        AddPasswordField(body, resources, preview.Password, showPasswords, registerPasswordBox);
        AddReadOnlyField(body, resources, "URL", preview.Url);

        if (!string.IsNullOrEmpty(preview.ProviderTrail))
        {
            body.Children.Add(new TextBlock
            {
                Text = preview.ProviderTrail,
                Margin = new Thickness(0, 8, 0, 0),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)resources.FindResource("BrandBlueBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.Wrap
            });
        }

        AddReadOnlyField(detailsHost, resources, "Notes",
            string.IsNullOrWhiteSpace(preview.Notes) ? "—" : preview.Notes);
        AddReadOnlyField(detailsHost, resources, "Folder",
            string.IsNullOrWhiteSpace(preview.Folder) ? "—" : preview.Folder);
        AddReadOnlyField(detailsHost, resources, "Favorite", preview.IsFavorite ? "True" : "False");
        AddReadOnlyField(detailsHost, resources, "Created",
            VaultConsolidateHints.FormatTimestampLocal(survivor.CreatedAt));
        AddReadOnlyField(detailsHost, resources, "Updated",
            VaultConsolidateHints.FormatTimestampLocal(survivor.ModifiedAt ?? survivor.CreatedAt));
        body.Children.Add(detailsHost);

        var expandBtn = new Button
        {
            Content = "Expand details",
            Style = (Style)resources.FindResource("TextActionButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(0, 6, 0, 0),
            FontSize = 12,
            ToolTip = "Show notes, folder, favorite, timestamps"
        };
        expandBtn.Click += (_, e) =>
        {
            e.Handled = true;
            var open = detailsHost.Visibility != Visibility.Visible;
            detailsHost.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            expandBtn.Content = open ? "Collapse details" : "Expand details";
        };
        body.Children.Add(expandBtn);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 10, 0, 0)
        };

        var acceptBtn = new Button
        {
            Content = "Accept",
            Style = (Style)resources.FindResource(hard ? "SecondaryButton" : "PrimaryButton"),
            Padding = new Thickness(10, 4, 10, 4),
            FontSize = 12,
            Margin = new Thickness(0, 0, 8, 0),
            IsEnabled = !hard,
            ToolTip = hard
                ? (string.IsNullOrEmpty(hardReason) ? "Review required — fields conflict" : hardReason)
                : "Commit this suggested merge"
        };
        acceptBtn.Click += async (_, e) =>
        {
            e.Handled = true;
            if (!hard && onAccept is not null)
                await onAccept();
        };

        var editBtn = new Button
        {
            Content = "Edit",
            Style = (Style)resources.FindResource(hard ? "PrimaryButton" : "SecondaryButton"),
            Padding = new Thickness(10, 4, 10, 4),
            FontSize = 12,
            ToolTip = "Open field picker with this suggestion pre-applied"
        };
        editBtn.Click += async (_, e) =>
        {
            e.Handled = true;
            if (onEdit is not null)
                await onEdit();
        };

        actions.Children.Add(acceptBtn);
        actions.Children.Add(editBtn);
        body.Children.Add(actions);
        card.Child = body;
        return card;
    }

    public static SuggestPreviewChoice ShowDialog(
        Window owner,
        VaultItem survivor,
        IReadOnlyList<VaultItem> donors,
        MergeFieldSelection selection,
        bool showPasswords,
        Action<TextBox>? registerPasswordBox = null)
    {
        var choice = SuggestPreviewChoice.Cancel;
        var win = new Window
        {
            Title = "Suggested merge",
            Owner = owner,
            Width = 380,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
            Background = (Brush)owner.FindResource("PageBackgroundBrush"),
            Foreground = (Brush)owner.FindResource("PrimaryTextBrush")
        };
        SyncfusionBootstrap.ApplyTo(win);

        var root = new DockPanel { Margin = new Thickness(16) };
        var cancelRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var cancelBtn = new Button
        {
            Content = "Cancel",
            Style = (Style)owner.FindResource("SecondaryButton"),
            IsCancel = true,
            Padding = new Thickness(12, 4, 12, 4)
        };
        cancelBtn.Click += (_, _) => win.Close();
        cancelRow.Children.Add(cancelBtn);
        DockPanel.SetDock(cancelRow, Dock.Bottom);
        root.Children.Add(cancelRow);

        var card = BuildResultCard(
            owner,
            survivor,
            donors,
            selection,
            showPasswords,
            onAccept: () =>
            {
                choice = SuggestPreviewChoice.Accept;
                win.Close();
                return Task.CompletedTask;
            },
            onEdit: () =>
            {
                choice = SuggestPreviewChoice.Edit;
                win.Close();
                return Task.CompletedTask;
            },
            registerPasswordBox);
        card.Margin = new Thickness(0);
        card.MaxWidth = double.PositiveInfinity;
        card.HorizontalAlignment = HorizontalAlignment.Stretch;
        if (card.Child is StackPanel sp)
            sp.Width = double.NaN;
        root.Children.Add(card);

        win.Content = root;
        win.ShowDialog();
        return choice;
    }

    private static void AddPasswordField(
        StackPanel body,
        FrameworkElement resources,
        string password,
        bool showPasswords,
        Action<TextBox>? registerPasswordBox)
    {
        body.Children.Add(new TextBlock
        {
            Text = "Password",
            FontSize = 11,
            Foreground = (Brush)resources.FindResource("SecondaryTextBrush"),
            Margin = new Thickness(0, 6, 0, 2)
        });

        var plain = password ?? "";
        var state = new ConsolidatePasswordFieldState { Plain = plain };
        var box = new TextBox
        {
            Text = plain.Length == 0
                ? ""
                : showPasswords
                    ? plain
                    : new string('•', Math.Min(12, Math.Max(4, plain.Length))),
            Style = (Style)resources.FindResource("DialogInput"),
            Tag = state,
            IsReadOnly = true,
            Padding = new Thickness(6, 4, 6, 4),
            FontFamily = new FontFamily("Consolas"),
            Focusable = false
        };
        body.Children.Add(box);
        registerPasswordBox?.Invoke(box);
    }

    private static void AddReadOnlyField(
        StackPanel body,
        FrameworkElement resources,
        string label,
        string value)
    {
        body.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11,
            Foreground = (Brush)resources.FindResource("SecondaryTextBrush"),
            Margin = new Thickness(0, body.Children.Count == 0 ? 0 : 6, 0, 2)
        });
        body.Children.Add(new TextBlock
        {
            Text = string.IsNullOrEmpty(value) ? "—" : value,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Segoe UI"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
    }
}
