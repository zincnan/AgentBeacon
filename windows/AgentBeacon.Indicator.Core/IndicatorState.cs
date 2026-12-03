namespace AgentBeacon.Indicator.Core;

/// <summary>User choices only: Receiver state and card timers are never persisted.</summary>
public sealed class IndicatorState
{
    public const int CurrentVersion = 1;
    public int Version { get; set; } = CurrentVersion;
    public Dictionary<string, string> Labels { get; set; } = new(StringComparer.Ordinal);
    public List<LampGroup> Groups { get; set; } = new();
    public PanelPosition? Panel { get; set; }
}

public sealed class LampGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public List<string> Sessions { get; set; } = new();
}

public sealed class PanelPosition
{
    public string Monitor { get; set; } = "";
    public double RightDip { get; set; }
    public double TopDip { get; set; }
}

/// <summary>Stable manual grouping, including seats belonging to temporarily absent sessions.</summary>
public sealed class LampGroupLayout
{
    private readonly IndicatorState _state;

    public LampGroupLayout(IndicatorState state)
    {
        _state = state;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var groupIds = new HashSet<string>(StringComparer.Ordinal);
        _state.Groups ??= new();
        _state.Labels ??= new(StringComparer.Ordinal);
        _state.Labels = _state.Labels.Where(kv => !string.IsNullOrWhiteSpace(kv.Key)
                && !string.IsNullOrWhiteSpace(kv.Value))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        foreach (var group in _state.Groups.Where(g => g is not null))
        {
            if (string.IsNullOrWhiteSpace(group.Id) || !groupIds.Add(group.Id))
            {
                group.Id = Guid.NewGuid().ToString("N");
                groupIds.Add(group.Id);
            }
            group.Sessions = (group.Sessions ?? new()).Where(id =>
                !string.IsNullOrWhiteSpace(id) && seen.Add(id)).ToList();
        }
        _state.Groups.RemoveAll(g => g is null || g.Sessions.Count == 0);
    }

    public bool EnsureSessions(IEnumerable<string> sessions)
    {
        var known = _state.Groups.SelectMany(g => g.Sessions).ToHashSet(StringComparer.Ordinal);
        bool changed = false;
        foreach (var id in sessions)
        {
            if (string.IsNullOrWhiteSpace(id) || !known.Add(id)) continue;
            _state.Groups.Add(new LampGroup { Sessions = new() { id } });
            changed = true;
        }
        return changed;
    }

    public IReadOnlyList<LampGroup> VisibleGroups(IEnumerable<string> visibleSessions)
    {
        var visible = visibleSessions.ToHashSet(StringComparer.Ordinal);
        return _state.Groups.Select(g => new LampGroup
            { Id = g.Id, Sessions = g.Sessions.Where(visible.Contains).ToList() })
            .Where(g => g.Sessions.Count > 0).ToList();
    }

    /// <summary>Insert before a visible neighbour, or append. Absent seats keep their order.</summary>
    public bool Join(string sessionId, string targetGroupId, string? beforeSessionId)
    {
        var source = _state.Groups.FirstOrDefault(g => g.Sessions.Contains(sessionId));
        var target = _state.Groups.FirstOrDefault(g => g.Id == targetGroupId);
        if (source is null || target is null || beforeSessionId == sessionId) return false;
        var previous = target.Sessions.ToArray();
        source.Sessions.Remove(sessionId);
        int index = beforeSessionId is null ? -1 : target.Sessions.IndexOf(beforeSessionId);
        target.Sessions.Insert(index < 0 ? target.Sessions.Count : index, sessionId);
        _state.Groups.RemoveAll(g => g.Sessions.Count == 0);
        return source != target || !previous.SequenceEqual(target.Sessions);
    }

    /// <summary>Make a new row immediately before another row, or at the bottom.</summary>
    public bool Split(string sessionId, string? beforeGroupId)
    {
        var source = _state.Groups.FirstOrDefault(g => g.Sessions.Contains(sessionId));
        if (source is null || source.Id == beforeGroupId && source.Sessions.Count == 1) return false;
        source.Sessions.Remove(sessionId);
        _state.Groups.RemoveAll(g => g.Sessions.Count == 0);
        int index = beforeGroupId is null ? -1 : _state.Groups.FindIndex(g => g.Id == beforeGroupId);
        _state.Groups.Insert(index < 0 ? _state.Groups.Count : index,
            new LampGroup { Sessions = new() { sessionId } });
        return true;
    }
}
