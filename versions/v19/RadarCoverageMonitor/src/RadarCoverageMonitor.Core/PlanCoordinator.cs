using System.Diagnostics;

namespace RadarCoverageMonitor.Core;

/// <summary>Sends a plan request (JSON) to the LLM service and returns its JSON reply, or null if there is none.</summary>
public interface IPlanProvider
{
    Task<string?> RequestAsync(string requestJson, CancellationToken cancellationToken);
}

/// <summary>
/// One planning round: show the algorithm's layout at once, ask the LLM, validate whatever comes back
/// and pick the best layout. The algorithm's layout is also the fallback.
/// </summary>
public sealed class PlanCoordinator
{
    // Everything one round learns on the way; turned into a FinalPlan at the end.
    private sealed class Round
    {
        public required BaselinePlan Baseline { get; init; }
        public string? OperatorGoal { get; init; }
        public bool BaselineProvided { get; init; }
        public List<CandidateEvaluation> Evaluations { get; } = new();
        public string? Fallback { get; set; }
        public string? Model { get; set; }
        public TimeSpan? Latency { get; set; }
        public LlmStatus Llm { get; set; } = LlmStatus.NotAsked;
        public string? LlmError { get; set; }
        public IReadOnlyList<Zone> Zones { get; set; } = Array.Empty<Zone>();
        public bool Stale { get; set; }
    }

    private readonly CoverageMonitor _monitor;
    private readonly IPlanProvider? _provider;
    private readonly TimeProvider _time;
    private int _requestCounter;

    public PlanCoordinator(CoverageMonitor monitor, IPlanProvider? provider, TimeProvider? time = null)
    {
        _monitor = monitor;
        _provider = provider;
        _time = time ?? TimeProvider.System;
    }

