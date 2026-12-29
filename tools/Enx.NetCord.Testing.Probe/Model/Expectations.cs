using System.Collections.Immutable;

namespace Enx.NetCord.Testing.Probe.Model;

/// <summary>What a body value must be, at a dotted path.</summary>
internal abstract record JsonExpectation
{
    /// <summary>The value equals this number.</summary>
    internal sealed record Number(long Value) : JsonExpectation;

    /// <summary>The value equals this string.</summary>
    internal sealed record Text(string Value) : JsonExpectation;

    /// <summary>The value equals this boolean.</summary>
    internal sealed record Flag(bool Value) : JsonExpectation;

    /// <summary>The value is JSON <c>null</c>.</summary>
    internal sealed record Null : JsonExpectation;

    /// <summary>The path exists and is not <c>null</c>.</summary>
    internal sealed record PresentValue : JsonExpectation;

    /// <summary>The path does not exist.</summary>
    internal sealed record AbsentValue : JsonExpectation;

    /// <summary>The path does not exist or is <c>null</c>.</summary>
    internal sealed record AbsentOrNullValue : JsonExpectation;

    /// <summary>The value is a list of at most this many entries (the free slots a creation needs).</summary>
    internal sealed record CountAtMost(int Value) : JsonExpectation;

    /// <summary>
    /// What a text, a list or an object holds, never its value: what is observed and quoted is only <c>empty</c>,
    /// <c>non-empty</c>, <c>null</c> or <c>absent</c> (<c>ContentShape</c>).
    /// </summary>
    internal sealed record Shape(ShapeKind Kind) : JsonExpectation;

    /// <summary>The value is a number with at least one of these bits set (or none of them, when <paramref name="Set"/> is false).</summary>
    internal sealed record Bits(long Mask, bool Set) : JsonExpectation;

    /// <summary>The value is the string of this reference.</summary>
    internal sealed record IsReference(Ref Reference) : JsonExpectation;

    /// <summary>The value is <paramref name="Prefix"/> followed by this emoji as it was written, <c>&lt;:name:id&gt;</c>.</summary>
    internal sealed record EmojiKept(string Prefix, EmojiText Emoji) : JsonExpectation;

    /// <summary>The value is a list of strings that holds the ID of this reference (the <c>roles</c> of a member).</summary>
    internal sealed record Holds(Ref Reference) : JsonExpectation;

    /// <summary>The value is a list of roles, and the role of this ID is in it without any of these permission bits.</summary>
    internal sealed record RoleWithout(Ref Role, ulong Permissions) : JsonExpectation;

    /// <summary>The value is a list of roles, and the own role of the bot is in it at this position or higher.</summary>
    internal sealed record BotRoleAtLeast(Ref Bot, long Position) : JsonExpectation;

    /// <summary>
    /// The value is an object keyed by ID (<c>data.resolved.channels</c>) whose entry for this reference holds, at this path,
    /// what <paramref name="Value"/> says.
    /// </summary>
    internal sealed record Entry(Ref Key, string Path, JsonExpectation Value) : JsonExpectation;

    /// <summary>
    /// The value is a list (<c>channels</c> of <c>GUILD_CREATE</c>) whose element with this reference as its <c>id</c> holds, at this
    /// path, what <paramref name="Value"/> says.
    /// </summary>
    internal sealed record Item(Ref Id, string Path, JsonExpectation Value) : JsonExpectation;

    /// <summary>
    /// The value is a list of strings (<c>features</c>) that holds every one of <paramref name="Values"/> when
    /// <paramref name="Held"/> is true, and none of them when it is false.
    /// </summary>
    internal sealed record Words(ImmutableArray<string> Values, bool Held) : JsonExpectation;

    /// <summary>
    /// The value is a list (of roles, of guilds) whose element with <paramref name="Id"/> as its <c>id</c> holds exactly these
    /// <c>permissions</c>. A permission mask of fifteen digits would read as an ID in the plan, which writes it in hexadecimal.
    /// </summary>
    internal sealed record ExactPermissions(Ref Id, ulong Value) : JsonExpectation;

    /// <summary>
    /// The value is a list of roles where the role <paramref name="Higher"/> has a greater <c>position</c> than the role
    /// <paramref name="Lower"/>; false unless both are found.
    /// </summary>
    internal sealed record RoleAbove(Ref Higher, Ref Lower) : JsonExpectation;

    /// <summary>The value is a list of roles whose role <paramref name="Role"/> grants every bit of <paramref name="Permissions"/>.</summary>
    internal sealed record RoleWith(Ref Role, ulong Permissions) : JsonExpectation;

