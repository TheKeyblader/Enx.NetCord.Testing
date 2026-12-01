using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Tests.Rest.Pins;

internal static class PinsTestSupport
{
    /// <summary>The seed options of a message that is already pinned, as a user other than the bot would have left it (no system message).</summary>
    public static SeededMessageOptions Pinned => new() { Pinned = true };

    /// <summary>The ID of the guild-less (DM) channel between the bot and a user, opened by the fake.</summary>
    public static ulong OpenDm(FakeDiscord discord, ulong userId)
        => discord.State.GetOrCreateDmChannel(new CreateDmChannelInput(userId)).Value.Channel.Id;
}
