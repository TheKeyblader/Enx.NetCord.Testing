using System.Globalization;
using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.UrPermissions;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-209: which bits the bot may write in an overwrite (hypotheses HO1 to HO5 of <c>rest-validation.md</c>). The bot is no
/// administrator and lacks <c>MANAGE_MESSAGES</c> in the guild. The two overwrites it can never write itself, a grant of what it
/// lacks and of <c>MANAGE_ROLES</c>, are made by the user on a temporary category and a temporary channel: nothing is removed
/// from the bot, and everything goes with the temporary channels.
/// </summary>
internal sealed class Ur209OverwriteGrants : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-209";

    /// <inheritdoc />
    public string Title => "Permissions: what the bot may grant in a channel overwrite";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds);
        var plain = scenario.TempRole(g1, "ur209");

        DeclareCostsAndDeviations(scenario);

        scenario.Step("0.connect", "connect the bot (GUILDS)").Connect(bot);

        var botRole = OwnRole(scenario, "0.a", g1);
        scenario
            .Step("0.b", "guard: the bot is no administrator and lacks MANAGE_MESSAGES")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/roles")
            .Needs(botRole)
            .Expect(
                NotGranted(botRole, g1, Administrator | ManageMessages)
                    .Or("granted by the bot's role or @everyone: nothing would be refused", Expect.Status(200))
            )
            .Precondition();

        ParentCategory(scenario, g1, plain);
        DestinationCategory(scenario, bot, g1, botRole, plain);
        ManageRolesOverwrite(scenario, bot, g1, botRole, plain);
        Lists(scenario, g1, plain);

        scenario.Step("9.disconnect", "close the Gateway connection").Disconnect(bot);
    }

    private static void DeclareCostsAndDeviations(ScenarioBuilder scenario)
    {
        scenario.Costs(
            Cost.Quota("guild role creations", 1, "about 250 role creations per 48 h and guild, refusals included"),
            Cost.Quota("channels-create", 6, "no documented limit: Discord may rate-limit the creation of channels in a guild"),
            Cost.Note(
                "before the run: the bot of $G1 has ONE role, WITHOUT Administrator and Manage Messages (neither its role nor @everyone), and WITH View Channels, Manage Channels, Manage Roles and Send Messages; you can edit the permissions of the channels of $G1"
            )
        );
        scenario.Deviation("the steps are played in the order 2, 4, 1, 3, 5: the overwrite that 1 needs is the one 4 writes");
        scenario.Deviation(
            "1: the bot lacks MANAGE_MESSAGES in the guild; the existing overwrite that denies it is written by 4, in a category that allows it to the role of the bot, and the channel then leaves that category (1.0). 1.b is added: the control that the bot cannot grant MANAGE_MESSAGES there"
        );
        scenario.Deviation(
            "3 and 4: the overwrites that allow the role of the bot MANAGE_ROLES (3) or MANAGE_MESSAGES (4) are made by you (gestures A.1 and B.1): a bot that is no administrator cannot write them"
        );
    }

    // Step 2: the category denies the bot a bit it has in the guild.
    private static void ParentCategory(ScenarioBuilder scenario, Ref guild, Ref plain)
    {
        var category = Channel(
            scenario,
            "0.c",
            "category that denies the bot SEND_MESSAGES",
            guild,
            $$"""{"name": "probe-ur209-deny-<run>", "type": 4, "permission_overwrites": [{"id": {{scenario.Bot}}, "type": 1, "deny": "2048"}]}"""
        );
        var child = Channel(
            scenario,
            "0.d",
            "text channel in that category",
            guild,
            $$"""{"name": "probe-ur209-child-<run>", "type": 0, "parent_id": {{category}} }"""
        );
        scenario
            .Step("2", "allow on the child the bit the category denies to the bot (SEND_MESSAGES)")
            .Rest(HttpMethod.Put, $"/channels/{child}/permissions/{plain}")
            .Json($$"""{"type": 0, "allow": "2048"}""")
            .Expect(Expect.Status(204).Or("the category alone is the base", Expect.Status(403).Code(50013)))
            .Observe("error message", "message");
    }

    // Steps 4 and 1: a category that allows the role of the bot what it lacks, then the channel that took the bit there.
    private static void DestinationCategory(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref botRole, Ref plain)
    {
        var category = Channel(
            scenario,
            "0.e",
            "category, the destination of 4",
            guild,
            $$"""{"name": "probe-ur209-grant-<run>", "type": 4}"""
        );
        var moved = Channel(
            scenario,
            "0.f",
            "text channel outside any category",
            guild,
            $$"""{"name": "probe-ur209-moved-<run>", "type": 0}"""
        );
        scenario
            .Step("A.1", "you allow the role of the bot Manage Messages on the category probe-ur209-grant")
            .Human(
                $"in $G1, right-click the category probe-ur209-grant-… > Edit Category > Permissions: add the ROLE of the bot, set Manage Messages to ALLOW (the green check) and Save Changes; leave every other permission on the neutral slash: the step waits for this one alone",
                Allowed(category, botRole, ManageMessages).On(bot)
            );
        scenario
            .Step("A.2", "guard: the category allows the role of the bot MANAGE_MESSAGES")
            .Rest(HttpMethod.Get, $"/channels/{category}")
            .CaptureIfMatched("id", out var granting)
            .Expect(Expect.Status(200).WithBody("permission_overwrites", Json.Item(botRole, "allow", Json.Is("8192"))));

        scenario
            .Step("4", "move the channel into that category and deny MANAGE_MESSAGES there in the same body")
            .Rest(HttpMethod.Patch, $"/channels/{moved}")
            .Needs(granting)
            .Json($$"""{"parent_id": {{category}}, "permission_overwrites": [{"id": {{plain}}, "type": 0, "deny": "8192"}]}""")
            .CaptureIfMatched("id", out var written)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("permission_overwrites", Json.Item(plain, "deny", Json.Is("8192")))
                    .Or("the category of departure is the base", Expect.Status(403).Code(50013))
            )
            .Observe("error message", "message");

        scenario
            .Step("1.0", "move the channel out of the category: the bot lacks MANAGE_MESSAGES there again")
            .Rest(HttpMethod.Patch, $"/channels/{moved}")
            .Needs(written)
            .Json($$"""{"parent_id": null}""")
            .CaptureIfMatched("id", out var outside)
            .Expect(Expect.Status(200).WithBody("permission_overwrites", Json.Item(plain, "deny", Json.Is("8192"))));
        scenario
            .Step("1.b", "control: allow @everyone MANAGE_MESSAGES there")
            .Rest(HttpMethod.Put, $"/channels/{moved}/permissions/{guild}")
            .Needs(outside)
            .Json($$"""{"type": 0, "allow": "8192"}""")
            .Expect(Expect.Status(403).Code(50013).Or("accepted: step 1.a proves nothing", Expect.Status(204)));
        scenario
            .Step("1.a", "PUT the overwrite that already denies MANAGE_MESSAGES, with SEND_MESSAGES allowed in addition")
            .Rest(HttpMethod.Put, $"/channels/{moved}/permissions/{plain}")
            .Needs(outside)
            .Json($$"""{"type": 0, "allow": "2048", "deny": "8192"}""")
            .Expect(Expect.Status(204).Or("the whole entry is judged", Expect.Status(403).Code(50013)))
            .Observe("error message", "message");
    }

    // Step 3: a channel that allows the role of the bot MANAGE_ROLES.
    private static void ManageRolesOverwrite(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref botRole, Ref plain)
    {
        var channel = Channel(
            scenario,
            "0.g",
            "text channel for the MANAGE_ROLES overwrite",
            guild,
            $$"""{"name": "probe-ur209-manage-<run>", "type": 0}"""
        );
        scenario
            .Step("B.1", "you allow the role of the bot Manage Permissions on the channel probe-ur209-manage")
            .Human(
                $"in $G1, right-click the channel probe-ur209-manage-… > Edit Channel > Permissions: add the ROLE of the bot, set Manage Permissions to ALLOW (the green check) and Save Changes; leave every other permission on the neutral slash: the step waits for this one alone",
                Allowed(channel, botRole, ManageRoles).On(bot)
            );
        scenario
            .Step("B.2", "guard: the channel allows the role of the bot MANAGE_ROLES")
            .Rest(HttpMethod.Get, $"/channels/{channel}")
            .CaptureIfMatched("id", out var manages)
            .Expect(Expect.Status(200).WithBody("permission_overwrites", Json.Item(botRole, "allow", Json.Is("268435456"))));

        scenario
            .Step("3.a", "allow a bit the bot does not have (MANAGE_MESSAGES)")
            .Rest(HttpMethod.Put, $"/channels/{channel}/permissions/{plain}")
            .Needs(manages)
            .Json($$"""{"type": 0, "allow": "8192"}""")
            .Expect(Expect.Status(204).Or("refused", Expect.Status(403).Code(50013)))
            .Observe("error message", "message");
        scenario
            .Step("3.b", "add the MANAGE_ROLES bit")
            .Rest(HttpMethod.Put, $"/channels/{channel}/permissions/{plain}")
            .Needs(manages)
            .Json($$"""{"type": 0, "allow": "268443648"}""")
            .Expect(Expect.Status(204).Or("reserved to an administrator", Expect.Status(403).Code(50013)))
            .Observe("error message", "message");
        scenario
            .Step("3.c", "create a channel whose overwrite allows MANAGE_ROLES")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json(
                $$"""{"name": "probe-ur209-created-<run>", "type": 0, "permission_overwrites": [{"id": {{plain}}, "type": 0, "allow": "268435456"}]}"""
            )
            .CaptureIfCreated("id", out var unexpected)
            .Cleanup(HttpMethod.Delete, $"/channels/{unexpected}")
            .Expect(Expect.Status(403).Code(50013).Or("created", Expect.Status(201)))
            .Observe("error message", "message");
    }

    // Step 5: the list of a body.
    private static void Lists(ScenarioBuilder scenario, Ref guild, Ref plain)
    {
        var channel = Channel(scenario, "0.h", "text channel for the lists", guild, $$"""{"name": "probe-ur209-list-<run>", "type": 0}""");
        scenario
            .Step("5.a", "PATCH a list with a forbidden bit, then an unknown role")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json(
                $$"""{"permission_overwrites": [{"id": {{plain}}, "type": 0, "allow": "8192"}, {"id": {{scenario.Unknown}}, "type": 0, "allow": "0"}]}"""
            )
            .Expect(
                Expect
                    .Status(403)
                    .Code(50013)
                    .Or("the target of every entry is judged first", Expect.Status(404).Code(10011))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("error message", "message");
        scenario
            .Step("5.b", "PATCH a list that names the same role twice")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json(
                $$"""{"permission_overwrites": [{"id": {{plain}}, "type": 0, "allow": "2048"}, {"id": {{plain}}, "type": 0, "deny": "2048"}]}"""
            )
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("permission_overwrites", Json.CountAtMost(1))
                    .WithBody("permission_overwrites", Json.Item(plain, "deny", Json.Is("2048")))
                    .WithBody("permission_overwrites", Json.Item(plain, "allow", Json.Is("0")))
                    .Or("a repeated target is refused", Expect.Status(400).Code(50035))
                    .Or("another entry is written", Expect.Status(200))
            )
            .Observe("overwrites", "permission_overwrites")
            .Observe("errors tree", "errors");
    }

    private static Ref Channel(ScenarioBuilder scenario, string number, string title, Ref guild, ProbeJson body)
    {
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json(body)
            .Capture("id", out var channel, "channel" + number.Replace(".", "", StringComparison.Ordinal))
            .Cleanup(HttpMethod.Delete, $"/channels/{channel}")
            .Expect(Expect.Status(201));
        return channel;
    }

    // Adding the role to the permissions of a channel is an update of its own: only the wanted allow ends the gesture.
    private static EventCompletion Allowed(Ref channel, Ref role, ulong permission) =>
        HumanCompletion.Event(
            Dispatch
                .Named("CHANNEL_UPDATE")
                .Where("id", Json.Is(channel))
                .Where("permission_overwrites", Json.Item(role, "allow", Json.Is(permission.ToString(CultureInfo.InvariantCulture))))
        );
}
