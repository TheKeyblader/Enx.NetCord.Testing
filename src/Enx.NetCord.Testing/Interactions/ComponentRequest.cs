using System.Collections.Immutable;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Interactions;

/// <summary>
/// A click on a button, or a choice in a select menu, of a message (<c>MESSAGE_COMPONENT</c>, M2-05): <c>data.custom_id</c>,
/// <c>data.component_type</c>, <c>data.values</c> and <c>data.resolved</c>, and the message in <c>message</c>.
/// </summary>
internal sealed class ComponentRequest : InteractionRequest
{
    private readonly string _customId;
    private readonly int _componentType;
    private readonly ulong _user;
    private readonly ulong _message;
    private readonly ImmutableArray<string> _strings;
    private readonly ImmutableArray<ulong> _entities;

    internal ComponentRequest(
        FakeDiscordInteractions owner,
        string customId,
        int componentType,
        ulong user,
        ulong message,
        ImmutableArray<string> strings,
        ImmutableArray<ulong> entities
    )
        : base(owner)
    {
        _customId = InteractionArguments.ValidateCustomId(customId, nameof(customId));
        _componentType = componentType;
        _user = InteractionArguments.ValidateId(user, nameof(user));
        _message = InteractionArguments.ValidateId(message, nameof(message));
        _strings = strings;
        _entities = entities;
    }

    /// <inheritdoc />
    private protected override string UserInstallRefusal =>
        "A component interaction is authorized by the installation of its message: WithUserInstall() does not apply. Call it on the request that created the message.";

    /// <inheritdoc />
    internal override ChannelSnapshot? FindTargetChannel(FakeDiscordState state) => state.FindInteractionMessageChannel(_message);

    /// <inheritdoc />
    internal override InteractionCreation Create(FakeDiscordState state, InteractionDelivery delivery) =>
        state.CreateComponentInteraction(
            new CreateComponentInput(_customId, _componentType, _user, _message, _strings, _entities, Locale, delivery)
        );
}
