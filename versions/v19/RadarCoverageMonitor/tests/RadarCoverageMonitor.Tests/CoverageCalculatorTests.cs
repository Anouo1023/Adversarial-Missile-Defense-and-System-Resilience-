using RadarCoverageMonitor.Core;

namespace RadarCoverageMonitor.Tests;

public class CoverageCalculatorTests
{
    private static readonly Field Field = Field.Default;

    [Fact]
    public void SingleBottomRadarCoversAboutHalfDiscArea()
    {
        // Half disc of radius 100 cm: pi * 100^2 / 2 = 15708 cm^2 of 45000 cm^2 = 34.9%.
        var result = CoverageCalculator.Compute(Field, new[] { new Placement(0, 0, 90, 100) });

        Assert.Equal(1800, result.TotalCells);
        Assert.InRange(result.Fraction, 0.34, 0.36);
    }

    [Fact]
    public void CellsBehindTheRadarAreNotCovered()
    {
        var radar = new Placement(0, 75, 90, 100);

        Assert.True(CoverageCalculator.Covers(radar, 0, 100));
        Assert.False(CoverageCalculator.Covers(radar, 0, 50));
    }

    [Fact]
    public void CellsBeyondTheRadiusAreNotCovered()
    {
        var radar = new Placement(0, 0, 90, 100);

        Assert.True(CoverageCalculator.Covers(radar, 0, 99));
        Assert.False(CoverageCalculator.Covers(radar, 0, 101));
    }

    [Fact]
    public void OverlappingRadarsAreCountedOnce()
    {
        var one = CoverageCalculator.Compute(Field, new[] { new Placement(0, 0, 90, 100) });
        var twoAtSameSpot = CoverageCalculator.Compute(
            Field, new[] { new Placement(0, 0, 90, 100), new Placement(0, 0, 90, 100) });

        Assert.Equal(one.CoveredCells, twoAtSameSpot.CoveredCells);
    }

    [Fact]
    public void DisjointRadarsAddUp()
    {
        var left = new Placement(-150, 95, 0, 100);
        var right = new Placement(150, 95, 180, 100);

        int leftCells = CoverageCalculator.Compute(Field, new[] { left }).CoveredCells;
        int rightCells = CoverageCalculator.Compute(Field, new[] { right }).CoveredCells;
        int both = CoverageCalculator.Compute(Field, new[] { left, right }).CoveredCells;

        Assert.Equal(leftCells + rightCells, both);
    }

    [Fact]
    public void NoRadarMeansZeroCoverage()
    {
        Assert.Equal(0, CoverageCalculator.Compute(Field, Array.Empty<Placement>()).Fraction);
    }
}
