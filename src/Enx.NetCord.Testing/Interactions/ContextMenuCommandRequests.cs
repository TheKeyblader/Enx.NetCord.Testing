using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Interactions;

/// <summary>A user command invocation (<c>USER</c>): <c>data.target_id</c> and <c>data.resolved</c> name the target user.</summary>
internal sealed class UserCommandRequest : InteractionRequest
{
    private readonly string _name;
    private readonly ulong _user;
    private readonly ulong _channel;
    private readonly ulong _target;

    internal UserCommandRequest(FakeDiscordInteractions owner, string name, ulong user, ulong channel, ulong target)
        : base(owner)
    {
        _name = InteractionArguments.ValidateContextMenuName(name, nameof(name));
        _user = InteractionArguments.ValidateId(user, nameof(user));
        _channel = InteractionArguments.ValidateId(channel, nameof(channel));
        _target = InteractionArguments.ValidateId(target, nameof(target));
    }

    /// <inheritdoc />
    internal override ChannelSnapshot? FindTargetChannel(FakeDiscordState state) => state.FindChannel(_channel);

    /// <inheritdoc />
    internal override InteractionCreation Create(FakeDiscordState state, InteractionDelivery delivery) =>
        state.CreateUserCommandInteraction(
            new CreateUserCommandInput(_name, _user, _channel, _target, Locale, delivery) { UserInstall = UserInstall }
        );
}

/// <summary>A message command invocation (<c>MESSAGE</c>): <c>data.target_id</c> and <c>data.resolved.messages</c> name the target message.</summary>
internal sealed class MessageCommandRequest : InteractionRequest
{
    private readonly string _name;
    private readonly ulong _user;
    private readonly ulong _target;

    internal MessageCommandRequest(FakeDiscordInteractions owner, string name, ulong user, ulong target)
        : base(owner)
    {
        _name = InteractionArguments.ValidateContextMenuName(name, nameof(name));
        _user = InteractionArguments.ValidateId(user, nameof(user));
        _target = InteractionArguments.ValidateId(target, nameof(target));
    }

    /// <inheritdoc />
    internal override ChannelSnapshot? FindTargetChannel(FakeDiscordState state) => state.FindInteractionMessageChannel(_target);

    /// <inheritdoc />
    internal override InteractionCreation Create(FakeDiscordState state, InteractionDelivery delivery) =>
        state.CreateMessageCommandInteraction(
            new CreateMessageCommandInput(_name, _user, _target, Locale, delivery) { UserInstall = UserInstall }
        );
}
