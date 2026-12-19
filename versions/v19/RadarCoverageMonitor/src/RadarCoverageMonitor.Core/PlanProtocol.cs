using System.Text.Json;
using System.Text.Json.Serialization;

namespace RadarCoverageMonitor.Core;

public sealed record FieldDto(
    [property: JsonPropertyName("x_min")] int XMin,
    [property: JsonPropertyName("x_max")] int XMax,
    [property: JsonPropertyName("y_min")] int YMin,
    [property: JsonPropertyName("y_max")] int YMax,
    [property: JsonPropertyName("grid_cm")] int GridCm);

public sealed record RailDto(
    [property: JsonPropertyName("axis")] string Axis,
    [property: JsonPropertyName("fixed")] int Fixed,
    [property: JsonPropertyName("min")] int Min,
    [property: JsonPropertyName("max")] int Max);

public sealed record PointDto(
    [property: JsonPropertyName("x")] int X,
    [property: JsonPropertyName("y")] int Y);

public sealed record RadarDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("online")] bool Online,
    [property: JsonPropertyName("unstable")] bool Unstable,
    [property: JsonPropertyName("rail")] RailDto Rail,
    [property: JsonPropertyName("theta")] int Theta,
    [property: JsonPropertyName("radius")] int Radius,
    [property: JsonPropertyName("current")] PointDto Current);

public sealed record BaselineDto(
    [property: JsonPropertyName("layout")] Dictionary<string, int> Layout,
    [property: JsonPropertyName("coverage")] double Coverage);

public sealed record PlanRequestDto(
    [property: JsonPropertyName("request_id")] string RequestId,
    [property: JsonPropertyName("state_version")] int StateVersion,
    [property: JsonPropertyName("trigger")] string Trigger,
    [property: JsonPropertyName("field")] FieldDto Field,
    [property: JsonPropertyName("min_gap_cm")] int MinGapCm,
    [property: JsonPropertyName("radars")] List<RadarDto> Radars,
    [property: JsonPropertyName("operator_goal")] string? OperatorGoal,
    [property: JsonPropertyName("baseline")] BaselineDto? Baseline);

public sealed record ZoneDto(
    [property: JsonPropertyName("x")] double[]? X,
    [property: JsonPropertyName("y")] double[]? Y,
    [property: JsonPropertyName("w")] double W);

public sealed record CandidateDto(
    [property: JsonPropertyName("layout")] Dictionary<string, double>? Layout,
    [property: JsonPropertyName("zones")] List<ZoneDto>? Zones,
    [property: JsonPropertyName("reason")] string? Reason);

public sealed record PlanReplyDto(
    [property: JsonPropertyName("request_id")] string? RequestId,
    [property: JsonPropertyName("state_version")] int StateVersion,
    [property: JsonPropertyName("model")] string? Model,
    [property: JsonPropertyName("candidates")] List<CandidateDto>? Candidates,
    [property: JsonPropertyName("latency_ms")] double? LatencyMs,
    [property: JsonPropertyName("error")] string? Error);

public sealed record PoseDto(
    [property: JsonPropertyName("x")] int X,
    [property: JsonPropertyName("y")] int Y,
    [property: JsonPropertyName("theta")] int Theta);

/// <summary>The final recommendation published on coverage.plan.result.</summary>
public sealed record PlanResultDto(
    [property: JsonPropertyName("state_version")] int StateVersion,
    [property: JsonPropertyName("trigger")] string Trigger,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("model")] string? Model,
    [property: JsonPropertyName("fallback_reason")] string? FallbackReason,
    [property: JsonPropertyName("online")] List<string> Online,
    [property: JsonPropertyName("layout")] Dictionary<string, int> Layout,
    [property: JsonPropertyName("poses")] Dictionary<string, PoseDto> Poses,
    [property: JsonPropertyName("coverage")] double Coverage,
    [property: JsonPropertyName("weighted_coverage")] double? WeightedCoverage,
    [property: JsonPropertyName("current_coverage")] double CurrentCoverage,
    [property: JsonPropertyName("total_movement_cm")] int TotalMovementCm,
    [property: JsonPropertyName("grid_cm")] int GridCm,
    [property: JsonPropertyName("operator_goal")] string? OperatorGoal = null);

public static class PlanProtocol
{
    public const string RequestSubject = "coverage.plan.request";
    public const string ResultSubject = "coverage.plan.result";

    private static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static bool TryParseReply(string? json, out PlanReplyDto? reply, out string? error)
    {
        reply = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "empty reply";
            return false;
        }
        try
        {
            reply = JsonSerializer.Deserialize<PlanReplyDto>(json, Options);
        }
        catch (JsonException exception)
        {
            error = exception.Message;
            return false;
        }

        error = reply is null ? "reply is not a JSON object" : null;
        return reply is not null;
    }

    public static PlanResultDto ToResult(FinalPlan plan, int gridCm) => new(
        plan.StateVersion,
        plan.Trigger.ToString().ToLowerInvariant(),
        plan.Source.ToString().ToLowerInvariant(),
        plan.Model,
        plan.FallbackReason,
        plan.OnlineIds.ToList(),
        new Dictionary<string, int>(plan.Layout),
        plan.Poses.ToDictionary(pair => pair.Key, pair => new PoseDto(pair.Value.X, pair.Value.Y, pair.Value.Theta)),
        plan.Coverage,
        plan.WeightedCoverage,
        plan.CurrentCoverage,
        plan.TotalMovement,
        gridCm,
        plan.OperatorGoal);
}
