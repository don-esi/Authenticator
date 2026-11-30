using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Authenticator.Data.Models;
using Authenticator.Services.Providers;

namespace Authenticator.Services;

/// <summary>Shared list/card formatting for vault entry types.</summary>
public static class VaultItemDisplay
{
    public static string FormatEntryType(VaultItemType type) => type switch
    {
        VaultItemType.Login => "Login",
        VaultItemType.SecureNote => "Secure note",
        VaultItemType.CreditCard => "Credit card",
        VaultItemType.Address => "Address",
        VaultItemType.BankAccount => "Bank account",
        VaultItemType.Server => "Server",
        VaultItemType.EmailAccount => "Email account",
        VaultItemType.Database => "Database",
        VaultItemType.InstantMessenger => "Instant messenger",
        VaultItemType.SshKey => "SSH key",
        VaultItemType.Wifi => "Wi‑Fi",
        VaultItemType.Membership => "Membership",
        VaultItemType.Passport => "Passport",
        VaultItemType.DriverLicense => "Driver license",
        VaultItemType.Insurance => "Insurance",
        VaultItemType.HealthInsurance => "Health insurance",
        VaultItemType.Other => "Other",
        _ => type.ToString()
    };

    public static string AbbreviatedDetail(VaultItemType type, string? username, string? host, string? url)
    {
        var user = (username ?? "").Trim();
        var h = (host ?? "").Trim();
        if (string.IsNullOrEmpty(h) && !VaultSecureNotePayload.IsSentinelUrl(url))
            h = VaultDomain.NormalizeDomain(url) ?? "";

        return type switch
        {
            VaultItemType.Login => FirstNonEmpty(user, h, "Login"),
            VaultItemType.Wifi => FirstNonEmpty(user, "Wi‑Fi"),
            VaultItemType.Server or VaultItemType.Database =>
                string.IsNullOrEmpty(user) ? FirstNonEmpty(h, FormatEntryType(type))
                    : string.IsNullOrEmpty(h) ? user : $"{user} · {h}",
            VaultItemType.EmailAccount or VaultItemType.InstantMessenger =>
                FirstNonEmpty(user, h, FormatEntryType(type)),
            VaultItemType.CreditCard => FirstNonEmpty(user, "Credit card"),
            VaultItemType.BankAccount => FirstNonEmpty(user, "Bank account"),
            VaultItemType.Address => FirstNonEmpty(user, "Address"),
            VaultItemType.SecureNote => "Secure note",
            VaultItemType.SshKey => FirstNonEmpty(user, h, "SSH key"),
            VaultItemType.Membership => FirstNonEmpty(user, "Membership"),
            VaultItemType.Passport => FirstNonEmpty(user, "Passport"),
            VaultItemType.DriverLicense => FirstNonEmpty(user, "Driver license"),
            VaultItemType.Insurance or VaultItemType.HealthInsurance =>
                FirstNonEmpty(user, FormatEntryType(type)),
            _ => FirstNonEmpty(user, h, FormatEntryType(type))
        };
    }

    public static VaultCardModel BuildCardModel(VaultItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        var display = CloneForDisplay(item);
        VaultSecureNotePayload.NormalizeVaultItem(display);
        var payload = VaultSecureNotePayload.DeserializeFields(display.PayloadJson);

        return display.ItemType switch
        {
            VaultItemType.Login => BuildLoginCard(display),
            VaultItemType.SecureNote => BuildSecureNoteCard(display, payload),
            VaultItemType.Address => BuildAddressCard(display, payload),
            VaultItemType.Wifi => BuildWifiCard(display, payload),
            VaultItemType.CreditCard => BuildCreditCardCard(display, payload),
            VaultItemType.BankAccount => BuildBankCard(display, payload),
            VaultItemType.Server => BuildServerCard(display, payload),
            VaultItemType.EmailAccount => BuildEmailCard(display, payload),
            VaultItemType.Database => BuildDatabaseCard(display, payload),
            VaultItemType.InstantMessenger => BuildMessengerCard(display, payload),
            VaultItemType.SshKey => BuildSshCard(display, payload),
            VaultItemType.Membership => BuildMembershipCard(display, payload),
            VaultItemType.Passport => BuildPassportCard(display, payload),
            VaultItemType.DriverLicense => BuildDriverLicenseCard(display, payload),
            VaultItemType.Insurance => BuildInsuranceCard(display, payload),
            VaultItemType.HealthInsurance => BuildHealthInsuranceCard(display, payload),
            _ => BuildGenericCard(display, payload)
        };
    }

