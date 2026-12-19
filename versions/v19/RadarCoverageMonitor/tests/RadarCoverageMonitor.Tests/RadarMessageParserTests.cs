using RadarCoverageMonitor.Core;

namespace RadarCoverageMonitor.Tests;

public class RadarMessageParserTests
{
    [Fact]
    public void ParsesAValidReading()
    {
        Assert.True(RadarMessageParser.TryParseReading("0,0,90,97,68,1,8\r\n", out RadarReading? reading));

        Assert.Equal(new RadarReading(0, 0, 90, 97, 68, 1, 8), reading);
        Assert.Equal(new RadarPose(0, 0, 90), reading!.Pose);
    }

    [Fact]
    public void AcceptsNegativePositions()
    {
        Assert.True(RadarMessageParser.TryParseReading("-150,95,0,10,20,0,2", out RadarReading? reading));
        Assert.Equal(-150, reading!.X);
    }

    [Theory]
    [InlineData("0,0,90,97,68,1")]
    [InlineData("0,0,90,97,68,1,8,9")]
    [InlineData("0,0,90,abc,68,1,8")]
    [InlineData("0,0,181,97,68,1,8")]
    [InlineData("0,0,90,181,68,1,8")]
    [InlineData("0,0,90,97,0,1,8")]
    [InlineData("")]
    public void RejectsInvalidReadings(string payload)
    {
        Assert.False(RadarMessageParser.TryParseReading(payload, out RadarReading? reading));
        Assert.Null(reading);
    }

    [Theory]
    [InlineData("radar.pi1.raw", true, "pi1")]
    [InlineData("radar.pi4.raw", true, "pi4")]
    [InlineData("radar.pi1.cmd", false, "")]
    [InlineData("radar.raw", false, "")]
    [InlineData("other.pi1.raw", false, "")]
    public void ParsesSubjects(string subject, bool expected, string expectedId)
    {
        Assert.Equal(expected, RadarMessageParser.TryParseSubject(subject, out string id));
        Assert.Equal(expectedId, id);
    }
}
