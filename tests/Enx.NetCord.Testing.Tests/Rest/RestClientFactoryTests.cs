using Enx.NetCord.Testing.Rest;
using NetCord;
using NetCord.Logging;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest;

/// <summary>M5-01C: what the REST configuration of a fake client keeps of the caller's one.</summary>
public sealed class RestClientFactoryTests
{
    [Fact]
    public void CreateConfiguration_NoCaller_LeavesTheSettingsOfTheBotUnset()
    {
        using var harness = new RestTestHarness();

        var configuration = RestClientFactory.CreateConfiguration(harness.Context);

        Assert.Null(configuration.Version);
        Assert.Null(configuration.DefaultRequestProperties);
        Assert.Null(configuration.Logger);
    }

    [Fact]
    public void CreateConfiguration_FallbackLogger_IsUsedOnlyWhenTheCallerHasNone()
    {
        using var harness = new RestTestHarness();
        var (own, fallback) = (new ConsoleLogger(), new ConsoleLogger());

        var withoutCaller = RestClientFactory.CreateConfiguration(harness.Context, fallbackLogger: fallback);
        var withoutLogger = RestClientFactory.CreateConfiguration(harness.Context, new() { Version = ApiVersion.V9 }, fallback);
        var withLogger = RestClientFactory.CreateConfiguration(harness.Context, new() { Logger = own }, fallback);

        Assert.Same(fallback, withoutCaller.Logger);
        Assert.Same(fallback, withoutLogger.Logger);
        Assert.Equal(ApiVersion.V9, withoutLogger.Version);
        Assert.Same(own, withLogger.Logger);
    }
}
