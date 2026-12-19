using System.Text;
using NATS.Client.Core;
using RadarCoverageMonitor.Core;

namespace RadarCoverageMonitor.Runtime;

/// <summary>
/// Connects to NATS, feeds radar messages to the monitor, runs one planning round at a time and records
/// every round in the experiment log. The console and the window both sit on top of this class.
/// Events arrive on background threads; a window must marshal them to its own thread.
/// </summary>
public sealed class MonitorRuntime
{
    private const int PlanRepeatSeconds = 5;

    private readonly object _gate = new();
    private readonly JsonlExperimentLog? _log;
    private bool _planPending = true;
    private PlanTrigger _pendingTrigger = PlanTrigger.Startup;
    private string? _operatorGoal;
    private Task? _running;
    private string _connectionState = "Not started";
    private FinalPlan? _lastPlan;
    private FinalPlan? _provisional;
    private bool _planning;

    public MonitorRuntime(MonitorSettings settings, JsonlExperimentLog? log = null)
    {
        Settings = settings;
        Monitor = new CoverageMonitor(settings, RadarRegistry.CreateDefault(settings));
        _log = log;
    }

    public MonitorSettings Settings { get; }

    public CoverageMonitor Monitor { get; }

    /// <summary>Plain-text status lines, for example "radar pi1 ONLINE (stable)".</summary>
    public event Action<string>? LogMessage;

    /// <summary>A plan changed: the algorithm-only plan (true) or the final one (false).</summary>
    public event Action<FinalPlan, bool>? PlanUpdated;

    /// <summary>The connection state or the planning state changed.</summary>
    public event Action? StateChanged;

    public string ConnectionState => Read(() => _connectionState);

    public string? OperatorGoal => Read(() => _operatorGoal);

    /// <summary>The newest final plan that was not discarded as outdated.</summary>
    public FinalPlan? LastPlan => Read(() => _lastPlan);

    /// <summary>The algorithm-only plan of the round in progress, if any.</summary>
    public FinalPlan? ProvisionalPlan => Read(() => _provisional);

    public bool Planning => Read(() => _planning);

    public string? LogFile => _log?.PathFor(DateTimeOffset.Now);

    /// <summary>Keeps the goal for all later plans (until cleared) and plans again now.</summary>
    public void SetOperatorGoal(string? goal)
    {
        lock (_gate)
        {
            _operatorGoal = string.IsNullOrWhiteSpace(goal) ? null : goal.Trim();
            _planPending = true;
            _pendingTrigger = PlanTrigger.Operator;
        }
        Emit(_operatorGoal is null ? "operator goal cleared" : $"operator goal: {_operatorGoal}");
    }

    public void RequestPlan(PlanTrigger trigger)
    {
        lock (_gate)
        {
            _planPending = true;
            _pendingTrigger = trigger;
        }
    }

    /// <summary>Adds a bottom-edge radar (at most 5 in total) and plans again.</summary>
    public bool TryAddRadar(string id, int x, out string? error)
    {
        if (!Monitor.TryAddBottomRadar(id, x, out error))
        {
            return false;
        }
        Emit($"radar {id} added at x={x}; it joins the plan once its data has been stable for {Settings.RecoverStable.TotalSeconds:0} s");
        RequestPlan(PlanTrigger.Added);
        return true;
    }

    public async Task RunAsync(NatsEndpoint endpoint, CancellationToken cancellationToken)
    {
        await using var client = new NatsConnection(new NatsOpts
        {
            Url = endpoint.Url,
            Name = "radar-coverage-monitor",
            AuthOpts = new NatsAuthOpts { Token = endpoint.Token },
            // The client's own default is 5 s; the LLM may take up to LlmTimeout (the coordinator enforces it).
            RequestTimeout = Settings.LlmTimeout + TimeSpan.FromSeconds(5),
        });
        client.ConnectionOpened += (_, _) =>
        {
            SetConnectionState("Connected");
            return default;
        };
        client.ConnectionDisconnected += (_, _) =>
        {
            SetConnectionState("Disconnected, reconnecting...");
            return default;
        };

        SetConnectionState("Connecting...");
        var coordinator = new PlanCoordinator(Monitor, new NatsPlanProvider(client));

        Task receiver = Task.Run(async () =>
        {
            await foreach (NatsMsg<byte[]> message in client.SubscribeAsync<byte[]>(endpoint.Subject, cancellationToken: cancellationToken))
            {
                if (message.Data is null)
                {
                    continue;
                }
                MessageOutcome outcome = Monitor.OnMessage(message.Subject, Encoding.UTF8.GetString(message.Data), DateTimeOffset.UtcNow);
                Handle(outcome.Events);
            }
        }, CancellationToken.None);

        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            int ticks = 0;
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                Handle(Monitor.Tick(DateTimeOffset.UtcNow));
                StartPlanIfNeeded(coordinator, client, cancellationToken);

                // NATS keeps no old messages, so a display opened later would never see the plan.
                // Repeating the newest one lets any late subscriber catch up within seconds.
                if (++ticks % PlanRepeatSeconds == 0)
                {
                    await RepeatLastPlanAsync(client, cancellationToken);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }

        try
        {
            await receiver;
        }
        catch (OperationCanceledException)
        {
            // The subscription ends with the cancellation.
        }
        SetConnectionState("Stopped");
    }

