using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Authenticator.Crypto;
using Authenticator.Data.Models;
using Authenticator.Logging;
using Authenticator.Services;
using Authenticator.Services.Providers;

namespace Authenticator;

public partial class VaultView
{
    private void SelectFilter(VaultFilterMode mode, bool reload)
    {
        _filter = mode;
        if (ChipRelevant is null || ChipAll is null || ChipFavorites is null || ChipRecents is null)
            return;

        _chipSync = true;
        ChipRelevant.IsChecked = mode == VaultFilterMode.Relevant;
        ChipAll.IsChecked = mode == VaultFilterMode.All;
        ChipFavorites.IsChecked = mode == VaultFilterMode.Favorites;
        ChipRecents.IsChecked = mode == VaultFilterMode.Recents;
        if (ChipConflicts is not null)
            ChipConflicts.IsChecked = mode == VaultFilterMode.Conflicts;
        _chipSync = false;
        if (TryFindResource("VaultListTemplateSelector") is VaultListTemplateSelector selector)
            selector.UseConflictTemplate = mode == VaultFilterMode.Conflicts;
        UpdateFilterHint();
        if (reload)
            _ = ReloadAsync();
    }

    private void UpdateConflictsChip()
    {
        if (ChipConflicts is null)
            return;

        var count = _allRowsView.Count(r => r.HasMismatch);
        ChipConflicts.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ChipConflicts.Content = count > 0 ? $"Conflicts ({count})" : "Conflicts";
        if (count == 0 && _filter == VaultFilterMode.Conflicts)
            SelectFilter(VaultFilterMode.All, reload: false);
    }

    private void UpdateFilterHint()
    {
        if (FilterHint is null)
            return;

        if (_filter != VaultFilterMode.Relevant || string.IsNullOrWhiteSpace(_autoFilter))
        {
            FilterHint.Text = "";
            return;
        }

        FilterHint.Text = $"Filter: {_autoFilter}";
    }

    private void ApplyFilter() => _ = ApplyFilterAsync();

    private async Task ApplyFilterAsync()
    {
        if (SearchBox is null || ItemsList is null)
            return;

        CloseOpenSlide();
        var q = SearchBox.Text?.Trim() ?? "";

        if (q.Length > 0)
            await EnsurePasswordIndexAsync();

        UpdateConflictsChip();

        IEnumerable<VaultRow> rows = _filter switch
        {
            VaultFilterMode.Favorites => _allRowsView.Where(r => r.IsFavorite),
            VaultFilterMode.Recents => _all
                .Where(i => i.LastUsedAt is not null)
                .OrderByDescending(i => i.LastUsedAt)
                .Take(10)
                .Select(i => _rowById[i.Id]),
            VaultFilterMode.Conflicts => _allRowsView.Where(r => r.HasMismatch),
            VaultFilterMode.Relevant => FilterRelevantRows(),
            _ => _allRowsView
        };

        if (!string.IsNullOrWhiteSpace(q))
            rows = rows.Where(r => MatchesSearch(q, r));

        // Recents keep last-used order; Relevant with captured host is already score-sorted.
        List<VaultRow> nextList;
        if (_filter == VaultFilterMode.Recents ||
            (_filter == VaultFilterMode.Relevant && !string.IsNullOrWhiteSpace(_capturedHost)))
            nextList = rows.ToList();
        else
            nextList = SortRows(rows).ToList();

        BindRows(nextList);
    }

    private async Task EnsurePasswordIndexAsync()
    {
        if (_passwordIndex is not null)
            return;
        try
        {
            _passwordIndex = await _vault.GetPasswordIndexAsync();
        }
        catch (Exception ex)
        {
            LoggingConfiguration.LogException(ex, "Failed to build vault password search index.", nameof(VaultView));
            _passwordIndex = new Dictionary<Guid, string>();
        }
    }

    private IEnumerable<VaultRow> SortRows(IEnumerable<VaultRow> rows) => _sortMode switch
    {
        VaultSortMode.TitleDesc => rows
            .OrderByDescending(r => r.SortTitle, StringComparer.OrdinalIgnoreCase),
        VaultSortMode.UsernameAsc => rows
            .OrderBy(r => r.Username, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.SortTitle, StringComparer.OrdinalIgnoreCase),
        VaultSortMode.UsernameDesc => rows
            .OrderByDescending(r => r.Username, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.SortTitle, StringComparer.OrdinalIgnoreCase),
        _ => rows.OrderBy(r => r.SortTitle, StringComparer.OrdinalIgnoreCase)
    };

    private void BindRows(List<VaultRow> nextList)
    {
        if (_groupMode == VaultGroupMode.None)
        {
            // Conflicts uses a different DataTemplate — always replace ItemsSource so the selector re-runs.
            if (_filter != VaultFilterMode.Conflicts &&
                SameRowIds(_rows, nextList) &&
                ReferenceEquals(ItemsList.ItemsSource, _rows))
            {
                for (var i = 0; i < _rows.Count; i++)
                    _rows[i].ApplyFrom(nextList[i]);
                return;
            }

            _rows = new ObservableCollection<VaultRow>(nextList);
            ItemsList.ItemsSource = null;
            ItemsList.ItemsSource = _rows;
            return;
        }

        foreach (var row in nextList)
            row.GroupKey = GroupKeyFor(row);

        // Recents: keep last-used order inside each group; other chips use the sort menu.
        nextList = GroupThenSort(nextList, preserveItemOrder: _filter == VaultFilterMode.Recents);
        _rows = new ObservableCollection<VaultRow>(nextList);

        // Flat headers + rows — CollectionView GroupStyle breaks virtualized ScrollViewer extent.
        ItemsList.ItemsSource = BuildGroupedFlatList(nextList);
    }

