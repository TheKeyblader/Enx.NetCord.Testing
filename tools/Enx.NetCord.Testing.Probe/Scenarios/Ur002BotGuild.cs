using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-002: the bot that joins or leaves a guild, seen from the Gateway. The expectation is the hypothesis of the point (amendment 04B
/// of ADR 0004): <c>GUILD_CREATE</c> alone on arrival, <c>GUILD_DELETE</c> with the <c>id</c> only on departure. Both gestures are
/// human (the OAuth2 invitation, the kick) and are left to MP-04B: their steps keep the intended dispatches in the plan and are not run
/// by the tool. What the tool does now is the connection with the privileged intent <c>GUILD_MEMBERS</c> and the check that the
/// <c>GUILD_CREATE</c> of $G1 arrives at the start with no <c>GUILD_MEMBER_ADD</c>.
/// </summary>
internal sealed class Ur002BotGuild : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-002";

    /// <inheritdoc />
    public string Title => "The bot joins or leaves a guild, on the Gateway";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var g2 = scenario.GuildWithoutBot("G2");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildUsers);

        scenario.Deviation("the guild the bot joins and leaves is $G2 (the guild it is not a member of), which is in the whitelist");
        scenario.Deviation(
            "1 and 2 are human gestures (the invitation by its OAuth2 URL, the kick by a moderator): NotAutomated, with the intended dispatches kept in the plan for MP-04B"
        );
        scenario.Deviation(
            "0.connect is added: it connects with the privileged intent GUILD_MEMBERS (to activate in the developer portal) and checks the start of the session"
        );

        scenario
            .Step("0.connect", "connect the bot (GUILDS, GUILD_MEMBERS): the guilds it is in arrive as GUILD_CREATE alone")
            .Connect(bot)
            .ExpectDispatches(bot, window =>
                window.Scope(g1).InOrder(Dispatch.Named("GUILD_CREATE").Where("id", Json.Is(g1))).Never("GUILD_MEMBER_ADD")
            );

        scenario
            .Step("1", "invite the bot to $G2: GUILD_CREATE seen, without GUILD_MEMBER_ADD for the bot")
            .NotAutomated(
                "the invitation is an OAuth2 authorization by a human with Manage Server on $G2 (MP-04B prints the URL and waits for the GUILD_CREATE); the bot cannot join a guild by itself"
            )
            .ExpectDispatches(bot, window =>
                window
                    .Scope(g2)
                    .InOrder(Dispatch.Named("GUILD_CREATE").Where("id", Json.Is(g2)))
                    .Never("GUILD_MEMBER_ADD")
                    .Or("a GUILD_MEMBER_ADD of the bot follows the GUILD_CREATE", other =>
                        other.InOrder(
                            Dispatch.Named("GUILD_CREATE").Where("id", Json.Is(g2)),
                            Dispatch.Named("GUILD_MEMBER_ADD").Where("user.id", Json.Is(scenario.Bot))
                        )
                    )
                    .Or("a GUILD_MEMBER_ADD of the bot comes first", other =>
                        other.InOrder(
                            Dispatch.Named("GUILD_MEMBER_ADD").Where("user.id", Json.Is(scenario.Bot)),
                            Dispatch.Named("GUILD_CREATE").Where("id", Json.Is(g2))
                        )
                    )
            );

        scenario
            .Step("2", "kick the bot from $G2: GUILD_DELETE with the id only")
            .NotAutomated(
                "the kick is a moderator's gesture on $G2 (MP-04B); the bot could leave by DELETE /users/@me/guilds/$G2, which would not be the expulsion of the point"
            )
            .ExpectDispatches(bot, window =>
                window
                    .Scope(g2)
                    .InOrder(Dispatch.Named("GUILD_DELETE").Where("id", Json.Is(g2)).Where("unavailable", Json.Absent))
                    .Or("GUILD_DELETE with unavailable false", other =>
                        other.InOrder(Dispatch.Named("GUILD_DELETE").Where("id", Json.Is(g2)).Where("unavailable", Json.Is(false)))
                    )
                    .Or("GUILD_DELETE with unavailable true", other =>
                        other.InOrder(Dispatch.Named("GUILD_DELETE").Where("id", Json.Is(g2)).Where("unavailable", Json.Is(true)))
                    )
            );

        scenario.Step("9.disconnect", "close the bot").Disconnect(bot);
    }
}
