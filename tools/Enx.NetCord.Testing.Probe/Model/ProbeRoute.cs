using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Enx.NetCord.Testing.Probe.Model;

/// <summary>One piece of a route: literal text, a reference or a secret.</summary>
internal abstract record RoutePart
{
    internal sealed record Literal(string Text) : RoutePart;

    internal sealed record Reference(Ref Value) : RoutePart;

    internal sealed record Secret(SecretRef Value) : RoutePart;
}

/// <summary>
/// A route whose holes only accept <see cref="Ref"/> and <see cref="SecretRef"/>: passing an ID as a string does not
/// compile, and a literal path segment made of digits is refused when the plan is built.
/// </summary>
[InterpolatedStringHandler]
internal sealed partial class ProbeRoute
{
    private readonly List<RoutePart> _parts = new();

    /// <summary>Creates the handler (called by the compiler).</summary>
    public ProbeRoute(int literalLength, int formattedCount) { }

    /// <summary>The pieces, in order.</summary>
    public IReadOnlyList<RoutePart> Parts => _parts;

    /// <summary>Appends literal text (called by the compiler).</summary>
    public void AppendLiteral(string value) => _parts.Add(new RoutePart.Literal(value));

    /// <summary>Appends a reference (called by the compiler).</summary>
    public void AppendFormatted(Ref value) => _parts.Add(new RoutePart.Reference(value));

    /// <summary>Appends a secret (called by the compiler).</summary>
    public void AppendFormatted(SecretRef value) => _parts.Add(new RoutePart.Secret(value));

    /// <summary>Builds a route from parts, for the tool's own requests.</summary>
    internal static ProbeRoute From(params object[] pieces)
    {
        var route = new ProbeRoute(0, 0);
        foreach (var piece in pieces)
        {
            switch (piece)
            {
                case string text:
                    route.AppendLiteral(text);
                    break;
                case Ref reference:
                    route.AppendFormatted(reference);
                    break;
                case SecretRef secret:
                    route.AppendFormatted(secret);
                    break;
                default:
                    throw new ArgumentException(
                        $"A route piece must be text, a reference or a secret, not {piece.GetType().Name}.",
                        nameof(pieces)
                    );
            }
        }

        return route;
    }

    /// <summary>The route with every hole shown as <c>{}</c>, for matching.</summary>
    public string Template
    {
        get
        {
            var builder = new StringBuilder();
            foreach (var part in _parts)
            {
                builder.Append(part is RoutePart.Literal literal ? literal.Text : "{}");
            }

            return builder.ToString();
        }
    }

    /// <summary>Renders the route for the plan: references and secrets by their label.</summary>
    public string Render()
    {
        var builder = new StringBuilder();
        foreach (var part in _parts)
        {
            builder.Append(
                part switch
                {
                    RoutePart.Literal literal => literal.Text,
                    RoutePart.Reference reference => reference.Value.Label,
                    RoutePart.Secret secret => secret.Value.Label,
                    _ => string.Empty,
                }
            );
        }

        return builder.ToString();
    }

    /// <summary>Throws when the route cannot be part of a plan.</summary>
    internal void Validate()
    {
        var template = Template;
        if (!template.StartsWith('/'))
        {
            throw new ScenarioException($"Route '{template}' must start with '/'.");
        }

        if (template.Contains('?'))
        {
            throw new ScenarioException($"Route '{template}' carries a query string: use Query(name, value).");
        }

        foreach (var segment in template.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (DigitsOnly().IsMatch(segment))
            {
                throw new ScenarioException(
                    $"Route '{template}' has the literal numeric segment '{segment}': use a Ref (a configured value, a temporary resource, a capture or scenario.Unknown)."
                );
            }
        }
    }

    [GeneratedRegex(@"^\d+$")]
    private static partial Regex DigitsOnly();
}
