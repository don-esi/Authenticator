namespace Authenticator.Services.Providers;

public sealed class VaultSyncResult
{
    public int Imported { get; set; }
    public int Unchanged { get; set; }
    public int Conflicts { get; set; }
    public int TotalProcessed => Imported + Unchanged + Conflicts;
}

public sealed class VaultPushResult
{
    public int Updated { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    public int LinkCount { get; set; }
    public bool Attempted => LinkCount > 0;
    public List<string> Messages { get; } = new();
}

/// <summary>Per-field source for consolidate merge (single id, multi-id join, or direct edit override).</summary>
public sealed class MergeFieldSelection
{
    private readonly Dictionary<string, Guid> _sources = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Guid>> _multiSources = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _overrides = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, Guid> Sources => _sources;
    public IReadOnlyDictionary<string, List<Guid>> MultiSources => _multiSources;
    public IReadOnlyDictionary<string, string> Overrides => _overrides;

    public void Set(string field, Guid itemId)
    {
        _sources[field] = itemId;
        _multiSources.Remove(field);
        _overrides.Remove(field);
    }

    /// <summary>Join non-empty values from multiple items (Notes / URL / EquivalentDomains style).</summary>
    public void SetMulti(string field, IEnumerable<Guid> itemIds)
    {
        var list = itemIds.Distinct().ToList();
        if (list.Count == 0)
            return;
        if (list.Count == 1)
        {
            Set(field, list[0]);
            return;
        }

        _multiSources[field] = list;
        _sources.Remove(field);
        _overrides.Remove(field);
    }

    public void SetOverride(string field, string value)
    {
        _overrides[field] = value;
        _sources.Remove(field);
        _multiSources.Remove(field);
    }

    public Guid Get(string field, Guid fallback) =>
        _sources.TryGetValue(field, out var id) ? id : fallback;

    public bool TryGetOverride(string field, out string? value) =>
        _overrides.TryGetValue(field, out value);

    public bool TryGetMulti(string field, out IReadOnlyList<Guid> ids)
    {
        if (_multiSources.TryGetValue(field, out var list))
        {
            ids = list;
            return true;
        }

        ids = Array.Empty<Guid>();
        return false;
    }
}

public sealed class VaultMergeResult
{
    public Guid SurvivorId { get; set; }
    public int DonorsDeleted { get; set; }
    public int LinksTransferred { get; set; }
    public int LinksDroppedSameProvider { get; set; }
    public int OriginsDeleted { get; set; }
    public int OriginsCreated { get; set; }
    public string? CanonicalPath { get; set; }
    public VaultPushResult? Push { get; set; }
    public List<string> Messages { get; } = new();
}

public sealed class VaultDeleteEverywhereResult
{
    public bool VaultDeleted { get; set; }
    public int ProvidersDeleted { get; set; }
    public int ProvidersFailed { get; set; }
    public int ProvidersSkipped { get; set; }
    public List<string> Messages { get; } = new();
}

public sealed class ConsolidateSuggestGroup
{
    public string Key { get; init; } = "";
    public string Label { get; init; } = "";
    public bool IsExactHost { get; init; }
    public List<VaultItem> Items { get; init; } = new();
}

/// <summary>Resolved automerge fields for Suggested result card / preview dialog.</summary>
public sealed class MergePreviewFields
{
    public string Title { get; init; } = "";
    public string Username { get; init; } = "";
    public string Password { get; init; } = "";
    public string Url { get; init; } = "";
    public string Notes { get; init; } = "";
    public string Folder { get; init; } = "";
    public bool IsFavorite { get; init; }
    public string ProviderTrail { get; init; } = "";
    public string Caption { get; init; } = "";
}

