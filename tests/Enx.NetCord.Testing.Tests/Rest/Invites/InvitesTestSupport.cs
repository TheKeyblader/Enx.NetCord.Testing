using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;

namespace Enx.NetCord.Testing.Tests.Rest.Invites;

internal static class InvitesTestSupport
{
    /// <summary>A fake whose clock the test controls, started at <see cref="VirtualTimeProvider.DefaultNow"/>.</summary>
    public static FakeDiscord CreateWithClock(out FakeTimeProvider clock)
    {
        clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        return FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
    }
}
