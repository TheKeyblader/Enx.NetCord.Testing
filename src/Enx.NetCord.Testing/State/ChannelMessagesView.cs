using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

/// <summary>A message of a channel as the test reads it, with whether the bot wrote it.</summary>
/// <param name="Message">The message, whole.</param>
/// <param name="IsWrittenByBot">
/// Whether it is a user message (type 0, 19, 20 or 23) of the bot or of a webhook of its application, and is not a deferred response still loading.
/// </param>
internal readonly record struct ChannelMessageView(MessageSnapshot Message, bool IsWrittenByBot);

/// <summary>What <see cref="FakeDiscordState.GetChannelMessages(ulong, out Task)"/> read.</summary>
/// <param name="Messages">Every message of the channel, oldest first (by ID); empty on a refusal.</param>
/// <param name="Failure">
/// <see cref="StateFailureKind.UnknownChannel"/> or <see cref="StateFailureKind.CannotSendInNonTextChannel"/>, or <see langword="null"/>.
/// </param>
/// <param name="Kind">The kind of the channel; meaningless for an unknown one.</param>
internal sealed record ChannelMessagesView(ImmutableArray<ChannelMessageView> Messages, StateFailureKind? Failure, ChannelKind Kind);
