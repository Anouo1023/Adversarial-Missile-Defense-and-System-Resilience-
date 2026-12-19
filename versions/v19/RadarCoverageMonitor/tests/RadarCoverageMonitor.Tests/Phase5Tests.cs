using System.Text.Json;
using RadarCoverageMonitor.Core;

namespace RadarCoverageMonitor.Tests;

public class ZoneTests
{
    private static readonly Field Field = Field.Default;

    [Fact]
    public void ParsesValidZones()
    {
        IReadOnlyList<Zone> zones = ZoneParser.Parse(new[] { new ZoneDto(new[] { -150.0, 0 }, new[] { 75.0, 150 }, 3) });

        Assert.Equal(new Zone(-150, 0, 75, 150, 3), Assert.Single(zones));
    }

    [Theory]
    [InlineData(new[] { 0.0 }, new[] { 0.0, 10 }, 1)]
    [InlineData(new[] { 0.0, 10 }, new[] { 0.0, 10, 20 }, 1)]
    [InlineData(new[] { 10.0, 10 }, new[] { 0.0, 10 }, 1)]
    [InlineData(new[] { 10.0, 0 }, new[] { 0.0, 10 }, 1)]
    [InlineData(new[] { 0.0, 10 }, new[] { 5.0, 5 }, 1)]
    [InlineData(new[] { 0.0, 10 }, new[] { 0.0, 10 }, 0)]
    [InlineData(new[] { 0.0, 10 }, new[] { 0.0, 10 }, -2)]
    [InlineData(new[] { 0.0, 10 }, new[] { 0.0, 10 }, 101)]
    [InlineData(new[] { 0.0, double.NaN }, new[] { 0.0, 10 }, 1)]
    [InlineData(new[] { 0.0, 10 }, new[] { 0.0, 10 }, double.PositiveInfinity)]
    public void DropsMalformedZones(double[] x, double[] y, double weight)
    {
        Assert.Empty(ZoneParser.Parse(new[] { new ZoneDto(x, y, weight) }));
    }

    [Fact]
    public void MissingCoordinatesAndNullListAreIgnored()
    {
        Assert.Empty(ZoneParser.Parse(null));
        Assert.Empty(ZoneParser.Parse(new[] { new ZoneDto(null, new[] { 0.0, 1 }, 2) }));
    }

    [Fact]
    public void CellsOutsideEveryZoneWeighOne()
    {
        double[] weights = ZoneParser.CellWeights(Field, new[] { new Zone(-150, -100, 100, 150, 5) });

        Assert.Equal(1800, weights.Length);
        Assert.Equal(5, weights[27 * 60 + 0]);   // x -147.5, y 137.5 is inside
        Assert.Equal(1, weights[0]);             // x -147.5, y 2.5 is outside
        Assert.Equal(1, weights[27 * 60 + 59]);  // x 147.5, y 137.5 is outside
    }

    [Fact]
    public void OverlappingZonesUseTheLargestWeight()
    {
        double[] weights = ZoneParser.CellWeights(Field, new[] { new Zone(-150, 0, 0, 150, 2), new Zone(-50, 50, 0, 150, 7) });

        Assert.Equal(7, weights[0 * 60 + 29]);   // x -2.5 lies in both
        Assert.Equal(2, weights[0 * 60 + 0]);    // only in the first
    }

    [Fact]
    public void ZoneWeightBelowOneLowersThoseCells()
    {
        double[] weights = ZoneParser.CellWeights(Field, new[] { new Zone(-150, 0, 0, 150, 0.25) });

        Assert.Equal(0.25, weights[0]);
        Assert.Equal(1, weights[59]);
    }
}

public class WeightedCoverageTests
{
    private static readonly Field Field = Field.Default;
    private static readonly Placement[] BottomRadar = { new(0, 0, 90, 100) };

    [Fact]
    public void WithoutZonesTheWeightedNumberEqualsThePlainOne()
    {
        double[] weights = ZoneParser.CellWeights(Field, Array.Empty<Zone>());

        double weighted = CoverageCalculator.ComputeWeighted(Field, BottomRadar, weights);

        Assert.Equal(CoverageCalculator.Compute(Field, BottomRadar).Fraction, weighted, 12);
    }

