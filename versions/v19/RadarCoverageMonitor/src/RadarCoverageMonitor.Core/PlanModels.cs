namespace RadarCoverageMonitor.Core;

public enum PlanSource
{
    Algorithm,
    Llm,
}

public enum LlmStatus
{
    /// <summary>The LLM was not asked (no radar online, or no service configured).</summary>
    NotAsked,
    Answered,
    TimedOut,
    Failed,
}

/// <summary>One candidate after validation, with coverage recomputed by C# (never the LLM's own number).</summary>
public sealed record CandidateEvaluation(
    PlanSource Source,
    int Index,
    IReadOnlyDictionary<string, int>? Layout,
    bool IsValid,
    IReadOnlyList<string> Errors,
    int CoveredCells,
    int TotalCells,
    int Movement,
    string? Reason,
    double? WeightedCoverage = null)
{
    public double Coverage => TotalCells == 0 ? 0 : (double)CoveredCells / TotalCells;
}

public sealed record FinalPlan(
    int StateVersion,
    PlanTrigger Trigger,
    PlanSource Source,
    string? Model,
    IReadOnlyList<string> OnlineIds,
    IReadOnlyDictionary<string, int> Layout,
    IReadOnlyDictionary<string, RadarPose> Poses,
    int CoveredCells,
    int TotalCells,
    int TotalMovement,
    double CurrentCoverage,
    string? FallbackReason,
    TimeSpan? LlmLatency,
    bool IsStale,
    IReadOnlyList<CandidateEvaluation> Candidates,
    double? WeightedCoverage = null,
    IReadOnlyList<Zone>? Zones = null,
    string? OperatorGoal = null,
    bool BaselineProvided = false,
    TimeSpan AlgorithmElapsed = default,
    LlmStatus Llm = LlmStatus.NotAsked,
    string? LlmError = null,
    string? LlmModel = null)
{
    public double Coverage => TotalCells == 0 ? 0 : (double)CoveredCells / TotalCells;
}

public sealed record ValidationResult(IReadOnlyDictionary<string, int>? Layout, IReadOnlyList<string> Errors)
{
    public bool IsValid => Errors.Count == 0;
}

public static class LayoutValidator
{
    /// <summary>
    /// A layout must give every online radar one whole-centimetre position on its own rail, name no other radar,
    /// and keep radars on the same rail at least <paramref name="minGapCm"/> apart.
    /// </summary>
    public static ValidationResult Validate(
        IReadOnlyList<OptimizerRadar> onlineRadars, IReadOnlyDictionary<string, double>? layout, int minGapCm)
    {
        if (layout is null)
        {
            return new ValidationResult(null, new[] { "layout is missing" });
        }

        var errors = new List<string>();
        var radars = onlineRadars.ToDictionary(radar => radar.Definition.Id);
        var positions = new Dictionary<string, int>();

        foreach ((string id, double value) in layout)
        {
            if (!radars.TryGetValue(id, out OptimizerRadar? radar))
            {
                errors.Add($"'{id}' is not an online radar");
                continue;
            }
            if (!double.IsFinite(value) || value != Math.Floor(value))
            {
                errors.Add($"{id}: position must be a whole number of cm");
                continue;
            }
            if (value < radar.Definition.Min || value > radar.Definition.Max)
            {
                errors.Add($"{id}: position {value} is outside its rail ({radar.Definition.Min} to {radar.Definition.Max})");
                continue;
            }
            positions[id] = (int)value;
        }

        foreach (string id in radars.Keys.Where(id => !layout.ContainsKey(id)))
        {
            errors.Add($"{id}: no position given");
        }

        var placed = positions.Keys.OrderBy(id => id, StringComparer.Ordinal).ToList();
        for (int a = 0; a < placed.Count; a++)
        {
            for (int b = a + 1; b < placed.Count; b++)
            {
                if (radars[placed[a]].Definition.SameRail(radars[placed[b]].Definition)
                    && Math.Abs(positions[placed[a]] - positions[placed[b]]) < minGapCm)
                {
                    errors.Add($"{placed[a]} and {placed[b]} are closer than {minGapCm} cm");
                }
            }
        }

        return new ValidationResult(errors.Count == 0 ? positions : null, errors);
    }
}

public static class PlanSelector
{
    /// <summary>
    /// Highest coverage wins. Layouts whose coverage is within the tie fraction of the best count as equal,
    /// and among them the one needing the least total movement wins. With <paramref name="useWeighted"/>
    /// the zone-weighted coverage replaces the plain one (candidates without it fall back to the plain value).
    /// </summary>
    public static CandidateEvaluation? Choose(
        IReadOnlyList<CandidateEvaluation> evaluations, double tieFraction, bool useWeighted = false)
    {
        var valid = evaluations.Where(evaluation => evaluation.IsValid).ToList();
        if (valid.Count == 0)
        {
            return null;
        }

        if (useWeighted)
        {
            double Metric(CandidateEvaluation e) => e.WeightedCoverage ?? e.Coverage;
            double bestWeighted = valid.Max(Metric);
            return valid
                .Where(e => bestWeighted - Metric(e) < tieFraction)
                .OrderBy(e => e.Movement)
                .ThenByDescending(Metric)
                .ThenBy(e => e.Source)
                .ThenBy(e => e.Index)
                .First();
        }

        int best = valid.Max(evaluation => evaluation.CoveredCells);
        return valid
            .Where(evaluation => (best - evaluation.CoveredCells) / (double)evaluation.TotalCells < tieFraction
                                 || evaluation.CoveredCells == best)
            .OrderBy(evaluation => evaluation.Movement)
            .ThenByDescending(evaluation => evaluation.CoveredCells)
            .ThenBy(evaluation => evaluation.Source)
            .ThenBy(evaluation => evaluation.Index)
            .First();
    }
}
