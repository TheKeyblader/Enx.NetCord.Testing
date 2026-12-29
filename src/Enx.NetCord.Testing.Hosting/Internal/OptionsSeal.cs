using System.Runtime.CompilerServices;

namespace Enx.NetCord.Testing.Hosting;

/// <summary>Remembers the transport the fake left in each options instance, to tell later whether something replaced it.</summary>
/// <typeparam name="TOptions">The type of the options.</typeparam>
/// <param name="properties">The properties that carry the transport, by name.</param>
internal sealed class OptionsSeal<TOptions>(params (string Name, Func<TOptions, object?> Read)[] properties)
    where TOptions : class
{
    /// <summary>Weak on purpose: options may be created more than once (<c>IOptionsMonitor</c>, <c>IOptionsSnapshot</c>).</summary>
    private readonly ConditionalWeakTable<TOptions, object?[]> _sealed = [];

    /// <summary>Records the current values; sealing the same instance again replaces them.</summary>
    /// <param name="options">The options the fake has just wired.</param>
    public void Seal(TOptions options) => _sealed.AddOrUpdate(options, [.. properties.Select(property => property.Read(options))]);

    /// <summary>Throws when the options were never wired, or when a sealed property no longer has its value.</summary>
    /// <param name="options">The final options.</param>
    /// <exception cref="InvalidOperationException">The options do not carry the transport of the fake.</exception>
    public void Verify(TOptions options)
    {
        var expected = _sealed.TryGetValue(options, out var values) ? values : null;
        for (var i = 0; i < properties.Length; i++)
        {
            if (expected is null || !Equals(expected[i], properties[i].Read(options)))
            {
                throw HostWiring.NoLongerWired($"{typeof(TOptions).Name}.{properties[i].Name}");
            }
        }
    }
}
