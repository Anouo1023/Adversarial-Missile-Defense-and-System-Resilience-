namespace RadarCoverageMonitor.Core;

public enum PlanTrigger
{
    Startup,
    Offline,
    Recovered,
    Added,
    Operator,
}

public sealed record MessageOutcome(bool Accepted, string? Reason, IReadOnlyList<TrackerEvent> Events);

/// <summary>A registered radar together with its current heartbeat and sync state, for display.</summary>
public sealed record RadarView(RadarDefinition Definition, RadarStatus Status);

/// <summary>The algorithm's layout for the radars that are online right now.</summary>
public sealed record BaselinePlan(
    int StateVersion,
    PlanTrigger Trigger,
    IReadOnlyList<string> OnlineIds,
    IReadOnlyList<OptimizerRadar> Radars,
    CoverageResult CurrentCoverage,
    LayoutResult Layout,
    IReadOnlyDictionary<string, RadarPose> RecommendedPoses);

/// <summary>
/// Thread-safe: the NATS receiver, the one-second timer and the planner may all call it at the same time.
/// </summary>
public sealed class CoverageMonitor
{
    private readonly object _gate = new();
    private readonly MonitorSettings _settings;
    private readonly LayoutOptimizer _optimizer;
    private int _stateVersion;

    public CoverageMonitor(MonitorSettings settings, RadarRegistry registry)
    {
        _settings = settings;
        Registry = registry;
        Tracker = new RadarTracker(settings, registry.Radars.Select(radar => radar.Id));
        _optimizer = new LayoutOptimizer(settings.Field, settings.MinGapCm, settings.Restarts, settings.Seed);
    }

    public MonitorSettings Settings => _settings;

    public RadarRegistry Registry { get; }

    /// <summary>Not synchronised; production code should use the monitor's own methods instead.</summary>
    public RadarTracker Tracker { get; }

    public int StateVersion
    {
        get
        {
            lock (_gate)
            {
                return _stateVersion;
            }
        }
    }

    public MessageOutcome OnMessage(string subject, string payload, DateTimeOffset now)
    {
        if (!RadarMessageParser.TryParseSubject(subject, out string id) || !Registry.Contains(id))
        {
            return new MessageOutcome(false, "unregistered radar subject", Array.Empty<TrackerEvent>());
        }
        if (!RadarMessageParser.TryParseReading(payload, out RadarReading? reading) || reading is null)
        {
            return new MessageOutcome(false, "invalid reading", Array.Empty<TrackerEvent>());
        }
        lock (_gate)
        {
            return new MessageOutcome(true, null, Tracker.OnReading(id, reading, now));
        }
    }

    public IReadOnlyList<TrackerEvent> Tick(DateTimeOffset now)
    {
        lock (_gate)
        {
            return Tracker.Tick(now);
        }
    }

    /// <summary>Every registered radar with its status at the given time.</summary>
    public IReadOnlyList<RadarView> GetRadarViews(DateTimeOffset now)
    {
        lock (_gate)
        {
            return Registry.Radars.Select(radar => new RadarView(radar, Tracker.GetStatus(radar.Id, now))).ToList();
        }
    }

    /// <summary>Adds a bottom-edge radar and starts monitoring it.</summary>
    public bool TryAddBottomRadar(string id, int x, out string? error)
    {
        lock (_gate)
        {
            if (!Registry.TryAddBottomRadar(id, x, out error))
            {
                return false;
            }
            Tracker.Register(id);
            return true;
        }
    }

    /// <summary>Computes the baseline layout for the radars that are online. Each call is a new state version.</summary>
    public BaselinePlan Plan(PlanTrigger trigger)
    {
        lock (_gate)
        {
            _stateVersion++;
            var online = Registry.Radars.Where(radar => Tracker.GetLink(radar.Id) == LinkState.Online).ToList();
            var radars = online.Select(radar => new OptimizerRadar(radar, CurrentPosition(radar))).ToList();

            CoverageResult current = CoverageCalculator.Compute(
                _settings.Field, radars.Select(radar => radar.Definition.PlacementAt(radar.CurrentPosition)));
            LayoutResult layout = _optimizer.Optimize(radars);

            var poses = online.ToDictionary(radar => radar.Id, radar => radar.PoseAt(layout.Layout[radar.Id]));
            return new BaselinePlan(_stateVersion, trigger, online.Select(radar => radar.Id).ToList(), radars, current, layout, poses);
        }
    }

    /// <summary>The request sent to the LLM service for the given baseline plan.</summary>
    public PlanRequestDto BuildRequest(BaselinePlan plan, string requestId, string? operatorGoal, DateTimeOffset now)
    {
        lock (_gate)
        {
            Field field = _settings.Field;
            var radars = Registry.Radars.Select(radar =>
            {
                RadarPose pose = radar.PoseAt(CurrentPosition(radar));
                RadarStatus status = Tracker.GetStatus(radar.Id, now);
                return new RadarDto(
                    radar.Id,
                    plan.OnlineIds.Contains(radar.Id),
                    status.IsUnstable,
                    new RailDto(radar.Axis == RailAxis.X ? "x" : "y", radar.Fixed, radar.Min, radar.Max),
                    radar.Theta,
                    radar.Radius,
                    new PointDto(pose.X, pose.Y));
            }).ToList();

            BaselineDto? baseline = _settings.IncludeBaselineInRequest
                ? new BaselineDto(new Dictionary<string, int>(plan.Layout.Layout), plan.Layout.Coverage)
                : null;

            return new PlanRequestDto(
                requestId,
                plan.StateVersion,
                plan.Trigger.ToString().ToLowerInvariant(),
                new FieldDto(field.XMin, field.XMax, field.YMin, field.YMax, field.GridCm),
                _settings.MinGapCm,
                radars,
                operatorGoal,
                baseline);
        }
    }

    /// <summary>Remembers the poses the Pis should report, so the sync state can be shown.</summary>
    public void ApplyRecommendation(IReadOnlyDictionary<string, RadarPose> poses)
    {
        lock (_gate)
        {
            Tracker.SetRecommendation(poses);
        }
    }

    // The Pi's own report is the truth; fall back to the registered position before the first reading.
    private int CurrentPosition(RadarDefinition radar)
    {
        RadarPose? pose = Tracker.GetPose(radar.Id);
        int position = pose is { } reported ? radar.PositionOf(reported) : radar.InitialPosition;
        return Math.Clamp(position, radar.Min, radar.Max);
    }
}
