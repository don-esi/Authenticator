using Authenticator.Crypto;
using Authenticator.Data;
using Authenticator.Data.Models;
using Authenticator.Logging;
using Authenticator.Services;
using Microsoft.EntityFrameworkCore;

namespace Authenticator.Services.Providers;
/// <summary>Timestamp + survivor ranking helpers for consolidate UI / automerge.</summary>
public static class VaultConsolidateHints
{
    public static DateTime? EffectiveTimestampUtc(VaultItem item)
    {
        var raw = item.ModifiedAt ?? (item.CreatedAt == default ? null : item.CreatedAt);
        if (raw is null || raw == default)
            return null;
        return raw.Value.Kind switch
        {
            DateTimeKind.Utc => raw.Value,
            DateTimeKind.Local => raw.Value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(raw.Value, DateTimeKind.Utc)
        };
    }

    public static string FormatTimestampLocal(DateTime? utcOrUnspecified)
    {
        if (utcOrUnspecified is null || utcOrUnspecified == default)
            return "—";
        var local = utcOrUnspecified.Value.Kind == DateTimeKind.Local
            ? utcOrUnspecified.Value
            : DateTime.SpecifyKind(utcOrUnspecified.Value, DateTimeKind.Utc).ToLocalTime();
        return local.ToString("yyyy-MM-dd HH:mm");
    }

