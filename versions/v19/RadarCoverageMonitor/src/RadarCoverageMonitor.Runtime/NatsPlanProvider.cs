using NATS.Client.Core;
using RadarCoverageMonitor.Core;

namespace RadarCoverageMonitor.Runtime;

/// <summary>Sends the request to the Python LLM service with NATS request/reply.</summary>
public sealed class NatsPlanProvider : IPlanProvider
{
    private readonly NatsConnection _client;

    public NatsPlanProvider(NatsConnection client) => _client = client;

    public async Task<string?> RequestAsync(string requestJson, CancellationToken cancellationToken)
    {
        NatsMsg<string> reply = await _client.RequestAsync<string, string>(
            PlanProtocol.RequestSubject, requestJson, cancellationToken: cancellationToken);
        return reply.Data;
    }
}
