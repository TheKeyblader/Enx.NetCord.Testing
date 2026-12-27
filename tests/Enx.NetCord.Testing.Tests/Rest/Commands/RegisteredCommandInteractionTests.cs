using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest.Commands;

/// <summary>
/// A registered command gives its ID to <c>data.id</c> of the interactions that invoke it (M2-07); a command that was never registered keeps the
/// ad hoc ID of M2-01 where no command is visible. Validating an invocation against the registered definition is covered by
/// <c>Interactions/CommandRegistryValidationTests</c>.
/// </summary>
public sealed class RegisteredCommandInteractionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<ulong> InvokeAsync(FakeDiscord discord, string name, ulong user, ulong channel)
    {
        ulong id = 0;
        await discord
            .Interactions.SlashCommand(name, user, channel)
            .ExecuteAsync(
                i =>
                {
                    id = ((SlashCommandInteraction)i).Data.Id;
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );
        return id;
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_GlobalCommandIsRegistered_UsesItsIdAsDataId()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var registered = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("ping", "Ping"),
            cancellationToken: Ct
        );

        var id = await InvokeAsync(discord, "ping", alice, general.Id);

        Assert.Equal(registered.Id, id);
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_GuildCommandOfTheSameNameAsAGlobalOne_WinsInThatGuild()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var other = discord.Seed.Guild("Other");
        var otherGeneral = other.TextChannel("general");
        var bob = other.Member("bob");
        using var rest = discord.CreateRestClient();
        var global = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("ping", "Global"),
            cancellationToken: Ct
        );
        var local = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("ping", "Local"),
            cancellationToken: Ct
        );

        Assert.Equal(local.Id, await InvokeAsync(discord, "ping", alice, general.Id));
        Assert.Equal(global.Id, await InvokeAsync(discord, "ping", bob, otherGeneral.Id));
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_CommandDeletedAfterRegistration_FallsBackToAnAdHocId()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var registered = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("ping", "Ping"),
            cancellationToken: Ct
        );
        await rest.DeleteGlobalApplicationCommandAsync(discord.ApplicationId, registered.Id, cancellationToken: Ct);

        var id = await InvokeAsync(discord, "ping", alice, general.Id);

        Assert.NotEqual(0UL, id);
        Assert.NotEqual(registered.Id, id);
        Assert.Equal(id, await InvokeAsync(discord, "ping", alice, general.Id));
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_UnregisteredCommandWhereNoCommandIsVisible_KeepsItsStableAdHocId()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var other = discord.Seed.Guild("Other");
        using var rest = discord.CreateRestClient();
        var registered = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            other.Id,
            new SlashCommandProperties("other", "Other"),
            cancellationToken: Ct
        );

        var first = await InvokeAsync(discord, "ping", alice, general.Id);
        var second = await InvokeAsync(discord, "ping", alice, general.Id);

        Assert.Equal(first, second);
        Assert.NotEqual(registered.Id, first);
    }
}
