using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Authenticator.Data.Models;
using Authenticator.Services;
using Authenticator.Services.Providers;

namespace Authenticator;

/// <summary>
/// Modeless large-card viewer. Layout is type-specific (address block, wifi network, etc.).
/// </summary>
public partial class VaultItemCardWindow : Window
{
    private static readonly Dictionary<Guid, VaultItemCardWindow> OpenCards = new();

    private readonly VaultItemService _vault = new();
    private readonly Action? _onChanged;
    private Guid _itemId;
    private VaultItem? _item;
    private bool _favorite;

    private VaultItemCardWindow(Guid itemId, Action? onChanged)
    {
        InitializeComponent();
        _itemId = itemId;
        _onChanged = onChanged;
    }

    public static async Task ShowForAsync(Guid itemId, Window? owner, Action? onChanged = null)
    {
        if (OpenCards.TryGetValue(itemId, out var existing))
        {
            if (existing.WindowState == WindowState.Minimized)
                existing.WindowState = WindowState.Normal;
            existing.Activate();
            await existing.ReloadAsync();
            return;
        }

        var win = new VaultItemCardWindow(itemId, onChanged);
        if (owner is not null)
            win.Owner = owner;
        OpenCards[itemId] = win;
        win.Show();
        await win.ReloadAsync();
    }

    public static void CloseAll()
    {
        foreach (var win in OpenCards.Values.ToList())
            win.Close();
        OpenCards.Clear();
    }

    private async Task ReloadAsync()
    {
        var item = await _vault.GetByIdAsync(_itemId, revealSecrets: true, revealPassword: true);
        if (item is null || item.IsDeleted)
        {
            Close();
            return;
        }

        _item = item;
        _favorite = item.IsFavorite;
        var model = VaultItemDisplay.BuildCardModel(item);
        ApplyHeader(item, model);
        RebuildBody(model);
        UpdateFavoriteButton();
    }

    private void ApplyHeader(VaultItem item, VaultCardModel model)
    {
        Title = model.Headline;
        TitleText.Text = model.Headline;
        TypeText.Text = model.Subtitle;
        TypeText.Visibility = string.IsNullOrWhiteSpace(model.Subtitle) ||
                              string.Equals(model.Subtitle, model.Headline, StringComparison.OrdinalIgnoreCase)
            ? Visibility.Collapsed
            : Visibility.Visible;

        var seed = string.IsNullOrWhiteSpace(model.Headline) ? item.Title : model.Headline;
        IconInitial.Text = string.IsNullOrWhiteSpace(seed) ? "?" : seed.Trim()[..1].ToUpperInvariant();
        IconChrome.Background = AccountEdits.InitialBrush(seed);
    }

