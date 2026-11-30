using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Authenticator.Data.Models;
using Authenticator.Logging;
using Authenticator.Services;
using Authenticator.Services.Providers;

namespace Authenticator;

public partial class DiffMatchWindow
{
    private static string? GetRaw(string field, DiffSource source) => field switch
    {
        "Title" => source.Title,
        "Created" => FormatTimestamp(source.CreatedAt),
        "Updated" => FormatTimestamp(source.ModifiedAt),
        "Username" => source.Username,
        "Password" => source.Password,
        "URL" => source.Url,
        "Host" => VaultImportService.NormalizeDomain(source.Url),
        "Notes" => source.Notes,
        "Favorite" => source.IsFavorite.ToString(),
        "TOTP" => source.Totp,
        _ => null
    };

    private static string? FormatTimestamp(DateTime? utc)
    {
        if (utc is null || utc == default)
            return null;
        var local = utc.Value.Kind == DateTimeKind.Local
            ? utc.Value
            : DateTime.SpecifyKind(utc.Value, DateTimeKind.Utc).ToLocalTime();
        return local.ToString("yyyy-MM-dd HH:mm");
    }

    private static string FormatField(string field, DiffSource source, bool maskPassword)
    {
        if (source.Unavailable && field != "Title")
            return "—";
        var raw = GetRaw(field, source);
        if (field == "Password")
        {
            if (string.IsNullOrEmpty(raw))
                return "";
            return maskPassword ? new string('•', Math.Min(12, raw.Length)) : raw;
        }

        if (field == "TOTP")
            return string.IsNullOrEmpty(raw) ? "" : (maskPassword ? "••••" : raw);

        if (field is "Created" or "Updated")
            return string.IsNullOrEmpty(raw) ? "—" : raw;

        return raw ?? "";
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

    private void LaunchUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !LooksLikeUrl(url))
            return;
        try
        {
            var launch = url.Contains("://", StringComparison.Ordinal) ? url.Trim() : "https://" + url.Trim();
            Process.Start(new ProcessStartInfo { FileName = launch, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppDialog.Alert(this, ex.Message, "Open site", AppDialogKind.Warning);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private enum SourceMatchState
    {
        Vault,
        MatchesVault,
        Differs,
        Unavailable
    }

    private sealed class DiffSource
    {
        public string Id { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public bool IsVault { get; init; }
        public bool IsMismatch { get; init; }
        public bool Unavailable { get; init; }
        public string? Title { get; set; }
        public string? Username { get; set; }
        public string? Password { get; set; }
        public string? Url { get; set; }
        public string? Notes { get; set; }
        public bool IsFavorite { get; set; }
        public string? Totp { get; set; }
        public DateTime? CreatedAt { get; init; }
        public DateTime? ModifiedAt { get; init; }
    }
}
