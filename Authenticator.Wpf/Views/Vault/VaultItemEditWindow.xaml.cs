using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Authenticator.Data.Models;
using Authenticator.Services;
using Authenticator.Services.Providers;

namespace Authenticator;

public partial class VaultItemEditWindow : Window
{
    private readonly VaultItem _item;
    private readonly VaultItemService _vault = new();
    private readonly bool _isNew;
    private readonly Dictionary<string, TextBox> _typedFieldBoxes = new(StringComparer.OrdinalIgnoreCase);
    private bool _passwordRevealed;
    private bool _passwordLoaded;
    private bool _passwordTouched;
    private bool _hasStoredPassword;
    private string? _sealedPassword;
    private bool _suppressTypeChange;

    public VaultItemEditWindow(VaultItem item, bool isNew = false)
    {
        InitializeComponent();
        _item = item;
        _isNew = isNew;

        // Existing items: keep ciphertext off the UI until Reveal; preserve on save if untouched.
        if (!_isNew && !string.IsNullOrEmpty(item.Password))
        {
            _sealedPassword = item.Password;
            _item.Password = null;
            _hasStoredPassword = true;
        }

        // Display-only repair for older LastPass imports (typed fields collapsed into Notes + http://sn).
        // Persists on Save; Cancel leaves the stored row unchanged.
        var display = new VaultItem
        {
            ItemType = item.ItemType,
            Username = item.Username,
            Password = item.Password,
            Url = item.Url,
            Notes = item.Notes,
            PayloadJson = item.PayloadJson
        };
        VaultSecureNotePayload.NormalizeVaultItem(display);

        _suppressTypeChange = true;
        foreach (VaultItemType t in Enum.GetValues(typeof(VaultItemType)))
            TypeBox.Items.Add(t);
        TypeBox.SelectedItem = display.ItemType != VaultItemType.Login ? display.ItemType : item.ItemType;
        _suppressTypeChange = false;

        TitleBox.Text = item.Title;
        UserBox.Text = display.Username ?? item.Username ?? "";
        var url = display.Url ?? item.Url ?? "";
        UrlBox.Text = VaultSecureNotePayload.IsSentinelUrl(url) ? "" : url;
        EquivalentDomainsBox.Text = VaultDomain.FormatDomainList(VaultDomain.ParseDomainList(item.EquivalentDomains));
        NotesBox.Text = display.Notes ?? "";
        TotpBox.Text = item.TotpSecret ?? "";
        LinkedBox.Text = item.LinkedAccountId?.ToString() ?? "";
        FavoriteCheck.IsChecked = item.IsFavorite;
        AutoFillCheck.IsChecked = item.AllowAutoFill;
        AutoLoginCheck.IsChecked = item.AllowAutoLogin;
        SyncAutoLoginEnabled();
        UpdateLinkedSourcesSummary(item);
        var type = TypeBox.SelectedItem is VaultItemType selected ? selected : item.ItemType;
        var payloadFields = VaultSecureNotePayload.DeserializeFields(display.PayloadJson);
        if (type == VaultItemType.CreditCard)
            payloadFields = VaultSecureNotePayload.ExpandCreditCardDates(payloadFields);
        RebuildTypedFields(type, payloadFields);
        ApplyTypeLayout(type);

        PassMasked.PasswordChanged += (_, _) =>
        {
            _passwordTouched = true;
            UpdatePasswordPlaceholder();
        };
        PassPlain.TextChanged += (_, _) => _passwordTouched = true;

        if (_isNew)
        {
            // New entries: show plaintext so the user can type immediately.
            RevealPassButton.Content = "Hide";
            SetPasswordRevealed(true);
        }
        else
        {
            UpdatePasswordPlaceholder();
        }
    }

