namespace Enx.NetCord.Testing.Rest.Routes.Recipients;

/// <summary>The two IDs of <c>/channels/{channel_id}/recipients/{user_id}</c>.</summary>
/// <param name="ChannelId">The group DM.</param>
/// <param name="UserId">The recipient.</param>
internal sealed record RecipientRoute(ulong ChannelId, ulong UserId);

/// <summary>Structural validators of the recipient routes (ADR 0005, step 3, ADR 0014, § 4): no state is read.</summary>
internal static class RecipientValidators
{
    /// <summary>The longest <c>access_token</c> or <c>nick</c> of the spec (<c>maxLength: 152133</c>).</summary>
    internal const int MaxStringLength = 152133;

    /// <summary>Validates <c>DELETE …/recipients/{user_id}</c>: there is no body, only the two snowflakes of the route.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="RecipientRoute"/> payload, or <c>50035</c>.</returns>
    public static RestValidation ValidateRoute(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var route = ReadRoute(request, errors);
        return errors.IsEmpty ? RestValidation.Valid(route) : DiscordError.InvalidFormBody(errors);
    }

    /// <summary>
    /// Validates <c>PUT …/recipients/{user_id}</c> with the spec's body: it is required (a missing or non-JSON body is <c>50109</c>), and
    /// <c>access_token</c> and <c>nick</c> are each a string of at most 152133 characters, <c>null</c> or absent, so <c>{}</c> is well
    /// formed. A route ID that is no snowflake is reported before the body, which then is not read. Whether the token is valid is not
    /// judged here (ADR 0014, § 4): none can be.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="RecipientRoute"/> payload, or <c>50109</c>/<c>50035</c>.</returns>
    public static RestValidation ValidateAddRecipient(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var route = ReadRoute(request, errors);
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return errors.IsEmpty ? error : DiscordError.InvalidFormBody(errors);
        }

        using (document)
        {
            var root = document.RootElement;
            foreach (var name in (ReadOnlySpan<string>)["access_token", "nick"])
            {
                var value = FormValidation.ReadNullableString(root, name, errors, out _);
                if (value is not null)
                {
                    FormValidation.CheckMaxLength(value, name, MaxStringLength, errors);
                }
            }

            return errors.IsEmpty ? RestValidation.Valid(route) : DiscordError.InvalidFormBody(errors);
        }
    }

    private static RecipientRoute ReadRoute(FakeRestRequest request, FormErrors errors)
        => new(
            FormValidation.ReadRouteSnowflake(request, "channel_id", errors),
            FormValidation.ReadRouteSnowflake(request, "user_id", errors));
}