    public static List<VaultCardField> BuildCardFields(VaultItem item) =>
        BuildCardModel(item).Sections.SelectMany(s => s.Fields).ToList();

    public static string FormatFieldValue(string? label, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";

        var value = raw.Trim();
        if (LooksLikeLastPassPhoneJson(value))
            return FormatLastPassPhone(value) ?? value;

        if (IsPhoneishLabel(label) && LooksLikeDigitsPhone(value))
            return FormatDigitPhone(value);

        if (IsCardNumberLabel(label))
            return FormatCardNumber(value);

        return value;
    }

    // ── Type builders ────────────────────────────────────────────────────────

    private static VaultCardModel BuildLoginCard(VaultItem item)
    {
        var creds = new List<VaultCardField>();
        Add(creds, "Username", item.Username);
        Add(creds, "Password", item.Password, secret: true, revealable: true);

        var site = new List<VaultCardField>();
        if (!VaultSecureNotePayload.IsSentinelUrl(item.Url))
            Add(site, "URL", item.Url);
        var alts = VaultDomain.FormatDomainList(VaultDomain.ParseDomainList(item.EquivalentDomains));
        Add(site, "Also match", string.IsNullOrWhiteSpace(alts) ? null : alts, multiline: true);
        Add(site, "TOTP", item.TotpSecret, secret: true, revealable: true);

        var sections = new List<VaultCardSection>();
        if (creds.Count > 0)
            sections.Add(new VaultCardSection("Credentials", creds));
        if (site.Count > 0)
            sections.Add(new VaultCardSection("Site", site));
        AddNotesSection(sections, item.Notes);

        var host = VaultDomain.NormalizeDomain(item.Url);
        return Model(item.Title, FirstNonEmpty(host, item.Username, "Login"), sections);
    }

