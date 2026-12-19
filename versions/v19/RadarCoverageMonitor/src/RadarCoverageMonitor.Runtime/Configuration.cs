using System.Text.RegularExpressions;
using RadarCoverageMonitor.Core;

namespace RadarCoverageMonitor.Runtime;

public sealed record NatsEndpoint(string Url, string Subject, string Token)
{
    public const string DefaultUrl = "nats://192.168.50.138:4222";
    public const string DefaultSubject = "radar.*.raw";

    /// <summary>NATS_URL, NATS_SUBJECT and NATS_TOKEN; the token falls back to this laptop's NATS server config.</summary>
    public static NatsEndpoint FromEnvironment()
    {
        string? token = Environment.GetEnvironmentVariable("NATS_TOKEN");
        if (string.IsNullOrWhiteSpace(token))
        {
            token = TryReadTokenFromLocalServerConfig();
        }
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException("Missing NATS token. Set NATS_TOKEN or run on the laptop hosting the NATS server.");
        }

        return new NatsEndpoint(
            Environment.GetEnvironmentVariable("NATS_URL") ?? DefaultUrl,
            Environment.GetEnvironmentVariable("NATS_SUBJECT") ?? DefaultSubject,
            token);
    }

    // Reads the token from the NATS server config on this laptop so it is not copied elsewhere.
    private static string? TryReadTokenFromLocalServerConfig()
    {
        string configPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "nats-server", "nats.conf");
        try
        {
            Match match = Regex.Match(File.ReadAllText(configPath), "token:\\s*\"([^\"]+)\"");
            return match.Success ? match.Groups[1].Value : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>Settings and experiment variables from environment variables, so runs can be repeated.</summary>
public static class RuntimeConfig
{
    public static MonitorSettings SettingsFromEnvironment()
    {
        var defaults = new MonitorSettings();
        double? seconds = double.TryParse(Environment.GetEnvironmentVariable("LLM_TIMEOUT_SECONDS"), out double s) && s > 0 ? s : null;
        return defaults with
        {
            // The LLM service (COVERAGE_LLM_TIMEOUT) must answer a little earlier than this.
            LlmTimeout = seconds is { } value ? TimeSpan.FromSeconds(value) : defaults.LlmTimeout,
            IncludeBaselineInRequest = Environment.GetEnvironmentVariable("INCLUDE_BASELINE_FOR_LLM") != "0",
            SelectByWeightedCoverage = Environment.GetEnvironmentVariable("SELECT_BY_WEIGHTED_COVERAGE") == "1",
        };
    }

    /// <summary>COVERAGE_LOG_DIR, or Documents\RadarCoverageLogs.</summary>
    public static string LogDirectory() =>
        Environment.GetEnvironmentVariable("COVERAGE_LOG_DIR")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "RadarCoverageLogs");
}