    public static int LinkCount(VaultItem item) =>
        (item.ExternalLinks ?? Array.Empty<ExternalLink>())
        .Count(l => !string.IsNullOrWhiteSpace(l.Provider) &&
                    !string.Equals(l.Provider, "Shared", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Provenance trail for UI: origin first, then other linked providers.
    /// e.g. "KeePass → Shared · LastPass" or "LastPass" when origin unset.
    /// </summary>
    public static string FormatProviderTrail(VaultItem item)
    {
        var links = (item.ExternalLinks ?? Array.Empty<ExternalLink>())
            .Where(l => !string.IsNullOrWhiteSpace(l.Provider) &&
                        !string.Equals(l.Provider, "Shared", StringComparison.OrdinalIgnoreCase))
            .Select(l => l.Provider.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var origin = string.IsNullOrWhiteSpace(item.OriginProvider) ? null : item.OriginProvider.Trim();
        if (origin is not null &&
            !links.Any(p => string.Equals(p, origin, StringComparison.OrdinalIgnoreCase)))
            links.Insert(0, origin);

        if (links.Count == 0)
            return origin is null ? "" : $"{origin} → Shared";

        if (origin is null)
            return string.Join(" · ", links);

        var others = links
            .Where(p => !string.Equals(p, origin, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return others.Count == 0
            ? $"{origin} → Shared"
            : $"{origin} → Shared · {string.Join(" · ", others)}";
    }

    /// <summary>
    /// Pure origin-mirror: only linked to OriginProvider (or no links beyond that),
    /// used to deprioritize tautological KeePass clones when peers differ.
    /// </summary>
    public static bool IsPureOriginMirror(VaultItem item)
    {
        var origin = item.OriginProvider?.Trim();
        if (string.IsNullOrWhiteSpace(origin))
            return false;
        var links = (item.ExternalLinks ?? Array.Empty<ExternalLink>())
            .Where(l => !string.IsNullOrWhiteSpace(l.Provider) &&
                        !string.Equals(l.Provider, "Shared", StringComparison.OrdinalIgnoreCase))
            .Select(l => l.Provider.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (links.Count == 0)
            return true;
        return links.Count == 1 &&
               string.Equals(links[0], origin, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Preferred survivor: most provider links, then non-origin-mirrors when peers differ,
    /// then newest Updated (else Created).
    /// </summary>
    public static VaultItem? SuggestSurvivor(IReadOnlyList<VaultItem> items)
    {
        if (items.Count < 2)
            return null;

        var hasNonMirrorPeer = items.Any(i => !IsPureOriginMirror(i));
        var ranked = items
            .Select(i => (
                Item: i,
                Links: LinkCount(i),
                MirrorPenalty: hasNonMirrorPeer && IsPureOriginMirror(i) ? 1 : 0,
                Ts: EffectiveTimestampUtc(i) ?? DateTime.MinValue))
            .OrderByDescending(t => t.Links)
            .ThenBy(t => t.MirrorPenalty)
            .ThenByDescending(t => t.Ts)
            .ThenBy(t => t.Item.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return ranked[0].Item;
    }

    /// <summary>
    /// Per-field pick: prefer non-empty value from the newest-dated source; fall back to survivor.
    /// Notes: if multiple distinct non-empty notes exist, multi-merge them.
    /// </summary>
    public static MergeFieldSelection BuildAutomergeSelection(
        VaultItem survivor,
        IReadOnlyList<VaultItem> donors)
    {
        var all = new List<VaultItem> { survivor };
        all.AddRange(donors);
        var selection = new MergeFieldSelection();

        foreach (var field in new[] { "Title", "Username", "Password", "URL", "Notes", "Favorite", "TOTP", "Folder" })
        {
            if (field is "Notes")
            {
                var withNotes = all
                    .Where(i => !string.IsNullOrWhiteSpace(i.Notes))
                    .Select(i => (i.Id, Text: i.Notes!.Trim()))
                    .GroupBy(t => t.Text, StringComparer.Ordinal)
                    .Select(g => g.First().Id)
                    .ToList();
                if (withNotes.Count > 1)
                {
                    selection.SetMulti("Notes", withNotes);
                    continue;
                }
            }

            if (field is "Folder")
            {
                // Prefer Shared folder name; else richest provider Path among linked origins.
                var bestShared = all
                    .Select(i => (Item: i, Value: FolderDisplayName(i), Ts: EffectiveTimestampUtc(i) ?? DateTime.MinValue))
                    .Where(t => !string.IsNullOrWhiteSpace(t.Value))
                    .OrderByDescending(t => t.Value!.Length)
                    .ThenByDescending(t => t.Ts)
                    .ThenByDescending(t => t.Item.Id == survivor.Id)
                    .FirstOrDefault();
                if (bestShared.Item is not null)
                {
                    selection.Set("Folder", bestShared.Item.Id);
                    continue;
                }

                var bestPath = all
                    .Select(i => (Item: i, Value: RichestProviderPath(i), Ts: EffectiveTimestampUtc(i) ?? DateTime.MinValue))
                    .Where(t => !string.IsNullOrWhiteSpace(t.Value))
                    .OrderByDescending(t => t.Value!.Length)
                    .ThenByDescending(t => t.Ts)
                    .FirstOrDefault();
                if (bestPath.Item is not null && !string.IsNullOrWhiteSpace(bestPath.Value))
                    selection.SetOverride("Folder", bestPath.Value!);
                else
                    selection.Set("Folder", survivor.Id);
                continue;
            }

            var best = all
                .Select(i => (Item: i, Value: FieldRaw(field, i), Ts: EffectiveTimestampUtc(i) ?? DateTime.MinValue))
                .Where(t => !string.IsNullOrWhiteSpace(t.Value))
                .OrderByDescending(t => t.Ts)
                .ThenByDescending(t => t.Item.Id == survivor.Id)
                .FirstOrDefault();

            selection.Set(field, best.Item?.Id ?? survivor.Id);
        }

        return selection;
    }

    public static string? FolderDisplayName(VaultItem item)
    {
        var name = item.Folder?.Name?.Trim();
        if (!string.IsNullOrEmpty(name))
            return name;
        return null;
    }

    /// <summary>Longest non-empty provider Path from cached remote entries for this item's links.</summary>
    public static string? RichestProviderPath(VaultItem item)
    {
        string? best = null;
        foreach (var link in item.ExternalLinks ?? Array.Empty<ExternalLink>())
        {
            if (string.IsNullOrWhiteSpace(link.Provider) ||
                string.Equals(link.Provider, "Shared", StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.IsNullOrWhiteSpace(link.ExternalId))
                continue;
            if (!ProviderSessionService.Instance.TryGetCachedRemote(link.Provider, link.ExternalId, out var remote) ||
                remote is null)
                continue;
            var path = NormalizeCanonicalPath(remote.Path);
            if (string.IsNullOrEmpty(path))
                continue;
            if (best is null || path.Length > best.Length)
                best = path;
        }

        return best;
    }

    public static string? NormalizeCanonicalPath(string? path)
    {
        var p = (path ?? "").Trim();
        if (string.IsNullOrEmpty(p) || string.Equals(p, "(none)", StringComparison.OrdinalIgnoreCase))
            return null;
        return p.Replace('\\', '/');
    }

    /// <summary>
    /// True when any path segment looks like a provider recycle/trash/deleted-items folder
    /// (KeePass Recycle Bin, LastPass Deleted Items, etc.). Sync/import should skip those entries.
    /// </summary>
    public static bool IsDeletedItemsFolderPath(string? path)
    {
        var normalized = NormalizeCanonicalPath(path);
        if (normalized is null)
            return false;

        foreach (var segment in normalized.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (LooksLikeDeletedItemsFolder(segment))
                return true;
        }

        return false;
    }

    /// <summary>Match folder names like Recycle Bin, Trash, Deleted Items (ignores spaces/_/-).</summary>
    public static bool LooksLikeDeletedItemsFolder(string? folderName)
    {
        if (string.IsNullOrWhiteSpace(folderName))
            return false;

        var compact = new string(folderName
            .Where(c => !char.IsWhiteSpace(c) && c is not '_' and not '-' and not '.')
            .ToArray());
        if (compact.Length == 0)
            return false;

        return compact.Equals("recyclebin", StringComparison.OrdinalIgnoreCase)
               || compact.Equals("trash", StringComparison.OrdinalIgnoreCase)
               || compact.Equals("trashbin", StringComparison.OrdinalIgnoreCase)
               || compact.Equals("trashcan", StringComparison.OrdinalIgnoreCase)
               || compact.Equals("deleted", StringComparison.OrdinalIgnoreCase)
               || compact.Equals("deleteditem", StringComparison.OrdinalIgnoreCase)
               || compact.Equals("deleteditems", StringComparison.OrdinalIgnoreCase)
               || compact.Equals("recentlydeleted", StringComparison.OrdinalIgnoreCase)
               || compact.Equals("rubbish", StringComparison.OrdinalIgnoreCase)
               || compact.Equals("rubbishbin", StringComparison.OrdinalIgnoreCase)
               || compact.Equals("wastebasket", StringComparison.OrdinalIgnoreCase)
               || compact.Equals("wastebin", StringComparison.OrdinalIgnoreCase)
               || compact.Equals("papierkorb", StringComparison.OrdinalIgnoreCase)
               || compact.Equals("corbeille", StringComparison.OrdinalIgnoreCase);
    }

    private static string? FieldRaw(string field, VaultItem item) => field switch
    {
        "Title" => item.Title,
        "Username" => item.Username,
        "Password" => item.Password,
        "URL" => item.Url,
        "Notes" => item.Notes,
        "Favorite" => item.IsFavorite.ToString(),
        "TOTP" => item.TotpSecret,
        "Folder" => FolderDisplayName(item) ?? RichestProviderPath(item),
        _ => null
    };

    /// <summary>
    /// Suggested duplicate groups: exact username+host (≥2), plus username+registrable-domain cousins
    /// that span multiple hosts.
    /// </summary>
    public static List<ConsolidateSuggestGroup> BuildSuggestedGroups(IEnumerable<VaultItem> items)
    {
        var live = items.Where(i => !i.IsDeleted).ToList();
        var groups = new List<ConsolidateSuggestGroup>();
        var coveredExact = new HashSet<Guid>();

        var byExact = live
            .Select(i => (Item: i, Key: UserDomainKey(i.Username, i.Url)))
            .Where(t => t.Key is not null)
            .GroupBy(t => t.Key!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() >= 2)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

        foreach (var g in byExact)
        {
            var list = g.Select(x => x.Item).OrderBy(i => i.Title, StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var i in list)
                coveredExact.Add(i.Id);
            var user = (list[0].Username ?? "").Trim();
            var host = VaultDomain.NormalizeDomain(list[0].Url) ?? "?";
            groups.Add(new ConsolidateSuggestGroup
            {
                Key = "exact:" + g.Key,
                Label = $"{user} @ {host} ({list.Count})",
                IsExactHost = true,
                Items = list
            });
        }

        var byReg = live
            .Select(i =>
            {
                var user = (i.Username ?? "").Trim();
                var host = VaultDomain.NormalizeDomain(i.Url);
                var reg = VaultDomain.RegistrableDomain(host);
                string? key = null;
                if (!string.IsNullOrEmpty(user) && !string.IsNullOrEmpty(reg))
                    key = $"{user}\n{reg}";
                return (Item: i, Key: key, Host: host, Reg: reg);
            })
            .Where(t => t.Key is not null)
            .GroupBy(t => t.Key!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() >= 2)
            .Where(g => g.Select(x => x.Host).Distinct(StringComparer.OrdinalIgnoreCase).Count() >= 2)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

        foreach (var g in byReg)
        {
            var list = g.Select(x => x.Item).OrderBy(i => i.Title, StringComparer.OrdinalIgnoreCase).ToList();
            if (list.All(i => coveredExact.Contains(i.Id)))
                continue;
            var user = (list[0].Username ?? "").Trim();
            var reg = g.First().Reg ?? "?";
            groups.Add(new ConsolidateSuggestGroup
            {
                Key = "reg:" + g.Key,
                Label = $"{user} @ *.{reg} ({list.Count})",
                IsExactHost = false,
                Items = list
            });
        }

        return groups;
    }

    /// <summary>True when any non-empty donor field differs from survivor (field picker needed).</summary>
    public static bool MergeNeedsFieldResolve(VaultItem survivor, IReadOnlyList<VaultItem> donors)
    {
        foreach (var donor in donors)
        {
            if (FieldDiffers(survivor.Title, donor.Title) ||
                FieldDiffers(survivor.Username, donor.Username) ||
                FieldDiffers(survivor.Password, donor.Password) ||
                FieldDiffers(survivor.Url, donor.Url) ||
                FieldDiffers(survivor.Notes, donor.Notes) ||
                FieldDiffers(survivor.TotpSecret, donor.TotpSecret) ||
                survivor.IsFavorite != donor.IsFavorite)
                return true;
        }

        return false;
    }

    public static string? UserDomainKey(string? username, string? url)
    {
        var user = (username ?? "").Trim();
        if (string.IsNullOrEmpty(user))
            return null;
        var domain = VaultDomain.NormalizeDomain(url);
        if (string.IsNullOrEmpty(domain))
            return null;
        return $"{user}\n{domain}";
    }

    private static bool FieldDiffers(string? a, string? b)
    {
        var left = (a ?? "").Trim();
        var right = (b ?? "").Trim();
        if (string.IsNullOrEmpty(right))
            return false;
        if (string.IsNullOrEmpty(left))
            return true;
        return !string.Equals(left, right, StringComparison.Ordinal);
    }
}

