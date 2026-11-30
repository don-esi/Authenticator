using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Authenticator.Data.Models;
using Authenticator.Services;

namespace Authenticator;

public sealed class VaultRow : INotifyPropertyChanged
{
    private bool _isFavorite;
    private VaultItemType _itemType;
    private string _subtitle = "";
    private string _identity = "";
    private string _typeLabel = "Login";
    private string _username = "";
    private string _sortTitle = "";
    private string _host = "";
    private string? _url;
    private string _initial = "?";
    private Brush _iconBrush = Brushes.Gray;
    private bool _hasMismatch;
    private string _badgeGlyph = "\uE77B";
    private Brush _badgeBrush = AccountEdits.BrushFromHex("#1A73E8");

    public Guid Id { get; set; }
    public VaultItemType ItemType
    {
        get => _itemType;
        set
        {
            if (_itemType == value)
                return;
            _itemType = value;
            Notify(nameof(ItemType));
            Notify(nameof(CopyPasswordVisible));
        }
    }
    public string Subtitle
    {
        get => _subtitle;
        set { if (_subtitle == value) return; _subtitle = value; Notify(nameof(Subtitle)); }
    }
    public string Identity
    {
        get => _identity;
        set { if (_identity == value) return; _identity = value; Notify(nameof(Identity)); }
    }
    public string TypeLabel
    {
        get => _typeLabel;
        set { if (_typeLabel == value) return; _typeLabel = value; Notify(nameof(TypeLabel)); }
    }
    /// <summary>Copy-password shortcut on the row — logins / wifi / credential-ish types.</summary>
    public Visibility CopyPasswordVisible =>
        ItemType is VaultItemType.Login or VaultItemType.Wifi or VaultItemType.Server
            or VaultItemType.EmailAccount or VaultItemType.Database or VaultItemType.InstantMessenger
            or VaultItemType.SshKey or VaultItemType.Membership
            ? Visibility.Visible
            : Visibility.Collapsed;
    public string Username
    {
        get => _username;
        set { if (_username == value) return; _username = value; Notify(nameof(Username)); }
    }
    public string SortTitle
    {
        get => _sortTitle;
        set { if (_sortTitle == value) return; _sortTitle = value; Notify(nameof(SortTitle)); }
    }
    public string Host
    {
        get => _host;
        set { if (_host == value) return; _host = value; Notify(nameof(Host)); }
    }
    public string? Url
    {
        get => _url;
        set { if (_url == value) return; _url = value; Notify(nameof(Url)); }
    }
    public string? EquivalentDomains { get; set; }
    public string GroupKey { get; set; } = "";
    /// <summary>Lowercased title/username/host/url blob for partial relevance matching.</summary>
    public string MatchBlob { get; set; } = "";
    public string[] MatchTokens { get; set; } = Array.Empty<string>();
    /// <summary>Provider ids with <c>ExternalLink.IsMismatch</c> for this row.</summary>
    public string[] MismatchProviders { get; set; } = Array.Empty<string>();
    public bool AllowAutoFill { get; set; }
    public bool AllowAutoLogin { get; set; }
    /// <summary>Transient domain match score for Relevant filter (0–100).</summary>
    public int DomainScore { get; set; }
    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite == value)
                return;
            _isFavorite = value;
            Notify(nameof(IsFavorite));
            Notify(nameof(Star));
            Notify(nameof(StarBrush));
        }
    }

    public bool HasMismatchFor(string providerId) =>
        MismatchProviders.Any(p => string.Equals(p, providerId, StringComparison.OrdinalIgnoreCase));
    public string Initial
    {
        get => _initial;
        set { if (_initial == value) return; _initial = value; Notify(nameof(Initial)); }
    }
    public Brush IconBrush
    {
        get => _iconBrush;
        set { if (ReferenceEquals(_iconBrush, value)) return; _iconBrush = value; Notify(nameof(IconBrush)); }
    }
    public bool HasMismatch
    {
        get => _hasMismatch;
        set
        {
            if (_hasMismatch == value)
                return;
            _hasMismatch = value;
            Notify(nameof(HasMismatch));
            Notify(nameof(BadgeCursor));
            Notify(nameof(BadgeToolTip));
        }
    }
    public string BadgeGlyph
    {
        get => _badgeGlyph;
        set { if (_badgeGlyph == value) return; _badgeGlyph = value; Notify(nameof(BadgeGlyph)); }
    }
    public Brush BadgeBrush
    {
        get => _badgeBrush;
        set { if (ReferenceEquals(_badgeBrush, value)) return; _badgeBrush = value; Notify(nameof(BadgeBrush)); }
    }
    public Cursor BadgeCursor => HasMismatch ? Cursors.Hand : Cursors.Arrow;
    public string? BadgeToolTip => HasMismatch ? "Conflict — open Diff/match" : null;
    public string Star => IsFavorite ? "★" : "☆";
    public Brush StarBrush => IsFavorite
        ? AccountEdits.BrushFromHex("#F5B301")
        : AccountEdits.BrushFromHex("#9CA3AF");

    public event PropertyChangedEventHandler? PropertyChanged;

    public void ApplyFrom(VaultRow other)
    {
        Id = other.Id;
        ItemType = other.ItemType;
        Subtitle = other.Subtitle;
        Identity = other.Identity;
        TypeLabel = other.TypeLabel;
        Username = other.Username;
        SortTitle = other.SortTitle;
        Host = other.Host;
        Url = other.Url;
        EquivalentDomains = other.EquivalentDomains;
        GroupKey = other.GroupKey;
        MatchBlob = other.MatchBlob;
        MatchTokens = other.MatchTokens;
        MismatchProviders = other.MismatchProviders;
        AllowAutoFill = other.AllowAutoFill;
        AllowAutoLogin = other.AllowAutoLogin;
        DomainScore = other.DomainScore;
        IsFavorite = other.IsFavorite;
        Initial = other.Initial;
        IconBrush = other.IconBrush;
        HasMismatch = other.HasMismatch;
        BadgeGlyph = other.BadgeGlyph;
        BadgeBrush = other.BadgeBrush;
        Notify(nameof(CopyPasswordVisible));
    }

    private void Notify(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public static VaultRow From(VaultItem item)
    {
        var host = VaultDomain.NormalizeDomain(item.Url) ?? "";
        var alts = VaultDomain.ParseDomainList(item.EquivalentDomains);
        var username = item.Username?.Trim() ?? "";
        var subtitle = !string.IsNullOrWhiteSpace(host) ? host : item.Title;
        // Skip type chip on Login rows (majority) — still show for Address / Wi‑Fi / etc.
        var typeLabel = item.ItemType == VaultItemType.Login
            ? ""
            : VaultItemDisplay.FormatEntryType(item.ItemType);
        // Type-aware abbreviated secondary line (list path has no PayloadJson).
        var identity = VaultItemDisplay.AbbreviatedDetail(item.ItemType, username, host, item.Url);
        if (!string.IsNullOrEmpty(typeLabel) &&
            string.Equals(identity, typeLabel, StringComparison.OrdinalIgnoreCase))
            identity = ""; // avoid "Address · Address"
        var seed = string.IsNullOrWhiteSpace(item.Title) ? identity : item.Title;
        var blob = string.Join(' ',
            item.Title,
            item.Username,
            item.Url,
            host,
            string.Join(' ', alts),
            host.Contains('.') ? host.Split('.')[0] : "").ToLowerInvariant();
        var tokens = ForegroundWindowMonitor.StrongMatchTerms(
            new[] { item.Title, item.Username ?? "", item.Url ?? "", host }.Concat(alts));
        var mismatchProviders = item.ExternalLinks?
            .Where(l => l.IsMismatch && !string.IsNullOrWhiteSpace(l.Provider))
            .Select(l => l.Provider)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray() ?? Array.Empty<string>();
        var hasMismatch = item.HasMismatch || mismatchProviders.Length > 0;
        return new VaultRow
        {
            Id = item.Id,
            ItemType = item.ItemType,
            Subtitle = subtitle,
            Identity = identity,
            TypeLabel = typeLabel,
            Username = username,
            SortTitle = item.Title,
            Host = host,
            Url = item.Url,
            EquivalentDomains = item.EquivalentDomains,
            MatchBlob = blob,
            MatchTokens = tokens.ToArray(),
            MismatchProviders = mismatchProviders,
            IsFavorite = item.IsFavorite,
            AllowAutoFill = item.AllowAutoFill,
            AllowAutoLogin = item.AllowAutoLogin,
            HasMismatch = hasMismatch,
            Initial = string.IsNullOrWhiteSpace(seed) ? "?" : seed.Trim()[..1].ToUpperInvariant(),
            IconBrush = AccountEdits.InitialBrush(seed),
            BadgeGlyph = hasMismatch ? "\uE7BA" : GlyphFor(item.ItemType), // Warning / type
            BadgeBrush = hasMismatch
                ? AccountEdits.BrushFromHex("#B00020")
                : AccountEdits.BrushFromHex("#1A73E8")
        };
    }

    private static string GlyphFor(VaultItemType type) => type switch
    {
        VaultItemType.Login => "\uE77B",             // Contact
        VaultItemType.SecureNote => "\uE70B",        // Page
        VaultItemType.CreditCard => "\uE8C7",        // PaymentCard
        VaultItemType.Address => "\uE707",           // Home
        VaultItemType.BankAccount => "\uE825",       // Bank
        VaultItemType.Server => "\uE968",            // Server
        VaultItemType.EmailAccount => "\uE715",      // Mail
        VaultItemType.Database => "\uE81E",          // ScrollMode / data list
        VaultItemType.InstantMessenger => "\uE8BD",  // Message
        VaultItemType.SshKey => "\uE8D7",            // Permissions (key)
        VaultItemType.Wifi => "\uE701",              // Wifi
        VaultItemType.Membership => "\uE8F2",        // People
        VaultItemType.Passport => "\uE734",          // Globe
        VaultItemType.DriverLicense => "\uE8EC",     // ContactCard
        VaultItemType.Insurance => "\uE72E",         // Admin / shield
        VaultItemType.HealthInsurance => "\uE95E",   // Medical
        _ => "\uE8B7"                                // More
    };
}

public sealed class VaultGroupHeader
{
    public string Title { get; init; } = "";
    public int Count { get; init; }
    public bool IsExpanded { get; init; }
    public string Chevron => IsExpanded ? "\uE70D" : "\uE76C"; // ChevronDown / ChevronRight
    public string CountLabel => $"({Count})";
}

public sealed class VaultListTemplateSelector : DataTemplateSelector
{
    public DataTemplate? ItemTemplate { get; set; }
    public DataTemplate? ConflictItemTemplate { get; set; }
    public DataTemplate? HeaderTemplate { get; set; }
    public bool UseConflictTemplate { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container)
    {
        if (item is VaultGroupHeader)
            return HeaderTemplate;
        if (UseConflictTemplate)
            return ConflictItemTemplate ?? ItemTemplate;
        return ItemTemplate;
    }
}