    private ObservableCollection<object> BuildGroupedFlatList(IReadOnlyList<VaultRow> rows)
    {
        var flat = new ObservableCollection<object>();
        foreach (var group in rows.GroupBy(r => r.GroupKey, StringComparer.OrdinalIgnoreCase))
        {
            var key = group.Key;
            var items = group.ToList();
            var expanded = _expandedGroups.Contains(key);
            flat.Add(new VaultGroupHeader
            {
                Title = key,
                Count = items.Count,
                IsExpanded = expanded
            });
            if (!expanded)
                continue;
            foreach (var row in items)
                flat.Add(row);
        }
        return flat;
    }

    private List<VaultRow> GroupThenSort(List<VaultRow> rows, bool preserveItemOrder)
    {
        IEnumerable<IGrouping<string, VaultRow>> groups = rows
            .GroupBy(r => r.GroupKey)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

        var ordered = new List<VaultRow>(rows.Count);
        foreach (var group in groups)
            ordered.AddRange(preserveItemOrder ? group : SortRows(group));
        return ordered;
    }

    private string GroupKeyFor(VaultRow row) => _groupMode switch
    {
        VaultGroupMode.EntryType => FormatEntryType(row.ItemType),
        VaultGroupMode.UrlDomain => string.IsNullOrWhiteSpace(row.Host) ? "(No domain)" : NormalizeDomain(row.Host),
        VaultGroupMode.Username => string.IsNullOrWhiteSpace(row.Username) ? "(No username)" : row.Username,
        _ => ""
    };

    private static string FormatEntryType(VaultItemType type) => VaultItemDisplay.FormatEntryType(type);

    private static string NormalizeDomain(string host)
    {
        host = host.Trim().Trim('.').ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal))
            host = host[4..];
        return host;
    }

    private IEnumerable<VaultRow> FilterRelevantRows()
    {
        // Seed from current foreground if we haven't received an event yet.
        if (_autoMatchTerms.Count == 0 && ForegroundWindowMonitor.Instance.Current is { } current)
        {
            _autoFilter = current.UrlHint;
            _capturedHost = current.CapturedHost;
            _foregroundHwnd = current.Hwnd;
            _autoMatchTerms = current.MatchTerms;
            UpdateFilterHint();
        }

        // Domain path: scored host match only (no title-token false positives).
        if (!string.IsNullOrWhiteSpace(_capturedHost))
        {
            var equivalence = _domainEquivalence ?? DomainEquivalenceSnapshot.Empty;
            foreach (var row in _allRowsView)
                row.DomainScore = VaultDomain.ScoreItemMatch(
                    _capturedHost, row.Url, row.EquivalentDomains, equivalence);

            return _allRowsView
                .Where(r => r.DomainScore > 0)
                .OrderByDescending(r => r.DomainScore)
                .ThenBy(r => r.SortTitle, StringComparer.OrdinalIgnoreCase);
        }

        if (_autoMatchTerms.Count == 0 && string.IsNullOrWhiteSpace(_autoFilter))
            return _allRowsView;

        var raw = _autoMatchTerms.Count > 0
            ? _autoMatchTerms
            : string.IsNullOrWhiteSpace(_autoFilter) ? Array.Empty<string>() : new[] { _autoFilter! };
        var terms = ForegroundWindowMonitor.StrongMatchTerms(raw);
        if (terms.Count == 0)
            return Array.Empty<VaultRow>();

        foreach (var row in _allRowsView)
            row.DomainScore = 0;

        return _allRowsView.Where(r => MatchesRelevant(terms, r));
    }

    private static bool SameRowIds(IReadOnlyList<VaultRow> current, IReadOnlyList<VaultRow> next)
    {
        if (current.Count != next.Count)
            return false;
        for (var i = 0; i < current.Count; i++)
        {
            if (current[i].Id != next[i].Id)
                return false;
        }
        return true;
    }

    private bool MatchesSearch(string needle, VaultRow r)
    {
        if (r.Subtitle.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
            r.Identity.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
            r.Username.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
            r.SortTitle.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
            r.MatchBlob.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
            FormatEntryType(r.ItemType).Contains(needle, StringComparison.OrdinalIgnoreCase))
            return true;

        return _passwordIndex is not null
               && _passwordIndex.TryGetValue(r.Id, out var password)
               && !string.IsNullOrEmpty(password)
               && password.Contains(needle, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Title-heuristic fallback when no captured host: distinctive whole-word / domain-label hits only.
    /// </summary>
    private static bool MatchesRelevant(IReadOnlyList<string> terms, VaultRow r)
    {
        var vaultTokens = r.MatchTokens;
        foreach (var term in terms)
        {
            if (ForegroundWindowMonitor.IsWeakToken(term) && !term.Contains('.'))
                continue;

            if (VaultDomain.ScoreItemMatch(term, r.Url, r.EquivalentDomains) > 0)
                return true;

            if (HasWholeWord(r.SortTitle, term) ||
                HasWholeWord(r.Subtitle, term) ||
                HasWholeWord(r.Identity, term) ||
                HasWholeWord(r.Host, term))
                return true;

            if (term.Length >= 5 &&
                !term.Contains(' ') &&
                (r.Host.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                 r.SortTitle.Contains(term, StringComparison.OrdinalIgnoreCase)))
                return true;

            foreach (var vaultToken in vaultTokens)
            {
                if (vaultToken.Equals(term, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    private static bool HasWholeWord(string? text, string term)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(term))
            return false;
        foreach (var token in ForegroundWindowMonitor.Tokenize(text))
        {
            if (token.Equals(term, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        if (term.Contains(' ') && text.Contains(term, StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

}