    private async Task RepeatLastPlanAsync(NatsConnection client, CancellationToken cancellationToken)
    {
        FinalPlan? plan = LastPlan;
        if (plan is null)
        {
            return;
        }
        try
        {
            await client.PublishAsync(
                PlanProtocol.ResultSubject,
                PlanProtocol.Serialize(PlanProtocol.ToResult(plan, Settings.Field.GridCm)),
                cancellationToken: cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The connection is down; the next repeat will try again.
        }
    }

    private void Handle(IEnumerable<TrackerEvent> events)
    {
        foreach (TrackerEvent trackerEvent in events)
        {
            bool offline = trackerEvent.Kind == TrackerEventKind.WentOffline;
            Emit($"radar {trackerEvent.RadarId} {(offline ? "OFFLINE" : "ONLINE (stable)")}");
            RequestPlan(offline ? PlanTrigger.Offline : PlanTrigger.Recovered);
        }
    }

    private void StartPlanIfNeeded(PlanCoordinator coordinator, NatsConnection client, CancellationToken cancellationToken)
    {
        PlanTrigger trigger;
        string? goal;
        lock (_gate)
        {
            // One round at a time; changes that arrive meanwhile are planned right after it.
            if (!_planPending || (_running is not null && !_running.IsCompleted))
            {
                return;
            }
            _planPending = false;
            trigger = _pendingTrigger;
            goal = _operatorGoal;
            _planning = true;
            _provisional = null;
            _running = Task.Run(() => RunPlanAsync(coordinator, client, trigger, goal, cancellationToken), CancellationToken.None);
        }
        StateChanged?.Invoke();
    }

    private async Task RunPlanAsync(PlanCoordinator coordinator, NatsConnection client, PlanTrigger trigger, string? goal, CancellationToken cancellationToken)
    {
        try
        {
            FinalPlan plan = await coordinator.RunAsync(
                trigger,
                goal,
                onProvisional: provisional =>
                {
                    lock (_gate)
                    {
                        _provisional = provisional;
                    }
                    PlanUpdated?.Invoke(provisional, true);
                },
                cancellationToken);

            lock (_gate)
            {
                if (!plan.IsStale)
                {
                    _lastPlan = plan;
                }
            }
            WriteLog(plan);
            Emit(plan.IsStale
                ? $"plan v{plan.StateVersion} discarded: {plan.FallbackReason}"
                : $"plan v{plan.StateVersion} ({trigger}): {plan.Source}, coverage {plan.Coverage:P1}" +
                  (plan.FallbackReason is null ? "" : $" [{plan.FallbackReason}]"));
            PlanUpdated?.Invoke(plan, false);

            if (!plan.IsStale)
            {
                await client.PublishAsync(
                    PlanProtocol.ResultSubject,
                    PlanProtocol.Serialize(PlanProtocol.ToResult(plan, Settings.Field.GridCm)),
                    cancellationToken: cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch (Exception exception)
        {
            Emit($"planning failed: {exception.Message}");
        }
        finally
        {
            lock (_gate)
            {
                _planning = false;
                _provisional = null;
            }
            StateChanged?.Invoke();
        }
    }

    private void WriteLog(FinalPlan plan)
    {
        if (_log is null)
        {
            return;
        }
        try
        {
            DateTimeOffset now = DateTimeOffset.Now;
            _log.Append(ExperimentRecord.From(plan, now, Settings.Field.GridCm), now);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Emit($"could not write the experiment log: {exception.Message}");
        }
    }

    private void SetConnectionState(string state)
    {
        lock (_gate)
        {
            _connectionState = state;
        }
        Emit($"NATS: {state}");
        StateChanged?.Invoke();
    }

    private void Emit(string message) => LogMessage?.Invoke($"{DateTime.Now:HH:mm:ss} {message}");

    private T Read<T>(Func<T> read)
    {
        lock (_gate)
        {
            return read();
        }
    }
}
