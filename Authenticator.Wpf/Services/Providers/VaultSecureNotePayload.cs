using System.Text;
using System.Text.Json;
using Authenticator.Data.Models;

namespace Authenticator.Services.Providers;

/// <summary>
/// LastPass (and similar) typed secure notes store template fields as <c>Key:Value</c> lines in
/// Notes, with sentinel URL <c>http://sn</c>. Shared vault keeps structured fields in
/// <see cref="VaultItem.PayloadJson"/> and free-text in <see cref="VaultItem.Notes"/> — never the sentinel as a real link.
/// </summary>
internal static class VaultSecureNotePayload
{
    public const string SentinelUrl = "http://sn";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = null
    };

    private static readonly HashSet<string> MetaKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "NoteType",
        "Language"
    };

    private static readonly HashSet<string> SecretFieldNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Password", "Passphrase", "Pin", "PIN", "Security Code", "CVV",
        "Account Number", "Routing Number", "Private Key", "License Key"
    };

    public static bool IsSentinelUrl(string? url) =>
        string.Equals((url ?? "").Trim(), SentinelUrl, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Split LastPass-style note body into typed fields + free-text Notes.
    /// Returns false when the body is not structured (plain note).
    /// </summary>
    public static bool TryParseNoteBody(
        string? notes,
        out string? noteType,
        out Dictionary<string, string> fields,
        out string? freeTextNotes)
    {
        noteType = null;
        fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        freeTextNotes = null;

        if (string.IsNullOrWhiteSpace(notes))
            return false;

        var text = notes.Replace("\r\n", "\n").Replace('\r', '\n');
        // Plain notes rarely start with NoteType: — treat as free text.
        if (!text.StartsWith("NoteType:", StringComparison.OrdinalIgnoreCase) &&
            !text.Contains("\nNoteType:", StringComparison.OrdinalIgnoreCase))
        {
            // Still allow bodies that only have Key:Value without NoteType (rare).
            if (!LooksStructured(text))
                return false;
        }

        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var sep = line.IndexOf(':');
            if (sep <= 0)
                continue;

            var key = line[..sep].Trim();
            var value = line[(sep + 1)..]; // preserve leading spaces in values sparingly
            if (value.StartsWith(' '))
                value = value[1..];

            if (key.Equals("Notes", StringComparison.OrdinalIgnoreCase))
            {
                var rest = new StringBuilder(value);
                for (var j = i + 1; j < lines.Length; j++)
                {
                    rest.Append('\n');
                    rest.Append(lines[j]);
                }

                freeTextNotes = rest.ToString();
                if (string.IsNullOrWhiteSpace(freeTextNotes))
                    freeTextNotes = null;
                break;
            }

            if (key.Equals("NoteType", StringComparison.OrdinalIgnoreCase))
            {
                noteType = value.Trim();
                continue;
            }

            if (MetaKeys.Contains(key))
                continue;

            if (string.IsNullOrWhiteSpace(value) && !fields.ContainsKey(key))
                continue;

            fields[key] = value;
        }

        return noteType is not null || fields.Count > 0;
    }

    public static string? SerializeFields(IReadOnlyDictionary<string, string>? fields)
    {
        if (fields is null || fields.Count == 0)
            return null;

        var ordered = fields
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && !MetaKeys.Contains(kv.Key))
            .ToDictionary(kv => kv.Key, kv => kv.Value ?? "", StringComparer.OrdinalIgnoreCase);
        if (ordered.Count == 0)
            return null;

        return JsonSerializer.Serialize(ordered, JsonOptions);
    }

    public static Dictionary<string, string> DeserializeFields(string? payloadJson)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(payloadJson))
            return result;

        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(payloadJson);
            if (parsed is null)
                return result;
            foreach (var kv in parsed)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key))
                    result[kv.Key] = kv.Value ?? "";
            }
        }
        catch (JsonException)
        {
            // Leave empty — corrupt payload should not break edit/import.
        }

        return result;
    }

    /// <summary>
    /// LastPass stores card dates as <c>Month,Year</c> (e.g. <c>December,2030</c>).
    /// Expand to separate Month / Year fields for UI; drop bogus <c>undefined</c> years.
    /// </summary>
    public static Dictionary<string, string> ExpandCreditCardDates(
        IReadOnlyDictionary<string, string> fields)
    {
        var result = new Dictionary<string, string>(fields, StringComparer.OrdinalIgnoreCase);
        ExpandMonthYearField(result, "Expiration Date", "Expiration Month", "Expiration Year");
        ExpandMonthYearField(result, "Start Date", "Start Month", "Start Year");
        return result;
    }

    /// <summary>
    /// Collapse UI Month/Year fields back to LastPass <c>Expiration Date</c> / <c>Start Date</c>.
    /// </summary>
    public static Dictionary<string, string> CollapseCreditCardDates(
        IReadOnlyDictionary<string, string> fields)
    {
        var result = new Dictionary<string, string>(fields, StringComparer.OrdinalIgnoreCase);
        CollapseMonthYearField(result, "Expiration Date", "Expiration Month", "Expiration Year");
        CollapseMonthYearField(result, "Start Date", "Start Month", "Start Year");
        return result;
    }

    private static void ExpandMonthYearField(
        Dictionary<string, string> fields,
        string combinedKey,
        string monthKey,
        string yearKey)
    {
        fields.TryGetValue(monthKey, out var existingMonth);
        fields.TryGetValue(yearKey, out var existingYear);
        var hasMonth = !string.IsNullOrWhiteSpace(existingMonth);
        var hasYear = !string.IsNullOrWhiteSpace(existingYear);

        if (fields.TryGetValue(combinedKey, out var combined) &&
            !string.IsNullOrWhiteSpace(combined) &&
            TryParseMonthYear(combined, out var month, out var year))
        {
            if (!hasMonth)
                fields[monthKey] = month;
            if (!hasYear && !string.IsNullOrWhiteSpace(year))
                fields[yearKey] = year;
        }

        fields.Remove(combinedKey);

        if (fields.TryGetValue(yearKey, out var y) && !string.IsNullOrWhiteSpace(y))
            fields[yearKey] = NormalizeYear(y);
    }

    private static void CollapseMonthYearField(
        Dictionary<string, string> fields,
        string combinedKey,
        string monthKey,
        string yearKey)
    {
        fields.TryGetValue(monthKey, out var month);
        fields.TryGetValue(yearKey, out var year);
        month = month?.Trim() ?? "";
        year = NormalizeYear(year?.Trim() ?? "");

        fields.Remove(monthKey);
        fields.Remove(yearKey);

        if (string.IsNullOrWhiteSpace(month) && string.IsNullOrWhiteSpace(year))
        {
            // Keep an existing combined value if UI never showed splits.
            return;
        }

        if (string.IsNullOrWhiteSpace(year) ||
            year.Equals("undefined", StringComparison.OrdinalIgnoreCase))
        {
            // LastPass writes Month,undefined for incomplete years — omit rather than store junk.
            fields.Remove(combinedKey);
            return;
        }

        fields[combinedKey] = string.IsNullOrWhiteSpace(month)
            ? year
            : $"{month},{year}";
    }

    /// <summary>
    /// Parse LastPass month/year: <c>March,2028</c>, <c>December, 30</c>, <c>September,undefined</c>.
    /// </summary>
    public static bool TryParseMonthYear(string? raw, out string month, out string year)
    {
        month = "";
        year = "";
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var parts = raw.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length < 2)
            return false;

        month = parts[0].Trim();
        // Card dates are Month,Year. Ignore a middle day part if somehow present.
        var yearPart = parts.Length >= 3 ? parts[^1] : parts[1];
        if (yearPart.Equals("undefined", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(yearPart))
        {
            year = "";
            return !string.IsNullOrWhiteSpace(month);
        }

        year = NormalizeYear(yearPart);
        return !string.IsNullOrWhiteSpace(month) || !string.IsNullOrWhiteSpace(year);
    }

    private static string NormalizeYear(string year)
    {
        year = year.Trim();
        if (year.Equals("undefined", StringComparison.OrdinalIgnoreCase))
            return "";
        // LastPass / user shorthand: "30" → "2030"
        if (year.Length == 2 && year.All(char.IsDigit))
            return "20" + year;
        return year;
    }

    /// <summary>
    /// Normalize a provider entry after import: lift template fields into PayloadJson / core columns,
    /// strip sentinel URL, leave free-text in Notes.
    /// Only runs for LastPass-shaped typed notes (sentinel URL and/or <c>NoteType:</c> body) —
    /// not for KeePass free-text that happens to contain colons.
    /// </summary>
    public static void NormalizeProviderEntry(ProviderEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var hadSentinel = IsSentinelUrl(entry.Url);
        var hasNoteType = HasLastPassNoteTypeMarker(entry.Notes);
        if (!hadSentinel && !hasNoteType && entry.ItemType == VaultItemType.Login)
            return;

        var parsed = TryParseNoteBody(entry.Notes, out var noteType, out var fields, out var freeNotes);

        if (!string.IsNullOrWhiteSpace(noteType) && entry.ItemType == VaultItemType.Login)
            entry.ItemType = ProviderItemTypes.FromLooseName(noteType, VaultItemType.SecureNote);

        if (hadSentinel && entry.ItemType == VaultItemType.Login)
            entry.ItemType = VaultItemType.SecureNote;

        if (parsed && (hasNoteType || hadSentinel || entry.ItemType != VaultItemType.Login))
        {
            // Merge any Fields already set by the provider.
            foreach (var kv in entry.Fields)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && !fields.ContainsKey(kv.Key))
                    fields[kv.Key] = kv.Value;
            }

            LiftCoreCredentials(entry, fields);
            entry.Fields = fields;
            entry.Notes = freeNotes;
        }

        if (IsSentinelUrl(entry.Url))
            entry.Url = null;
    }

    public static bool HasLastPassNoteTypeMarker(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes))
            return false;
        var text = notes.Replace("\r\n", "\n").Replace('\r', '\n');
        return text.StartsWith("NoteType:", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("\nNoteType:", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Repair Shared rows that were imported before typed-note expansion (everything in Notes + http://sn).
    /// </summary>
    public static bool NormalizeVaultItem(VaultItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var changed = false;

        if (IsSentinelUrl(item.Url))
        {
            item.Url = null;
            changed = true;
        }

        var hasPayload = !string.IsNullOrWhiteSpace(item.PayloadJson);
        if (hasPayload)
            return changed;

        // Only expand genuine LastPass typed bodies — not arbitrary colon-separated notes.
        if (!HasLastPassNoteTypeMarker(item.Notes))
            return changed;

        if (!TryParseNoteBody(item.Notes, out var noteType, out var fields, out var freeNotes))
            return changed;

        if (fields.Count == 0 && string.IsNullOrWhiteSpace(noteType))
            return changed;

        if (!string.IsNullOrWhiteSpace(noteType) && item.ItemType == VaultItemType.Login)
            item.ItemType = ProviderItemTypes.FromLooseName(noteType, VaultItemType.SecureNote);

        // Lift password/username when core columns empty.
        LiftCoreCredentialsOntoItem(item, fields);

        item.PayloadJson = SerializeFields(fields);
        item.Notes = freeNotes;
        return true;
    }

    public static void ApplyFieldsToItem(VaultItem item, IReadOnlyDictionary<string, string>? fields)
    {
        if (fields is null || fields.Count == 0)
        {
            if (string.IsNullOrWhiteSpace(item.PayloadJson))
                item.PayloadJson = null;
            return;
        }

        // Persist card dates in LastPass Month,Year form.
        var toStore = item.ItemType == VaultItemType.CreditCard
            ? CollapseCreditCardDates(fields)
            : fields;
        item.PayloadJson = SerializeFields(toStore);
    }

    /// <summary>
    /// Rebuild LastPass <c>extra</c> body for write-back. Returns null when there is nothing typed to emit
    /// (caller may send plain Notes).
    /// </summary>
    public static string? BuildLastPassNoteBody(VaultItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (item.ItemType == VaultItemType.Login)
            return item.Notes;

        var noteType = ToLastPassNoteType(item.ItemType);
        var fields = DeserializeFields(item.PayloadJson);
        if (fields.Count == 0 &&
            string.IsNullOrWhiteSpace(item.Notes) &&
            item.ItemType == VaultItemType.SecureNote)
            return item.Notes;

        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(noteType))
        {
            sb.Append("NoteType:");
            sb.Append(noteType);
            sb.Append('\n');
            sb.Append("Language:en-US");
            sb.Append('\n');
        }

        // Prefer canonical credential columns when payload omitted them.
        EnsureField(fields, "Username", item.Username);
        EnsureField(fields, "Password", item.Password);
        if (item.ItemType == VaultItemType.Wifi)
            EnsureField(fields, "SSID", item.Username);
        if (item.ItemType is VaultItemType.Server or VaultItemType.Database or VaultItemType.EmailAccount)
            EnsureField(fields, "Hostname", item.Url);
        if (item.ItemType == VaultItemType.CreditCard)
            fields = CollapseCreditCardDates(fields);

        foreach (var kv in fields)
        {
            if (string.IsNullOrWhiteSpace(kv.Key) || MetaKeys.Contains(kv.Key))
                continue;
            if (kv.Key.Equals("Notes", StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.IsNullOrEmpty(kv.Value))
                continue;
            sb.Append(kv.Key);
            sb.Append(':');
            sb.Append(kv.Value.Replace("\r\n", "\n").Replace('\r', '\n'));
            sb.Append('\n');
        }

        sb.Append("Notes:");
        if (!string.IsNullOrEmpty(item.Notes))
            sb.Append(item.Notes.Replace("\r\n", "\n").Replace('\r', '\n'));

        return sb.ToString();
    }

    public static string UrlForLastPassWriteBack(VaultItem item)
    {
        if (item.ItemType == VaultItemType.Login)
            return item.Url ?? "";
        // LastPass requires the sentinel for typed / secure notes.
        return SentinelUrl;
    }

    public static IReadOnlyList<string> TemplateFieldsFor(VaultItemType type) => type switch
    {
        VaultItemType.Address =>
        [
            "Title", "First Name", "Middle Name", "Last Name", "Username", "Gender", "Birthday",
            "Company", "Address 1", "Address 2", "Address 3", "City / Town", "State",
            "Zip / Postal Code", "Country", "Timezone", "Email Address", "Phone",
            "Evening Phone", "Mobile Phone", "Fax"
        ],
        VaultItemType.Wifi =>
        [
            "SSID", "Password", "Connection Type", "Connection Mode", "Authentication",
            "Encryption", "Use 802.1X", "FIPS Mode", "Key Type", "Protected", "Key Index"
        ],
        VaultItemType.CreditCard =>
        [
            "Name on Card", "Type", "Number", "Security Code",
            "Start Month", "Start Year", "Expiration Month", "Expiration Year"
        ],
        VaultItemType.BankAccount =>
        [
            "Bank Name", "Account Type", "Routing Number", "Account Number", "SWIFT Code",
            "IBAN Number", "Pin", "Branch Address", "Branch Phone"
        ],
        VaultItemType.Server => ["Hostname", "Username", "Password"],
        VaultItemType.EmailAccount =>
        [
            "Username", "Password", "Server", "Port", "Type", "SMTP Server", "SMTP Port"
        ],
        VaultItemType.Database =>
        [
            "Type", "Hostname", "Port", "Database", "Username", "Password", "SID", "Alias"
        ],
        VaultItemType.InstantMessenger => ["Type", "Username", "Password", "Server", "Port"],
        VaultItemType.SshKey =>
        [
            "Bit Strength", "Format", "Passphrase", "Private Key", "Public Key", "Hostname", "Date"
        ],
        VaultItemType.Membership =>
        [
            "Organization", "Membership Number", "Member Name", "Start Date", "Expiration Date",
            "Website", "Telephone", "Password"
        ],
        VaultItemType.Passport =>
        [
            "Type", "Name", "Country", "Number", "Sex", "Nationality", "Date of Birth",
            "Issued Date", "Expiration Date"
        ],
        VaultItemType.DriverLicense =>
        [
            "Number", "Expiration Date", "License Class", "Name", "Address", "City / Town",
            "State", "ZIP / Postal Code", "Country", "Date of Birth", "Sex", "Height"
        ],
        VaultItemType.Insurance =>
        [
            "Company", "Policy Type", "Policy Number", "Expiration", "Agent Name", "Agent Phone", "URL"
        ],
        VaultItemType.HealthInsurance =>
        [
            "Company", "Company Phone", "Policy Type", "Policy Number", "Group ID", "Member Name",
            "Member ID", "Physician Name", "Physician Phone", "Physician Address", "Co-pay"
        ],
        _ => Array.Empty<string>()
    };

    public static bool IsSecretField(string name) => SecretFieldNames.Contains(name);

    public static bool UsesLoginCredentialPanel(VaultItemType type) => type is
        VaultItemType.Login or
        VaultItemType.Server or
        VaultItemType.EmailAccount or
        VaultItemType.Database or
        VaultItemType.InstantMessenger or
        VaultItemType.SshKey or
        VaultItemType.Wifi or
        VaultItemType.Membership;

    public static string? ToLastPassNoteType(VaultItemType type) => type switch
    {
        VaultItemType.SecureNote => "Generic",
        VaultItemType.CreditCard => "Credit Card",
        VaultItemType.Address => "Address",
        VaultItemType.BankAccount => "Bank Account",
        VaultItemType.Server => "Server",
        VaultItemType.EmailAccount => "Email Account",
        VaultItemType.Database => "Database",
        VaultItemType.InstantMessenger => "Instant Messenger",
        VaultItemType.SshKey => "SSH Key",
        VaultItemType.Wifi => "Wi-Fi Password",
        VaultItemType.Membership => "Membership",
        VaultItemType.Passport => "Passport",
        VaultItemType.DriverLicense => "Driver's License",
        VaultItemType.Insurance => "Insurance",
        VaultItemType.HealthInsurance => "Health Insurance",
        VaultItemType.Other => "Generic",
        VaultItemType.Login => null,
        _ => "Generic"
    };

    private static void LiftCoreCredentials(ProviderEntry entry, Dictionary<string, string> fields)
    {
        if (string.IsNullOrWhiteSpace(entry.Username))
        {
            if (TryGetField(fields, out var user, "Username"))
                entry.Username = user;
            else if (entry.ItemType == VaultItemType.Wifi && TryGetField(fields, out var ssid, "SSID"))
                entry.Username = ssid;
        }

        if (string.IsNullOrWhiteSpace(entry.Password) &&
            TryGetField(fields, out var pass, "Password", "Passphrase"))
            entry.Password = pass;

        if (string.IsNullOrWhiteSpace(entry.Url) || IsSentinelUrl(entry.Url))
        {
            if (TryGetField(fields, out var host, "Hostname", "Server", "Website", "URL") &&
                !IsSentinelUrl(host))
                entry.Url = host;
        }
    }

    private static void LiftCoreCredentialsOntoItem(VaultItem item, Dictionary<string, string> fields)
    {
        if (string.IsNullOrWhiteSpace(item.Username))
        {
            if (TryGetField(fields, out var user, "Username"))
                item.Username = user;
            else if (item.ItemType == VaultItemType.Wifi && TryGetField(fields, out var ssid, "SSID"))
                item.Username = ssid;
        }

        if (string.IsNullOrWhiteSpace(item.Password) &&
            TryGetField(fields, out var pass, "Password", "Passphrase"))
            item.Password = pass;

        if (string.IsNullOrWhiteSpace(item.Url) || IsSentinelUrl(item.Url))
        {
            if (TryGetField(fields, out var host, "Hostname", "Server", "Website", "URL") &&
                !IsSentinelUrl(host))
                item.Url = host;
            else if (IsSentinelUrl(item.Url))
                item.Url = null;
        }
    }

    private static bool TryGetField(
        Dictionary<string, string> fields,
        out string value,
        params string[] keys)
    {
        foreach (var key in keys)
        {
            if (!fields.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw))
                continue;
            value = raw;
            return true;
        }

        value = "";
        return false;
    }

    private static void EnsureField(Dictionary<string, string> fields, string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;
        if (fields.TryGetValue(key, out var existing) && !string.IsNullOrWhiteSpace(existing))
            return;
        fields[key] = value;
    }

    private static bool LooksStructured(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length < 2)
            return false;
        var keyed = 0;
        foreach (var line in lines.Take(8))
        {
            var sep = line.IndexOf(':');
            if (sep > 0 && sep < 40 && !line[..sep].Contains(' '))
                keyed++;
            else if (sep > 0 && sep < 40)
                keyed++;
        }

        return keyed >= 2;
    }
}