    [Fact]
    public void AHeavyZoneNobodyWatchesLowersTheWeightedCoverage()
    {
        double[] weights = ZoneParser.CellWeights(Field, new[] { new Zone(-150, -100, 100, 150, 10) });

        double weighted = CoverageCalculator.ComputeWeighted(Field, BottomRadar, weights);

        Assert.True(weighted < CoverageCalculator.Compute(Field, BottomRadar).Fraction);
    }

    [Fact]
    public void AHeavyZoneThatIsWatchedRaisesTheWeightedCoverage()
    {
        double[] weights = ZoneParser.CellWeights(Field, new[] { new Zone(-50, 50, 0, 50, 10) });

        double weighted = CoverageCalculator.ComputeWeighted(Field, BottomRadar, weights);

        Assert.True(weighted > CoverageCalculator.Compute(Field, BottomRadar).Fraction);
    }

    [Fact]
    public void NoRadarMeansZero()
    {
        Assert.Equal(0, CoverageCalculator.ComputeWeighted(Field, Array.Empty<Placement>(), ZoneParser.CellWeights(Field, Array.Empty<Zone>())));
    }
}

public class WeightedSelectionTests
{
    private static CandidateEvaluation Candidate(PlanSource source, int index, int cells, double weighted, int movement) =>
        new(source, index, new Dictionary<string, int>(), true, Array.Empty<string>(), cells, 1800, movement, null, weighted);

    [Fact]
    public void PlainSelectionIgnoresTheWeightedNumber()
    {
        var chosen = PlanSelector.Choose(new[]
        {
            Candidate(PlanSource.Algorithm, 0, 1400, 0.60, 0),
            Candidate(PlanSource.Llm, 1, 1300, 0.80, 50),
        }, 0.005, useWeighted: false);

        Assert.Equal(PlanSource.Algorithm, chosen!.Source);
    }

    [Fact]
    public void WeightedSelectionFollowsTheWeightedNumber()
    {
        var chosen = PlanSelector.Choose(new[]
        {
            Candidate(PlanSource.Algorithm, 0, 1400, 0.60, 0),
            Candidate(PlanSource.Llm, 1, 1300, 0.80, 50),
        }, 0.005, useWeighted: true);

        Assert.Equal(PlanSource.Llm, chosen!.Source);
    }

    [Fact]
    public void WeightedTiesStillPreferLessMovement()
    {
        var chosen = PlanSelector.Choose(new[]
        {
            Candidate(PlanSource.Algorithm, 0, 1400, 0.700, 0),
            Candidate(PlanSource.Llm, 1, 1300, 0.703, 50),
        }, 0.005, useWeighted: true);

        Assert.Equal(PlanSource.Algorithm, chosen!.Source);
    }

    [Fact]
    public void CandidatesWithoutAWeightedNumberFallBackToThePlainCoverage()
    {
        var plain = new CandidateEvaluation(PlanSource.Algorithm, 0, new Dictionary<string, int>(), true, Array.Empty<string>(), 900, 1800, 0, null);

        var chosen = PlanSelector.Choose(new[] { plain }, 0.005, useWeighted: true);

        Assert.Same(plain, chosen);
    }
}

