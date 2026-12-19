namespace RadarCoverageMonitor.Core;

public enum LinkState
{
    Offline,
    /// <summary>Data is arriving again but has not been stable long enough to count as online.</summary>
    Recovering,
    Online,
}

public enum SyncState
{
    /// <summary>No recommendation has been issued for this radar.</summary>
    NotRequested,
    /// <summary>A recommendation was issued but the Pi still reports a different pose.</summary>
    AwaitingSync,
    Synced,
}

public enum TrackerEventKind
{
    /// <summary>An online radar stopped sending valid data; the layout must be recomputed.</summary>
    WentOffline,
    /// <summary>A radar has been stable for the full confirmation time; the layout must be recomputed.</summary>
    Recovered,
}

public sealed record TrackerEvent(string RadarId, TrackerEventKind Kind, DateTimeOffset At);

public sealed record RadarStatus(
    string Id,
    LinkState Link,
    SyncState Sync,
    bool IsUnstable,
    RadarPose? ReportedPose,
    DateTimeOffset? LastValidAt);

/// <summary>
/// Heartbeat per radar. The last valid reading is the heartbeat; time is always passed in,
/// so the state machine can be tested without waiting.
/// </summary>
public sealed class RadarTracker
{
    private sealed class Entry
    {
        public LinkState Link = LinkState.Offline;
        public DateTimeOffset? LastValid;
        public DateTimeOffset RecoverStart;
        public RadarPose? Pose;
        public RadarPose? Expected;
        public readonly Queue<DateTimeOffset> OfflineTimes = new();
    }

    private readonly MonitorSettings _settings;
    private readonly Dictionary<string, Entry> _entries = new();

    public RadarTracker(MonitorSettings settings, IEnumerable<string> radarIds)
    {
        _settings = settings;
        foreach (string id in radarIds)
        {
            Register(id);
        }
    }

    public void Register(string id) => _entries.TryAdd(id, new Entry());

    public bool IsRegistered(string id) => _entries.ContainsKey(id);

    /// <summary>Records one valid reading. Expiry is evaluated first, so a long silence is never hidden by new data.</summary>
    public IReadOnlyList<TrackerEvent> OnReading(string id, RadarReading reading, DateTimeOffset now)
    {
        List<TrackerEvent> events = Tick(now);
        Entry entry = _entries[id];
        if (entry.Link == LinkState.Offline)
        {
            entry.Link = LinkState.Recovering;
            entry.RecoverStart = now;
        }
        entry.LastValid = now;
        entry.Pose = reading.Pose;
        return events;
    }

    /// <summary>Marks silent radars offline and confirms radars that were stable long enough.</summary>
    public List<TrackerEvent> Tick(DateTimeOffset now)
    {
        var events = new List<TrackerEvent>();
        foreach ((string id, Entry entry) in _entries)
        {
            if (entry.Link != LinkState.Offline && entry.LastValid is { } last && now - last > _settings.OfflineAfter)
            {
                // Only a radar that was counted as online changes the layout; a failed recovery is just a flap.
                bool wasOnline = entry.Link == LinkState.Online;
                entry.Link = LinkState.Offline;
                entry.OfflineTimes.Enqueue(now);
                if (wasOnline)
                {
                    events.Add(new TrackerEvent(id, TrackerEventKind.WentOffline, now));
                }
            }
            else if (entry.Link == LinkState.Recovering && now - entry.RecoverStart >= _settings.RecoverStable)
            {
                entry.Link = LinkState.Online;
                events.Add(new TrackerEvent(id, TrackerEventKind.Recovered, now));
            }
        }
        return events;
    }

    /// <summary>Remembers the pose each radar should report; the sync state follows the Pi's actual pose.</summary>
    public void SetRecommendation(IReadOnlyDictionary<string, RadarPose> expected)
    {
        foreach ((string id, RadarPose pose) in expected)
        {
            if (_entries.TryGetValue(id, out Entry? entry))
            {
                entry.Expected = pose;
            }
        }
    }

    public LinkState GetLink(string id) => _entries[id].Link;

    public RadarPose? GetPose(string id) => _entries[id].Pose;

    public RadarStatus GetStatus(string id, DateTimeOffset now)
    {
        Entry entry = _entries[id];
        SyncState sync = entry.Expected is not { } expected
            ? SyncState.NotRequested
            : entry.Pose == expected ? SyncState.Synced : SyncState.AwaitingSync;
        return new RadarStatus(id, entry.Link, sync, IsUnstable(entry, now), entry.Pose, entry.LastValid);
    }

    public IReadOnlyList<RadarStatus> GetStatuses(DateTimeOffset now) =>
        _entries.Keys.OrderBy(id => id, StringComparer.Ordinal).Select(id => GetStatus(id, now)).ToList();

    private bool IsUnstable(Entry entry, DateTimeOffset now)
    {
        while (entry.OfflineTimes.Count > 0 && now - entry.OfflineTimes.Peek() > _settings.UnstableWindow)
        {
            entry.OfflineTimes.Dequeue();
        }
        return entry.OfflineTimes.Count >= _settings.UnstableOfflineCount;
    }
}
