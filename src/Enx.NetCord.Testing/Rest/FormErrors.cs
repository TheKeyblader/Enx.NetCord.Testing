using Enx.NetCord.Testing.Serialization;

namespace Enx.NetCord.Testing.Rest;

/// <summary>
/// Collects field-level validation errors for an <c>Invalid Form Body</c> (50035) response.
/// <para>
/// <b>A conversion error cuts the constraints</b> (UR-074, observed on <c>PATCH /channels/{channel_id}</c>: <c>{"name":"","rate_limit_per_user":"x"}</c> gives
/// the <c>NUMBER_TYPE_COERCE</c> of <c>rate_limit_per_user</c> alone). Every error is classified by its code (<see cref="IsConversion"/>): as soon as the
/// collector holds one conversion error, the errors that are not conversions (lengths, bounds, choices, required fields, <c>CHANNEL_NAME_INVALID</c>…) are
/// left out of <see cref="Root"/>, those already added and those added later. The conversion errors themselves are all kept, in the order they were added
/// (observed with two of them, UR-004, fourth run). Validators do not know about the rule: they add every error they find.
/// </para>
/// </summary>
internal sealed class FormErrors
{
    private readonly List<Entry>? _entries;
    private readonly FormErrors? _parent;
    private readonly string _prefix = string.Empty;
    private int _scopedCount;

    /// <summary>Initializes a new, empty collector.</summary>
    public FormErrors()
    {
        _entries = [];
    }

    private FormErrors(FormErrors parent, string prefix)
    {
        _parent = parent;
        _prefix = prefix;
    }

    /// <summary>Gets a value indicating whether no error has been added (through this collector, for a <see cref="Scope"/>), whatever the rule of the conversion errors leaves out.</summary>
    public bool IsEmpty => _parent is null ? _entries!.Count == 0 : _scopedCount == 0;

    /// <summary>Gets the <c>errors</c> tree: every conversion error and, when there is none, every other error.</summary>
    internal FormErrorNode Root => BuildRoot();

    /// <summary>
    /// Gets whether a code is a conversion error: the value could not be read as the type of the field. These are the <c>*_TYPE_COERCE</c> codes
    /// (<c>NUMBER</c>, <c>BIGINT</c>, <c>ENUM</c>), the <c>*_TYPE_CONVERT</c> codes (<c>BOOLEAN</c>, <c>STRING</c>, <c>MODEL</c>),
    /// <c>BASE_TYPE_BAD_TYPE</c> and <c>DATE_TIME_TYPE_PARSE</c>. Observed: <c>NUMBER_TYPE_COERCE</c> (UR-004, UR-074),
    /// <c>BOOLEAN_TYPE_CONVERT</c> and <c>ENUM_TYPE_COERCE</c> (UR-004, fourth run); that the others cut too is extrapolated (UR-074).
    /// </summary>
    /// <param name="code">The text code.</param>
    /// <returns><see langword="true"/> for a conversion error.</returns>
    internal static bool IsConversion(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return code.EndsWith("_TYPE_COERCE", StringComparison.Ordinal)
            || code.EndsWith("_TYPE_CONVERT", StringComparison.Ordinal)
            || code == "BASE_TYPE_BAD_TYPE"
            || code == "DATE_TIME_TYPE_PARSE";
    }

    /// <summary>
    /// Returns a view that adds its errors under <paramref name="prefix"/> in this collector, so the <c>Read*</c> helpers of
    /// <see cref="FormValidation"/> can read a nested object with its own property names (<c>embeds.0</c>, <c>allowed_mentions</c>…).
    /// </summary>
    /// <param name="prefix">The dot-separated path of the nested object.</param>
    /// <returns>The scoped view; its <see cref="IsEmpty"/> only reflects what was added through it.</returns>
    public FormErrors Scope(string prefix)
    {
        ArgumentException.ThrowIfNullOrEmpty(prefix);
        return new FormErrors(this, prefix);
    }

    /// <summary>Adds an error at a dot-separated path of property names and decimal indices.</summary>
    /// <param name="path">The path, such as <c>embeds.0.title</c>; empty for the root.</param>
    /// <param name="code">The Discord text code, such as <c>BASE_TYPE_MAX_LENGTH</c>.</param>
    /// <param name="message">The message.</param>
    /// <returns>This instance, for chaining.</returns>
    public FormErrors Add(string path, string code, string message)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentException.ThrowIfNullOrEmpty(code);
        ArgumentException.ThrowIfNullOrEmpty(message);

        if (_parent is not null)
        {
            _scopedCount++;
            _parent.Add(path.Length == 0 ? _prefix : $"{_prefix}.{path}", code, message);
            return this;
        }

        if (path.Length > 0)
        {
            foreach (var part in path.Split('.'))
            {
                ArgumentException.ThrowIfNullOrEmpty(part, nameof(path));
            }
        }

        _entries!.Add(new Entry(path, new FieldError(code, message), IsConversion(code)));
        return this;
    }

    /// <summary>
    /// Reads the errors as a flat list, in the order they were added, applying the same rule as <see cref="Root"/>: when the collector holds a
    /// conversion error, only the conversion errors are listed. For a message that cites every error (the seed), not for a response body.
    /// </summary>
    /// <returns>The path (empty for the root), the code and the message of each error.</returns>
    internal IReadOnlyList<(string Path, string Code, string Message)> Flatten()
    {
        if (_parent is not null)
        {
            return _parent.Flatten();
        }

        var hasConversion = _entries!.Any(entry => entry.Conversion);
        return
        [
            .. _entries!
                .Where(entry => !hasConversion || entry.Conversion)
                .Select(entry => (entry.Path, entry.Error.Code, entry.Error.Message)),
        ];
    }

    private FormErrorNode BuildRoot()
    {
        if (_parent is not null)
        {
            return _parent.BuildRoot();
        }

        var root = new FormErrorNode();
        var hasConversion = _entries!.Any(entry => entry.Conversion);
        foreach (var entry in _entries!)
        {
            if (hasConversion && !entry.Conversion)
            {
                continue;
            }

            var node = root;
            if (entry.Path.Length > 0)
            {
                foreach (var part in entry.Path.Split('.'))
                {
                    node = node.GetOrAddChild(part);
                }
            }

            node.Errors.Add(entry.Error);
        }

        return root;
    }

    private readonly record struct Entry(string Path, FieldError Error, bool Conversion);
}
