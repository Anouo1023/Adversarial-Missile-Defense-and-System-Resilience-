using RadarCoverageMonitor.Core;

namespace RadarCoverageMonitor.Tests;

public class LayoutValidatorTests
{
    private static readonly RadarRegistry Registry = RadarRegistry.CreateDefault(new MonitorSettings());

    private static List<OptimizerRadar> Online(params string[] ids) =>
        ids.Select(id => new OptimizerRadar(Registry.Find(id)!, Registry.Find(id)!.InitialPosition)).ToList();

    private static ValidationResult Validate(IReadOnlyList<OptimizerRadar> radars, Dictionary<string, double>? layout) =>
        LayoutValidator.Validate(radars, layout, minGapCm: 30);

    [Fact]
    public void AcceptsACompleteLayoutInsideTheRails()
    {
        ValidationResult result = Validate(Online("pi1", "pi2", "pi4"),
            new() { ["pi1"] = -50, ["pi2"] = 50, ["pi4"] = 75 });

        Assert.True(result.IsValid);
        Assert.Equal(75, result.Layout!["pi4"]);
    }

    [Fact]
    public void RejectsAMissingLayout()
    {
        Assert.False(Validate(Online("pi1"), null).IsValid);
    }

    [Fact]
    public void RejectsARadarThatIsOfflineOrUnknown()
    {
        ValidationResult result = Validate(Online("pi1"), new() { ["pi1"] = 0, ["pi3"] = 50, ["pi9"] = 0 });

        Assert.Contains(result.Errors, e => e.Contains("'pi3' is not an online radar"));
        Assert.Contains(result.Errors, e => e.Contains("'pi9' is not an online radar"));
    }

    [Fact]
    public void RejectsAnOnlineRadarWithoutAPosition()
    {
        ValidationResult result = Validate(Online("pi1", "pi2"), new() { ["pi1"] = 0 });

        Assert.Contains(result.Errors, e => e.Contains("pi2: no position given"));
    }

    [Theory]
    [InlineData(-151)]
    [InlineData(151)]
    [InlineData(1e12)]
    public void RejectsPositionsOutsideTheRail(double position)
    {
        Assert.False(Validate(Online("pi1"), new() { ["pi1"] = position }).IsValid);
    }

    [Theory]
    [InlineData(10.5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void RejectsPositionsThatAreNotWholeCentimetres(double position)
    {
        Assert.False(Validate(Online("pi1"), new() { ["pi1"] = position }).IsValid);
    }

    [Fact]
    public void RejectsBottomRadarsCloserThanTheMinimumGap()
    {
        ValidationResult tooClose = Validate(Online("pi1", "pi2"), new() { ["pi1"] = 0, ["pi2"] = 29 });
        ValidationResult exactGap = Validate(Online("pi1", "pi2"), new() { ["pi1"] = 0, ["pi2"] = 30 });

        Assert.Contains(tooClose.Errors, e => e.Contains("closer than 30"));
        Assert.True(exactGap.IsValid);
    }

    [Fact]
    public void RadarsOnDifferentRailsMayBeAtTheSameCoordinate()
    {
        Assert.True(Validate(Online("pi3", "pi4"), new() { ["pi3"] = 50, ["pi4"] = 50 }).IsValid);
    }
}

public class PlanSelectorTests
{
    private static CandidateEvaluation Candidate(PlanSource source, int index, int cells, int movement, bool valid = true) =>
        new(source, index, valid ? new Dictionary<string, int>() : null, valid, Array.Empty<string>(), cells, 1800, movement, null);

    [Fact]
    public void HigherCoverageWinsEvenWithMoreMovement()
    {
        var chosen = PlanSelector.Choose(new[]
        {
            Candidate(PlanSource.Algorithm, 0, 1000, 0),
            Candidate(PlanSource.Llm, 1, 1100, 200),
        }, 0.005);

        Assert.Equal(PlanSource.Llm, chosen!.Source);
    }

    [Fact]
    public void CoverageWithinHalfAPercentIsATieAndLessMovementWins()
    {
        // 8 cells is 0.44% of 1800, so the layouts count as equal.
        var chosen = PlanSelector.Choose(new[]
        {
            Candidate(PlanSource.Algorithm, 0, 1000, 120),
            Candidate(PlanSource.Llm, 1, 1008, 40),
        }, 0.005);

        Assert.Equal(PlanSource.Llm, chosen!.Source);
    }

    [Fact]
    public void ExactlyHalfAPercentApartIsNotATie()
    {
        // 9 cells is exactly 0.5% of 1800.
        var chosen = PlanSelector.Choose(new[]
        {
            Candidate(PlanSource.Algorithm, 0, 1000, 40),
            Candidate(PlanSource.Llm, 1, 1009, 120),
        }, 0.005);

        Assert.Equal(PlanSource.Llm, chosen!.Source);
    }

    [Fact]
    public void EqualCoverageAndMovementPrefersTheAlgorithm()
    {
        var chosen = PlanSelector.Choose(new[]
        {
            Candidate(PlanSource.Llm, 1, 1000, 50),
            Candidate(PlanSource.Algorithm, 0, 1000, 50),
        }, 0.005);

        Assert.Equal(PlanSource.Algorithm, chosen!.Source);
    }

    [Fact]
    public void InvalidCandidatesAreNeverChosen()
    {
        var chosen = PlanSelector.Choose(new[]
        {
            Candidate(PlanSource.Algorithm, 0, 800, 10),
            Candidate(PlanSource.Llm, 1, 1500, 0, valid: false),
        }, 0.005);

        Assert.Equal(PlanSource.Algorithm, chosen!.Source);
        Assert.Null(PlanSelector.Choose(new[] { Candidate(PlanSource.Llm, 1, 1500, 0, valid: false) }, 0.005));
    }
}