    /// <param name="onProvisional">Called with the algorithm-only plan before the LLM is asked.</param>
    public async Task<FinalPlan> RunAsync(
        PlanTrigger trigger,
        string? operatorGoal = null,
        Action<FinalPlan>? onProvisional = null,
        CancellationToken cancellationToken = default)
    {
        MonitorSettings settings = _monitor.Settings;
        BaselinePlan baseline = _monitor.Plan(trigger);
        string? goal = string.IsNullOrWhiteSpace(operatorGoal) ? null : operatorGoal.Trim();
        var round = new Round { Baseline = baseline, OperatorGoal = goal, BaselineProvided = settings.IncludeBaselineInRequest };

        CandidateEvaluation algorithm = Evaluate(
            baseline, PlanSource.Algorithm, 0,
            baseline.Layout.Layout.ToDictionary(pair => pair.Key, pair => (double)pair.Value), "algorithm baseline", null);
        round.Evaluations.Add(algorithm);
        onProvisional?.Invoke(Build(round, algorithm, "waiting for the LLM"));

        if (baseline.OnlineIds.Count == 0)
        {
            return Finish(round, algorithm);
        }
        if (_provider is null)
        {
            round.Fallback = "LLM service not configured";
            return Finish(round, algorithm);
        }

        DateTimeOffset now = _time.GetUtcNow();
        string requestId = $"{now:yyyy-MM-ddTHH:mm:ss.fffZ}-{Interlocked.Increment(ref _requestCounter):D4}";
        string requestJson = PlanProtocol.Serialize(_monitor.BuildRequest(baseline, requestId, goal, now));

        PlanReplyDto? reply = null;
        var stopwatch = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(settings.LlmTimeout);
        try
        {
            string? json = await _provider.RequestAsync(requestJson, timeout.Token);
            round.Latency = stopwatch.Elapsed;
            if (!PlanProtocol.TryParseReply(json, out reply, out string? parseError))
            {
                round.Fallback = $"LLM reply malformed: {parseError}";
                round.Llm = LlmStatus.Failed;
                round.LlmError = round.Fallback;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            round.Fallback = $"LLM did not answer within {settings.LlmTimeout.TotalSeconds:0.##} s";
            round.Llm = LlmStatus.TimedOut;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            round.Fallback = $"LLM service unavailable: {exception.Message}";
            round.Llm = LlmStatus.Failed;
            round.LlmError = round.Fallback;
        }

        // State changed while waiting: the answer no longer fits, so the caller must plan again.
        if (_monitor.StateVersion != baseline.StateVersion)
        {
            round.Fallback = "state changed while waiting";
            round.Stale = true;
            return Finish(round, algorithm);
        }

        if (round.Fallback is null && reply is not null)
        {
            round.Model = reply.Model;
            if (reply.RequestId != requestId || reply.StateVersion != baseline.StateVersion)
            {
                round.Fallback = "LLM reply does not match the request";
                round.Llm = LlmStatus.Failed;
                round.LlmError = round.Fallback;
            }
            else if (!string.IsNullOrWhiteSpace(reply.Error))
            {
                round.Fallback = $"LLM error: {reply.Error}";
                round.Llm = LlmStatus.Failed;
                round.LlmError = reply.Error;
            }
            else
            {
                round.Llm = LlmStatus.Answered;
                List<CandidateDto> candidates = (reply.Candidates ?? new List<CandidateDto>()).Take(settings.MaxLlmCandidates).ToList();

                // One zone set (from the first candidate that has any) scores every candidate,
                // so the weighted numbers are comparable.
                if (goal is not null)
                {
                    round.Zones = candidates.Select(c => ZoneParser.Parse(c.Zones)).FirstOrDefault(z => z.Count > 0)
                                  ?? Array.Empty<Zone>();
                }
                double[]? weights = round.Zones.Count > 0 ? ZoneParser.CellWeights(settings.Field, round.Zones) : null;

                int index = 0;
                foreach (CandidateDto candidate in candidates)
                {
                    round.Evaluations.Add(Evaluate(baseline, PlanSource.Llm, ++index, candidate.Layout, candidate.Reason, weights));
                }
                if (weights is not null)
                {
                    round.Evaluations[0] = WithWeighted(round.Evaluations[0], baseline, weights);
                }

                var llm = round.Evaluations.Where(evaluation => evaluation.Source == PlanSource.Llm).ToList();
                if (!llm.Any(evaluation => evaluation.IsValid))
                {
                    string detail = llm.Count == 0
                        ? "the reply had no candidates"
                        : string.Join("; ", llm.SelectMany(evaluation => evaluation.Errors).Distinct().Take(3));
                    round.Fallback = $"no LLM candidate was valid: {detail}";
                }
            }
        }

        CandidateEvaluation chosen = PlanSelector.Choose(round.Evaluations, settings.CoverageTieFraction, settings.SelectByWeightedCoverage)
                                     ?? round.Evaluations[0];
        return Finish(round, chosen);
    }

    private FinalPlan Finish(Round round, CandidateEvaluation chosen)
    {
        FinalPlan plan = Build(round, chosen, round.Fallback);
        if (!round.Stale)
        {
            _monitor.ApplyRecommendation(plan.Poses);
        }
        return plan;
    }

    private static FinalPlan Build(Round round, CandidateEvaluation chosen, string? fallback)
    {
        BaselinePlan baseline = round.Baseline;
        Dictionary<string, int> layout = chosen.Layout is null ? new() : new(chosen.Layout);
        var poses = baseline.Radars
            .Where(radar => layout.ContainsKey(radar.Definition.Id))
            .ToDictionary(radar => radar.Definition.Id, radar => radar.Definition.PoseAt(layout[radar.Definition.Id]));

        return new FinalPlan(
            baseline.StateVersion,
            baseline.Trigger,
            chosen.Source,
            chosen.Source == PlanSource.Llm ? round.Model : null,
            baseline.OnlineIds,
            layout,
            poses,
            chosen.CoveredCells,
            chosen.TotalCells,
            chosen.Movement,
            baseline.CurrentCoverage.Fraction,
            fallback,
            round.Latency,
            round.Stale,
            round.Evaluations.ToList(),
            chosen.WeightedCoverage,
            round.Zones,
            round.OperatorGoal,
            round.BaselineProvided,
            baseline.Layout.Elapsed,
            round.Llm,
            round.LlmError,
            round.Model);
    }

    private CandidateEvaluation Evaluate(
        BaselinePlan baseline,
        PlanSource source,
        int index,
        IReadOnlyDictionary<string, double>? layout,
        string? reason,
        double[]? weights = null)
    {
        MonitorSettings settings = _monitor.Settings;
        ValidationResult validation = LayoutValidator.Validate(baseline.Radars, layout, settings.MinGapCm);
        if (!validation.IsValid || validation.Layout is null)
        {
            return new CandidateEvaluation(source, index, null, false, validation.Errors, 0, settings.Field.CellCount, 0, reason);
        }

        var placements = baseline.Radars.Select(radar => radar.Definition.PlacementAt(validation.Layout[radar.Definition.Id])).ToList();
        CoverageResult coverage = CoverageCalculator.Compute(settings.Field, placements);
        int movement = baseline.Radars.Sum(radar => Math.Abs(validation.Layout[radar.Definition.Id] - radar.CurrentPosition));
        double? weighted = weights is null ? null : CoverageCalculator.ComputeWeighted(settings.Field, placements, weights);
        return new CandidateEvaluation(
            source, index, validation.Layout, true, Array.Empty<string>(), coverage.CoveredCells, coverage.TotalCells, movement, reason, weighted);
    }

    // The algorithm's candidate is evaluated before the zones exist; score it with the same zones afterwards.
    private CandidateEvaluation WithWeighted(CandidateEvaluation evaluation, BaselinePlan baseline, double[] weights)
    {
        if (!evaluation.IsValid || evaluation.Layout is null)
        {
            return evaluation;
        }
        var placements = baseline.Radars.Select(radar => radar.Definition.PlacementAt(evaluation.Layout[radar.Definition.Id]));
        return evaluation with { WeightedCoverage = CoverageCalculator.ComputeWeighted(_monitor.Settings.Field, placements, weights) };
    }
}
