using System.Diagnostics;

namespace RadarCoverageMonitor.Core;

/// <summary>A radar to place and where it currently is on its rail.</summary>
public sealed record OptimizerRadar(RadarDefinition Definition, int CurrentPosition);

public sealed record LayoutResult(
    IReadOnlyDictionary<string, int> Layout,
    int CoveredCells,
    int TotalCells,
    int TotalMovement,
    TimeSpan Elapsed)
{
    public double Coverage => TotalCells == 0 ? 0 : (double)CoveredCells / TotalCells;
}

/// <summary>
/// Coordinate descent from several starting layouts. It raises coverage but does not
/// claim to find the global optimum. Positions lie on the grid, so every result is whole centimetres.
/// </summary>
public sealed class LayoutOptimizer
{
    private readonly Field _field;
    private readonly int _minGapCm;
    private readonly int _restarts;
    private readonly int _seed;

    public LayoutOptimizer(Field field, int minGapCm, int restarts, int seed)
    {
        _field = field;
        _minGapCm = minGapCm;
        _restarts = restarts;
        _seed = seed;
    }

    public LayoutResult Optimize(IReadOnlyList<OptimizerRadar> radars)
    {
        var stopwatch = Stopwatch.StartNew();
        int n = radars.Count;
        if (n == 0)
        {
            return new LayoutResult(new Dictionary<string, int>(), 0, _field.CellCount, 0, stopwatch.Elapsed);
        }

        int[][] positions = new int[n][];
        CoverageMask[][] masks = new CoverageMask[n][];
        for (int i = 0; i < n; i++)
        {
            RadarDefinition definition = radars[i].Definition;
            var rail = new List<int>();
            for (int position = definition.Min; position <= definition.Max; position += _field.GridCm)
            {
                rail.Add(position);
            }
            positions[i] = rail.ToArray();
            masks[i] = positions[i].Select(p => CoverageMask.Build(_field, definition.PlacementAt(p))).ToArray();
        }

        var random = new Random(_seed);
        int[]? bestState = null;
        int bestCount = -1;
        int bestMovement = int.MaxValue;

        for (int start = 0; start < Math.Max(1, _restarts); start++)
        {
            int[]? state = start == 0 ? NearestFeasibleStart(radars, positions) : RandomStart(radars, positions, random);
            if (state is null)
            {
                continue;
            }

            Descend(radars, positions, masks, state);
            int count = CountState(masks, state);
            int movement = Movement(radars, positions, state);
            if (count > bestCount || (count == bestCount && movement < bestMovement))
            {
                bestState = state;
                bestCount = count;
                bestMovement = movement;
            }
        }

        if (bestState is null)
        {
            throw new InvalidOperationException("No layout satisfies the rail limits and minimum gap.");
        }

        var layout = new Dictionary<string, int>();
        for (int i = 0; i < n; i++)
        {
            layout[radars[i].Definition.Id] = positions[i][bestState[i]];
        }
        return new LayoutResult(layout, bestCount, _field.CellCount, bestMovement, stopwatch.Elapsed);
    }

    private bool IsFeasible(IReadOnlyList<OptimizerRadar> radars, int[][] positions, int[] state, int radar, int position)
    {
        RadarDefinition definition = radars[radar].Definition;
        for (int other = 0; other < radars.Count; other++)
        {
            if (other == radar || state[other] < 0 || !definition.SameRail(radars[other].Definition))
            {
                continue;
            }
            if (Math.Abs(position - positions[other][state[other]]) < _minGapCm)
            {
                return false;
            }
        }
        return true;
    }

    private int[]? NearestFeasibleStart(IReadOnlyList<OptimizerRadar> radars, int[][] positions)
    {
        int[] state = Enumerable.Repeat(-1, radars.Count).ToArray();
        for (int i = 0; i < radars.Count; i++)
        {
            int best = -1;
            for (int k = 0; k < positions[i].Length; k++)
            {
                if (!IsFeasible(radars, positions, state, i, positions[i][k]))
                {
                    continue;
                }
                if (best < 0 || Math.Abs(positions[i][k] - radars[i].CurrentPosition) < Math.Abs(positions[i][best] - radars[i].CurrentPosition))
                {
                    best = k;
                }
            }
            if (best < 0)
            {
                return null;
            }
            state[i] = best;
        }
        return state;
    }

    private int[]? RandomStart(IReadOnlyList<OptimizerRadar> radars, int[][] positions, Random random)
    {
        // Dense packing can make a random order fail; a few retries are enough for at most 5 radars.
        for (int attempt = 0; attempt < 10; attempt++)
        {
            int[] state = Enumerable.Repeat(-1, radars.Count).ToArray();
            bool failed = false;
            for (int i = 0; i < radars.Count && !failed; i++)
            {
                var candidates = new List<int>();
                for (int k = 0; k < positions[i].Length; k++)
                {
                    if (IsFeasible(radars, positions, state, i, positions[i][k]))
                    {
                        candidates.Add(k);
                    }
                }
                if (candidates.Count == 0)
                {
                    failed = true;
                }
                else
                {
                    state[i] = candidates[random.Next(candidates.Count)];
                }
            }
            if (!failed)
            {
                return state;
            }
        }
        return null;
    }

    // Each accepted move strictly improves (coverage, then less movement), so the loop always ends.
    private void Descend(IReadOnlyList<OptimizerRadar> radars, int[][] positions, CoverageMask[][] masks, int[] state)
    {
        var others = new CoverageMask(_field.CellCount);
        bool improved = true;
        while (improved)
        {
            improved = false;
            for (int i = 0; i < radars.Count; i++)
            {
                others.Clear();
                for (int j = 0; j < radars.Count; j++)
                {
                    if (j != i)
                    {
                        others.UnionWith(masks[j][state[j]]);
                    }
                }

                int current = radars[i].CurrentPosition;
                int bestIndex = state[i];
                int bestCount = CoverageMask.UnionCount(others, masks[i][bestIndex]);
                int bestMove = Math.Abs(positions[i][bestIndex] - current);
                for (int k = 0; k < positions[i].Length; k++)
                {
                    if (k == state[i] || !IsFeasible(radars, positions, state, i, positions[i][k]))
                    {
                        continue;
                    }
                    int count = CoverageMask.UnionCount(others, masks[i][k]);
                    int move = Math.Abs(positions[i][k] - current);
                    if (count > bestCount || (count == bestCount && move < bestMove))
                    {
                        bestIndex = k;
                        bestCount = count;
                        bestMove = move;
                    }
                }

                if (bestIndex != state[i])
                {
                    state[i] = bestIndex;
                    improved = true;
                }
            }
        }
    }

    private int CountState(CoverageMask[][] masks, int[] state)
    {
        var union = new CoverageMask(_field.CellCount);
        for (int i = 0; i < state.Length; i++)
        {
            union.UnionWith(masks[i][state[i]]);
        }
        return union.Count;
    }

    private static int Movement(IReadOnlyList<OptimizerRadar> radars, int[][] positions, int[] state)
    {
        int total = 0;
        for (int i = 0; i < state.Length; i++)
        {
            total += Math.Abs(positions[i][state[i]] - radars[i].CurrentPosition);
        }
        return total;
    }
}
