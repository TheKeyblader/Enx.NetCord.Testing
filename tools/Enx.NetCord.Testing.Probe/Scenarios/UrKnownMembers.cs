using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// The precondition that a configured account is a member of the guild, for the scenarios whose expectations or cleanup need it
/// (UR-145, UR-150). It protects nobody else: the presences, voice states and members of third parties are left out of the frames by
/// <c>GatewayFramePrivacy.Screen</c>.
/// </summary>
internal static class UrKnownMembers
{
    /// <summary>Declares the precondition: <c>GET</c> of the member.</summary>
    /// <param name="scenario">The scenario.</param>
    /// <param name="number">The number of the step (<c>0.g</c>).</param>
    /// <param name="title">The title of the step.</param>
    /// <param name="guild">The guild.</param>
    /// <param name="account">The account that must be a member of it.</param>
    /// <param name="withoutServerVoiceFlags">Also asks that the member is neither server muted nor server deafened.</param>
    public static void Require(
        ScenarioBuilder scenario,
        string number,
        string title,
        Ref guild,
        Ref account,
        bool withoutServerVoiceFlags = false
    )
    {
        var expectation = Expect.Status(200).WithBody("user.id", Json.Is(account));
        if (withoutServerVoiceFlags)
        {
            expectation = expectation.WithBody("mute", Json.Is(false)).WithBody("deaf", Json.Is(false));
        }

        scenario.Step(number, title).Rest(HttpMethod.Get, $"/guilds/{guild}/members/{account}").Expect(expectation).Precondition();
    }
}
