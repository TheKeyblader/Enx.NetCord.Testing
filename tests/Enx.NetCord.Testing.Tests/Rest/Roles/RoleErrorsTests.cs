using System.Net;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.State;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest.Roles;

/// <summary>The catalog errors the role routes add (M1-REST-08).</summary>
public sealed class RoleErrorsTests
{
    [Fact]
    [Parity("30005")]
    public void FromStateFailure_MaxGuildRoles_Maps30005WithTheDocumentedMessage()
    {
        var error = DiscordError.FromStateFailure(new StateFailure(StateFailureKind.MaxGuildRoles, 1));

        Assert.Equal(
            (HttpStatusCode.BadRequest, 30005, "Maximum number of server roles reached (250)"),
            (error.Status, error.Code, error.Message)
        );
        Assert.True(DiscordError.TryCreateSimple(HttpStatusCode.BadRequest, 30005, out var simple));
        Assert.Equal(30005, simple.Code);
    }
}
