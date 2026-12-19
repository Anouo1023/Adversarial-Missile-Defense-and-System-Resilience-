namespace RadarCoverageMonitor.Core;

/// <summary>A rectangle in field coordinates. Cells inside it count with this weight (1 is normal).</summary>
public sealed record Zone(double XMin, double XMax, double YMin, double YMax, double Weight);

public static class ZoneParser
{
    public const double MaxWeight = 100;

    /// <summary>
    /// Zones the LLM derived from the operator goal. Malformed ones (wrong shape, non-finite numbers,
    /// empty rectangle, weight outside (0, 100]) are dropped instead of failing the whole plan.
    /// </summary>
    public static IReadOnlyList<Zone> Parse(IEnumerable<ZoneDto>? dtos)
    {
        var zones = new List<Zone>();
        foreach (ZoneDto dto in dtos ?? Enumerable.Empty<ZoneDto>())
        {
            if (dto.X is not { Length: 2 } x || dto.Y is not { Length: 2 } y)
            {
                continue;
            }
            if (!x.All(double.IsFinite) || !y.All(double.IsFinite) || !double.IsFinite(dto.W))
            {
                continue;
            }
            if (x[0] >= x[1] || y[0] >= y[1] || dto.W <= 0 || dto.W > MaxWeight)
            {
                continue;
            }
            zones.Add(new Zone(x[0], x[1], y[0], y[1], dto.W));
        }
        return zones;
    }

    /// <summary>One weight per grid cell: the largest weight of the zones containing its centre, or 1.</summary>
    public static double[] CellWeights(Field field, IReadOnlyList<Zone> zones)
    {
        var weights = new double[field.CellCount];
        for (int row = 0; row < field.Rows; row++)
        {
            double cy = field.CellCenterY(row);
            for (int col = 0; col < field.Cols; col++)
            {
                double cx = field.CellCenterX(col);
                double weight = 1;
                bool inZone = false;
                foreach (Zone zone in zones)
                {
                    if (cx >= zone.XMin && cx <= zone.XMax && cy >= zone.YMin && cy <= zone.YMax)
                    {
                        weight = inZone ? Math.Max(weight, zone.Weight) : zone.Weight;
                        inZone = true;
                    }
                }
                weights[row * field.Cols + col] = weight;
            }
        }
        return weights;
    }
}
