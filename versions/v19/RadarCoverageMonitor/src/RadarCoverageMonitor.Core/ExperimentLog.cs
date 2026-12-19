using System.Text.Json;
using System.Text.Json.Serialization;

namespace RadarCoverageMonitor.Core;

public sealed record LoggedCandidate(
    [property: JsonPropertyName("index")] int Index,
    [property: JsonPropertyName("layout")] Dictionary<string, int>? Layout,
    [property: JsonPropertyName("valid")] bool Valid,
    [property: JsonPropertyName("errors")] List<string> Errors,
    [property: JsonPropertyName("coverage")] double Coverage,
    [property: JsonPropertyName("weighted_coverage")] double? WeightedCoverage,
    [property: JsonPropertyName("movement_cm")] int MovementCm,
    [property: JsonPropertyName("reason")] string? Reason);

public sealed record LoggedAlgorithm(
    [property: JsonPropertyName("layout")] Dictionary<string, int>? Layout,
    [property: JsonPropertyName("coverage")] double Coverage,
    [property: JsonPropertyName("weighted_coverage")] double? WeightedCoverage,
    [property: JsonPropertyName("movement_cm")] int MovementCm,
    [property: JsonPropertyName("compute_ms")] double ComputeMs);

public sealed record LoggedLlm(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("model")] string? Model,
    [property: JsonPropertyName("latency_ms")] double? LatencyMs,
    [property: JsonPropertyName("timed_out")] bool TimedOut,
    [property: JsonPropertyName("error")] string? Error,
    [property: JsonPropertyName("candidates")] List<LoggedCandidate> Candidates);

public sealed record LoggedFinal(
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("layout")] Dictionary<string, int> Layout,
    [property: JsonPropertyName("coverage")] double Coverage,
    [property: JsonPropertyName("weighted_coverage")] double? WeightedCoverage,
    [property: JsonPropertyName("movement_cm")] int MovementCm,
    [property: JsonPropertyName("fallback_reason")] string? FallbackReason,
    [property: JsonPropertyName("stale")] bool Stale);

/// <summary>One line of the experiment log: everything about one planning round (spec section 9).</summary>
public sealed record ExperimentRecord(
    [property: JsonPropertyName("time")] string Time,
    [property: JsonPropertyName("state_version")] int StateVersion,
    [property: JsonPropertyName("trigger")] string Trigger,
    [property: JsonPropertyName("online")] List<string> Online,
    [property: JsonPropertyName("operator_goal")] string? OperatorGoal,
    [property: JsonPropertyName("baseline_given_to_llm")] bool BaselineGivenToLlm,
    [property: JsonPropertyName("grid_cm")] int GridCm,
    [property: JsonPropertyName("current_coverage")] double CurrentCoverage,
    [property: JsonPropertyName("zones")] List<double[]> Zones,
    [property: JsonPropertyName("algorithm")] LoggedAlgorithm Algorithm,
    [property: JsonPropertyName("llm")] LoggedLlm Llm,
    [property: JsonPropertyName("final")] LoggedFinal Final)
{
    public static ExperimentRecord From(FinalPlan plan, DateTimeOffset now, int gridCm)
    {
        CandidateEvaluation algorithm = plan.Candidates.First(c => c.Source == PlanSource.Algorithm);
        var llmCandidates = plan.Candidates
            .Where(c => c.Source == PlanSource.Llm)
            .Select(c => new LoggedCandidate(
                c.Index,
                c.Layout is null ? null : new Dictionary<string, int>(c.Layout),
                c.IsValid,
                c.Errors.ToList(),
                c.Coverage,
                c.WeightedCoverage,
                c.Movement,
                c.Reason))
            .ToList();

        return new ExperimentRecord(
            now.ToString("O"),
            plan.StateVersion,
            plan.Trigger.ToString().ToLowerInvariant(),
            plan.OnlineIds.ToList(),
            plan.OperatorGoal,
            plan.BaselineProvided,
            gridCm,
            plan.CurrentCoverage,
            (plan.Zones ?? Array.Empty<Zone>()).Select(z => new[] { z.XMin, z.XMax, z.YMin, z.YMax, z.Weight }).ToList(),
            new LoggedAlgorithm(
                algorithm.Layout is null ? null : new Dictionary<string, int>(algorithm.Layout),
                algorithm.Coverage,
                algorithm.WeightedCoverage,
                algorithm.Movement,
                plan.AlgorithmElapsed.TotalMilliseconds),
            new LoggedLlm(
                plan.Llm.ToString().ToLowerInvariant(),
                plan.LlmModel,
                plan.LlmLatency?.TotalMilliseconds,
                plan.Llm == LlmStatus.TimedOut,
                plan.LlmError,
                llmCandidates),
            new LoggedFinal(
                plan.Source.ToString().ToLowerInvariant(),
                new Dictionary<string, int>(plan.Layout),
                plan.Coverage,
                plan.WeightedCoverage,
                plan.TotalMovement,
                plan.FallbackReason,
                plan.IsStale));
    }
}

/// <summary>Appends one JSON object per line. Safe to call from several threads.</summary>
public sealed class JsonlExperimentLog
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    private readonly object _gate = new();
    private readonly string _directory;

    public JsonlExperimentLog(string directory) => _directory = directory;

    /// <summary>The file for the given day, one file per day: plans-yyyyMMdd.jsonl.</summary>
    public string PathFor(DateTimeOffset when) => Path.Combine(_directory, $"plans-{when.LocalDateTime:yyyyMMdd}.jsonl");

    public string Append(ExperimentRecord record, DateTimeOffset when)
    {
        string line = JsonSerializer.Serialize(record, Options);
        string path = PathFor(when);
        lock (_gate)
        {
            Directory.CreateDirectory(_directory);
            File.AppendAllText(path, line + Environment.NewLine);
        }
        return path;
    }
}