    private static VaultCardModel BuildSecureNoteCard(VaultItem item, Dictionary<string, string> payload)
    {
        var fields = new List<VaultCardField>();
        Add(fields, "Notes", item.Notes, multiline: true);
        foreach (var kv in payload.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            Add(fields, kv.Key, kv.Value,
                secret: VaultSecureNotePayload.IsSecretField(kv.Key),
                revealable: VaultSecureNotePayload.IsSecretField(kv.Key),
                multiline: IsMultilineKey(kv.Key));
        return Model(item.Title, "Secure note", [new VaultCardSection("", fields)]);
    }

    private static VaultCardModel BuildAddressCard(VaultItem item, Dictionary<string, string> payload)
    {
        var person = JoinName(Get(payload, "First Name"), Get(payload, "Middle Name"), Get(payload, "Last Name"));
        var company = Get(payload, "Company");
        var headline = FirstNonEmpty(item.Title, person, company, "Address");
        // Prefer company under a custom title; fall back to person name, then type.
        var sub = FirstNonEmpty(
            company,
            !string.IsNullOrWhiteSpace(person) &&
            !string.Equals(person, headline, StringComparison.OrdinalIgnoreCase)
                ? person : null,
            "Address");

        var sections = new List<VaultCardSection>();

        var addressLines = new List<string>();
        foreach (var key in new[] { "Address 1", "Address 2", "Address 3" })
            AppendLine(addressLines, Get(payload, key));
        AppendLine(addressLines, JoinCityStateZip(
            Get(payload, "City / Town"), Get(payload, "State"),
            Get(payload, "Zip / Postal Code", "ZIP / Postal Code")));
        AppendLine(addressLines, Get(payload, "Country"));
        if (addressLines.Count > 0)
            sections.Add(new VaultCardSection("Address",
            [
                new VaultCardField("Address", string.Join("\n", addressLines), false, true, false)
            ]));

        var contact = new List<VaultCardField>();
        Add(contact, "Email", Get(payload, "Email Address"));
        Add(contact, "Phone", Get(payload, "Phone"));
        Add(contact, "Mobile", Get(payload, "Mobile Phone"));
        Add(contact, "Evening", Get(payload, "Evening Phone"));
        Add(contact, "Fax", Get(payload, "Fax"));
        if (contact.Count > 0)
            sections.Add(new VaultCardSection("Contact", contact));

        var details = new List<VaultCardField>();
        Add(details, "Username", Get(payload, "Username"));
        Add(details, "Birthday", Get(payload, "Birthday"));
        Add(details, "Gender", Get(payload, "Gender"));
        Add(details, "Timezone", Get(payload, "Timezone"));
        if (details.Count > 0)
            sections.Add(new VaultCardSection("Details", details));
        AddNotesSection(sections, item.Notes);

        return Model(headline, sub, sections);
    }

    private static VaultCardModel BuildWifiCard(VaultItem item, Dictionary<string, string> payload)
    {
        var ssid = FirstNonEmpty(Get(payload, "SSID"), item.Username, item.Title, "Wi‑Fi");
        var network = new List<VaultCardField>();
        Add(network, "SSID", ssid);
        Add(network, "Password", FirstNonEmpty(Get(payload, "Password"), item.Password),
            secret: true, revealable: true);

        var tech = new List<VaultCardField>();
        foreach (var key in new[]
                 {
                     "Connection Type", "Connection Mode", "Authentication", "Encryption",
                     "Key Type", "Use 802.1X", "FIPS Mode", "Protected", "Key Index"
                 })
            Add(tech, key, Get(payload, key));

        var sections = new List<VaultCardSection>
        {
            new("Network", network)
        };
        if (tech.Count > 0)
            sections.Add(new VaultCardSection("Security", tech));
        AddNotesSection(sections, item.Notes);
        return Model(ssid, "Wi‑Fi", sections);
    }

    private static VaultCardModel BuildCreditCardCard(VaultItem item, Dictionary<string, string> payload)
    {
        // LastPass stores "Expiration Date:December,2030" — never show the joined string.
        var expanded = VaultSecureNotePayload.ExpandCreditCardDates(payload);

        var name = FirstNonEmpty(Get(expanded, "Name on Card"), item.Username);
        var cardType = Get(expanded, "Type");
        var number = Get(expanded, "Number");
        var headline = FirstNonEmpty(item.Title, name, "Credit card");
        var expMonth = Get(expanded, "Expiration Month");
        var expYear = Get(expanded, "Expiration Year");
        var sub = FirstNonEmpty(
            FormatMonthYearHint(expMonth, expYear),
            cardType,
            MaskCardHint(number),
            "Credit card");

        var card = new List<VaultCardField>();
        Add(card, "Name on Card", name);
        Add(card, "Type", cardType);
        Add(card, "Number", number, secret: true, revealable: true);
        Add(card, "Security Code", Get(expanded, "Security Code"), secret: true, revealable: true);

        var dates = new List<VaultCardField>();
        Add(dates, "Expiration Month", expMonth);
        Add(dates, "Expiration Year", expYear);
        Add(dates, "Start Month", Get(expanded, "Start Month"));
        Add(dates, "Start Year", Get(expanded, "Start Year"));

        var sections = new List<VaultCardSection> { new("Card", card) };
        if (dates.Count > 0)
            sections.Add(new VaultCardSection("Dates", dates));
        AddNotesSection(sections, item.Notes);
        return Model(headline, sub, sections);
    }

    private static string? FormatMonthYearHint(string? month, string? year)
    {
        if (string.IsNullOrWhiteSpace(month) && string.IsNullOrWhiteSpace(year))
            return null;
        if (string.IsNullOrWhiteSpace(year))
            return month?.Trim();
        if (string.IsNullOrWhiteSpace(month))
            return year?.Trim();
        return $"{month!.Trim()} {year!.Trim()}";
    }

    private static VaultCardModel BuildBankCard(VaultItem item, Dictionary<string, string> payload)
    {
        var bank = FirstNonEmpty(Get(payload, "Bank Name"), item.Title, "Bank account");
        var account = new List<VaultCardField>();
        Add(account, "Bank Name", Get(payload, "Bank Name"));
        Add(account, "Account Type", Get(payload, "Account Type"));
        Add(account, "Account Number", Get(payload, "Account Number"), secret: true, revealable: true);
        Add(account, "Routing Number", Get(payload, "Routing Number"), secret: true, revealable: true);
        Add(account, "SWIFT Code", Get(payload, "SWIFT Code"));
        Add(account, "IBAN Number", Get(payload, "IBAN Number"), secret: true, revealable: true);
        Add(account, "PIN", Get(payload, "Pin", "PIN"), secret: true, revealable: true);

        var branch = new List<VaultCardField>();
        Add(branch, "Branch Address", Get(payload, "Branch Address"), multiline: true);
        Add(branch, "Branch Phone", Get(payload, "Branch Phone"));

        var sections = new List<VaultCardSection> { new("Account", account) };
        if (branch.Count > 0)
            sections.Add(new VaultCardSection("Branch", branch));
        AddNotesSection(sections, item.Notes);
        return Model(bank, FirstNonEmpty(Get(payload, "Account Type"), "Bank account"), sections);
    }

    private static VaultCardModel BuildServerCard(VaultItem item, Dictionary<string, string> payload)
    {
        var host = FirstNonEmpty(Get(payload, "Hostname"), item.Url, item.Title, "Server");
        var creds = new List<VaultCardField>();
        Add(creds, "Hostname", host);
        Add(creds, "Username", FirstNonEmpty(Get(payload, "Username"), item.Username));
        Add(creds, "Password", FirstNonEmpty(Get(payload, "Password"), item.Password),
            secret: true, revealable: true);
        var sections = new List<VaultCardSection> { new("Connection", creds) };
        AddNotesSection(sections, item.Notes);
        return Model(FirstNonEmpty(item.Title, host), "Server", sections);
    }

    private static VaultCardModel BuildEmailCard(VaultItem item, Dictionary<string, string> payload)
    {
        var user = FirstNonEmpty(Get(payload, "Username"), item.Username, item.Title);
        var account = new List<VaultCardField>();
        Add(account, "Username", user);
        Add(account, "Password", FirstNonEmpty(Get(payload, "Password"), item.Password),
            secret: true, revealable: true);
        Add(account, "Type", Get(payload, "Type"));

        var servers = new List<VaultCardField>();
        Add(servers, "Server", FirstNonEmpty(Get(payload, "Server"), item.Url));
        Add(servers, "Port", Get(payload, "Port"));
        Add(servers, "SMTP Server", Get(payload, "SMTP Server"));
        Add(servers, "SMTP Port", Get(payload, "SMTP Port"));

        var sections = new List<VaultCardSection> { new("Account", account) };
        if (servers.Count > 0)
            sections.Add(new VaultCardSection("Servers", servers));
        AddNotesSection(sections, item.Notes);
        return Model(FirstNonEmpty(item.Title, user), "Email account", sections);
    }

    private static VaultCardModel BuildDatabaseCard(VaultItem item, Dictionary<string, string> payload)
    {
        var host = FirstNonEmpty(Get(payload, "Hostname"), item.Url);
        var dbName = Get(payload, "Database");
        var headline = FirstNonEmpty(item.Title, dbName, host, "Database");

        var conn = new List<VaultCardField>();
        Add(conn, "Type", Get(payload, "Type"));
        Add(conn, "Hostname", host);
        Add(conn, "Port", Get(payload, "Port"));
        Add(conn, "Database", dbName);
        Add(conn, "SID", Get(payload, "SID"));
        Add(conn, "Alias", Get(payload, "Alias"));

        var creds = new List<VaultCardField>();
        Add(creds, "Username", FirstNonEmpty(Get(payload, "Username"), item.Username));
        Add(creds, "Password", FirstNonEmpty(Get(payload, "Password"), item.Password),
            secret: true, revealable: true);

        var sections = new List<VaultCardSection> { new("Connection", conn) };
        if (creds.Count > 0)
            sections.Add(new VaultCardSection("Credentials", creds));
        AddNotesSection(sections, item.Notes);
        return Model(headline, FirstNonEmpty(Get(payload, "Type"), "Database"), sections);
    }

    private static VaultCardModel BuildMessengerCard(VaultItem item, Dictionary<string, string> payload)
    {
        var user = FirstNonEmpty(Get(payload, "Username"), item.Username, item.Title);
        var fields = new List<VaultCardField>();
        Add(fields, "Type", Get(payload, "Type"));
        Add(fields, "Username", user);
        Add(fields, "Password", FirstNonEmpty(Get(payload, "Password"), item.Password),
            secret: true, revealable: true);
        Add(fields, "Server", FirstNonEmpty(Get(payload, "Server"), item.Url));
        Add(fields, "Port", Get(payload, "Port"));
        var sections = new List<VaultCardSection> { new("Account", fields) };
        AddNotesSection(sections, item.Notes);
        return Model(FirstNonEmpty(item.Title, user),
            FirstNonEmpty(Get(payload, "Type"), "Instant messenger"), sections);
    }

    private static VaultCardModel BuildSshCard(VaultItem item, Dictionary<string, string> payload)
    {
        var host = FirstNonEmpty(Get(payload, "Hostname"), item.Url, item.Title, "SSH key");
        var meta = new List<VaultCardField>();
        Add(meta, "Hostname", host);
        Add(meta, "Bit Strength", Get(payload, "Bit Strength"));
        Add(meta, "Format", Get(payload, "Format"));
        Add(meta, "Date", Get(payload, "Date"));
        Add(meta, "Passphrase", FirstNonEmpty(Get(payload, "Passphrase"), item.Password),
            secret: true, revealable: true);

        var keys = new List<VaultCardField>();
        Add(keys, "Public Key", Get(payload, "Public Key"), multiline: true);
        Add(keys, "Private Key", Get(payload, "Private Key"), secret: true, revealable: true, multiline: true);

        var sections = new List<VaultCardSection> { new("Key", meta) };
        if (keys.Count > 0)
            sections.Add(new VaultCardSection("Material", keys));
        AddNotesSection(sections, item.Notes);
        return Model(FirstNonEmpty(item.Title, host), "SSH key", sections);
    }

    private static VaultCardModel BuildMembershipCard(VaultItem item, Dictionary<string, string> payload)
    {
        var org = FirstNonEmpty(Get(payload, "Organization"), item.Title, "Membership");
        var member = new List<VaultCardField>();
        Add(member, "Organization", Get(payload, "Organization"));
        Add(member, "Member Name", Get(payload, "Member Name"));
        Add(member, "Membership Number", Get(payload, "Membership Number"));
        Add(member, "Password", FirstNonEmpty(Get(payload, "Password"), item.Password),
            secret: true, revealable: true);

        var dates = new List<VaultCardField>();
        Add(dates, "Start Date", Get(payload, "Start Date"));
        Add(dates, "Expiration Date", Get(payload, "Expiration Date"));

        var contact = new List<VaultCardField>();
        Add(contact, "Website", FirstNonEmpty(Get(payload, "Website"), item.Url));
        Add(contact, "Telephone", Get(payload, "Telephone"));

        var sections = new List<VaultCardSection> { new("Membership", member) };
        if (dates.Count > 0)
            sections.Add(new VaultCardSection("Dates", dates));
        if (contact.Count > 0)
            sections.Add(new VaultCardSection("Contact", contact));
        AddNotesSection(sections, item.Notes);
        return Model(org, "Membership", sections);
    }

    private static VaultCardModel BuildPassportCard(VaultItem item, Dictionary<string, string> payload)
    {
        var name = FirstNonEmpty(Get(payload, "Name"), item.Title, "Passport");
        var id = new List<VaultCardField>();
        Add(id, "Type", Get(payload, "Type"));
        Add(id, "Name", Get(payload, "Name"));
        Add(id, "Number", Get(payload, "Number"), secret: true, revealable: true);
        Add(id, "Country", Get(payload, "Country"));
        Add(id, "Nationality", Get(payload, "Nationality"));
        Add(id, "Sex", Get(payload, "Sex"));

        var dates = new List<VaultCardField>();
        Add(dates, "Date of Birth", Get(payload, "Date of Birth"));
        Add(dates, "Issued Date", Get(payload, "Issued Date"));
        Add(dates, "Expiration Date", Get(payload, "Expiration Date"));

        var sections = new List<VaultCardSection> { new("Passport", id) };
        if (dates.Count > 0)
            sections.Add(new VaultCardSection("Dates", dates));
        AddNotesSection(sections, item.Notes);
        return Model(name, FirstNonEmpty(Get(payload, "Country"), "Passport"), sections);
    }

    private static VaultCardModel BuildDriverLicenseCard(VaultItem item, Dictionary<string, string> payload)
    {
        var name = FirstNonEmpty(Get(payload, "Name"), item.Title, "Driver license");
        var id = new List<VaultCardField>();
        Add(id, "Name", Get(payload, "Name"));
        Add(id, "Number", Get(payload, "Number"), secret: true, revealable: true);
        Add(id, "License Class", Get(payload, "License Class"));
        Add(id, "Sex", Get(payload, "Sex"));
        Add(id, "Height", Get(payload, "Height"));
        Add(id, "Date of Birth", Get(payload, "Date of Birth"));
        Add(id, "Expiration Date", Get(payload, "Expiration Date"));

        var addressLines = new List<string>();
        AppendLine(addressLines, Get(payload, "Address"));
        AppendLine(addressLines, JoinCityStateZip(
            Get(payload, "City / Town"), Get(payload, "State"),
            Get(payload, "ZIP / Postal Code", "Zip / Postal Code")));
        AppendLine(addressLines, Get(payload, "Country"));

        var sections = new List<VaultCardSection> { new("License", id) };
        if (addressLines.Count > 0)
            sections.Add(new VaultCardSection("Address",
            [
                new VaultCardField("Address", string.Join("\n", addressLines), false, true, false)
            ]));
        AddNotesSection(sections, item.Notes);
        return Model(name, FirstNonEmpty(Get(payload, "State"), "Driver license"), sections);
    }

    private static VaultCardModel BuildInsuranceCard(VaultItem item, Dictionary<string, string> payload)
    {
        var company = FirstNonEmpty(Get(payload, "Company"), item.Title, "Insurance");
        var policy = new List<VaultCardField>();
        Add(policy, "Company", Get(payload, "Company"));
        Add(policy, "Policy Type", Get(payload, "Policy Type"));
        Add(policy, "Policy Number", Get(payload, "Policy Number"), secret: true, revealable: true);
        Add(policy, "Expiration", Get(payload, "Expiration"));

        var agent = new List<VaultCardField>();
        Add(agent, "Agent Name", Get(payload, "Agent Name"));
        Add(agent, "Agent Phone", Get(payload, "Agent Phone"));
        Add(agent, "URL", FirstNonEmpty(Get(payload, "URL"), item.Url));

        var sections = new List<VaultCardSection> { new("Policy", policy) };
        if (agent.Count > 0)
            sections.Add(new VaultCardSection("Agent", agent));
        AddNotesSection(sections, item.Notes);
        return Model(company, FirstNonEmpty(Get(payload, "Policy Type"), "Insurance"), sections);
    }

    private static VaultCardModel BuildHealthInsuranceCard(VaultItem item, Dictionary<string, string> payload)
    {
        var company = FirstNonEmpty(Get(payload, "Company"), item.Title, "Health insurance");
        var policy = new List<VaultCardField>();
        Add(policy, "Company", Get(payload, "Company"));
        Add(policy, "Company Phone", Get(payload, "Company Phone"));
        Add(policy, "Policy Type", Get(payload, "Policy Type"));
        Add(policy, "Policy Number", Get(payload, "Policy Number"), secret: true, revealable: true);
        Add(policy, "Group ID", Get(payload, "Group ID"));
        Add(policy, "Member Name", Get(payload, "Member Name"));
        Add(policy, "Member ID", Get(payload, "Member ID"), secret: true, revealable: true);
        Add(policy, "Co-pay", Get(payload, "Co-pay"));

        var physician = new List<VaultCardField>();
        Add(physician, "Physician Name", Get(payload, "Physician Name"));
        Add(physician, "Physician Phone", Get(payload, "Physician Phone"));
        Add(physician, "Physician Address", Get(payload, "Physician Address"), multiline: true);

        var sections = new List<VaultCardSection> { new("Policy", policy) };
        if (physician.Count > 0)
            sections.Add(new VaultCardSection("Physician", physician));
        AddNotesSection(sections, item.Notes);
        return Model(company, FirstNonEmpty(Get(payload, "Member Name"), "Health insurance"), sections);
    }

    private static VaultCardModel BuildGenericCard(VaultItem item, Dictionary<string, string> payload)
    {
        var fields = new List<VaultCardField>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in VaultSecureNotePayload.TemplateFieldsFor(item.ItemType))
        {
            if (!payload.TryGetValue(name, out var raw) || string.IsNullOrWhiteSpace(raw))
            {
                raw = name switch
                {
                    "Username" => item.Username,
                    "Password" or "Passphrase" => item.Password,
                    "Hostname" or "Server" or "Website" or "URL" =>
                        VaultSecureNotePayload.IsSentinelUrl(item.Url) ? null : item.Url,
                    _ => null
                };
            }

            if (string.IsNullOrWhiteSpace(raw))
                continue;
            seen.Add(name);
            Add(fields, name, raw,
                secret: VaultSecureNotePayload.IsSecretField(name),
                revealable: VaultSecureNotePayload.IsSecretField(name),
                multiline: IsMultilineKey(name));
        }

        foreach (var kv in payload.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (seen.Contains(kv.Key) || string.IsNullOrWhiteSpace(kv.Value))
                continue;
            Add(fields, kv.Key, kv.Value,
                secret: VaultSecureNotePayload.IsSecretField(kv.Key),
                revealable: VaultSecureNotePayload.IsSecretField(kv.Key),
                multiline: IsMultilineKey(kv.Key));
        }

        if (!seen.Contains("Username") && !string.IsNullOrWhiteSpace(item.Username))
            Add(fields, "Username", item.Username);
        if (!seen.Contains("Password") && !string.IsNullOrWhiteSpace(item.Password))
            Add(fields, "Password", item.Password, secret: true, revealable: true);
        if (!VaultSecureNotePayload.IsSentinelUrl(item.Url) &&
            !string.IsNullOrWhiteSpace(item.Url) &&
            !seen.Contains("Hostname") && !seen.Contains("URL") && !seen.Contains("Website"))
            Add(fields, "URL", item.Url);
        Add(fields, "Notes", item.Notes, multiline: true);

        return Model(item.Title, FormatEntryType(item.ItemType),
            [new VaultCardSection("", fields)]);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static VaultCardModel Model(string? title, string? subtitle, List<VaultCardSection> sections) =>
        new(FirstNonEmpty(title, "Vault item"), FirstNonEmpty(subtitle, ""), sections);

    private static void AddNotesSection(List<VaultCardSection> sections, string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes))
            return;
        sections.Add(new VaultCardSection("Notes",
        [
            new VaultCardField("Notes", notes.Trim(), false, true, false)
        ]));
    }

    private static void Add(
        List<VaultCardField> fields,
        string label,
        string? raw,
        bool secret = false,
        bool revealable = false,
        bool multiline = false)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return;
        var formatted = FormatFieldValue(label, raw);
        if (string.IsNullOrWhiteSpace(formatted))
            return;
        fields.Add(new VaultCardField(label, formatted, secret, multiline, revealable));
    }

    private static void AppendLine(List<string> lines, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            lines.Add(value.Trim());
    }

    private static string? Get(Dictionary<string, string> payload, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (payload.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }

        return null;
    }

    private static string JoinName(params string?[] parts)
    {
        var sb = new StringBuilder();
        foreach (var p in parts)
        {
            if (string.IsNullOrWhiteSpace(p))
                continue;
            if (sb.Length > 0)
                sb.Append(' ');
            sb.Append(p.Trim());
        }

        return sb.ToString();
    }

    private static string JoinCityStateZip(string? city, string? state, string? zip)
    {
        var left = string.IsNullOrWhiteSpace(city) ? "" : city.Trim();
        if (!string.IsNullOrWhiteSpace(state))
            left = string.IsNullOrEmpty(left) ? state.Trim() : $"{left}, {state.Trim()}";
        if (!string.IsNullOrWhiteSpace(zip))
            left = string.IsNullOrEmpty(left) ? zip.Trim() : $"{left} {zip.Trim()}";
        return left;
    }

    private static bool LooksLikeLastPassPhoneJson(string value) =>
        value.StartsWith('{', StringComparison.Ordinal) &&
        value.Contains("\"num\"", StringComparison.Ordinal);

    private static bool IsPhoneishLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
            return false;
        var compact = Regex.Replace(label, @"[\s_\-]", "").ToLowerInvariant();
        return compact is "phone" or "mobile" or "mobilephone" or "evening" or "eveningphone"
            or "fax" or "telephone" or "workphone" or "homephone" or "agentphone"
            or "companyphone" or "physicianphone" or "branchphone";
    }

    private static bool IsCardNumberLabel(string? label) =>
        string.Equals(label, "Number", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(label, "Account Number", StringComparison.OrdinalIgnoreCase);

    private static bool LooksLikeDigitsPhone(string value)
    {
        var digits = CountDigits(value);
        return digits >= 10 && digits <= 15 && value.Length <= 20;
    }

    private static string? FormatLastPassPhone(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var num = root.TryGetProperty("num", out var n) ? n.GetString() : null;
            var ext = root.TryGetProperty("ext", out var e) ? e.GetString() : null;
            if (string.IsNullOrWhiteSpace(num))
                return null;

            var formatted = FormatDigitPhone(num);
            if (!string.IsNullOrWhiteSpace(ext))
                formatted = $"{formatted} ext. {ext.Trim()}";
            return formatted;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string FormatDigitPhone(string raw)
    {
        var digits = new string(raw.Where(char.IsDigit).ToArray());
        if (digits.Length == 11 && digits.StartsWith('1'))
            return $"+1 {digits[1..4]}-{digits[4..7]}-{digits[7..]}";
        if (digits.Length == 10)
            return $"({digits[..3]}) {digits[3..6]}-{digits[6..]}";
        if (digits.Length > 10)
            return $"+{digits}";
        return raw.Trim();
    }

    private static string FormatCardNumber(string raw)
    {
        var digits = new string(raw.Where(char.IsDigit).ToArray());
        if (digits.Length is < 12 or > 19)
            return raw.Trim();
        var sb = new StringBuilder();
        for (var i = 0; i < digits.Length; i++)
        {
            if (i > 0 && i % 4 == 0)
                sb.Append(' ');
            sb.Append(digits[i]);
        }

        return sb.ToString();
    }

    private static string? MaskCardHint(string? number)
    {
        if (string.IsNullOrWhiteSpace(number))
            return null;
        var digits = new string(number.Where(char.IsDigit).ToArray());
        return digits.Length >= 4 ? $"•••• {digits[^4..]}" : null;
    }

    private static int CountDigits(string value)
    {
        var n = 0;
        foreach (var c in value)
        {
            if (char.IsDigit(c))
                n++;
        }

        return n;
    }

    private static VaultItem CloneForDisplay(VaultItem item) => new()
    {
        Id = item.Id,
        ItemType = item.ItemType,
        Title = item.Title,
        Username = item.Username,
        Password = item.Password,
        Url = item.Url,
        EquivalentDomains = item.EquivalentDomains,
        Notes = item.Notes,
        TotpSecret = item.TotpSecret,
        PayloadJson = item.PayloadJson,
        IsFavorite = item.IsFavorite,
        AllowAutoFill = item.AllowAutoFill,
        AllowAutoLogin = item.AllowAutoLogin,
        LinkedAccountId = item.LinkedAccountId,
        OriginProvider = item.OriginProvider,
        FolderId = item.FolderId
    };

    private static bool IsMultilineKey(string name) =>
        name.Equals("Private Key", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Public Key", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Notes", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Address", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Branch Address", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Physician Address", StringComparison.OrdinalIgnoreCase);

    private static string FirstNonEmpty(params string?[] parts)
    {
        foreach (var p in parts)
        {
            if (!string.IsNullOrWhiteSpace(p))
                return p.Trim();
        }

        return "";
    }
}

public sealed record VaultCardModel(
    string Headline,
    string Subtitle,
    IReadOnlyList<VaultCardSection> Sections);

public sealed record VaultCardSection(
    string Title,
    IReadOnlyList<VaultCardField> Fields);

public sealed record VaultCardField(
    string Label,
    string Value,
    bool IsSecret,
    bool IsMultiline,
    bool Revealable);
