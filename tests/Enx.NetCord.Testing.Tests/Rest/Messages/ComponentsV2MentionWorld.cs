using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest.Messages;

/// <summary>
/// A guild with a channel, three members and a role, and a Components V2 layout that names them in text displays at several depths, plus one
/// member only in a button label.
/// </summary>
internal sealed class ComponentsV2MentionWorld
{
    public ComponentsV2MentionWorld(FakeDiscord discord)
    {
        var guild = discord.Seed.Guild("Test");
        Channel = guild.TextChannel("general").Id;
        Alice = guild.Member("alice");
        Bob = guild.Member("bob");
        Carol = guild.Member("carol");
        Role = guild.Role("Team");
    }

    public ulong Channel { get; }

    public ulong Alice { get; }

    public ulong Bob { get; }

    /// <summary>Named by a button label only: never mentioned.</summary>
    public ulong Carol { get; }

    public ulong Role { get; }

    /// <summary>
    /// A container (a section, then a text) followed by a top-level text: Bob comes before Alice in document order, and is named twice.
    /// </summary>
    public IMessageComponentProperties[] Layout() =>
        [
            new ComponentContainerProperties([
                new ComponentSectionProperties(
                    new ButtonProperties("label", $"<@{Carol}>", ButtonStyle.Primary),
                    [new TextDisplayProperties($"hello <@{Bob}>")]
                ),
                new TextDisplayProperties($"<@&{Role}> @everyone"),
            ]),
            new TextDisplayProperties($"<@{Alice}> <@{Bob}>"),
        ];

    public static IMessageComponentProperties[] Naming(ulong user) => [new TextDisplayProperties($"<@{user}>")];

    public void AssertEverything(RestMessage message)
    {
        Assert.Equal([Bob, Alice], message.MentionedUsers.Select(user => user.Id));
        Assert.Equal([Role], message.MentionedRoleIds);
        Assert.True(message.MentionEveryone);
    }

    public void AssertUsersOnly(RestMessage message)
    {
        Assert.Equal([Bob, Alice], message.MentionedUsers.Select(user => user.Id));
        Assert.Empty(message.MentionedRoleIds);
        Assert.False(message.MentionEveryone);
    }

    public static void AssertOnly(RestMessage message, params ulong[] users)
    {
        Assert.Equal(users, message.MentionedUsers.Select(user => user.Id));
        Assert.Empty(message.MentionedRoleIds);
        Assert.False(message.MentionEveryone);
    }
}