    /// <summary>
    /// The value is a permission mask (a string of digits, the <c>permissions</c> of one role) with every bit of
    /// <paramref name="Permissions"/> when <paramref name="Held"/> is true, and none of them when it is false.
    /// </summary>
    internal sealed record PermissionBits(ulong Permissions, bool Held) : JsonExpectation;

    /// <summary>
    /// The value is a number at least (<paramref name="AtLeast"/>) or at most the one <paramref name="Bound"/> holds (a position
    /// read earlier).
    /// </summary>
    internal sealed record Against(Ref Bound, bool AtLeast) : JsonExpectation;

    /// <summary>The references the expectation reads: the plan checks that something defines them.</summary>
    public IEnumerable<Ref> References =>
        this switch
        {
            IsReference reference => [reference.Reference],
            EmojiKept kept => [kept.Emoji.Emoji],
            Holds holds => [holds.Reference],
            RoleWithout role => [role.Role],
            RoleWith role => [role.Role],
            ExactPermissions exact => [exact.Id],
            RoleAbove above => [above.Higher, above.Lower],
            Against against => [against.Bound],
            BotRoleAtLeast role => [role.Bot],
            Entry entry => [entry.Key, .. entry.Value.References],
            Item item => [item.Id, .. item.Value.References],
            _ => [],
        };

    /// <summary>True when the expectation judges a shape, so that what it reads is never quoted.</summary>
    public bool IsShape =>
        this switch
        {
            Shape => true,
            Entry entry => entry.Value.IsShape,
            Item item => item.Value.IsShape,
            _ => false,
        };

    /// <summary>A short text for the plan.</summary>
    public string Describe() =>
        this switch
        {
            Number number => number.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Text text => $"\"{text.Value}\"",
            Flag flag => flag.Value ? "true" : "false",
            Null => "null",
            PresentValue => "present",
            AbsentValue => "absent",
            AbsentOrNullValue => "absent or null",
            CountAtMost count => $"a list of at most {count.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)} entries",
            Shape { Kind: ShapeKind.Empty } => "empty",
            Shape { Kind: ShapeKind.NotEmpty } => "non-empty",
            Shape => "omitted",
            Bits bits =>
                $"a number with {(bits.Set ? "one" : "none")} of the bits {bits.Mask.ToString(System.Globalization.CultureInfo.InvariantCulture)} set",
            IsReference reference => reference.Reference.Label,
            EmojiKept kept => $"\"{kept.Prefix}<:{kept.Emoji.Name}:{kept.Emoji.Emoji.Label}>\"",
            Holds holds => $"a list that holds {holds.Reference.Label}",
            // A mask of fifteen digits would read as an ID in the plan.
            RoleWithout role when role.Permissions >= 100_000_000_000_000 =>
                $"the role {role.Role.Label} without the permission bits {new PermissionMask(role.Permissions).Label}",
            RoleWithout role => $"the role {role.Role.Label} without the permission bits {role.Permissions}",
            RoleWith role => $"the role {role.Role.Label} with the permission bits {role.Permissions}",
            ExactPermissions exact =>
                $"a list whose element of id {exact.Id.Label} holds exactly the permissions 0x{exact.Value.ToString("X", System.Globalization.CultureInfo.InvariantCulture)}",
            RoleAbove above => $"the role {above.Higher.Label} above the role {above.Lower.Label}",
            PermissionBits bits =>
                $"a permission mask {(bits.Held ? "with" : "without")} the bits {bits.Permissions.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            Against against => $"a number at {(against.AtLeast ? "least" : "most")} {against.Bound.Label}",
            BotRoleAtLeast role => $"the own role of {role.Bot.Label} at position {role.Position} or higher",
            Entry entry => $"an object whose entry {entry.Key.Label} holds {entry.Path} = {entry.Value.Describe()}",
            Item item => $"a list whose element of id {item.Id.Label} holds {item.Path} = {item.Value.Describe()}",
            Words words => $"a list {(words.Held ? "with" : "without")} {string.Join(", ", words.Values)}",
            _ => "?",
        };
}

/// <summary>What <see cref="JsonExpectation.Shape"/> accepts.</summary>
internal enum ShapeKind
{
    /// <summary>The value exists and is an empty string, list or object.</summary>
    Empty,

    /// <summary>The value exists, is not <c>null</c> and is not empty.</summary>
    NotEmpty,

    /// <summary>The path does not exist.</summary>
    Omitted,
}

