using RadarCoverageMonitor.Core;

namespace RadarCoverageMonitor.Tests;

public class CoverageMonitorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 19, 8, 0, 0, TimeSpan.Zero);

    private static CoverageMonitor CreateMonitor()
    {
        var settings = new MonitorSettings();
        return new CoverageMonitor(settings, RadarRegistry.CreateDefault(settings));
    }

    private static string Payload(RadarPose pose) => $"{pose.X},{pose.Y},{pose.Theta},90,50,1,8";

    private static readonly Dictionary<string, RadarPose> DefaultPoses = new()
    {
        ["pi1"] = new(0, 0, 90),
        ["pi2"] = new(100, 0, 90),
        ["pi3"] = new(150, 95, 180),
        ["pi4"] = new(-150, 95, 0),
    };

    // Every radar sends one reading per second; `silent` radars stay quiet.
    private static List<TrackerEvent> Run(CoverageMonitor monitor, int fromSecond, int toSecond, params string[] silent)
    {
        var events = new List<TrackerEvent>();
        for (int s = fromSecond; s <= toSecond; s++)
        {
            DateTimeOffset now = T0.AddSeconds(s);
            foreach ((string id, RadarPose pose) in DefaultPoses.Where(p => !silent.Contains(p.Key)))
            {
                events.AddRange(monitor.OnMessage($"radar.{id}.raw", Payload(pose), now).Events);
            }
            events.AddRange(monitor.Tracker.Tick(now));
        }
        return events;
    }

    [Fact]
    public void RejectsUnregisteredAndInvalidMessages()
    {
        CoverageMonitor monitor = CreateMonitor();

        Assert.False(monitor.OnMessage("radar.pi9.raw", "0,0,90,90,50,1,8", T0).Accepted);
        Assert.False(monitor.OnMessage("radar.pi1.raw", "garbage", T0).Accepted);
        Assert.True(monitor.OnMessage("radar.pi1.raw", "0,0,90,90,50,1,8", T0).Accepted);
    }

    [Fact]
    public void AllRadarsBecomeOnlineAndAreIncludedInThePlan()
    {
        CoverageMonitor monitor = CreateMonitor();

        List<TrackerEvent> events = Run(monitor, 0, 10);
        BaselinePlan plan = monitor.Plan(PlanTrigger.Startup);

        Assert.Equal(4, events.Count(e => e.Kind == TrackerEventKind.Recovered));
        Assert.Equal(new[] { "pi1", "pi2", "pi3", "pi4" }, plan.OnlineIds);
        Assert.Equal(1, plan.StateVersion);
        Assert.True(plan.Layout.CoveredCells >= plan.CurrentCoverage.CoveredCells);
    }

    [Fact]
    public void OfflineRadarIsLeftOutAndTheLayoutIsRecomputed()
    {
        CoverageMonitor monitor = CreateMonitor();
        Run(monitor, 0, 10);
        BaselinePlan before = monitor.Plan(PlanTrigger.Startup);

        // pi3 stops sending after second 10; the 5 s limit is passed at second 16.
        List<TrackerEvent> events = Run(monitor, 11, 16, "pi3");
        BaselinePlan after = monitor.Plan(PlanTrigger.Offline);

        TrackerEvent offline = Assert.Single(events);
        Assert.Equal("pi3", offline.RadarId);
        Assert.Equal(TrackerEventKind.WentOffline, offline.Kind);
        Assert.Equal(new[] { "pi1", "pi2", "pi4" }, after.OnlineIds);
        Assert.DoesNotContain("pi3", after.Layout.Layout.Keys);
        Assert.Equal(before.StateVersion + 1, after.StateVersion);
        Assert.True(after.Layout.CoveredCells < before.Layout.CoveredCells);
    }

    [Fact]
    public void RecoveredRadarReturnsAfterTenStableSeconds()
    {
        CoverageMonitor monitor = CreateMonitor();
        Run(monitor, 0, 10);
        Run(monitor, 11, 16, "pi3");

        List<TrackerEvent> events = Run(monitor, 17, 27);

        TrackerEvent recovered = Assert.Single(events);
        Assert.Equal(("pi3", TrackerEventKind.Recovered), (recovered.RadarId, recovered.Kind));
        Assert.Equal(4, monitor.Plan(PlanTrigger.Recovered).OnlineIds.Count);
    }

    [Fact]
    public void AllRadarsOfflineGivesAnEmptyPlanWithZeroCoverage()
    {
        CoverageMonitor monitor = CreateMonitor();

        BaselinePlan plan = monitor.Plan(PlanTrigger.Startup);

        Assert.Empty(plan.OnlineIds);
        Assert.Equal(0, plan.CurrentCoverage.Fraction);
        Assert.Equal(0, plan.Layout.Coverage);
    }

    [Fact]
    public void AddedRadarIsMonitoredAndJoinsThePlanOnceStable()
    {
        CoverageMonitor monitor = CreateMonitor();
        Assert.True(monitor.TryAddBottomRadar("pi5", -100, out string? error), error);

        for (int s = 0; s <= 10; s++)
        {
            monitor.OnMessage("radar.pi5.raw", "-100,0,90,90,50,1,8", T0.AddSeconds(s));
        }

        BaselinePlan plan = monitor.Plan(PlanTrigger.Added);
        Assert.Equal(new[] { "pi5" }, plan.OnlineIds);
        Assert.Equal(new RadarPose(plan.Layout.Layout["pi5"], 0, 90), plan.RecommendedPoses["pi5"]);
    }
}