public class ExperimentLogTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 19, 8, 0, 0, TimeSpan.Zero);

    private sealed class FakeProvider : IPlanProvider
    {
        private readonly Func<PlanRequestDto, string?> _answer;
        public FakeProvider(Func<PlanRequestDto, string?> answer) => _answer = answer;

        public Task<string?> RequestAsync(string requestJson, CancellationToken cancellationToken) =>
            Task.FromResult(_answer(JsonSerializer.Deserialize<PlanRequestDto>(requestJson)!));
    }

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

    private static string Reply(PlanRequestDto request, object candidates) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["request_id"] = request.RequestId,
            ["state_version"] = request.StateVersion,
            ["model"] = "test-model",
            ["candidates"] = candidates,
            ["error"] = null,
        });

    private static object Candidate(int position, params object[] zones) => new Dictionary<string, object?>
    {
        ["layout"] = new Dictionary<string, double> { ["pi1"] = position },
        ["zones"] = zones,
        ["reason"] = "r",
    };

    private static object Zone(double x0, double x1, double y0, double y1, double w) =>
        new Dictionary<string, object> { ["x"] = new[] { x0, x1 }, ["y"] = new[] { y0, y1 }, ["w"] = w };

    private static string TempDirectory() => Path.Combine(Path.GetTempPath(), "rcm-test-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ZonesFromTheLlmScoreEveryCandidateIncludingTheAlgorithm()
    {
        CoverageMonitor monitor = MonitorWithPi1();
        var provider = new FakeProvider(request => Reply(request, new[] { Candidate(50, Zone(50, 150, 0, 100, 10)) }));

        FinalPlan plan = await new PlanCoordinator(monitor, provider).RunAsync(PlanTrigger.Operator, "protect the right side");

        Assert.Equal("protect the right side", plan.OperatorGoal);
        Assert.Single(plan.Zones!);
        Assert.All(plan.Candidates, c => Assert.NotNull(c.WeightedCoverage));
        CandidateEvaluation llm = Assert.Single(plan.Candidates, c => c.Source == PlanSource.Llm);
        CandidateEvaluation algorithm = Assert.Single(plan.Candidates, c => c.Source == PlanSource.Algorithm);
        Assert.True(llm.WeightedCoverage > algorithm.WeightedCoverage);
        Assert.Equal(llm.CoveredCells, algorithm.CoveredCells);
    }

    [Fact]
    public async Task ByDefaultTheWeightedNumberIsOnlyShownNotUsedForTheChoice()
    {
        CoverageMonitor monitor = MonitorWithPi1();
        var provider = new FakeProvider(request => Reply(request, new[] { Candidate(50, Zone(50, 150, 0, 100, 10)) }));

        FinalPlan plan = await new PlanCoordinator(monitor, provider).RunAsync(PlanTrigger.Operator, "protect the right side");

        Assert.Equal(PlanSource.Algorithm, plan.Source);
    }

    [Fact]
    public async Task WeightedSelectionLetsAnLlmThatFollowsTheGoalWin()
    {
        CoverageMonitor monitor = MonitorWithPi1(new MonitorSettings { SelectByWeightedCoverage = true });
        var provider = new FakeProvider(request => Reply(request, new[] { Candidate(50, Zone(50, 150, 0, 100, 10)) }));

        FinalPlan plan = await new PlanCoordinator(monitor, provider).RunAsync(PlanTrigger.Operator, "protect the right side");

        Assert.Equal(PlanSource.Llm, plan.Source);
        Assert.Equal(50, plan.Layout["pi1"]);
        Assert.Equal("test-model", plan.Model);
    }

    [Fact]
    public async Task ZonesAreIgnoredWithoutAnOperatorGoal()
    {
        CoverageMonitor monitor = MonitorWithPi1();
        var provider = new FakeProvider(request => Reply(request, new[] { Candidate(50, Zone(50, 150, 0, 100, 10)) }));

        FinalPlan plan = await new PlanCoordinator(monitor, provider).RunAsync(PlanTrigger.Offline);

        Assert.Empty(plan.Zones!);
        Assert.All(plan.Candidates, c => Assert.Null(c.WeightedCoverage));
    }

    [Fact]
    public async Task RecordHasTheFieldsOfSpecSectionNine()
    {
        CoverageMonitor monitor = MonitorWithPi1(new MonitorSettings { IncludeBaselineInRequest = false });
        var provider = new FakeProvider(request => Reply(request, new[] { Candidate(0), Candidate(500) }));
        FinalPlan plan = await new PlanCoordinator(monitor, provider).RunAsync(PlanTrigger.Offline);

        ExperimentRecord record = ExperimentRecord.From(plan, T0, 5);
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(record));
        JsonElement root = document.RootElement;

        Assert.Equal("offline", root.GetProperty("trigger").GetString());
        Assert.Equal(plan.StateVersion, root.GetProperty("state_version").GetInt32());
        Assert.Equal("pi1", root.GetProperty("online")[0].GetString());
        Assert.False(root.GetProperty("baseline_given_to_llm").GetBoolean());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("operator_goal").ValueKind);
        Assert.Equal(20, root.GetProperty("algorithm").GetProperty("layout").GetProperty("pi1").GetInt32());
        Assert.True(root.GetProperty("algorithm").GetProperty("compute_ms").GetDouble() >= 0);

        JsonElement llm = root.GetProperty("llm");
        Assert.Equal("answered", llm.GetProperty("status").GetString());
        Assert.Equal("test-model", llm.GetProperty("model").GetString());
        Assert.False(llm.GetProperty("timed_out").GetBoolean());
        Assert.True(llm.GetProperty("latency_ms").GetDouble() >= 0);
        Assert.Equal(2, llm.GetProperty("candidates").GetArrayLength());
        Assert.True(llm.GetProperty("candidates")[0].GetProperty("valid").GetBoolean());
        Assert.False(llm.GetProperty("candidates")[1].GetProperty("valid").GetBoolean());
        Assert.Contains("outside its rail", llm.GetProperty("candidates")[1].GetProperty("errors")[0].GetString());

        JsonElement final = root.GetProperty("final");
        Assert.Equal("algorithm", final.GetProperty("source").GetString());
        Assert.Equal(20, final.GetProperty("layout").GetProperty("pi1").GetInt32());
        Assert.False(final.GetProperty("stale").GetBoolean());
    }

    [Fact]
    public async Task ATimedOutRoundIsLoggedAsSuch()
    {
        CoverageMonitor monitor = MonitorWithPi1(new MonitorSettings { LlmTimeout = TimeSpan.FromMilliseconds(100) });
        var provider = new SilentProvider();
        FinalPlan plan = await new PlanCoordinator(monitor, provider).RunAsync(PlanTrigger.Offline);

        ExperimentRecord record = ExperimentRecord.From(plan, T0, 5);

        Assert.Equal("timedout", record.Llm.Status);
        Assert.True(record.Llm.TimedOut);
        Assert.Empty(record.Llm.Candidates);
        Assert.Contains("did not answer", record.Final.FallbackReason);
    }

    private sealed class SilentProvider : IPlanProvider
    {
        public async Task<string?> RequestAsync(string requestJson, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return null;
        }
    }

    [Fact]
    public async Task WithoutAServiceTheLlmIsLoggedAsNotAsked()
    {
        FinalPlan plan = await new PlanCoordinator(MonitorWithPi1(), provider: null).RunAsync(PlanTrigger.Startup);

        Assert.Equal("notasked", ExperimentRecord.From(plan, T0, 5).Llm.Status);
    }

    [Fact]
    public async Task AppendWritesOneParsableLinePerRound()
    {
        string directory = TempDirectory();
        try
        {
            var log = new JsonlExperimentLog(directory);
            FinalPlan plan = await new PlanCoordinator(MonitorWithPi1(), provider: null).RunAsync(PlanTrigger.Startup);

            string path = log.Append(ExperimentRecord.From(plan, T0, 5), T0);
            log.Append(ExperimentRecord.From(plan, T0, 5), T0);

            string[] lines = File.ReadAllLines(path);
            Assert.Equal(2, lines.Length);
            Assert.All(lines, line => Assert.Equal("startup", JsonDocument.Parse(line).RootElement.GetProperty("trigger").GetString()));
            Assert.Equal($"plans-{T0.LocalDateTime:yyyyMMdd}.jsonl", Path.GetFileName(path));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    [Fact]
    public async Task ParallelAppendsNeverInterleaveLines()
    {
        string directory = TempDirectory();
        try
        {
            var log = new JsonlExperimentLog(directory);
            FinalPlan plan = await new PlanCoordinator(MonitorWithPi1(), provider: null).RunAsync(PlanTrigger.Startup);
            ExperimentRecord record = ExperimentRecord.From(plan, T0, 5);

            Parallel.For(0, 60, _ => log.Append(record, T0));

            string[] lines = File.ReadAllLines(log.PathFor(T0));
            Assert.Equal(60, lines.Length);
            Assert.All(lines, line => JsonDocument.Parse(line));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }
}
