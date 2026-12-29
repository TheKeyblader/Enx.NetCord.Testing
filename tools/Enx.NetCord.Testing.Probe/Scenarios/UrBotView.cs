using Enx.NetCord.Testing.Probe.Model;
using static Enx.NetCord.Testing.Probe.Scenarios.UrPermissions;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// What the points about what the bot sees (UR-214, UR-228) share: the bot hides channels from itself through temporary roles of the
/// run, below its own, which it gives itself and takes back with the guild permission <c>MANAGE_ROLES</c> alone.
/// </summary>
internal static class UrBotView
{
    public const long Obfuscated = 1L << 17;

    /// <summary>Steps <c>0.a</c> to <c>0.c</c>: the own role of the bot, no administrator, and above the three roles of the run.</summary>
    public static Ref HidingGuards(ScenarioBuilder scenario, Ref guild, Ref roleA, Ref roleB, Ref roleC)
    {
        var botRole = OwnRole(scenario, "0.a", guild);
        scenario
            .Step("0.b", "guard: the bot is no administrator")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/roles")
            .Needs(botRole)
            .Expect(
                NotGranted(botRole, guild, Administrator)
                    .Or("the bot or @everyone has Administrator: nothing would be hidden", Expect.Status(200))
            )
            .Precondition();
        // Without this the bot could give itself a role it cannot take back.
        scenario
            .Step("0.c", "guard: the role of the bot is above the three roles of the run")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/roles")
            .Needs(botRole)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("$", Json.RoleAbove(botRole, roleA))
                    .WithBody("$", Json.RoleAbove(botRole, roleB))
                    .WithBody("$", Json.RoleAbove(botRole, roleC))
            )
            .Precondition();
        return botRole;
    }

    /// <summary>
    /// The bot gives itself a role of the run. The removal is registered with the grant, after what the step comes after: the cleanup
    /// takes the role back before it deletes the channels created earlier.
    /// </summary>
    public static StepBuilder GiveRole(ScenarioBuilder scenario, string number, string title, Ref guild, Ref role) =>
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Put, $"/guilds/{guild}/members/{scenario.Bot}/roles/{role}")
            .Cleanup(HttpMethod.Delete, $"/guilds/{guild}/members/{scenario.Bot}/roles/{role}")
            .Expect(Expect.Status(204));

    /// <summary>The bot takes a role of the run back from itself.</summary>
    public static StepBuilder TakeRole(ScenarioBuilder scenario, string number, string title, Ref guild, Ref role) =>
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Delete, $"/guilds/{guild}/members/{scenario.Bot}/roles/{role}")
            .Expect(Expect.Status(204));

    /// <summary><c>CHANNEL_UPDATE</c> of a channel the bot no longer sees.</summary>
    public static DispatchMatcher Masked(Ref channel) =>
        Dispatch.Named("CHANNEL_UPDATE").Where("id", Json.Is(channel)).Where("flags", Json.AnyBit(Obfuscated));

    /// <summary><c>CHANNEL_UPDATE</c> of a channel in clear.</summary>
    public static DispatchMatcher Clear(Ref channel) =>
        Dispatch.Named("CHANNEL_UPDATE").Where("id", Json.Is(channel)).Where("flags", Json.NoBit(Obfuscated));

    /// <summary><c>GUILD_MEMBER_UPDATE</c> of the bot, sent without <c>GUILD_MEMBERS</c>.</summary>
    public static DispatchMatcher MemberUpdate(ScenarioBuilder scenario) =>
        Dispatch.Named("GUILD_MEMBER_UPDATE").Where("user.id", Json.Is(scenario.Bot));
}
