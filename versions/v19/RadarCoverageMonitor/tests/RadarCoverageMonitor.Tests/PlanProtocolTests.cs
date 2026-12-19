using System.Text.Json;
using RadarCoverageMonitor.Core;

namespace RadarCoverageMonitor.Tests;

public class PlanProtocolTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 19, 8, 0, 0, TimeSpan.Zero);

    private static (CoverageMonitor Monitor, BaselinePlan Plan) OnlineMonitor()
    {
        var settings = new MonitorSettings();
        var monitor = new CoverageMonitor(settings, RadarRegistry.CreateDefault(settings));
        for (int s = 0; s <= 10; s++)
        {
            foreach (string line in new[] { "radar.pi1.raw|0,0,90", "radar.pi2.raw|100,0,90", "radar.pi4.raw|-150,95,0" })
            {
                string[] parts = line.Split('|');
                monitor.OnMessage(parts[0], parts[1] + ",90,50,1,8", T0.AddSeconds(s));
            }
        }
        return (monitor, monitor.Plan(PlanTrigger.Offline));
    }

    [Fact]
    public void RequestMatchesTheSharedSampleUsedByThePythonService()
    {
        (CoverageMonitor monitor, BaselinePlan plan) = OnlineMonitor();

        string json = PlanProtocol.Serialize(monitor.BuildRequest(plan, "sample-request-1", "protect the upper left", T0.AddSeconds(10)));
        string path = Path.Combine(AppContext.BaseDirectory, "shared-test-data", "sample-request.json");

        using JsonDocument actual = JsonDocument.Parse(json);
        using JsonDocument expected = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(Canonical(expected.RootElement), Canonical(actual.RootElement));
    }

    // Re-serialising without whitespace makes the two documents comparable as text.
    private static string Canonical(JsonElement element) => JsonSerializer.Serialize(element);

    [Fact]
    public void RequestMatchesTheAgreedJsonShape()
    {
        (CoverageMonitor monitor, BaselinePlan plan) = OnlineMonitor();

        string json = PlanProtocol.Serialize(monitor.BuildRequest(plan, "req-1", "protect the upper left", T0.AddSeconds(10)));
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;

        Assert.Equal("req-1", root.GetProperty("request_id").GetString());
        Assert.Equal(plan.StateVersion, root.GetProperty("state_version").GetInt32());
        Assert.Equal("offline", root.GetProperty("trigger").GetString());
        Assert.Equal(5, root.GetProperty("field").GetProperty("grid_cm").GetInt32());
        Assert.Equal(-150, root.GetProperty("field").GetProperty("x_min").GetInt32());
        Assert.Equal(30, root.GetProperty("min_gap_cm").GetInt32());
        Assert.Equal("protect the upper left", root.GetProperty("operator_goal").GetString());
        Assert.True(root.GetProperty("baseline").GetProperty("layout").TryGetProperty("pi1", out _));
    }

    [Fact]
    public void RequestListsEveryRadarIncludingOfflineOnes()
    {
        (CoverageMonitor monitor, BaselinePlan plan) = OnlineMonitor();

        using JsonDocument document = JsonDocument.Parse(
            PlanProtocol.Serialize(monitor.BuildRequest(plan, "req-1", null, T0.AddSeconds(10))));
        JsonElement radars = document.RootElement.GetProperty("radars");

        Assert.Equal(4, radars.GetArrayLength());
        JsonElement pi3 = radars.EnumerateArray().Single(r => r.GetProperty("id").GetString() == "pi3");
        Assert.False(pi3.GetProperty("online").GetBoolean());
        Assert.Equal("y", pi3.GetProperty("rail").GetProperty("axis").GetString());
        Assert.Equal(150, pi3.GetProperty("rail").GetProperty("fixed").GetInt32());
        Assert.Equal(180, pi3.GetProperty("theta").GetInt32());
        Assert.Equal(100, pi3.GetProperty("radius").GetInt32());
        JsonElement pi1 = radars.EnumerateArray().Single(r => r.GetProperty("id").GetString() == "pi1");
        Assert.True(pi1.GetProperty("online").GetBoolean());
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("operator_goal").ValueKind);
    }

    [Fact]
    public void BaselineIsLeftOutWhenTheExperimentDisablesIt()
    {
        var settings = new MonitorSettings { IncludeBaselineInRequest = false };
        var monitor = new CoverageMonitor(settings, RadarRegistry.CreateDefault(settings));
        BaselinePlan plan = monitor.Plan(PlanTrigger.Startup);

        using JsonDocument document = JsonDocument.Parse(PlanProtocol.Serialize(monitor.BuildRequest(plan, "r", null, T0)));

        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("baseline").ValueKind);
    }

    [Fact]
    public void ParsesAReplyWithCandidatesAndZones()
    {
        const string json = """
            {"request_id":"r1","state_version":7,"model":"gpt-6-luna",
             "candidates":[{"layout":{"pi1":-100,"pi2":50.0},"zones":[{"x":[-150,0],"y":[75,150],"w":3}],"reason":"left"}],
             "latency_ms":8200,"error":null}
            """;

        Assert.True(PlanProtocol.TryParseReply(json, out PlanReplyDto? reply, out string? error), error);

        Assert.Equal("r1", reply!.RequestId);
        Assert.Equal(7, reply.StateVersion);
        Assert.Equal("gpt-6-luna", reply.Model);
        CandidateDto candidate = Assert.Single(reply.Candidates!);
        Assert.Equal(-100, candidate.Layout!["pi1"]);
        Assert.Equal(3, candidate.Zones![0].W);
        Assert.Equal("left", candidate.Reason);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[1,2]")]
    public void RejectsMalformedReplies(string json)
    {
        Assert.False(PlanProtocol.TryParseReply(json, out PlanReplyDto? reply, out string? error));
        Assert.Null(reply);
        Assert.NotNull(error);
    }

    [Fact]
    public void ResultDtoCarriesTheFinalLayoutAndPoses()
    {
        var plan = new FinalPlan(
            3, PlanTrigger.Offline, PlanSource.Algorithm, null, new[] { "pi1" },
            new Dictionary<string, int> { ["pi1"] = -50 },
            new Dictionary<string, RadarPose> { ["pi1"] = new(-50, 0, 90) },
            630, 1800, 50, 0.3, "LLM did not answer", null, false, Array.Empty<CandidateEvaluation>());

        using JsonDocument document = JsonDocument.Parse(PlanProtocol.Serialize(PlanProtocol.ToResult(plan, 5)));
        JsonElement root = document.RootElement;

        Assert.Equal("algorithm", root.GetProperty("source").GetString());
        Assert.Equal("LLM did not answer", root.GetProperty("fallback_reason").GetString());
        Assert.Equal(-50, root.GetProperty("layout").GetProperty("pi1").GetInt32());
        Assert.Equal(90, root.GetProperty("poses").GetProperty("pi1").GetProperty("theta").GetInt32());
        Assert.Equal(50, root.GetProperty("total_movement_cm").GetInt32());
        Assert.Equal(0.35, root.GetProperty("coverage").GetDouble(), 3);
    }
}
