using NetCord.Services.ApplicationCommands;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Services;

/// <summary>
/// Dependency injection of the harness (M2-08, ADR 0008, § 2): the test's provider, one scope per execution when it resolves
/// <c>IServiceScopeFactory</c>, disposed before <c>ExecuteAsync</c> returns; a provider without scope factory is passed as is.
/// </summary>
public sealed class ServicesScopeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ApplicationCommandService<SlashCommandContext> Probes()
    {
        var service = new ApplicationCommandService<SlashCommandContext>();
        service.AddModule<ProbeModule>();
        return service;
    }

    [Fact]
    [Parity("services:scoped-services")]
    public async Task ExecuteAsync_ProviderWithScopeFactory_RunsEachExecutionInANewScopeDisposedBeforeReturning()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general").Id;
        var alice = guild.Member("alice");
        var services = new ScopingServiceProvider();
        await using var bot = await discord.Services().UseServices(services).AddApplicationCommands(Probes()).BuildAsync(Ct);

        var first = await bot.ExecuteAsync(discord.Interactions.SlashCommand("probe", alice, general), Ct);
        Assert.True(Assert.Single(services.Scopes).IsDisposed);
        var second = await bot.ExecuteAsync(discord.Interactions.SlashCommand("probe", alice, general), Ct);

        Assert.Equal(2, services.Scopes.Count);
        Assert.All(services.Scopes, scope => Assert.True(scope.IsDisposed));
        Assert.Equal($"probe {services.Scopes[0].Probe.Id}", first.Interaction.Response!.Content);
        Assert.Equal($"probe {services.Scopes[1].Probe.Id}", second.Interaction.Response!.Content);
        Assert.NotEqual(services.Scopes[0].Probe.Id, services.Scopes[1].Probe.Id);
    }

    [Fact]
    [Parity("services:scoped-services")]
    public async Task ExecuteAsync_ModuleThrows_DisposesTheScopeBeforeRethrowing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general").Id;
        var alice = guild.Member("alice");
        var services = new ScopingServiceProvider();
        var commands = new ApplicationCommandService<SlashCommandContext>();
        commands.AddModule<SlashModule>();
        await using var bot = await discord.Services().UseServices(services).AddApplicationCommands(commands).BuildAsync(Ct);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bot.ExecuteAsync(discord.Interactions.SlashCommand("boom", alice, general), Ct)
        );

        Assert.True(Assert.Single(services.Scopes).IsDisposed);
    }

    [Fact]
    [Parity("services:scoped-services")]
    public async Task ExecuteAsync_ProviderWithoutScopeFactory_IsPassedAsIs()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general").Id;
        var alice = guild.Member("alice");
        var services = new FlatServiceProvider();
        await using var bot = await discord.Services().UseServices(services).AddApplicationCommands(Probes()).BuildAsync(Ct);

        var first = await bot.ExecuteAsync(discord.Interactions.SlashCommand("probe", alice, general), Ct);
        var second = await bot.ExecuteAsync(discord.Interactions.SlashCommand("probe", alice, general), Ct);

        Assert.Equal($"probe {services.Probe.Id}", first.Interaction.Response!.Content);
        Assert.Equal($"probe {services.Probe.Id}", second.Interaction.Response!.Content);
        Assert.False(services.Probe.IsDisposed);
    }

    [Fact]
    [Parity("services:scoped-services")]
    public async Task DisposeAsync_NeverDisposesTheProvider()
    {
        await using var discord = FakeDiscord.Create();
        var services = new FlatServiceProvider();
        var bot = await discord.Services().UseServices(services).AddApplicationCommands(Probes()).BuildAsync(Ct);

        await bot.DisposeAsync();

        Assert.False(services.Probe.IsDisposed);
    }
}
