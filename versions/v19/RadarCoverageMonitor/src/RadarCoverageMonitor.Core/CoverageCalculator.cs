using System.Numerics;

namespace RadarCoverageMonitor.Core;

/// <summary>The set of grid cells covered by one or more radars, one bit per cell.</summary>
public sealed class CoverageMask
{
    private readonly ulong[] _words;

    public CoverageMask(int cellCount)
    {
        CellCount = cellCount;
        _words = new ulong[(cellCount + 63) / 64];
    }

    public int CellCount { get; }

    public int Count
    {
        get
        {
            int total = 0;
            foreach (ulong word in _words)
            {
                total += BitOperations.PopCount(word);
            }
            return total;
        }
    }

    public static CoverageMask Build(Field field, Placement placement)
    {
        var mask = new CoverageMask(field.CellCount);
        for (int row = 0; row < field.Rows; row++)
        {
            double cy = field.CellCenterY(row);
            for (int col = 0; col < field.Cols; col++)
            {
                if (CoverageCalculator.Covers(placement, field.CellCenterX(col), cy))
                {
                    int index = row * field.Cols + col;
                    mask._words[index >> 6] |= 1UL << (index & 63);
                }
            }
        }
        return mask;
    }

    public void Clear() => Array.Clear(_words);

    public bool IsSet(int index) => (_words[index >> 6] & (1UL << (index & 63))) != 0;

    public void CopyFrom(CoverageMask other) => Array.Copy(other._words, _words, _words.Length);

    public void UnionWith(CoverageMask other)
    {
        for (int i = 0; i < _words.Length; i++)
        {
            _words[i] |= other._words[i];
        }
    }

    public static int UnionCount(CoverageMask a, CoverageMask b)
    {
        int total = 0;
        for (int i = 0; i < a._words.Length; i++)
        {
            total += BitOperations.PopCount(a._words[i] | b._words[i]);
        }
        return total;
    }
}

public sealed record CoverageResult(int CoveredCells, int TotalCells)
{
    public double Fraction => TotalCells == 0 ? 0 : (double)CoveredCells / TotalCells;
}

public static class CoverageCalculator
{
    // Cell centres on the heading's perpendicular line count as covered despite floating-point noise.
    private const double Tolerance = 1e-9;

    /// <summary>A cell is covered when its centre is within the radius and in front of the radar (180 degree view).</summary>
    public static bool Covers(Placement placement, double cellX, double cellY)
    {
        double dx = cellX - placement.X;
        double dy = cellY - placement.Y;
        double radius = placement.Radius;
        if (dx * dx + dy * dy > radius * radius)
        {
            return false;
        }

        double heading = placement.Theta * Math.PI / 180.0;
        return dx * Math.Cos(heading) + dy * Math.Sin(heading) >= -Tolerance;
    }

    /// <summary>Union of all placements; overlapping cells are counted once.</summary>
    public static CoverageResult Compute(Field field, IEnumerable<Placement> placements)
    {
        var union = new CoverageMask(field.CellCount);
        foreach (Placement placement in placements)
        {
            union.UnionWith(CoverageMask.Build(field, placement));
        }
        return new CoverageResult(union.Count, field.CellCount);
    }

    /// <summary>Covered weight divided by total weight, so cells in heavier zones matter more.</summary>
    public static double ComputeWeighted(Field field, IEnumerable<Placement> placements, double[] cellWeights)
    {
        var union = new CoverageMask(field.CellCount);
        foreach (Placement placement in placements)
        {
            union.UnionWith(CoverageMask.Build(field, placement));
        }

        double covered = 0;
        double total = 0;
        for (int i = 0; i < cellWeights.Length; i++)
        {
            total += cellWeights[i];
            if (union.IsSet(i))
            {
                covered += cellWeights[i];
            }
        }
        return total == 0 ? 0 : covered / total;
    }
}
