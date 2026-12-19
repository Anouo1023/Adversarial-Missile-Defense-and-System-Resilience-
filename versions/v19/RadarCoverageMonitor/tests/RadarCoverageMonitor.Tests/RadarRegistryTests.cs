using RadarCoverageMonitor.Core;

namespace RadarCoverageMonitor.Tests;

public class RadarRegistryTests
{
    private static readonly MonitorSettings Settings = new();

    [Fact]
    public void DefaultRegistryHasTheFourPis()
    {
        RadarRegistry registry = RadarRegistry.CreateDefault(Settings);

        Assert.Equal(new[] { "pi1", "pi2", "pi3", "pi4" }, registry.Radars.Select(r => r.Id));
        Assert.Equal(new RadarPose(150, 95, 180), registry.Find("pi3")!.PoseAt(95));
        Assert.Equal(new RadarPose(-150, 95, 0), registry.Find("pi4")!.PoseAt(95));
        Assert.Equal(new RadarPose(100, 0, 90), registry.Find("pi2")!.PoseAt(100));
    }

    [Fact]
    public void AddsOneBottomRadarUpToTheFiveRadarLimit()
    {
        RadarRegistry registry = RadarRegistry.CreateDefault(Settings);

        Assert.True(registry.TryAddBottomRadar("pi5", -100, out string? error), error);
        Assert.False(registry.TryAddBottomRadar("pi6", 50, out error));
        Assert.Contains("At most 5", error);
        Assert.Equal(5, registry.Radars.Count);
    }

    [Theory]
    [InlineData("pi1", 50, "already exists")]
    [InlineData("pi5", 20, "at least 30")]
    [InlineData("pi5", 200, "between")]
    [InlineData("Pi.5", 50, "Radar id")]
    [InlineData("", 50, "Radar id")]
    public void RejectsInvalidNewRadars(string id, int x, string expectedMessage)
    {
        RadarRegistry registry = RadarRegistry.CreateDefault(Settings);

        Assert.False(registry.TryAddBottomRadar(id, x, out string? error));
        Assert.Contains(expectedMessage, error);
        Assert.Equal(4, registry.Radars.Count);
    }

    [Fact]
    public void AllowsExactlyTheMinimumGap()
    {
        RadarRegistry registry = RadarRegistry.CreateDefault(Settings);

        Assert.True(registry.TryAddBottomRadar("pi5", 30, out string? error), error);
    }

    [Fact]
    public void RailCheckAcceptsOnlyTheFixedPose()
    {
        RadarDefinition pi4 = RadarRegistry.CreateDefault(Settings).Find("pi4")!;

        Assert.True(pi4.IsOnRail(new RadarPose(-150, 60, 0)));
        Assert.False(pi4.IsOnRail(new RadarPose(-100, 60, 0)));
        Assert.False(pi4.IsOnRail(new RadarPose(-150, 60, 90)));
    }
}
