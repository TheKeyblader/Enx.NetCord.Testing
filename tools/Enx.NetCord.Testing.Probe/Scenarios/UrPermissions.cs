using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>What the permission points (UR-192 to UR-194, ADR 0019) share: the permission bits and the own role of the bot.</summary>
internal static class UrPermissions
{
    public const ulong CreateInstantInvite = 1UL << 0;
    public const ulong KickMembers = 1UL << 1;
    public const ulong Administrator = 1UL << 3;
    public const ulong ManageChannels = 1UL << 4;
    public const ulong ViewChannel = 1UL << 10;
    public const ulong SendMessages = 1UL << 11;
    public const ulong Connect = 1UL << 20;
    public const ulong MuteMembers = 1UL << 22;
    public const ulong ManageRoles = 1UL << 28;
    public const ulong ManageWebhooks = 1UL << 29;

    /// <summary>
    /// Reads the member of the bot and keeps its only role, the managed one Discord gave it: the role a scenario checks and asks the
    /// user to edit. A bot that carries another role captures nothing, and every step that needs the role is then inconclusive.
    /// </summary>
    public static Ref OwnRole(ScenarioBuilder scenario, string number, Ref guild)
    {
        scenario
            .Step(number, "guard: the bot has one role only, its own managed one")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/members/{scenario.Bot}")
            .CaptureIfMatched("roles[0]", out var own, "botRole")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("roles[0]", Json.Present)
                    .WithBody("roles[1]", Json.Absent)
                    .Or("the bot carries other roles: remove them by hand", Expect.Status(200).WithBody("roles[1]", Json.Present))
            )
            .Observe("roles of the bot", "roles");
        return own;
    }

    /// <summary>The expectation that neither the own role of the bot nor <c>@everyone</c> grants any bit of <paramref name="bits"/>.</summary>
    public static RestExpectation NotGranted(Ref botRole, Ref guild, ulong bits) =>
        Expect.Status(200).WithBody("$", Json.RoleWithout(botRole, bits)).WithBody("$", Json.RoleWithout(guild, bits));
}