    private void TypeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressTypeChange || TypeBox.SelectedItem is not VaultItemType type)
            return;

        var current = CollectTypedFieldsFromUi();
        if (type == VaultItemType.CreditCard)
            current = VaultSecureNotePayload.ExpandCreditCardDates(current);
        RebuildTypedFields(type, current);
        ApplyTypeLayout(type);
    }

    private void ApplyTypeLayout(VaultItemType type)
    {
        var loginish = VaultSecureNotePayload.UsesLoginCredentialPanel(type);
        var isLogin = type == VaultItemType.Login;
        var showTyped = type != VaultItemType.Login && type != VaultItemType.SecureNote
                        || TypedFieldsHost.Children.Count > 0;

        LoginFieldsPanel.Visibility = loginish || isLogin ? Visibility.Visible : Visibility.Collapsed;
        UrlFieldsPanel.Visibility = isLogin ? Visibility.Visible : Visibility.Collapsed;
        LoginExtrasPanel.Visibility = isLogin ? Visibility.Visible : Visibility.Collapsed;
        AutoFillPanel.Visibility = isLogin ? Visibility.Visible : Visibility.Collapsed;
        TypedFieldsPanel.Visibility = showTyped && type != VaultItemType.Login
            ? Visibility.Visible
            : Visibility.Collapsed;

        UserLabel.Text = type == VaultItemType.Wifi ? "SSID / Username" : "Username";
        TypedFieldsLabel.Text = type switch
        {
            VaultItemType.Address => "Address",
            VaultItemType.Wifi => "Wi-Fi",
            VaultItemType.CreditCard => "Card",
            VaultItemType.BankAccount => "Bank",
            _ => "Fields"
        };

        if (!isLogin)
        {
            AutoFillCheck.IsChecked = false;
            AutoLoginCheck.IsChecked = false;
        }
    }

    private void RebuildTypedFields(VaultItemType type, Dictionary<string, string> values)
    {
        TypedFieldsHost.Children.Clear();
        _typedFieldBoxes.Clear();

        if (type == VaultItemType.Login)
            return;

        var names = new List<string>();
        foreach (var name in VaultSecureNotePayload.TemplateFieldsFor(type))
        {
            if (!names.Contains(name, StringComparer.OrdinalIgnoreCase))
                names.Add(name);
        }

        foreach (var key in values.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            if (!names.Contains(key, StringComparer.OrdinalIgnoreCase))
                names.Add(key);
        }

        // Wifi / credential types already expose Password in the login panel — skip duplicate.
        if (VaultSecureNotePayload.UsesLoginCredentialPanel(type))
        {
            names.RemoveAll(n =>
                n.Equals("Password", StringComparison.OrdinalIgnoreCase) ||
                n.Equals("Passphrase", StringComparison.OrdinalIgnoreCase) ||
                n.Equals("Username", StringComparison.OrdinalIgnoreCase) ||
                (type == VaultItemType.Wifi && n.Equals("SSID", StringComparison.OrdinalIgnoreCase)) ||
                (type is VaultItemType.Server or VaultItemType.Database &&
                 n.Equals("Hostname", StringComparison.OrdinalIgnoreCase)));
        }

        foreach (var name in names)
        {
            values.TryGetValue(name, out var value);
            // Show human phone numbers in the editor; raw LastPass JSON is still what we persist
            // until the user edits the field.
            var displayValue = string.IsNullOrWhiteSpace(value)
                ? ""
                : VaultItemDisplay.FormatFieldValue(name, value);
            var label = new TextBlock
            {
                Text = name,
                Style = (Style)FindResource("DialogLabel")
            };
            var box = new TextBox
            {
                Text = displayValue,
                Style = (Style)FindResource("DialogInput"),
                Margin = new Thickness(0, 0, 0, 12),
                AcceptsReturn = name.Equals("Private Key", StringComparison.OrdinalIgnoreCase) ||
                                name.Equals("Public Key", StringComparison.OrdinalIgnoreCase),
                TextWrapping = name.Equals("Private Key", StringComparison.OrdinalIgnoreCase)
                    ? TextWrapping.Wrap
                    : TextWrapping.NoWrap,
                MinHeight = name.Equals("Private Key", StringComparison.OrdinalIgnoreCase) ? 72 : 0,
                VerticalContentAlignment = name.Equals("Private Key", StringComparison.OrdinalIgnoreCase)
                    ? VerticalAlignment.Top
                    : VerticalAlignment.Center,
                ToolTip = VaultSecureNotePayload.IsSecretField(name) ? "Sensitive field" : null
            };
            AutomationProperties.SetName(box, name);
            TypedFieldsHost.Children.Add(label);
            TypedFieldsHost.Children.Add(box);
            _typedFieldBoxes[name] = box;
        }
    }

    private Dictionary<string, string> CollectTypedFieldsFromUi()
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in _typedFieldBoxes)
        {
            var text = kv.Value.Text ?? "";
            if (string.IsNullOrWhiteSpace(text))
                continue;
            fields[kv.Key] = text;
        }

        return fields;
    }

    private void AutoFillCheck_Changed(object sender, RoutedEventArgs e) => SyncAutoLoginEnabled();

    private void SyncAutoLoginEnabled()
    {
        var fillOn = AutoFillCheck.IsChecked == true;
        AutoLoginCheck.IsEnabled = fillOn;
        if (!fillOn)
            AutoLoginCheck.IsChecked = false;
    }

    private void UpdateLinkedSourcesSummary(VaultItem item)
    {
        if (LinkedSourcesText is null)
            return;

        var links = item.ExternalLinks?
            .Where(l => !string.IsNullOrWhiteSpace(l.Provider))
            .OrderBy(l => l.Provider, StringComparer.OrdinalIgnoreCase)
            .ToList() ?? [];

        if (links.Count == 0)
        {
            LinkedSourcesText.Text = "None — saves to Shared only until imported/synced from a provider.";
            return;
        }

        LinkedSourcesText.Text = string.Join(
            Environment.NewLine,
            links.Select(l =>
                $"{l.Provider}: {l.ExternalId}" + (l.IsMismatch ? " (conflict)" : "")));
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private async void RevealPass_Click(object sender, RoutedEventArgs e)
    {
        if (_passwordRevealed)
        {
            PassMasked.Password = PassPlain.Text;
            SetPasswordRevealed(false);
            RevealPassButton.Content = "Reveal";
            UpdatePasswordPlaceholder();
            return;
        }

        if (!_passwordLoaded && !_isNew)
        {
            RevealPassButton.IsEnabled = false;
            try
            {
                var password = await _vault.GetPasswordAsync(_item.Id);
                _item.Password = password;
                _sealedPassword = null;
                _hasStoredPassword = !string.IsNullOrEmpty(password);
                _passwordLoaded = true;
                // Don't mark touched — loading existing value is not an edit.
                var priorTouched = _passwordTouched;
                PassPlain.Text = password ?? "";
                _passwordTouched = priorTouched;
            }
            finally
            {
                RevealPassButton.IsEnabled = true;
            }
        }
        else if (string.IsNullOrEmpty(PassPlain.Text) && PassMasked.SecurePassword.Length > 0)
        {
            PassPlain.Text = PassMasked.Password;
        }

        SetPasswordRevealed(true);
        RevealPassButton.Content = "Hide";
        UpdatePasswordPlaceholder();
    }

    private void Generate_Click(object sender, RoutedEventArgs e)
    {
        var gen = new PasswordGeneratorWindow { Owner = this };
        if (gen.ShowDialog() != true)
            return;

        _passwordTouched = true;
        _passwordLoaded = true;
        _hasStoredPassword = true;
        if (_passwordRevealed)
            PassPlain.Text = gen.GeneratedPassword;
        else
            PassMasked.Password = gen.GeneratedPassword;
        UpdatePasswordPlaceholder();
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        _item.ItemType = TypeBox.SelectedItem is VaultItemType t ? t : VaultItemType.Login;
        _item.Title = TitleBox.Text.Trim();
        _item.Username = UserBox.Text.Trim();
        var urlText = UrlBox.Text.Trim();
        _item.Url = VaultSecureNotePayload.IsSentinelUrl(urlText) || string.IsNullOrWhiteSpace(urlText)
            ? null
            : urlText;
        var alts = VaultDomain.ParseDomainList(EquivalentDomainsBox.Text);
        _item.EquivalentDomains = alts.Count == 0 ? null : VaultDomain.FormatDomainList(alts);
        _item.Notes = NotesBox.Text;
        _item.TotpSecret = string.IsNullOrWhiteSpace(TotpBox.Text) ? null : TotpBox.Text.Trim();
        _item.IsFavorite = FavoriteCheck.IsChecked == true;
        _item.AllowAutoFill = _item.ItemType == VaultItemType.Login && AutoFillCheck.IsChecked == true;
        _item.AllowAutoLogin = _item.AllowAutoFill && AutoLoginCheck.IsChecked == true;
        if (int.TryParse(LinkedBox.Text.Trim(), out var linked))
            _item.LinkedAccountId = linked;
        else
            _item.LinkedAccountId = null;

        if (_isNew || _passwordTouched || _passwordLoaded)
            _item.Password = _passwordRevealed ? PassPlain.Text : PassMasked.Password;
        else
            _item.Password = _sealedPassword;

        if (_item.ItemType == VaultItemType.Login)
            _item.PayloadJson = null;
        else
            VaultSecureNotePayload.ApplyFieldsToItem(_item, CollectTypedFieldsFromUi());

        if (string.IsNullOrWhiteSpace(_item.Title))
        {
            AppDialog.Alert(this, "Title is required.", "Vault", AppDialogKind.Warning);
            return;
        }

        await _vault.SaveAsync(_item);

        // Push Shared edits to every linked origin store (ExternalLink.ExternalId).
        // Re-load with full secret reveal so write-back never sends sealed ciphertext.
        if (!_isNew)
        {
            var forPush = await _vault.GetByIdAsync(_item.Id) ?? _item;
            var push = await new VaultImportService().PushToLinkedProvidersAsync(forPush);
            if (push.Attempted)
            {
                var detail = push.Messages.Count > 0
                    ? "\n\n" + string.Join("\n", push.Messages.Take(6))
                    : "";
                if (push.Failed > 0 || push.Skipped > 0 || push.Updated == 0)
                {
                AppDialog.Alert(
                    this,
                    $"Saved to Shared. Updated {push.Updated} connected source(s); " +
                    $"{push.Skipped} skipped, {push.Failed} failed.{detail}",
                    "Vault",
                    push.Failed > 0 ? AppDialogKind.Warning : AppDialogKind.Info);
                }
            }
        }

        DialogResult = true;
        Close();
    }

    private void SetPasswordRevealed(bool revealed)
    {
        _passwordRevealed = revealed;
        PassMasked.Visibility = revealed ? Visibility.Collapsed : Visibility.Visible;
        PassPlain.Visibility = revealed ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdatePasswordPlaceholder()
    {
        if (PassPlaceholder is null)
            return;

        // Bullets only when a stored password exists and the masked box is still untouched/empty.
        var show = !_passwordRevealed
                   && !_passwordTouched
                   && !_passwordLoaded
                   && _hasStoredPassword
                   && PassMasked.SecurePassword.Length == 0;
        PassPlaceholder.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }
}
