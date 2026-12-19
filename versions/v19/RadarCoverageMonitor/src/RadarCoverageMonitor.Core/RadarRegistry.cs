using System.Text.RegularExpressions;

namespace RadarCoverageMonitor.Core;

public sealed class RadarRegistry
{
    public const int DefaultRadiusCm = 100;

    // The id becomes one NATS subject token, so it follows the same rule as RADAR_ID on the Pi.
    private static readonly Regex IdPattern = new("^[a-z0-9_-]{1,32}$", RegexOptions.Compiled);

    private readonly List<RadarDefinition> _radars;
    private readonly MonitorSettings _settings;

    private RadarRegistry(MonitorSettings settings, List<RadarDefinition> radars)
    {
        _settings = settings;
        _radars = radars;
    }

    public IReadOnlyList<RadarDefinition> Radars => _radars;

    /// <summary>Pi1 and Pi2 on the bottom edge, Pi3 on the right edge, Pi4 on the left edge.</summary>
    public static RadarRegistry CreateDefault(MonitorSettings settings)
    {
        Field field = settings.Field;
        return new RadarRegistry(settings, new List<RadarDefinition>
        {
            new("pi1", RailAxis.X, field.YMin, field.XMin, field.XMax, 90, DefaultRadiusCm, 0),
            new("pi2", RailAxis.X, field.YMin, field.XMin, field.XMax, 90, DefaultRadiusCm, 100),
            new("pi3", RailAxis.Y, field.XMax, field.YMin, field.YMax, 180, DefaultRadiusCm, 95),
            new("pi4", RailAxis.Y, field.XMin, field.YMin, field.YMax, 0, DefaultRadiusCm, 95),
        });
    }

    public bool Contains(string id) => _radars.Any(radar => radar.Id == id);

    public RadarDefinition? Find(string id) => _radars.FirstOrDefault(radar => radar.Id == id);

    /// <summary>Adds a radar on the bottom edge facing +Y, like Pi1 and Pi2.</summary>
    public bool TryAddBottomRadar(string id, int x, out string? error)
    {
        Field field = _settings.Field;
        if (!IdPattern.IsMatch(id))
        {
            error = "Radar id must be 1-32 characters of a-z, 0-9, _ or -.";
            return false;
        }
        if (Contains(id))
        {
            error = $"Radar id '{id}' already exists.";
            return false;
        }
        if (_radars.Count >= _settings.MaxRadars)
        {
            error = $"At most {_settings.MaxRadars} radars are supported.";
            return false;
        }
        if (x < field.XMin || x > field.XMax)
        {
            error = $"x must be between {field.XMin} and {field.XMax} cm.";
            return false;
        }

        var candidate = new RadarDefinition(id, RailAxis.X, field.YMin, field.XMin, field.XMax, 90, DefaultRadiusCm, x);
        foreach (RadarDefinition other in _radars.Where(candidate.SameRail))
        {
            if (Math.Abs(other.InitialPosition - x) < _settings.MinGapCm)
            {
                error = $"Too close to {other.Id}; bottom-edge radars must be at least {_settings.MinGapCm} cm apart.";
                return false;
            }
        }

        _radars.Add(candidate);
        error = null;
        return true;
    }
}
