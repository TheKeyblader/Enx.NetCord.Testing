using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// The preconditions of a scenario whose connection receives presences or voice states. The capture drops the payloads of guilds
/// outside the whitelist and of private messages of third parties, not those of another member of a whitelisted guild: the only
/// way to keep their presence, activities or voice state out of the journal is that there is no such member. These steps prove,
/// before any <c>IDENTIFY</c>, that the bot is in <c>$G1</c> only and that <c>$G1</c> holds three members: the bot,
/// <c>$Operator</c> and <c>$Second</c>.
/// </summary>
internal static class UrKnownMembers
{
    /// <summary>Declares the four preconditions, numbered <paramref name="prefix"/> followed by 1 to 4.</summary>
    /// <param name="scenario">The scenario.</param>
    /// <param name="prefix">The start of the step numbers (<c>0.g</c>): in the section of the connection they protect.</param>
    /// <param name="guild">The only guild the bot may be in.</param>
    /// <param name="operatorUser">The operator.</param>
    /// <param name="second">The second account.</param>
    /// <param name="withoutServerVoiceFlags">Also asks that <c>$Second</c> is neither server muted nor server deafened.</param>
    public static void Require(
        ScenarioBuilder scenario,
        string prefix,
        Ref guild,
        Ref operatorUser,
        Ref second,
        bool withoutServerVoiceFlags = false
    )
    {
        scenario
            .Step(prefix + "1", "guard: the bot is in $G1 only (the GUILD_CREATE of another guild would journal its members)")
            .Rest(HttpMethod.Get, $"/users/@me/guilds")
            .Expect(Expect.Status(200).WithBody("[0].id", Json.Is(guild)).WithBody("[1]", Json.Absent))
            .Precondition();

        scenario
            .Step(prefix + "2", "guard: $Operator is a member of $G1")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/members/{operatorUser}")
            .Expect(Expect.Status(200).WithBody("user.id", Json.Is(operatorUser)))
            .Precondition();

        var expectation = Expect.Status(200).WithBody("user.id", Json.Is(second));
        if (withoutServerVoiceFlags)
        {
            expectation = expectation.WithBody("mute", Json.Is(false)).WithBody("deaf", Json.Is(false));
        }

        scenario
            .Step(
                prefix + "3",
                withoutServerVoiceFlags
                    ? "guard: $Second is a member of $G1, not server muted nor deafened (a mute from before the run must not be lifted)"
                    : "guard: $Second is a member of $G1"
            )
            .Rest(HttpMethod.Get, $"/guilds/{guild}/members/{second}")
            .Expect(expectation)
            .Precondition();

        scenario
            .Step(prefix + "4", "guard: $G1 has three members, the bot, $Operator and $Second (another one would be journaled)")
            .Rest(HttpMethod.Get, $"/guilds/{guild}")
            .Query("with_counts", "true")
            .Expect(Expect.Status(200).WithBody("approximate_member_count", Json.Is(3)))
            .Precondition()
            .Observe("approximate_member_count", "approximate_member_count");
    }
}
