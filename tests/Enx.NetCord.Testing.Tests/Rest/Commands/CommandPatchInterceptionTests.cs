using System.Net;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Commands;

/// <summary>
/// Where the refusals of <c>PATCH …/commands/{command_id}</c> sit in the pipeline (ADR 0005): the structural <c>50035</c> comes before an armed
/// <c>Intercept</c> rule and leaves it armed, while a refusal the state decides (what depends on the type of the command) comes after it, so the
/// rule is consumed by that request and the state is never asked.
/// </summary>
public sealed class CommandPatchInterceptionTests
{
    private const string PatchRoute = "PATCH /applications/{application_id}/commands/{command_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity(PatchRoute)]
    public async Task ModifyGlobalApplicationCommandAsync_NameRefusedByTheState_ConsumesAnArmedInterceptRule()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "d"),
            cancellationToken: Ct
        );
        using var rule = discord.Rest.Intercept(PatchRoute, RestEffect.Error(HttpStatusCode.BadGateway));

        // Structural refusal (a name of 33 characters): before the interception, the rule stays armed.
        var structural = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGlobalApplicationCommandAsync(
                discord.ApplicationId,
                created.Id,
                o => o.Name = new string('a', 33),
                cancellationToken: Ct
            )
        );
        Assert.Equal("BASE_TYPE_BAD_LENGTH", Assert.Single(FieldErrors(structural, "name")).Code);

        // Refusal decided by the state (a capital letter on a slash command): the interception answers first and the rule is consumed.
        var intercepted = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGlobalApplicationCommandAsync(discord.ApplicationId, created.Id, o => o.Name = "Greet", cancellationToken: Ct)
        );
        Assert.Equal(HttpStatusCode.BadGateway, intercepted.StatusCode);

        var refused = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGlobalApplicationCommandAsync(discord.ApplicationId, created.Id, o => o.Name = "Greet", cancellationToken: Ct)
        );
        Assert.Equal("STRING_TYPE_REGEX", Assert.Single(FieldErrors(refused, "name")).Code);
    }

    [Fact]
    [Parity(PatchRoute)]
    public async Task ModifyGlobalApplicationCommandAsync_DescriptionRefusedByTheState_ConsumesAnArmedInterceptRule()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "d"),
            cancellationToken: Ct
        );
        using var rule = discord.Rest.Intercept(PatchRoute, RestEffect.Error(HttpStatusCode.BadGateway));

        var intercepted = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGlobalApplicationCommandAsync(
                discord.ApplicationId,
                created.Id,
                o => o.Description = string.Empty,
                cancellationToken: Ct
            )
        );
        Assert.Equal(HttpStatusCode.BadGateway, intercepted.StatusCode);

        var refused = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGlobalApplicationCommandAsync(
                discord.ApplicationId,
                created.Id,
                o => o.Description = string.Empty,
                cancellationToken: Ct
            )
        );
        Assert.Equal("BASE_TYPE_BAD_LENGTH", Assert.Single(FieldErrors(refused, "description")).Code);
    }
}
