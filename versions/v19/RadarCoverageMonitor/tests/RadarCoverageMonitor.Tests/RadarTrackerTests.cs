using RadarCoverageMonitor.Core;

namespace RadarCoverageMonitor.Tests;

public class RadarTrackerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 19, 8, 0, 0, TimeSpan.Zero);
    private static readonly RadarReading Reading = new(0, 0, 90, 90, 50, 1, 8);

    private static RadarTracker CreateTracker() => new(new MonitorSettings(), new[] { "pi1", "pi2" });

    // One reading per second for the given number of seconds, so the radar becomes stable.
    private static DateTimeOffset BringOnline(RadarTracker tracker, string id, DateTimeOffset start, int seconds = 10)
    {
        for (int s = 0; s <= seconds; s++)
        {
            tracker.OnReading(id, Reading, start.AddSeconds(s));
        }
        return start.AddSeconds(seconds);
    }

    [Fact]
    public void RadarStartsOffline()
    {
        Assert.Equal(LinkState.Offline, CreateTracker().GetLink("pi1"));
    }

    [Fact]
    public void FirstReadingStartsRecoveringNotOnline()
    {
        RadarTracker tracker = CreateTracker();
        tracker.OnReading("pi1", Reading, T0);

        Assert.Equal(LinkState.Recovering, tracker.GetLink("pi1"));
    }

    [Fact]
    public void BecomesOnlineOnlyAfterTenStableSeconds()
    {
        RadarTracker tracker = CreateTracker();
        for (int s = 0; s < 10; s++)
        {
            tracker.OnReading("pi1", Reading, T0.AddSeconds(s));
        }
        Assert.Equal(LinkState.Recovering, tracker.GetLink("pi1"));

        IReadOnlyList<TrackerEvent> events = tracker.OnReading("pi1", Reading, T0.AddSeconds(10));

        Assert.Equal(LinkState.Online, tracker.GetLink("pi1"));
        Assert.Equal(TrackerEventKind.Recovered, Assert.Single(events).Kind);
    }

    [Fact]
    public void RecoveryRaisesOneRecoveredEvent()
    {
        RadarTracker tracker = CreateTracker();
        var events = new List<TrackerEvent>();
        for (int s = 0; s <= 12; s++)
        {
            events.AddRange(tracker.OnReading("pi1", Reading, T0.AddSeconds(s)));
            events.AddRange(tracker.Tick(T0.AddSeconds(s)));
        }

        TrackerEvent recovered = Assert.Single(events);
        Assert.Equal(TrackerEventKind.Recovered, recovered.Kind);
        Assert.Equal("pi1", recovered.RadarId);
    }

    [Fact]
    public void GoesOfflineOnlyAfterMoreThanFiveSeconds()
    {
        RadarTracker tracker = CreateTracker();
        DateTimeOffset last = BringOnline(tracker, "pi1", T0);
        tracker.Tick(last);
        Assert.Equal(LinkState.Online, tracker.GetLink("pi1"));

        Assert.Empty(tracker.Tick(last.AddSeconds(5)));
        Assert.Equal(LinkState.Online, tracker.GetLink("pi1"));

        TrackerEvent offline = Assert.Single(tracker.Tick(last.AddSeconds(5.1)));
        Assert.Equal(TrackerEventKind.WentOffline, offline.Kind);
        Assert.Equal(LinkState.Offline, tracker.GetLink("pi1"));
    }

    [Fact]
    public void DataGapDuringRecoveryRestartsTheConfirmation()
    {
        RadarTracker tracker = CreateTracker();
        tracker.OnReading("pi1", Reading, T0);
        tracker.OnReading("pi1", Reading, T0.AddSeconds(4));

        // Silence for 7 s: the radar drops back to offline without a layout-changing event.
        Assert.Empty(tracker.Tick(T0.AddSeconds(11)));
        Assert.Equal(LinkState.Offline, tracker.GetLink("pi1"));

        tracker.OnReading("pi1", Reading, T0.AddSeconds(12));
        Assert.Equal(LinkState.Recovering, tracker.GetLink("pi1"));
        for (int s = 13; s <= 21; s++)
        {
            tracker.OnReading("pi1", Reading, T0.AddSeconds(s));
        }
        Assert.Equal(LinkState.Recovering, tracker.GetLink("pi1"));

        tracker.OnReading("pi1", Reading, T0.AddSeconds(22));
        Assert.Equal(LinkState.Online, tracker.GetLink("pi1"));
    }

    [Fact]
    public void ReadingAfterLongSilenceStillReportsTheOfflineEvent()
    {
        RadarTracker tracker = CreateTracker();
        DateTimeOffset last = BringOnline(tracker, "pi1", T0);
        tracker.Tick(last);

        IReadOnlyList<TrackerEvent> events = tracker.OnReading("pi1", Reading, last.AddSeconds(20));

        Assert.Equal(TrackerEventKind.WentOffline, Assert.Single(events).Kind);
        Assert.Equal(LinkState.Recovering, tracker.GetLink("pi1"));
    }

    [Fact]
    public void ThreeDropsInOneMinuteMarkTheRadarUnstable()
    {
        RadarTracker tracker = CreateTracker();
        DateTimeOffset now = T0;
        for (int drop = 0; drop < 3; drop++)
        {
            tracker.OnReading("pi1", Reading, now);
            now = now.AddSeconds(6);
            tracker.Tick(now);
            now = now.AddSeconds(1);
        }

        Assert.True(tracker.GetStatus("pi1", now).IsUnstable);
        Assert.False(tracker.GetStatus("pi2", now).IsUnstable);
        Assert.False(tracker.GetStatus("pi1", now.AddMinutes(2)).IsUnstable);
    }

    [Fact]
    public void SyncStateFollowsThePoseReportedByThePi()
    {
        RadarTracker tracker = CreateTracker();
        Assert.Equal(SyncState.NotRequested, tracker.GetStatus("pi1", T0).Sync);

        tracker.OnReading("pi1", Reading, T0);
        tracker.SetRecommendation(new Dictionary<string, RadarPose> { ["pi1"] = new(-50, 0, 90) });
        Assert.Equal(SyncState.AwaitingSync, tracker.GetStatus("pi1", T0).Sync);

        tracker.OnReading("pi1", Reading with { X = -50 }, T0.AddSeconds(1));
        Assert.Equal(SyncState.Synced, tracker.GetStatus("pi1", T0.AddSeconds(1)).Sync);
    }
}
