using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Enx.NetCord.Testing.Probe.Journal;

/// <summary>Where the entries of a run go.</summary>
internal interface IJournal
{
    /// <summary>Appends an entry and returns its <c>seq</c>.</summary>
    long Write(string kind, string? step, JsonObject? fields = null);

    /// <summary>
    /// What keeps third parties out of this journal. Whoever writes a value it cut or quoted out of its object filters it with
    /// this first: the journal can only recognize an account by the shape around it.
    /// </summary>
    ThirdPartyFilter? ThirdParties => null;
}

/// <summary>A token still showed after the sweep: the run must stop.</summary>
internal sealed class RedactionFailureException(string message) : Exception(message);

/// <summary>
/// Writes the JSONL journal: one entry per line, flushed at once, by a single writer. Every entry goes through the
/// <see cref="ThirdPartyFilter"/>, then every line through the sweep and the fuse of the <see cref="Redactor"/>, before it
/// reaches the disk.
/// </summary>
internal sealed class JournalWriter(TextWriter output, Redactor redactor, TimeProvider time, ThirdPartyFilter thirdParties) : IJournal
{
    private static readonly JsonSerializerOptions LineOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly object _lock = new();
    private long _seq;

    /// <inheritdoc />
    public ThirdPartyFilter ThirdParties => thirdParties;

    /// <inheritdoc />
    public long Write(string kind, string? step, JsonObject? fields = null)
    {
        lock (_lock)
        {
            if (fields is not null)
            {
                fields = (JsonObject)thirdParties.Filter(fields, out var removed)!;
                if (removed > 0)
                {
                    fields["third_party"] = removed;
                }

                // Vanity codes and short invite codes, which no registry can hold (the filtered fields are a copy).
                PathMasks.Mask(fields);
            }

            var seq = ++_seq;
            var entry = new JsonObject
            {
                ["seq"] = seq,
                ["at"] = time.GetUtcNow()
                    .UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture),
                ["kind"] = kind,
            };
            if (step is not null)
            {
                entry["step"] = step;
            }

            if (fields is not null)
            {
                foreach (var (name, value) in fields)
                {
                    if (name is "seq" or "at" or "kind" or "step")
                    {
                        throw new ArgumentException($"The field '{name}' is reserved by the journal.", nameof(fields));
                    }

                    entry[name] = value?.DeepClone();
                }
            }

            var line = redactor.Sweep(entry.ToJsonString(LineOptions));
            if (Redactor.TryFindLeak(line, out var family))
            {
                var failure = new JsonObject
                {
                    ["seq"] = seq,
                    ["at"] = entry["at"]?.GetValue<string>(),
                    ["kind"] = "redaction.failure",
                    ["family"] = family.ToString().ToLowerInvariant(),
                    ["blocked_kind"] = kind,
                };
                output.WriteLine(failure.ToJsonString(LineOptions));
                output.Flush();
                throw new RedactionFailureException(
                    $"A '{family}' token shape was still present in a '{kind}' entry after masking: the run stops. Regenerate the token if it was real."
                );
            }

            output.WriteLine(line);
            output.Flush();
            return seq;
        }
    }
}

/// <summary>
/// Holds entries until a journal exists (the pre-flight requests run before the run is accepted). The journal they are
/// replayed into filters them; <paramref name="thirdParties"/> serves a body that has to be cut before that.
/// </summary>
internal sealed class BufferedJournal(ThirdPartyFilter? thirdParties = null) : IJournal
{
    private readonly List<(string Kind, string? Step, JsonObject? Fields)> _entries = new();

    /// <inheritdoc />
    public ThirdPartyFilter? ThirdParties => thirdParties;

    /// <inheritdoc />
    public long Write(string kind, string? step, JsonObject? fields = null)
    {
        _entries.Add((kind, step, fields?.DeepClone().AsObject()));
        return _entries.Count;
    }

    /// <summary>Writes every held entry to <paramref name="target"/>, in order.</summary>
    public void ReplayTo(IJournal target)
    {
        foreach (var (kind, step, fields) in _entries)
        {
            target.Write(kind, step, fields?.DeepClone().AsObject());
        }
    }
}

/// <summary>A journal that drops everything (requests made before any journal exists, in tests).</summary>
internal sealed class NullJournal : IJournal
{
    /// <summary>The shared instance.</summary>
    public static NullJournal Instance { get; } = new();

    /// <inheritdoc />
    public long Write(string kind, string? step, JsonObject? fields = null) => 0;
}