/// <summary>Builders for <see cref="JsonExpectation"/>.</summary>
internal static class Json
{
    /// <summary>An empty string, list or object; the value is never quoted.</summary>
    public static JsonExpectation Empty { get; } = new JsonExpectation.Shape(ShapeKind.Empty);

    /// <summary>A value that holds something; it is never quoted.</summary>
    public static JsonExpectation NotEmpty { get; } = new JsonExpectation.Shape(ShapeKind.NotEmpty);

    /// <summary>Like <see cref="Absent"/>, for a value that must not be quoted when it is there (a poll holds a question).</summary>
    public static JsonExpectation Omitted { get; } = new JsonExpectation.Shape(ShapeKind.Omitted);

    /// <summary>A number with at least one bit of <paramref name="mask"/> set (the flags of an application).</summary>
    public static JsonExpectation AnyBit(long mask) => new JsonExpectation.Bits(mask, true);

    /// <summary>A number with no bit of <paramref name="mask"/> set.</summary>
    public static JsonExpectation NoBit(long mask) => new JsonExpectation.Bits(mask, false);

    /// <summary>The value equals this number.</summary>
    public static JsonExpectation Is(long value) => new JsonExpectation.Number(value);

    /// <summary>The value equals this string.</summary>
    public static JsonExpectation Is(string value) => new JsonExpectation.Text(value);

    /// <summary>The value equals this boolean.</summary>
    public static JsonExpectation Is(bool value) => new JsonExpectation.Flag(value);

    /// <summary>The value is a list of at most <paramref name="count"/> entries.</summary>
    public static JsonExpectation CountAtMost(int count) => new JsonExpectation.CountAtMost(count);

    /// <summary>The value is the ID of a reference.</summary>
    public static JsonExpectation Is(Ref reference) => new JsonExpectation.IsReference(reference);

    /// <summary>A string that is <paramref name="prefix"/> followed by the emoji as written: not reduced to <c>:name:</c>.</summary>
    public static JsonExpectation Kept(string prefix, EmojiText emoji) => new JsonExpectation.EmojiKept(prefix, emoji);

    /// <summary>The value is a list of strings that holds the ID of <paramref name="reference"/>.</summary>
    public static JsonExpectation Holds(Ref reference) => new JsonExpectation.Holds(reference);

    /// <summary>In a list of roles, the role of <paramref name="role"/> holds none of <paramref name="permissions"/>.</summary>
    public static JsonExpectation RoleWithout(Ref role, ulong permissions) => new JsonExpectation.RoleWithout(role, permissions);

    /// <summary>In a list of roles, the role of <paramref name="role"/> grants all of <paramref name="permissions"/>.</summary>
    public static JsonExpectation RoleWith(Ref role, ulong permissions) => new JsonExpectation.RoleWith(role, permissions);

    /// <summary>A permission mask that has every bit of <paramref name="permissions"/>.</summary>
    public static JsonExpectation Grants(ulong permissions) => new JsonExpectation.PermissionBits(permissions, true);

    /// <summary>A permission mask that has no bit of <paramref name="permissions"/>.</summary>
    public static JsonExpectation Withholds(ulong permissions) => new JsonExpectation.PermissionBits(permissions, false);

    /// <summary>A number at least the one <paramref name="bound"/> holds.</summary>
    public static JsonExpectation AtLeast(Ref bound) => new JsonExpectation.Against(bound, true);

    /// <summary>A number at most the one <paramref name="bound"/> holds.</summary>
    public static JsonExpectation AtMost(Ref bound) => new JsonExpectation.Against(bound, false);

    /// <summary>In a list, the element of <paramref name="id"/> holds exactly <paramref name="permissions"/>.</summary>
    public static JsonExpectation ExactPermissions(Ref id, ulong permissions) => new JsonExpectation.ExactPermissions(id, permissions);

    /// <summary>In a list of roles, the role <paramref name="higher"/> is above the role <paramref name="lower"/>.</summary>
    public static JsonExpectation RoleAbove(Ref higher, Ref lower) => new JsonExpectation.RoleAbove(higher, lower);

    /// <summary>In a list of roles, the role of the bot <paramref name="bot"/> (<c>tags.bot_id</c>) is at <paramref name="position"/> or higher.</summary>
    public static JsonExpectation BotRoleAtLeast(Ref bot, long position) => new JsonExpectation.BotRoleAtLeast(bot, position);

    /// <summary>
    /// The value is an object keyed by ID whose entry for <paramref name="key"/> holds <paramref name="value"/> at
    /// <paramref name="path"/> (<c>$</c> for the entry itself): a path one key of which is a reference.
    /// </summary>
    public static JsonExpectation Entry(Ref key, string path, JsonExpectation value) => new JsonExpectation.Entry(key, path, value);

