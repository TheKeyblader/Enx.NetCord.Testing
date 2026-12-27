using NetCord;

namespace Enx.NetCord.Testing.Probe.Model;

/// <summary>
/// The body of an interaction response sent through NetCord, as data: the scenario says which callback, the run builds NetCord's own
/// properties, so that what is measured is what NetCord writes.
/// </summary>
internal abstract record NetCordCallback
{
    /// <summary><c>DEFERRED_CHANNEL_MESSAGE_WITH_SOURCE</c> (type 5), with NetCord's flags when given.</summary>
    public static NetCordCallback Deferred(MessageFlags? flags = null) => new DeferredCallback(flags);

    /// <summary><c>CHANNEL_MESSAGE_WITH_SOURCE</c> (type 4), with no mention allowed.</summary>
    public static NetCordCallback Message(string content, MessageFlags? flags = null) => new MessageCallback(content, flags);

    /// <summary>What the plan shows.</summary>
    public abstract string Describe();
}

/// <summary>A deferred response.</summary>
/// <param name="Flags">The message flags of the deferral.</param>
internal sealed record DeferredCallback(MessageFlags? Flags) : NetCordCallback
{
    /// <inheritdoc />
    public override string Describe() => Flags is { } flags ? $"DeferredMessage({flags})" : "DeferredMessage";
}

/// <summary>A message response.</summary>
/// <param name="Content">The text.</param>
/// <param name="Flags">The message flags.</param>
internal sealed record MessageCallback(string Content, MessageFlags? Flags) : NetCordCallback
{
    /// <inheritdoc />
    public override string Describe() => Flags is { } flags ? $"Message(\"{Content}\", {flags})" : $"Message(\"{Content}\")";
}

/// <summary>A REST call made by NetCord's own client, through the tool's request handler.</summary>
internal abstract record NetCordCall
{
    /// <summary><c>SendInteractionResponseAsync</c>.</summary>
    public static NetCordCall InteractionResponse(Ref interaction, SecretRef token, NetCordCallback callback, bool withResponse = false) =>
        new InteractionResponseCall(interaction, token, callback, withResponse);

    /// <summary>What the plan shows after the route.</summary>
    public abstract string Describe();
}

/// <summary>The response to an interaction.</summary>
/// <param name="Interaction">The interaction.</param>
/// <param name="Token">Its token.</param>
/// <param name="Callback">What is answered.</param>
/// <param name="WithResponse">NetCord's <c>withResponse</c>: the 200 with the created resource instead of the 204.</param>
internal sealed record InteractionResponseCall(Ref Interaction, SecretRef Token, NetCordCallback Callback, bool WithResponse) : NetCordCall
{
    /// <inheritdoc />
    public override string Describe() =>
        $"SendInteractionResponseAsync({Callback.Describe()}{(WithResponse ? ", withResponse: true" : string.Empty)})";
}