    private void RebuildBody(VaultCardModel model)
    {
        FieldsHost.Children.Clear();
        var any = model.Sections.Any(s => s.Fields.Count > 0);
        EmptyHint.Visibility = any ? Visibility.Collapsed : Visibility.Visible;

        foreach (var section in model.Sections)
        {
            if (section.Fields.Count == 0)
                continue;

            if (!string.IsNullOrWhiteSpace(section.Title))
            {
                FieldsHost.Children.Add(new TextBlock
                {
                    Text = section.Title.ToUpperInvariant(),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = TryFindResource("SecondaryTextBrush") as Brush ?? Brushes.Gray,
                    Margin = new Thickness(0, FieldsHost.Children.Count == 0 ? 0 : 14, 0, 6)
                });
            }
            else if (FieldsHost.Children.Count > 0)
            {
                FieldsHost.Children.Add(new Border { Height = 8 });
            }

            var card = new Border
            {
                Background = TryFindResource("CardBackgroundBrush") as Brush ?? Brushes.White,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 8, 8, 8),
                Margin = new Thickness(0, 0, 0, 2)
            };
            var stack = new StackPanel();
            for (var i = 0; i < section.Fields.Count; i++)
            {
                if (i > 0)
                    stack.Children.Add(new Border
                    {
                        Height = 1,
                        Margin = new Thickness(0, 2, 0, 2),
                        Background = TryFindResource("ChipIdleBrush") as Brush ?? Brushes.LightGray,
                        Opacity = 0.55
                    });
                stack.Children.Add(BuildFieldRow(section.Fields[i], hideLabel: HideFieldLabel(section, section.Fields[i])));
            }

            card.Child = stack;
            FieldsHost.Children.Add(card);
        }
    }

    /// <summary>
    /// Single composed blocks (Address / Notes) omit the redundant inner label.
    /// </summary>
    private static bool HideFieldLabel(VaultCardSection section, VaultCardField field) =>
        section.Fields.Count == 1 &&
        (string.Equals(section.Title, field.Label, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(field.Label, "Notes", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(field.Label, "Address", StringComparison.OrdinalIgnoreCase));

    private UIElement BuildFieldRow(VaultCardField field, bool hideLabel)
    {
        var root = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (!hideLabel)
        {
            textStack.Children.Add(new TextBlock
            {
                Text = field.Label,
                FontSize = 11,
                Foreground = TryFindResource("SecondaryTextBrush") as Brush ?? Brushes.Gray,
                Margin = new Thickness(0, 0, 0, 1)
            });
        }

        var valueText = new TextBlock
        {
            Text = field.IsSecret && field.Revealable ? Mask(field.Value) : field.Value,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = field.IsSecret ? new FontFamily("Consolas") : FontFamily,
            FontSize = field.IsSecret ? 15 : 14,
            LineHeight = field.IsMultiline ? 20 : double.NaN
        };
        textStack.Children.Add(valueText);
        Grid.SetColumn(textStack, 0);
        root.Children.Add(textStack);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = field.IsMultiline ? VerticalAlignment.Top : VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0)
        };

        if (field.Revealable && field.IsSecret)
        {
            var reveal = MakeIconButton("\uE7B3", "Show or hide", (valueText, field, revealed: false));
            reveal.Click += RevealField_Click;
            actions.Children.Add(reveal);
        }

        var copy = MakeIconButton("\uE8C8", $"Copy {field.Label}", field.Value);
        copy.Click += CopyField_Click;
        actions.Children.Add(copy);

        if (IsOpenableUrl(field))
        {
            var open = MakeIconButton("\uE8A7", "Open", field.Value);
            open.Click += OpenUrl_Click;
            actions.Children.Add(open);
        }

        Grid.SetColumn(actions, 1);
        root.Children.Add(actions);
        return root;
    }

    private Button MakeIconButton(string glyph, string tip, object tag)
    {
        var btn = new Button
        {
            Style = (Style)FindResource("IconButton"),
            Tag = tag,
            ToolTip = tip,
            Padding = new Thickness(6, 4, 6, 4),
            MinWidth = 32,
            VerticalAlignment = VerticalAlignment.Center
        };
        btn.Content = new TextBlock
        {
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 14,
            Foreground = TryFindResource("SecondaryTextBrush") as Brush ?? Brushes.Gray,
            Text = glyph,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        return btn;
    }

    private static bool IsOpenableUrl(VaultCardField field)
    {
        if (!(field.Label.Equals("URL", StringComparison.OrdinalIgnoreCase) ||
              field.Label.Equals("Website", StringComparison.OrdinalIgnoreCase)))
            return false;
        return !string.IsNullOrWhiteSpace(field.Value) &&
               !VaultSecureNotePayload.IsSentinelUrl(field.Value);
    }

    private static string Mask(string value) =>
        value.Length == 0 ? "" : new string('•', Math.Min(12, Math.Max(6, value.Length)));

    private void RevealField_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not ValueTuple<TextBlock, VaultCardField, bool> state)
            return;

        var (text, field, revealed) = state;
        if (revealed)
        {
            text.Text = Mask(field.Value);
            btn.Tag = (text, field, false);
            btn.ToolTip = "Show";
            if (btn.Content is TextBlock glyph)
                glyph.Text = "\uE7B3"; // RedEye
        }
        else
        {
            text.Text = field.Value;
            btn.Tag = (text, field, true);
            btn.ToolTip = "Hide";
            if (btn.Content is TextBlock glyph)
                glyph.Text = "\uE7B5"; // Hide
        }
    }

    private void CopyField_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string value })
            return;
        ClipboardHelper.Copy(value);
        _ = _vault.TouchLastUsedAsync(_itemId);
    }

    private void OpenUrl_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string url } || string.IsNullOrWhiteSpace(url))
            return;
        if (VaultSecureNotePayload.IsSentinelUrl(url))
            return;

        try
        {
            var launch = url.Contains("://", StringComparison.Ordinal) ? url.Trim() : "https://" + url.Trim();
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = launch,
                UseShellExecute = true
            });
            _ = _vault.TouchLastUsedAsync(_itemId);
        }
        catch (Exception ex)
        {
            AppDialog.Alert(this, ex.Message, "Open site", AppDialogKind.Warning);
        }
    }

    private async void Favorite_Click(object sender, RoutedEventArgs e)
    {
        var next = !_favorite;
        try
        {
            await _vault.SetFavoriteAsync(_itemId, next);
            _favorite = next;
            if (_item is not null)
                _item.IsFavorite = next;
            UpdateFavoriteButton();
            _onChanged?.Invoke();
        }
        catch (Exception ex)
        {
            AppDialog.Alert(this, ex.Message, "Favorite", AppDialogKind.Error);
        }
    }

    private void UpdateFavoriteButton()
    {
        FavoriteButton.Content = _favorite ? "★" : "☆";
        FavoriteButton.ToolTip = _favorite ? "Remove favorite" : "Favorite";
    }

    private async void Edit_Click(object sender, RoutedEventArgs e)
    {
        var item = await _vault.GetByIdAsync(_itemId, revealSecrets: true, revealPassword: false);
        if (item is null)
        {
            Close();
            return;
        }

        var edit = new VaultItemEditWindow(item) { Owner = this };
        if (edit.ShowDialog() == true)
        {
            await ReloadAsync();
            _onChanged?.Invoke();
        }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        var title = _item?.Title ?? "this item";
        if (!AppDialog.Confirm(
                this,
                $"Delete “{title}”?",
                "Delete",
                confirmText: "Delete",
                kind: AppDialogKind.Warning))
            return;

        try
        {
            await _vault.DeleteAsync(_itemId);
            _onChanged?.Invoke();
            Close();
        }
        catch (Exception ex)
        {
            AppDialog.Alert(this, ex.Message, "Delete", AppDialogKind.Error);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closed(object? sender, EventArgs e) => OpenCards.Remove(_itemId);
}
