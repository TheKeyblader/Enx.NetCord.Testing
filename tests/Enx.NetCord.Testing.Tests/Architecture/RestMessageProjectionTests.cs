using System.Text.RegularExpressions;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Architecture;

/// <summary>
/// A message answered by a route goes through <c>MessageWire.ToRestResponse</c>, which applies what an application without the
/// <c>MESSAGE_CONTENT</c> intent may read. A route that projects a message another way would show content the application does not have.
/// Cross-cutting test: it covers no row of <c>docs/parity</c>.
/// </summary>
public sealed partial class RestMessageProjectionTests
{
    private const string Projector = "src/Enx.NetCord.Testing/Rest/Routes/Messages/MessageWire.cs";

    // The unfiltered projection (qualified or imported with `using static`), or a message DTO built by hand.
    [GeneratedRegex(@"\bMessageWire\s*\.\s*ToResponse\b|\busing\s+static\s+[\w.:]*\bMessageWire\s*;|\bnew\s+MessageResponse\b")]
    private static partial Regex Bypass();

    private static bool Bypasses(string source) => Bypass().IsMatch(RestIsolationScanner.Sanitize(source));

    [Fact]
    public void RestSources_NeverProjectAMessageWithoutTheContentRule()
    {
        var root = RestIsolationScanner.FindRepositoryRoot();
        var files = Directory.EnumerateFiles(Path.Combine(root, "src", "Enx.NetCord.Testing", "Rest"), "*.cs", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Where(path => path != Projector)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(files);
        Assert.True(File.Exists(Path.Combine(root, Projector)), $"'{Projector}' moved: update this test.");
        var offenders = files.Where(path => Bypasses(File.ReadAllText(Path.Combine(root, path)))).ToList();
        Assert.True(
            offenders.Count == 0,
            "A route answers a message through MessageWire.ToRestResponse (MESSAGE_CONTENT intent):"
            + Environment.NewLine
            + string.Join(Environment.NewLine, offenders));
    }

    [Theory]
    [InlineData("var body = MessageWire.ToResponse(message, request.State.FindUser);", true)]
    [InlineData("using static Enx.NetCord.Testing.Rest.Routes.Messages.MessageWire;", true)]
    [InlineData("var body = new MessageResponse { Id = id };", true)]
    [InlineData("var body = MessageWire.ToRestResponse(message, request.State);", false)]
    [InlineData("// MessageWire.ToResponse is not to be called here", false)]
    public void Bypass_Sample_IsDetected(string source, bool expected) => Assert.Equal(expected, Bypasses(source));
}
