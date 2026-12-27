using Enx.NetCord.Testing.Probe.Rest;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// A scripted transport behind the guard, as the HTTP handler of a real run is: the guard before the request leaves, what it keeps
/// after a 2xx. A refused request never reaches <paramref name="inner"/> and is listed in <paramref name="refusals"/>.
/// </summary>
internal sealed class GuardedTransport(IProbeRestTransport inner, TargetPolicy policy, List<string> refusals) : IProbeRestTransport
{
    public async Task<ProbeRestResponse> SendAsync(ProbeRestRequest request, CancellationToken cancellationToken)
    {
        var payload = GuardPayload.Of(request.Body);
        try
        {
            policy.Check(request.Method, request.Path, payload, request.Exemption);
        }
        catch (ProbeGuardException refusal)
        {
            refusals.Add($"{request.Step} {request.Method} {request.RouteTemplate}: {refusal.Message}");
            return ProbeRestResponse.Failed(RestFailure.Refused, refusal.Message);
        }

        var reply = await inner.SendAsync(request, cancellationToken);
        if (reply.Status is >= 200 and < 300)
        {
            policy.Record(request.Method, request.Path, payload, request.Exemption, reply.BodyText);
        }

        return reply;
    }
}
