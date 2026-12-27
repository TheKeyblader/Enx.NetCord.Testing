using System.Reflection;
using System.Text.Json.Serialization;
using Enx.NetCord.Testing.Gateway;
using Enx.NetCord.Testing.Serialization;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Architecture;

/// <summary>
/// Amendment 06B of ADR 0006: one serialization context per transport, generated with the same options, so that a REST DTO nested in a Gateway
/// payload is written with the same bytes on both sides; a resource that is a whole <c>d</c> goes through <see cref="FakeDiscordJsonContext"/>.
/// Cross-cutting test: it covers no row of <c>docs/parity</c>.
/// </summary>
public sealed class JsonContextTests
{
    private static readonly string RestNamespace = typeof(FakeDiscordJsonContext).Namespace!;
    private static readonly string GatewayNamespace = typeof(GatewayJsonContext).Namespace!;

    [Fact]
    public void Contexts_OfTheCoreLibrary_AreTheRestOneAndTheGatewayOne()
    {
        var contexts = typeof(FakeDiscord)
            .Assembly.GetTypes()
            .Where(type => type.IsSubclassOf(typeof(JsonSerializerContext)))
            .Select(type => type.Name);

        Assert.Equal([nameof(FakeDiscordJsonContext), nameof(GatewayJsonContext)], contexts.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Contexts_GenerationOptions_AreTheSame()
    {
        var rest = OptionsOf(typeof(FakeDiscordJsonContext));

        Assert.NotEmpty(rest);
        Assert.Equal(rest, OptionsOf(typeof(GatewayJsonContext)));

        // No naming policy and no global converter: a DTO names its own properties.
        Assert.DoesNotContain(rest, option =>
            option.StartsWith(nameof(JsonSourceGenerationOptionsAttribute.PropertyNamingPolicy), StringComparison.Ordinal)
            || option.StartsWith(nameof(JsonSourceGenerationOptionsAttribute.Converters), StringComparison.Ordinal)
        );

        // A root may override the generation mode of its context.
        Assert.All(RootsOf(typeof(FakeDiscordJsonContext)).Concat(RootsOf(typeof(GatewayJsonContext))), root =>
            Assert.DoesNotContain(root.NamedArguments, argument => argument.MemberName == nameof(JsonSerializableAttribute.GenerationMode))
        );
    }

    [Fact]
    public void GatewayContext_Roots_AreOnlyGatewayPayloads()
    {
        var roots = RootTypesOf(typeof(GatewayJsonContext));

        Assert.NotEmpty(roots);
        var offenders = roots.Where(root => !IsGatewayPayload(root)).Select(root => root.ToString()).ToList();
        Assert.True(
            offenders.Count == 0,
            "A Discord resource is a root of FakeDiscordJsonContext only; write it with that context, or wrap it in a payload of Gateway/:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, offenders)
        );
        Assert.Empty(roots.Intersect(RootTypesOf(typeof(FakeDiscordJsonContext))));
    }

    [Theory]
    [InlineData(typeof(HelloPayload), true)]
    [InlineData(typeof(Testing.Gateway.Dispatch.GuildRoleEventPayload), true)] // the role is nested: allowed
    [InlineData(typeof(List<UnavailableGuildPayload>), true)]
    [InlineData(typeof(MessageResponse), false)]
    [InlineData(typeof(List<UserResponse>), false)]
    [InlineData(typeof(UserResponse[]), false)]
    [InlineData(typeof(Dictionary<string, GuildRoleResponse>), false)]
    public void IsGatewayPayload_Sample_IsDetected(Type root, bool expected) => Assert.Equal(expected, IsGatewayPayload(root));

    /// <summary>Tells whether a root is a shape of the Gateway, or a collection of them: no resource of <c>Serialization/</c> in it.</summary>
    private static bool IsGatewayPayload(Type root)
    {
        var parts = Unwrap(root).ToList();
        return parts.Exists(part => IsIn(part, GatewayNamespace)) && !parts.Exists(part => IsIn(part, RestNamespace));
    }

    private static bool IsIn(Type type, string name) =>
        type.Namespace is { } actual && (actual == name || actual.StartsWith(name + ".", StringComparison.Ordinal));

    private static IEnumerable<Type> Unwrap(Type type) =>
        type.HasElementType ? Unwrap(type.GetElementType()!) : [type, .. type.GetGenericArguments().SelectMany(Unwrap)];

    /// <summary>Gets the options written on the attribute of a context, constructor arguments included.</summary>
    private static List<string> OptionsOf(Type context)
    {
        var attribute = Assert.Single(context.GetCustomAttributesData(), data =>
            data.AttributeType == typeof(JsonSourceGenerationOptionsAttribute)
        );
        return
        [
            .. attribute.ConstructorArguments.Select(argument => argument.ToString()),
            .. attribute.NamedArguments.Select(argument => argument.ToString()).Order(StringComparer.Ordinal),
        ];
    }

    private static List<CustomAttributeData> RootsOf(Type context) =>
        [.. context.GetCustomAttributesData().Where(data => data.AttributeType == typeof(JsonSerializableAttribute))];

    private static List<Type> RootTypesOf(Type context) => [.. RootsOf(context).Select(root => (Type)root.ConstructorArguments[0].Value!)];
}
