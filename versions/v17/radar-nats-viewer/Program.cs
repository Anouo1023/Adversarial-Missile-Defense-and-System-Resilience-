using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using NATS.Client.Core;

internal static class Program
{
    private const string DefaultNatsUrl = "nats://192.168.50.138:4222";
    private const string DefaultSubject = "radar.pi1.raw";

    private static async Task<int> Main()
    {
        string? token = Environment.GetEnvironmentVariable("NATS_TOKEN");
        if (string.IsNullOrWhiteSpace(token))
            token = TryReadTokenFromLocalServerConfig();
        if (string.IsNullOrWhiteSpace(token))
        {
            Console.Error.WriteLine(
                "Missing NATS token. Set NATS_TOKEN or run on the laptop hosting the NATS server.");
            return 1;
        }

        string serverUrl = Environment.GetEnvironmentVariable("NATS_URL") ?? DefaultNatsUrl;
        string subject = Environment.GetEnvironmentVariable("NATS_SUBJECT") ?? DefaultSubject;

        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += cancelHandler;

        try
        {
            var options = new NatsOpts
            {
                Url = serverUrl,
                Name = "radar-nats-viewer",
                AuthOpts = new NatsAuthOpts { Token = token },
            };

            await using var client = new NatsConnection(options);
            Console.WriteLine($"Connecting to {serverUrl}, subscribing to {subject}...");
            Console.WriteLine("Read-only viewer. Press Ctrl+C to exit.");

            await foreach (var message in client.SubscribeAsync<byte[]>(
                subject,
                cancellationToken: cancellation.Token))
            {
                DisplayMessage(message.Data);
            }

            return 0;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Console.WriteLine("Stopped.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"NATS receiver failed: {exception.Message}");
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
    }

    // Reads the token from the NATS server config on this laptop so it is not copied elsewhere.
    private static string? TryReadTokenFromLocalServerConfig()
    {
        string configPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "nats-server", "nats.conf");

        try
        {
            var match = Regex.Match(File.ReadAllText(configPath), "token:\\s*\"([^\"]+)\"");
            return match.Success ? match.Groups[1].Value : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void DisplayMessage(byte[]? payload)
    {
        if (payload is null)
        {
            Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} [invalid] <null payload>");
            return;
        }

        string raw = Encoding.UTF8.GetString(payload).TrimEnd('\r', '\n');
        string[] fields = raw.Split(',');

        if (fields.Length != 7 ||
            !TryParseField(fields[0], out int radarX) ||
            !TryParseField(fields[1], out int radarY) ||
            !TryParseField(fields[2], out int radarTheta) ||
            !TryParseField(fields[3], out int angle) ||
            !TryParseField(fields[4], out int distance) ||
            !TryParseField(fields[5], out int isObject) ||
            !TryParseField(fields[6], out int scanStep) ||
            radarTheta < 0 || radarTheta > 180 ||
            angle < 0 || angle > 180 ||
            distance <= 0)
        {
            Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} [invalid] {raw}");
            return;
        }

        Console.WriteLine(
            $"{DateTime.Now:HH:mm:ss.fff} radar=({radarX},{radarY})cm theta={radarTheta} deg " +
            $"angle={angle} deg distance={distance}cm " +
            $"object={isObject} scanStep={scanStep} | {raw}");
    }

    private static bool TryParseField(string value, out int result) =>
        int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
}