    /// <summary>
    /// The value is a list whose element with <paramref name="id"/> as its <c>id</c> holds <paramref name="value"/> at
    /// <paramref name="path"/>; false without such an element, even for <see cref="Absent"/>.
    /// </summary>
    public static JsonExpectation Item(Ref id, string path, JsonExpectation value) => new JsonExpectation.Item(id, path, value);

    /// <summary>The value is a list of strings that holds every one of <paramref name="words"/>.</summary>
    public static JsonExpectation Includes(params string[] words) => new JsonExpectation.Words([.. words], true);

    /// <summary>The value is a list of strings that holds none of <paramref name="words"/>; false when it is no list.</summary>
    public static JsonExpectation Lacks(params string[] words) => new JsonExpectation.Words([.. words], false);

    /// <summary>The value is JSON <c>null</c>.</summary>
    public static JsonExpectation Null { get; } = new JsonExpectation.Null();

    /// <summary>The path exists and is not <c>null</c>.</summary>
    public static JsonExpectation Present { get; } = new JsonExpectation.PresentValue();

    /// <summary>The path does not exist.</summary>
    public static JsonExpectation Absent { get; } = new JsonExpectation.AbsentValue();

    /// <summary>The path does not exist or is <c>null</c>.</summary>
    public static JsonExpectation AbsentOrNull { get; } = new JsonExpectation.AbsentOrNullValue();
}

/// <summary>An expected error on a field of the <c>errors</c> tree.</summary>
/// <param name="Path">Dotted path of the field inside <c>errors</c>.</param>
/// <param name="Code">The error code (<c>NUMBER_TYPE_MIN</c>), or <see langword="null"/> when any error will do.</param>
/// <param name="Message">The exact message, or <see langword="null"/> when it is not compared.</param>
internal sealed record FieldExpectation(string Path, string? Code, string? Message);

/// <summary>A value expected in the response body.</summary>
internal sealed record BodyExpectation(string Path, JsonExpectation Value);

/// <summary>An expected result already anticipated by the point: matching it is still a mismatch.</summary>
internal sealed record NamedAlternative(string Label, RestExpectation Expectation);

/// <summary>The expected REST result, as data.</summary>
internal sealed record RestExpectation
{
    internal RestExpectation(int status) => Status = status;

    /// <summary>The expected HTTP status.</summary>
    public int Status { get; }

    /// <summary>The expected JSON error <c>code</c>, if any.</summary>
    public int? ErrorCode { get; init; }

    /// <summary>The expected field errors.</summary>
    public ImmutableList<FieldExpectation> Fields { get; init; } = [];

    /// <summary>The expected body values.</summary>
    public ImmutableList<BodyExpectation> Body { get; init; } = [];

    /// <summary>The results the point already anticipates.</summary>
    public ImmutableList<NamedAlternative> Alternatives { get; init; } = [];

    /// <summary>Expects the JSON error <c>code</c>.</summary>
    public RestExpectation Code(int code) => this with { ErrorCode = code };

    /// <summary>Expects an error of this code (and message, when given) on a field of <c>errors</c>.</summary>
    public RestExpectation FieldError(string path, string code, string? message = null) =>
        this with
        {
            Fields = Fields.Add(new FieldExpectation(path, code, message)),
        };

    /// <summary>Expects at least one error on a field of <c>errors</c>, whatever its code.</summary>
    public RestExpectation FieldErrorPresent(string path) => this with { Fields = Fields.Add(new FieldExpectation(path, null, null)) };

    /// <summary>Expects a value in the body, at a dotted path.</summary>
    public RestExpectation WithBody(string path, JsonExpectation value) => this with { Body = Body.Add(new BodyExpectation(path, value)) };

    /// <summary>Names another result that the point already anticipates; matching it is still a mismatch.</summary>
    public RestExpectation Or(string label, RestExpectation alternative) =>
        this with
        {
            Alternatives = Alternatives.Add(new NamedAlternative(label, alternative with { Alternatives = [] })),
        };

    /// <summary>Every HTTP status the expectation or one of its alternatives mentions.</summary>
    public IEnumerable<int> AllStatuses() => Alternatives.Select(a => a.Expectation.Status).Prepend(Status);
}

/// <summary>Entry point for the expected results.</summary>
internal static class Expect
{
    /// <summary>Expects an HTTP status.</summary>
    public static RestExpectation Status(int status) => new(status);
}
