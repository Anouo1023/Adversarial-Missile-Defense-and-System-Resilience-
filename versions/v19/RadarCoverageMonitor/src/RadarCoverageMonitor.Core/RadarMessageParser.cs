using System.Globalization;

namespace RadarCoverageMonitor.Core;

public sealed record RadarReading(int X, int Y, int Theta, int Angle, int Distance, int IsObject, int ScanStep)
{
    public RadarPose Pose => new(X, Y, Theta);
}

public static class RadarMessageParser
{
    /// <summary>"radar.pi1.raw" gives "pi1".</summary>
    public static bool TryParseSubject(string subject, out string id)
    {
        id = "";
        string[] tokens = subject.Split('.');
        if (tokens.Length != 3 || tokens[0] != "radar" || tokens[2] != "raw" || tokens[1].Length == 0)
        {
            return false;
        }
        id = tokens[1];
        return true;
    }

    /// <summary>
    /// A valid line has exactly seven integers, Theta and angle within 0-180 and a positive distance,
    /// the same rules as the v19 display.
    /// </summary>
    public static bool TryParseReading(string payload, out RadarReading? reading)
    {
        reading = null;
        string[] fields = payload.TrimEnd('\r', '\n').Split(',');
        if (fields.Length != 7)
        {
            return false;
        }

        var values = new int[7];
        for (int i = 0; i < 7; i++)
        {
            if (!int.TryParse(fields[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out values[i]))
            {
                return false;
            }
        }

        int theta = values[2];
        int angle = values[3];
        int distance = values[4];
        if (theta < 0 || theta > 180 || angle < 0 || angle > 180 || distance <= 0)
        {
            return false;
        }

        reading = new RadarReading(values[0], values[1], theta, angle, distance, values[5], values[6]);
        return true;
    }
}
