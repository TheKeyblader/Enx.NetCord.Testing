using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Interactions;

/// <summary>
/// Judges the <c>type</c> of the components of a modal (callback 9) by their position: the top level, the component of a label and the children of
/// a legacy action row (PAR-INT-03). Nothing else of a modal is judged: the state keeps it as sent.
/// </summary>
/// <remarks>
/// The lists are those of the specification, without the color picker (28) it takes in a label: NetCord does not have it, so the fake refuses it
/// rather than show a modal it could not submit. The errors are those of a component out of its place in a message
/// (<see cref="ComponentValidation"/>); their codes are hypotheses (UR-098).
/// </remarks>
internal static class ModalComponentTypes
{
    private static readonly int[] TopLevel = [MessageComponents.ActionRow, MessageComponents.TextDisplay, MessageComponents.Label];

    private static readonly int[] RowChildren = [MessageComponents.TextInput];

    private static readonly int[] LabelChildren =
    [
        MessageComponents.StringSelect,
        MessageComponents.TextInput,
        MessageComponents.UserSelect,
        MessageComponents.RoleSelect,
        MessageComponents.MentionableSelect,
        MessageComponents.ChannelSelect,
        MessageComponents.FileUpload,
        MessageComponents.RadioGroup,
        MessageComponents.CheckboxGroup,
        MessageComponents.Checkbox,
    ];

    /// <summary>Adds the errors of the components whose type is missing, unreadable or not taken at their position.</summary>
    /// <param name="components">The array of components, as sent.</param>
    /// <param name="name">The property name, also the error path.</param>
    /// <param name="errors">The collector, scoped to the object that holds <paramref name="name"/>.</param>
    internal static void Check(JsonElement components, string name, FormErrors errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        foreach (var (component, scope) in Items(components, name, errors))
        {
            switch (ReadType(component, scope, TopLevel))
            {
                case MessageComponents.Label
                    when component.TryGetProperty("component", out var child) && child.ValueKind != JsonValueKind.Null:
                    ReadType(child, scope.Scope("component"), LabelChildren);
                    break;

                case MessageComponents.ActionRow
                    when component.TryGetProperty("components", out var children) && children.ValueKind == JsonValueKind.Array:
                    foreach (var (item, itemScope) in Items(children, "components", scope))
                    {
                        ReadType(item, itemScope, RowChildren);
                    }

                    break;
            }
        }
    }

    private static IEnumerable<(JsonElement Item, FormErrors Scope)> Items(JsonElement array, string name, FormErrors errors) =>
        array.EnumerateArray().Select((item, index) => (item, errors.Scope($"{name}.{index.ToString(CultureInfo.InvariantCulture)}")));

    // The type of a component of a position that takes the types in allowed; null when an error was added.
    private static int? ReadType(JsonElement component, FormErrors scope, int[] allowed)
    {
        if (component.ValueKind != JsonValueKind.Object)
        {
            scope.Add(string.Empty, "MODEL_TYPE_CONVERT", FormValidation.OnlyDictionariesMessage);
            return null;
        }

        if (!component.TryGetProperty("type", out var element) || element.ValueKind == JsonValueKind.Null)
        {
            FormValidation.AddRequired(scope, "type");
            return null;
        }

        if (FormValidation.ReadOptionalInteger(component, "type", int.MinValue, int.MaxValue, scope) is not { } type)
        {
            return null;
        }

        if (Array.IndexOf(allowed, type) < 0)
        {
            scope.Add("type", "UNION_TYPE_CHOICES", $"Value of field \"type\" must be one of {FormValidation.FormatChoices(allowed)}.");
            return null;
        }

        return type;
    }
}
