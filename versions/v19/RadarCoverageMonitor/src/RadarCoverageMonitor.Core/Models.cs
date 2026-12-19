namespace RadarCoverageMonitor.Core;

public enum RailAxis
{
    /// <summary>The radar slides along X; Y is fixed (a horizontal edge).</summary>
    X,
    /// <summary>The radar slides along Y; X is fixed (a vertical edge).</summary>
    Y,
}

/// <summary>The field is split into grid cells; coverage is estimated on the cell centres.</summary>
public sealed record Field(int XMin, int XMax, int YMin, int YMax, int GridCm)
{
    public static Field Default { get; } = new(-150, 150, 0, 150, 5);

    public int Cols => (XMax - XMin) / GridCm;
    public int Rows => (YMax - YMin) / GridCm;
    public int CellCount => Cols * Rows;

    public double CellCenterX(int col) => XMin + (col + 0.5) * GridCm;
    public double CellCenterY(int row) => YMin + (row + 0.5) * GridCm;
}

/// <summary>A radar's position, heading (degrees from +X, counter-clockwise) and range.</summary>
public readonly record struct Placement(double X, double Y, int Theta, int Radius);

/// <summary>Pose as reported by a Pi: the first three fields of a raw message.</summary>
public readonly record struct RadarPose(int X, int Y, int Theta);

/// <summary>A radar that can only move along one edge of the field and always faces inwards.</summary>
public sealed record RadarDefinition(
    string Id,
    RailAxis Axis,
    int Fixed,
    int Min,
    int Max,
    int Theta,
    int Radius,
    int InitialPosition)
{
    public bool SameRail(RadarDefinition other) => Axis == other.Axis && Fixed == other.Fixed;

    public Placement PlacementAt(int position) => Axis == RailAxis.X
        ? new Placement(position, Fixed, Theta, Radius)
        : new Placement(Fixed, position, Theta, Radius);

    public RadarPose PoseAt(int position) => Axis == RailAxis.X
        ? new RadarPose(position, Fixed, Theta)
        : new RadarPose(Fixed, position, Theta);

    public int PositionOf(RadarPose pose) => Axis == RailAxis.X ? pose.X : pose.Y;

    /// <summary>True when the pose is on this radar's rail and has its fixed heading.</summary>
    public bool IsOnRail(RadarPose pose)
    {
        int fixedCoordinate = Axis == RailAxis.X ? pose.Y : pose.X;
        int position = PositionOf(pose);
        return fixedCoordinate == Fixed && pose.Theta == Theta && position >= Min && position <= Max;
    }
}

public sealed record MonitorSettings
{
    public TimeSpan OfflineAfter { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan RecoverStable { get; init; } = TimeSpan.FromSeconds(10);
    public int UnstableOfflineCount { get; init; } = 3;
    public TimeSpan UnstableWindow { get; init; } = TimeSpan.FromMinutes(1);
    public int MinGapCm { get; init; } = 30;
    public int MaxRadars { get; init; } = 5;
    public int Restarts { get; init; } = 20;
    public int Seed { get; init; } = 19;
    public Field Field { get; init; } = Field.Default;

    /// <summary>How long to wait for the LLM service before falling back to the algorithm.</summary>
    public TimeSpan LlmTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Experiment variable: whether the algorithm's layout is sent to the LLM as a hint.</summary>
    public bool IncludeBaselineInRequest { get; init; } = true;

    public int MaxLlmCandidates { get; init; } = 3;

    /// <summary>
    /// The agreed spec picks by plain coverage and only shows the weighted number. Set this to let the operator
    /// goal's zone-weighted coverage decide instead; without it an LLM that follows a goal cannot win.
    /// </summary>
    public bool SelectByWeightedCoverage { get; init; }

    /// <summary>Coverage gaps smaller than this count as equal, so the layout needing less movement wins.</summary>
    public double CoverageTieFraction { get; init; } = 0.005;
}
