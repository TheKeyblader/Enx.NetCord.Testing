using Enx.NetCord.Testing.Probe.Model;
using static Enx.NetCord.Testing.Probe.Scenarios.ScenarioLabels;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-003: users and direct messages. The main expectation of a step is what Discord answered on 2026-12-10 (the "Réponse" of the
/// point): an access token that is not valid and a recipient that does not exist are 400 <c>50033</c>, a DM toward another bot is
/// 400 <c>50007</c> and creates no channel, a WebP avatar is accepted. The named alternative "(current fake, before PAR-REST-01A)" is
/// what the fake answers until it is aligned. The fields of <c>GET /users/@me</c> that belong to the account (<c>avatar</c>,
/// <c>discriminator</c>, <c>mfa_enabled</c>) are not compared. The DM with the bot itself (2.b, never observed) goes under the
/// named exception of amendment 15F of ADR 0015; its expectation is the one of the point, which the fake follows.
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

        scenario.CostsOf(
            Cost.Destructive(
                "step 3 gives the bot an avatar (a 1x1 WebP) and the cleanup removes it; the tool cannot put an earlier avatar back, so 3.0 stops step 3 when the bot has one (--steps 3 includes 3.0); if Discord refuses the removal (it limits how often an avatar changes), remove it in the developer portal"
            ),
            "3"
        );
        scenario.Deviation(
            "3 is run after 4: the point asks to change the avatar last (a rate limit), so the copy of GET /users/@me of 4 is taken before the change"
        );
        scenario.Deviation(
            "2.b: the DM with the bot itself goes under a named exception of ADR 0015 (amendment 15F, 3): the recipient is the ID read from GET /users/@me; if Discord creates the channel, nothing is written in it and the run closes it at the end"
        );
        scenario.Deviation(
            "2.c: the other bot is Users:OtherBot, which the run needs (a key that is optional for the other scenarios); if Discord creates the DM channel, the run closes it at the end"
        );
        scenario.Deviation("3: the small WebP is a 1x1 pixel image written in the plan; the journal keeps its type and size only");
        scenario.Deviation(
            "3.0 is added: step 3 is only sent when the bot has no avatar, the one state the tool can put back. After the run of 2026-12-10 the bot has the avatar that run gave it, so 3 stays unsent until it is removed in the developer portal"
        );
        scenario.Deviation(
            "4: avatar, discriminator and mfa_enabled are not compared: they belong to the account (after a first run the bot has the avatar of step 3)"
        );

        scenario
            .Step("1", "open a group DM with an access token that is not valid")
            .Rest(HttpMethod.Post, $"/users/@me/channels")
            .Json($$"""{"access_tokens": ["x"], "nicks": {} }""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50033)
                    .Or(CurrentFakeUntil("the grant is refused as a permission", "PAR-REST-01A"), Expect.Status(403).Code(50025))
                    .Or("the token is judged as a form field", Expect.Status(400).Code(50035))
                    .Or("the token is unauthorized", Expect.Status(401))
            )
            .Observe("error message", "message");

        scenario
            .Step("2.a", "open a DM with a user that does not exist")
            .Rest(HttpMethod.Post, $"/users/@me/channels")
            .Json($$"""{"recipient_id": {{unknown}} }""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50033)
                    .Or(CurrentFakeUntil("the user is unknown", "PAR-REST-01A"), Expect.Status(404).Code(10013))
                    .Or("the recipient is a form field", Expect.Status(400).Code(50035))
            )
            .Observe("error message", "message");

        // Never observed: the expectation is the one of the point, which the fake follows; the form of 2.c is the first alternative.
        scenario
            .Step("2.b", "open a DM with the bot itself")
            .Rest(HttpMethod.Post, $"/users/@me/channels")
            .Json($$"""{"recipient_id": {{scenario.Bot}} }""")
            .SelfDirectMessage()
            .CaptureIfCreated("id", out var selfDm)
            .Cleanup(HttpMethod.Delete, $"/channels/{selfDm}")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50007)
                    .Or("refused like another bot, the form observed in 2.c", Expect.Status(400).Code(50007))
                    .Or("an invalid recipient, like 2.a", Expect.Status(400).Code(50033))
                    .Or("a DM channel with the bot itself is created", Expect.Status(200).WithBody("type", Json.Is(1)))
            )
            .Observe("error message", "message");

        scenario
            .Step("2.c", "open a DM with another bot")
            .Rest(HttpMethod.Post, $"/users/@me/channels")
            .Json($$"""{"recipient_id": {{otherBot}} }""")
            .CaptureIfCreated("id", out var dm)
            .Cleanup(HttpMethod.Delete, $"/channels/{dm}")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50007)
                    .Or(
                        CurrentFakeUntil("a DM channel with a bot is created", "PAR-REST-01A"),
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
                    .WithBody("verified", Json.Is(true))
                    .WithBody("global_name", Json.Null)
                    .WithBody("banner", Json.AbsentOrNull)
                    .WithBody("accent_color", Json.AbsentOrNull)
                    .WithBody("email", Json.AbsentOrNull)
                    .WithBody("locale", Json.Is("en-US"))
                    .WithBody("flags", Json.Is(0))
                    .WithBody("public_flags", Json.Is(0))
            )
            .Observe("email", "email")
            .Observe("locale", "locale")
            .Observe("current user", "$");

        // An avatar cannot be read back as an image: the tool can only restore its absence (ADR 0015 (7)).
        scenario
            .Step("3.0", "check that the bot has no avatar, before step 3 gives it one")
            .Rest(HttpMethod.Get, $"/users/@me")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("avatar", Json.Null)
                    .Or("the bot has an avatar, which step 3 would lose", Expect.Status(200).WithBody("avatar", Json.Present))
            )
            .Precondition();

        scenario
            .Step("3", "change the avatar to a small WebP")
            .Rest(HttpMethod.Patch, $"/users/@me")
            .Json(ProbeJson.FromLiteral(new System.Text.Json.Nodes.JsonObject { ["avatar"] = TinyWebp }.ToJsonString()))
            .Cleanup(HttpMethod.Patch, $"/users/@me", $$"""{"avatar": null}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("avatar", Json.Present)
                    .Or("WebP refused, or the avatar changes too often", Expect.Status(400).Code(50035))
            )
            .Observe("error tree", "errors");
    }
}
