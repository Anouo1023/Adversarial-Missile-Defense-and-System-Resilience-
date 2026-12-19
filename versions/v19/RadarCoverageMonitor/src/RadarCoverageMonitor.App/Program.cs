using RadarCoverageMonitor.Core;
using RadarCoverageMonitor.Runtime;

// Console monitor: the same engine as the window (RadarCoverageMonitor.Ui), with text output.
NatsEndpoint endpoint;
try
{
    endpoint = NatsEndpoint.FromEnvironment();
}
catch (InvalidOperationException exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

var runtime = new MonitorRuntime(
    RuntimeConfig.SettingsFromEnvironment(),
    new JsonlExperimentLog(RuntimeConfig.LogDirectory()));

runtime.LogMessage += message => Console.WriteLine(message);
runtime.PlanUpdated += (plan, provisional) =>
{
    if (!plan.IsStale)
    {
        PrintPlan(provisional ? "provisional" : "final", plan);
    }
};

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, args) =>
{
    args.Cancel = true;
    cancellation.Cancel();
};

Console.WriteLine($"Connecting to {endpoint.Url}, subscribing to {endpoint.Subject}. Press Ctrl+C to exit.");
Console.WriteLine($"Experiment log: {runtime.LogFile}");
try
{
    await runtime.RunAsync(endpoint, cancellation.Token);
    Console.WriteLine("Stopped.");
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"Monitor failed: {exception.Message}");
    return 1;
}

static void PrintPlan(string label, FinalPlan plan)
{
    string online = plan.OnlineIds.Count == 0 ? "none" : string.Join(", ", plan.OnlineIds);
    Console.WriteLine($"--- plan v{plan.StateVersion} ({plan.Trigger}, {label}) online: {online}");
    if (plan.OnlineIds.Count == 0)
    {
        Console.WriteLine("No radar available; coverage 0%.");
        return;
    }

    string source = plan.Source == PlanSource.Llm ? $"LLM ({plan.Model ?? "unknown model"})" : "algorithm";
    string weighted = plan.WeightedCoverage is { } w ? $", weighted {w:P1}" : "";
    Console.WriteLine($"Current coverage {plan.CurrentCoverage:P1} -> {plan.Coverage:P1}{weighted} (5 cm grid estimate), movement {plan.TotalMovement} cm, source: {source}");
    if (plan.FallbackReason is not null)
    {
        Console.WriteLine($"Note: {plan.FallbackReason}");
    }
    foreach ((string id, RadarPose pose) in plan.Poses)
    {
        Console.WriteLine($"  {id}: X={pose.X} Y={pose.Y} Theta={pose.Theta}");
    }
}
