using System.Text.Json;
using RadarCoverageMonitor.Core;

namespace RadarCoverageMonitor.Tests;

public class PlanCoordinatorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 19, 8, 0, 0, TimeSpan.Zero);

    // A fake LLM service that gets the request JSON and decides what to answer.
    private sealed class FakeProvider : IPlanProvider
    {
        private readonly Func<PlanRequestDto, CancellationToken, Task<string?>> _handler;

        public FakeProvider(Func<PlanRequestDto, CancellationToken, Task<string?>> handler) => _handler = handler;

        public int Calls { get; private set; }

        public Task<string?> RequestAsync(string requestJson, CancellationToken cancellationToken)
        {
            Calls++;
            PlanRequestDto request = JsonSerializer.Deserialize<PlanRequestDto>(requestJson)!;
            return _handler(request, cancellationToken);
        }
    }

    // Only pi1 is online, currently at x = 20 (its best layout needs no movement).
    private static CoverageMonitor MonitorWithPi1(MonitorSettings? settings = null)
    {
        settings ??= new MonitorSettings();
        var monitor = new CoverageMonitor(settings, RadarRegistry.CreateDefault(settings));
        for (int s = 0; s <= 10; s++)
        {
            monitor.OnMessage("radar.pi1.raw", "20,0,90,90,50,1,8", T0.AddSeconds(s));
        }
        return monitor;
    }

    private static string Reply(PlanRequestDto request, Dictionary<string, double> layout) => ReplyAll(request, layout);

    private static string ReplyAll(PlanRequestDto request, params Dictionary<string, double>[] layouts) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["request_id"] = request.RequestId,
            ["state_version"] = request.StateVersion,
            ["model"] = "test-model",
            ["candidates"] = layouts.Select(layout => new Dictionary<string, object?> { ["layout"] = layout, ["reason"] = "test" }),
            ["latency_ms"] = 12,
            ["error"] = null,
        });

    [Fact]
    public async Task WithoutAnLlmServiceTheAlgorithmIsUsed()
    {
        CoverageMonitor monitor = MonitorWithPi1();

        FinalPlan plan = await new PlanCoordinator(monitor, provider: null).RunAsync(PlanTrigger.Startup);

        Assert.Equal(PlanSource.Algorithm, plan.Source);
        Assert.Equal("LLM service not configured", plan.FallbackReason);
        Assert.Equal(20, plan.Layout["pi1"]);
        Assert.False(plan.IsStale);
    }

    [Fact]
    public async Task NoOnlineRadarSkipsTheLlmAndGivesZeroCoverage()
    {
        var settings = new MonitorSettings();
        var monitor = new CoverageMonitor(settings, RadarRegistry.CreateDefault(settings));
        var provider = new FakeProvider((_, _) => Task.FromResult<string?>(null));

        FinalPlan plan = await new PlanCoordinator(monitor, provider).RunAsync(PlanTrigger.Startup);

        Assert.Equal(0, provider.Calls);
        Assert.Empty(plan.Layout);
        Assert.Equal(0, plan.Coverage);
    }

    [Fact]
    public async Task ProvisionalPlanIsShownBeforeTheLlmIsAsked()
    {
        CoverageMonitor monitor = MonitorWithPi1();
        var order = new List<string>();
        var provider = new FakeProvider((request, _) =>
        {
            order.Add("llm");
            return Task.FromResult<string?>(Reply(request, new() { ["pi1"] = 20 }));
        });

        await new PlanCoordinator(monitor, provider).RunAsync(
            PlanTrigger.Offline, onProvisional: plan => order.Add($"provisional:{plan.Source}"));

        Assert.Equal(new[] { "provisional:Algorithm", "llm" }, order);
    }

    [Fact]
    public async Task LlmCandidateWithEqualCoverageAndMoreMovementLosesToTheAlgorithm()
    {
        CoverageMonitor monitor = MonitorWithPi1();
        var provider = new FakeProvider((request, _) => Task.FromResult<string?>(Reply(request, new() { ["pi1"] = 0 })));

        FinalPlan plan = await new PlanCoordinator(monitor, provider).RunAsync(PlanTrigger.Offline);

        Assert.Equal(PlanSource.Algorithm, plan.Source);
        Assert.Null(plan.FallbackReason);
        CandidateEvaluation llm = Assert.Single(plan.Candidates, c => c.Source == PlanSource.Llm);
        Assert.True(llm.IsValid);
        Assert.Equal(20, llm.Movement);
        Assert.Equal(plan.CoveredCells, llm.CoveredCells);
    }

    [Fact]
    public async Task InvalidLlmCandidatesAreRejectedWithTheirReasons()
    {
        CoverageMonitor monitor = MonitorWithPi1();
        var provider = new FakeProvider((request, _) => Task.FromResult<string?>(ReplyAll(
            request,
            new Dictionary<string, double> { ["pi1"] = 500 },
            new Dictionary<string, double> { ["pi1"] = 0, ["pi3"] = 50 })));

        FinalPlan plan = await new PlanCoordinator(monitor, provider).RunAsync(PlanTrigger.Offline);

        Assert.Equal(PlanSource.Algorithm, plan.Source);
        Assert.Contains("no LLM candidate was valid", plan.FallbackReason);
        Assert.Equal(2, plan.Candidates.Count(c => c.Source == PlanSource.Llm && !c.IsValid));
    }

    [Fact]
    public async Task OnlyTheFirstThreeCandidatesAreConsidered()
    {
        CoverageMonitor monitor = MonitorWithPi1();
        var provider = new FakeProvider((request, _) => Task.FromResult<string?>(ReplyAll(
            request,
            Enumerable.Range(0, 5).Select(i => new Dictionary<string, double> { ["pi1"] = i * 10 }).ToArray())));

        FinalPlan plan = await new PlanCoordinator(monitor, provider).RunAsync(PlanTrigger.Offline);

        Assert.Equal(3, plan.Candidates.Count(c => c.Source == PlanSource.Llm));
    }

    [Fact]
    public async Task ASilentLlmFallsBackAfterTheTimeout()
    {
        CoverageMonitor monitor = MonitorWithPi1(new MonitorSettings { LlmTimeout = TimeSpan.FromMilliseconds(150) });
        var provider = new FakeProvider(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return null;
        });

        FinalPlan plan = await new PlanCoordinator(monitor, provider).RunAsync(PlanTrigger.Offline);

        Assert.Equal(PlanSource.Algorithm, plan.Source);
        Assert.Contains("did not answer", plan.FallbackReason);
        Assert.False(plan.IsStale);
    }

    [Fact]
    public async Task ACrashingServiceFallsBackToTheAlgorithm()
    {
        CoverageMonitor monitor = MonitorWithPi1();
        var provider = new FakeProvider((_, _) => throw new InvalidOperationException("no responders"));

        FinalPlan plan = await new PlanCoordinator(monitor, provider).RunAsync(PlanTrigger.Offline);

        Assert.Equal(PlanSource.Algorithm, plan.Source);
        Assert.Contains("LLM service unavailable: no responders", plan.FallbackReason);
    }

    [Theory]
    [InlineData("not json", "malformed")]
    [InlineData("", "malformed")]
    [InlineData("{\"request_id\":\"someone-else\",\"state_version\":1,\"candidates\":[]}", "does not match")]
    public async Task BadRepliesFallBackToTheAlgorithm(string reply, string expectedReason)
    {
        CoverageMonitor monitor = MonitorWithPi1();
        var provider = new FakeProvider((_, _) => Task.FromResult<string?>(reply));

        FinalPlan plan = await new PlanCoordinator(monitor, provider).RunAsync(PlanTrigger.Offline);

        Assert.Equal(PlanSource.Algorithm, plan.Source);
        Assert.Contains(expectedReason, plan.FallbackReason);
    }

    [Fact]
    public async Task AnErrorFromTheServiceIsReported()
    {
        CoverageMonitor monitor = MonitorWithPi1();
        var provider = new FakeProvider((request, _) => Task.FromResult<string?>(JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["request_id"] = request.RequestId,
            ["state_version"] = request.StateVersion,
            ["candidates"] = Array.Empty<object>(),
            ["error"] = "rate limited",
        })));

        FinalPlan plan = await new PlanCoordinator(monitor, provider).RunAsync(PlanTrigger.Offline);

        Assert.Equal("LLM error: rate limited", plan.FallbackReason);
    }

    [Fact]
    public async Task AnAnswerForAnOutdatedStateIsDiscarded()
    {
        CoverageMonitor monitor = MonitorWithPi1();
        var provider = new FakeProvider((request, _) =>
        {
            // A radar event arrives while the LLM is thinking: a newer state version exists.
            monitor.Plan(PlanTrigger.Recovered);
            return Task.FromResult<string?>(Reply(request, new() { ["pi1"] = 20 }));
        });

        FinalPlan plan = await new PlanCoordinator(monitor, provider).RunAsync(PlanTrigger.Offline);

        Assert.True(plan.IsStale);
        Assert.Equal(SyncState.NotRequested, monitor.Tracker.GetStatus("pi1", T0.AddSeconds(11)).Sync);
    }

    [Fact]
    public async Task FinalPlanStartsSyncTracking()
    {
        CoverageMonitor monitor = MonitorWithPi1();
        var provider = new FakeProvider((request, _) => Task.FromResult<string?>(Reply(request, new() { ["pi1"] = 20 })));

        FinalPlan plan = await new PlanCoordinator(monitor, provider).RunAsync(PlanTrigger.Offline);

        // The Pi already reports x = 20, which is the recommendation, so it is synced at once.
        Assert.Equal(SyncState.Synced, monitor.Tracker.GetStatus("pi1", T0.AddSeconds(11)).Sync);
        Assert.Equal(new RadarPose(20, 0, 90), plan.Poses["pi1"]);
    }

    [Fact]
    public async Task EachRoundGetsANewStateVersionAndRequestId()
    {
        CoverageMonitor monitor = MonitorWithPi1();
        var requests = new List<PlanRequestDto>();
        var provider = new FakeProvider((request, _) =>
        {
            requests.Add(request);
            return Task.FromResult<string?>(Reply(request, new() { ["pi1"] = 20 }));
        });
        var coordinator = new PlanCoordinator(monitor, provider);

        FinalPlan first = await coordinator.RunAsync(PlanTrigger.Startup);
        FinalPlan second = await coordinator.RunAsync(PlanTrigger.Offline);

        Assert.Equal(first.StateVersion + 1, second.StateVersion);
        Assert.NotEqual(requests[0].RequestId, requests[1].RequestId);
        Assert.Equal("startup", requests[0].Trigger);
        Assert.Equal("offline", requests[1].Trigger);
    }
}
