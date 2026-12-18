using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Assertions;

/// <summary>A fake with a guild, a channel and a member, a virtual clock, and a way to run a slash command against it.</summary>
internal sealed class InteractionAssertionFixture : IAsyncDisposable
{
    public const string CallbackRoute = "POST /interactions/{interaction_id}/{interaction_token}/callback";

    public static readonly InteractionExecutionOptions Http = new() { Transport = InteractionTransport.Http };

    private InteractionAssertionFixture(FakeDiscord discord, FakeTimeProvider clock, ulong channel, ulong alice)
    {
        Discord = discord;
        Clock = clock;
        Channel = channel;
        Alice = alice;
    }

    public FakeDiscord Discord { get; }

    public FakeTimeProvider Clock { get; }

    public ulong Channel { get; }

    public ulong Alice { get; }

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static InteractionAssertionFixture Create()
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        return new InteractionAssertionFixture(discord, clock, general.Id, guild.Member("alice"));
    }

    /// <summary>Runs the slash command <c>ping</c> and gives the interaction to the handler.</summary>
    /// <param name="handler">What the bot does; <see langword="null"/> for a bot that stays silent.</param>
    /// <param name="options">The execution options.</param>
    /// <returns>The snapshot taken once the handler returned.</returns>
    public Task<InteractionResult> RunAsync(Func<Interaction, Task>? handler = null, InteractionExecutionOptions? options = null)
        => Discord.Interactions.SlashCommand("ping", Alice, Channel).ExecuteAsync(handler ?? (_ => Task.CompletedTask), options, Ct);

    /// <summary>Runs <c>ping</c> and answers it with a message.</summary>
    /// <param name="content">The content.</param>
    /// <param name="followups">The followups sent after the response.</param>
    /// <returns>The snapshot.</returns>
    public Task<InteractionResult> RunWithMessageAsync(string content = "Pong!", params string[] followups)
        => RunAsync(async i =>
        {
            await i.SendResponseAsync(InteractionCallback.Message(content), cancellationToken: Ct);
            foreach (var followup in followups)
            {
                await i.SendFollowupMessageAsync(followup, cancellationToken: Ct);
            }
        });

    public ValueTask DisposeAsync() => Discord.DisposeAsync();
}
