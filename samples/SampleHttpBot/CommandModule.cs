using NetCord;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;

namespace SampleHttpBot;

/// <summary>The slash commands of the sample HTTP bot.</summary>
public sealed class CommandModule : ApplicationCommandModule<HttpApplicationCommandContext>
{
    [SlashCommand("ping", "Checks that the bot is alive")]
    public string Ping() => "Pong!";

    [SlashCommand("members", "Counts the members of the server", Contexts = [InteractionContextType.Guild])]
    public async Task MembersAsync()
    {
        // Discord waits three seconds for the first response. Defer it before doing anything that takes time.
        await RespondAsync(InteractionCallback.DeferredMessage());

        var guild = await Context.Client.GetGuildAsync(Context.Interaction.GuildId!.Value, withCounts: true);

        // The first followup of a deferred response replaces its "Bot is thinking…" message.
        await FollowupAsync($"This server has {guild.ApproximateUserCount} members.");
    }
}
