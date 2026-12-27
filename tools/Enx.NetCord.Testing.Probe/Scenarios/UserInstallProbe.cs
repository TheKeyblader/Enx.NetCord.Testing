using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>What the scenarios of an application installed by a user (UR-125, UR-135) share: the preparation check, the reading
/// of an interaction payload and the answer to it.</summary>
internal static class UserInstallProbe
{
    /// <summary>Permissions Discord keeps for a response (<c>ATTACH_FILES | EMBED_LINKS | MENTION_EVERYONE | USE_EXTERNAL_EMOJIS</c>).</summary>
    public const string ResponseBits = "442368";

    /// <summary><see cref="ResponseBits"/> without <c>MENTION_EVERYONE</c>: what <c>@everyone</c> of <c>$G2</c> gives once that right is off.</summary>
    public const string ResponseBitsWithoutMention = "311296";

    // A window on a human step closes on the dispatch that ended it: it must not eat into the 3 s of the response that follows.
    private static readonly TimeSpan PayloadQuiet = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan PayloadMax = TimeSpan.FromSeconds(1);

    /// <summary>Step <c>0.app</c>: User Install is enabled and no Interactions Endpoint URL takes the interactions away from the Gateway.</summary>
    public static void RequireUserInstall(ScenarioBuilder scenario) =>
        scenario
            .Step("0.app", "the application allows a user install and receives its interactions on the Gateway")
            .Rest(HttpMethod.Get, $"/applications/@me")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("integration_types_config.1", Json.Present)
                    .WithBody("interactions_endpoint_url", Json.AbsentOrNull)
                    .Or(
                        "User Install is not enabled: Developer Portal > Installation > Installation Contexts, then install it on $Operator",
                        Expect.Status(200).WithBody("integration_types_config.1", Json.Absent)
                    )
                    .Or(
                        "an Interactions Endpoint URL is set: remove it in General Information, or no interaction reaches the Gateway",
                        Expect.Status(200).WithBody("interactions_endpoint_url", Json.Present)
                    )
            )
            .Observe("integration types", "integration_types_config")
            .Observe("users who installed the application", "approximate_user_install_count")
            .Precondition();

    /// <summary>An interaction of type 2 or 3 as the Gateway delivers it.</summary>
    public static DispatchMatcher Interaction() => Dispatch.Named("INTERACTION_CREATE");

    /// <summary>
    /// Judges the payload of the interaction that ended a human step: <paramref name="expected"/> (and never
    /// <paramref name="never"/>), else the first matching alternative, else "another payload".
    /// </summary>
    public static void Payload(
        DispatchWindowBuilder window,
        DispatchMatcher expected,
        DispatchMatcher? never = null,
        params (string Label, DispatchMatcher Matcher)[] alternatives
    )
    {
        window.InOrder(expected).Window(PayloadQuiet, PayloadMax);
        if (never is not null)
        {
            window.Never(never);
        }

        foreach (var (label, matcher) in alternatives)
        {
            window.Or(label, other => other.InOrder(matcher));
        }

        window.Or("another payload (see the observations of the step)", other => other.InOrder(Interaction()));
    }

    /// <summary>Records what the two points read in a payload.</summary>
    public static StepBuilder ObservePayload(this StepBuilder step) =>
        step.Observe("authorizing_integration_owners", "authorizing_integration_owners")
            .Observe("context", "context")
            .Observe("app_permissions", "app_permissions")
            .Observe("member.permissions", "member.permissions")
            .Observe("guild", "guild")
            .Observe("channel", "channel")
            .Observe("data.resolved", "data.resolved");

    /// <summary>The initial response of an interaction, expected 204.</summary>
    public static StepBuilder Respond(this StepBuilder step, Ref id, SecretRef token, ProbeJson body) =>
        step.Rest(HttpMethod.Post, $"/interactions/{id}/{token}/callback", ProbeAuth.None).Json(body).Expect(Expect.Status(204));

    /// <summary>A message response (type 4), with a button when <paramref name="button"/> names its <c>custom_id</c>.</summary>
    public static ProbeJson Message(string content, string? button = null, bool ephemeral = false)
    {
        var flags = ephemeral ? ", \"flags\": 64" : string.Empty;
        return ProbeJson.FromLiteral($$"""{"type": 4, "data": {"content": "{{content}}"{{flags}}{{Button(button)}} } }""");
    }

    /// <summary>The body of a followup, with a button when <paramref name="button"/> names its <c>custom_id</c>.</summary>
    public static ProbeJson Followup(string content, string? button = null) =>
        ProbeJson.FromLiteral($$"""{"content": "{{content}}"{{Button(button)}}}""");

    private static string Button(string? customId) =>
        customId is null
            ? string.Empty
            : $$""", "components": [{"type": 1, "components": [{"type": 2, "style": 1, "label": "Probe: click me", "custom_id": "{{customId}}"}]}]""";

    /// <summary>A follow-up refused because the interaction already holds its five (UR-126).</summary>
    public static RestExpectation LimitReached() => Expect.Status(400).Code(40094);
}
