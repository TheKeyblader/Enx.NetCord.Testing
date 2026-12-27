using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-003: users and direct messages. The expectation of a step is the hypothesis of the point (M1-REST-01), which the fake follows
/// where it is implemented: a group DM without a valid OAuth2 grant is 403 <c>50025</c>, an unknown recipient is 404 <c>10013</c>,
/// a WebP avatar is accepted, and <c>GET /users/@me</c> has the fields the fake renders. A DM toward another bot is 403 <c>50007</c>
/// in the point but the fake does not refuse it yet ("manque"): the expectation is the hypothesis of the point and the named
/// alternative "(current fake)" is what the fake answers. The tool opens a DM with the accounts of <c>Users:*</c> only (ADR 0015,
/// § 7), so the DM with the bot itself (2.b) is left to a human.
/// </summary>
internal sealed class Ur003Users : IProbeScenario
{
    private const string TinyWebp = "data:image/webp;base64,UklGRhoAAABXRUJQVlA4TA0AAAAvAAAAEAcQERGIiP4HAA==";

    /// <inheritdoc />
    public string Id => "UR-003";

    /// <inheritdoc />
    public string Title => "Users and DM";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var otherBot = scenario.User("OtherBot");
        var unknown = scenario.Unknown;

        scenario.Costs(
            Cost.Destructive(
                "step 3 changes the avatar of the bot (a 1x1 WebP): the bot keeps it, the tool cannot restore the previous one, and Discord limits how often an avatar changes (step 3 is run last)"
            )
        );
        scenario.Deviation(
            "3 is run after 4: the point asks to change the avatar last (a rate limit), so the copy of GET /users/@me of 4 is taken before the change"
        );
        scenario.Deviation(
            "2.b: the tool only opens a DM with an account of Users:* (ADR 0015, 7): the bot itself is not one, so the request would be refused by the guard before it left; the step is left to a human gesture (a curl by the operator)"
        );
        scenario.Deviation(
            "2.c: the other bot is Users:OtherBot, which the run needs (a key that is optional for the other scenarios); if Discord creates the DM channel, the run closes it at the end"
        );
        scenario.Deviation("3: the small WebP is a 1x1 pixel image written in the plan; the journal keeps its type and size only");

        scenario
            .Step("1", "open a group DM with an access token that is not valid")
            .Rest(HttpMethod.Post, $"/users/@me/channels")
            .Json($$"""{"access_tokens": ["x"], "nicks": {} }""")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50025)
                    .Or("the token is judged as a form field", Expect.Status(400).Code(50035))
                    .Or("the token is unauthorized", Expect.Status(401))
            )
            .Observe("error message", "message");

        scenario
            .Step("2.a", "open a DM with a user that does not exist")
            .Rest(HttpMethod.Post, $"/users/@me/channels")
            .Json($$"""{"recipient_id": {{unknown}} }""")
            .Expect(Expect.Status(404).Code(10013).Or("the recipient is a form field", Expect.Status(400).Code(50035)))
            .Observe("error message", "message");

        scenario
            .Step("2.b", "open a DM with the bot itself")
            .NotAutomated(
                "the guard of ADR 0015 (7) lets the tool open a DM with an account of Users:* only, and the bot is not one: a human sends POST /users/@me/channels {\"recipient_id\": $APP}; the intended result is 403 50007 (the fake refuses it, CannotMessageUser)"
            );

        scenario
            .Step("2.c", "open a DM with another bot")
            .Rest(HttpMethod.Post, $"/users/@me/channels")
            .Json($$"""{"recipient_id": {{otherBot}} }""")
            .CaptureIfCreated("id", out var dm)
            .Cleanup(HttpMethod.Delete, $"/channels/{dm}")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50007)
                    .Or(
                        "a DM channel with a bot is created (the fake does not refuse it yet)",
                        Expect.Status(200).WithBody("type", Json.Is(1))
                    )
                    .Or("refused as a form field", Expect.Status(400).Code(50035))
            )
            .Observe("error message", "message");

        scenario
            .Step("4", "read the current user")
            .Rest(HttpMethod.Get, $"/users/@me")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("bot", Json.Is(true))
                    .WithBody("discriminator", Json.Is("0"))
                    .WithBody("verified", Json.Is(true))
                    .WithBody("mfa_enabled", Json.Is(false))
                    .WithBody("global_name", Json.Null)
                    // After a first run the bot has the avatar of step 3: this expectation is then a known mismatch (probe.md). The
                    // "observed" of the summary shows <profile avatar>; the hash stays in the JSONL.
                    .WithBody("avatar", Json.AbsentOrNull)
                    .WithBody("banner", Json.AbsentOrNull)
                    .WithBody("flags", Json.Is(0))
                    .WithBody("public_flags", Json.Is(0))
            )
            .Observe("email", "email")
            .Observe("locale", "locale")
            .Observe("current user", "$");

        scenario
            .Step("3", "change the avatar to a small WebP")
            .Rest(HttpMethod.Patch, $"/users/@me")
            .Json(ProbeJson.FromLiteral(new System.Text.Json.Nodes.JsonObject { ["avatar"] = TinyWebp }.ToJsonString()))
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("avatar", Json.Present)
                    .Or("WebP refused, or the avatar changes too often", Expect.Status(400).Code(50035))
            )
            .Observe("error tree", "errors");
    }
}
