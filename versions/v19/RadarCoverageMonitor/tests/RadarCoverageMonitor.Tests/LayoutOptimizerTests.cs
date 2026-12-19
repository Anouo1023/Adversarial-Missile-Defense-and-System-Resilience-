using RadarCoverageMonitor.Core;

namespace RadarCoverageMonitor.Tests;

public class LayoutOptimizerTests
{
    private static readonly MonitorSettings Settings = new();

    private static LayoutOptimizer CreateOptimizer() =>
        new(Settings.Field, Settings.MinGapCm, Settings.Restarts, Settings.Seed);

    private static RadarDefinition Bottom(string id, int initial) =>
        new(id, RailAxis.X, 0, -150, 150, 90, 100, initial);

    private static List<OptimizerRadar> DefaultRadars() =>
        RadarRegistry.CreateDefault(Settings).Radars.Select(r => new OptimizerRadar(r, r.InitialPosition)).ToList();

    [Fact]
    public void SingleRadarMovesInsideTheFieldWithLeastMovement()
    {
        // A bottom radar at |x| <= 50 keeps its whole half disc inside the field.
        // From -150 the least movement that reaches full coverage is -50.
        LayoutResult result = CreateOptimizer().Optimize(new[] { new OptimizerRadar(Bottom("pi1", -150), -150) });

        Assert.Equal(-50, result.Layout["pi1"]);
        Assert.InRange(result.Coverage, 0.34, 0.36);
        Assert.Equal(100, result.TotalMovement);
    }

    [Fact]
    public void KeepsThePositionWhenCoverageCannotImprove()
    {
        LayoutResult result = CreateOptimizer().Optimize(new[] { new OptimizerRadar(Bottom("pi1", 20), 20) });

        Assert.Equal(20, result.Layout["pi1"]);
        Assert.Equal(0, result.TotalMovement);
    }

    [Fact]
    public void BottomRadarsKeepTheMinimumGap()
    {
        var radars = new List<OptimizerRadar>
        {
            new(Bottom("pi1", 0), 0),
            new(Bottom("pi2", 0), 0),
        };

        LayoutResult result = CreateOptimizer().Optimize(radars);

        Assert.True(Math.Abs(result.Layout["pi1"] - result.Layout["pi2"]) >= Settings.MinGapCm);
    }

    [Fact]
    public void DefaultLayoutIsValidAndNeverWorseThanTheCurrentOne()
    {
        List<OptimizerRadar> radars = DefaultRadars();
        CoverageResult current = CoverageCalculator.Compute(
            Settings.Field, radars.Select(r => r.Definition.PlacementAt(r.CurrentPosition)));

        LayoutResult result = CreateOptimizer().Optimize(radars);

        Assert.True(result.CoveredCells >= current.CoveredCells);
        foreach (OptimizerRadar radar in radars)
        {
            int position = result.Layout[radar.Definition.Id];
            Assert.InRange(position, radar.Definition.Min, radar.Definition.Max);
            Assert.Equal(0, position % Settings.Field.GridCm);
        }
        Assert.True(Math.Abs(result.Layout["pi1"] - result.Layout["pi2"]) >= Settings.MinGapCm);
    }

    [Fact]
    public void SameSeedGivesTheSameLayout()
    {
        LayoutResult first = CreateOptimizer().Optimize(DefaultRadars());
        LayoutResult second = CreateOptimizer().Optimize(DefaultRadars());

        Assert.Equal(first.Layout, second.Layout);
        Assert.Equal(first.CoveredCells, second.CoveredCells);
    }

    [Fact]
    public void NoRadarGivesAnEmptyLayoutWithZeroCoverage()
    {
        LayoutResult result = CreateOptimizer().Optimize(Array.Empty<OptimizerRadar>());

        Assert.Empty(result.Layout);
        Assert.Equal(0, result.Coverage);
    }

    [Fact]
    public void FiveRadarsAreSolvedQuickly()
    {
        RadarRegistry registry = RadarRegistry.CreateDefault(Settings);
        Assert.True(registry.TryAddBottomRadar("pi5", -100, out _));
        var radars = registry.Radars.Select(r => new OptimizerRadar(r, r.InitialPosition)).ToList();

        LayoutResult result = CreateOptimizer().Optimize(radars);

        Assert.Equal(5, result.Layout.Count);
        Assert.True(result.Elapsed < TimeSpan.FromSeconds(10), $"took {result.Elapsed}");
    }

    [Fact]
    public void ImpossibleGapThrows()
    {
        var tight = new LayoutOptimizer(Settings.Field, minGapCm: 400, Settings.Restarts, Settings.Seed);
        var radars = new List<OptimizerRadar> { new(Bottom("pi1", 0), 0), new(Bottom("pi2", 100), 100) };

        Assert.Throws<InvalidOperationException>(() => tight.Optimize(radars));
    }
}
