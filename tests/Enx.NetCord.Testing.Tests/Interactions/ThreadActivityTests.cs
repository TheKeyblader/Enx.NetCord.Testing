using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// The messages an interaction writes in a thread are activity of that thread, from which its archiving is counted (ADR 0020, § 3). An
/// ephemeral message is not in the thread.
/// </summary>
public sealed class ThreadActivityTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("callback:4")]
    [Parity("rule:followups")]
    public async Task ExecuteAsync_ResponseAndFollowupInAThread_AreItsActivity()
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var bob = discord.Seed.User("bob");
        var guild = discord.Seed.Guild("Test", ownerId: bob);
        var thread = guild.TextChannel("general").Thread("topic", bob).Id;
        DateTimeOffset LastActivity() => discord.State.FindChannel(thread)!.Thread!.LastActivityAt;

        await discord
            .Interactions.SlashCommand("ping", bob, thread)
            .ExecuteAsync(
                async interaction =>
                {
                    clock.Advance(TimeSpan.FromSeconds(1));
                    await interaction.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
                    Assert.Equal(clock.GetUtcNow(), LastActivity());

                    var responded = clock.GetUtcNow();
                    clock.Advance(TimeSpan.FromSeconds(1));
                    await interaction.SendFollowupMessageAsync(
                        new InteractionMessageProperties { Content = "hidden", Flags = MessageFlags.Ephemeral },
                        cancellationToken: Ct
                    );
                    Assert.Equal(responded, LastActivity());

                    await interaction.SendFollowupMessageAsync("seen", cancellationToken: Ct);
                    Assert.Equal(clock.GetUtcNow(), LastActivity());
                },
                cancellationToken: Ct
            );
    }
}
