namespace Authenticator;

/// <summary>Where a vault delete should land: Shared row and/or selected provider origins.</summary>
public sealed class VaultDeleteChoice
{
    public bool DeleteVault { get; init; }
    public IReadOnlyList<string> ProviderIds { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Confirm delete of a vault entry: everywhere, or pick Shared + individual providers.
/// </summary>
public static class VaultDeletePrompt
{
    public static VaultDeleteChoice? Show(
        Window? owner,
        string title,
        IReadOnlyList<(string Id, string DisplayName)> providers)
    {
        VaultDeleteChoice? result = null;
        var win = new Window
        {
            Title = "Delete",
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = owner is null
                ? WindowStartupLocation.CenterScreen
                : WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
            Background = (Brush)Application.Current.FindResource("PageBackgroundBrush"),
            Foreground = (Brush)Application.Current.FindResource("PrimaryTextBrush")
        };
        if (owner is { IsLoaded: true })
            win.Owner = owner;
        SyncfusionBootstrap.ApplyTo(win);

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(new TextBlock
        {
            Text = $"Delete “{title}”?",
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        });
        root.Children.Add(new TextBlock
        {
            Text = providers.Count == 0
                ? "This entry is only in the Shared vault. It will be soft-deleted."
                : "Delete the Shared vault entry and every linked provider, or pick which copies to remove. Remote delete runs when the provider supports it; otherwise that origin is suppressed from Sync.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.FindResource("SecondaryTextBrush"),
            Margin = new Thickness(0, 0, 0, 12)
        });

        var vaultBox = new CheckBox
        {
            Content = "Shared vault entry",
            IsChecked = true,
            Margin = new Thickness(0, 0, 0, 6),
            FontWeight = FontWeights.SemiBold
        };
        var providerBoxes = new List<(string Id, CheckBox Box)>();
        foreach (var provider in providers)
        {
            providerBoxes.Add((provider.Id, new CheckBox
            {
                Content = provider.DisplayName,
                IsChecked = true,
                Margin = new Thickness(0, 2, 0, 2),
                Tag = provider.Id
            }));
        }

        var pickHost = new StackPanel { Margin = new Thickness(0, 0, 0, 12), Visibility = Visibility.Collapsed };
        pickHost.Children.Add(vaultBox);
        foreach (var (_, box) in providerBoxes)
            pickHost.Children.Add(box);

        var everywhere = new RadioButton
        {
            Content = providers.Count == 0 ? "Delete vault entry" : "Delete everywhere",
            IsChecked = true,
            Margin = new Thickness(0, 0, 0, 6),
            GroupName = "VaultDeleteScope"
        };
        var pick = new RadioButton
        {
            Content = "Choose copies…",
            GroupName = "VaultDeleteScope",
            Margin = new Thickness(0, 0, 0, 8),
            Visibility = providers.Count == 0 ? Visibility.Collapsed : Visibility.Visible
        };
        everywhere.Checked += (_, _) => pickHost.Visibility = Visibility.Collapsed;
        pick.Checked += (_, _) => pickHost.Visibility = Visibility.Visible;

        root.Children.Add(everywhere);
        root.Children.Add(pick);
        root.Children.Add(pickHost);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var cancel = new Button
        {
            Content = "Cancel",
            Style = (Style)Application.Current.FindResource("SecondaryButton"),
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true,
            Padding = new Thickness(12, 4, 12, 4)
        };
        var ok = new Button
        {
            Content = "Delete",
            Style = (Style)Application.Current.FindResource("PrimaryButton"),
            IsDefault = true,
            Padding = new Thickness(12, 4, 12, 4),
            Background = (Brush)Application.Current.FindResource("DangerBrush")
        };
        cancel.Click += (_, _) => win.Close();
        ok.Click += (_, _) =>
        {
            if (everywhere.IsChecked == true)
            {
                result = new VaultDeleteChoice
                {
                    DeleteVault = true,
                    ProviderIds = providers.Select(p => p.Id).ToList()
                };
                win.Close();
                return;
            }

            var selected = providerBoxes
                .Where(p => p.Box.IsChecked == true)
                .Select(p => p.Id)
                .ToList();
            var deleteVault = vaultBox.IsChecked == true;
            if (!deleteVault && selected.Count == 0)
            {
                AppDialog.Alert(win, "Select the vault entry and/or at least one provider.", "Delete", AppDialogKind.Warning);
                return;
            }

            result = new VaultDeleteChoice
            {
                DeleteVault = deleteVault,
                ProviderIds = selected
            };
            win.Close();
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        root.Children.Add(buttons);
        win.Content = root;
        win.ShowDialog();
        return result;
    }

    public static IReadOnlyList<(string Id, string DisplayName)> ProvidersFrom(VaultItem? item)
    {
        if (item is null)
            return Array.Empty<(string, string)>();

        return (item.ExternalLinks ?? Array.Empty<ExternalLink>())
            .Where(l => !string.IsNullOrWhiteSpace(l.Provider) &&
                        !string.Equals(l.Provider, "Shared", StringComparison.OrdinalIgnoreCase))
            .Select(l => l.Provider.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .Select(id => (id, DisplayName(id)))
            .ToList();
    }

    public static string DisplayName(string providerId) =>
        VaultProviderCatalog.CreateAll()
            .FirstOrDefault(p => string.Equals(p.ProviderId, providerId, StringComparison.OrdinalIgnoreCase))
            ?.DisplayName ?? providerId;
}
