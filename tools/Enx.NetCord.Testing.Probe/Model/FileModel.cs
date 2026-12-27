using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Enx.NetCord.Testing.Probe.Model;

/// <summary>
/// One file of a <c>multipart/form-data</c> request (<c>files[n]</c>). Its content is either a short text of the scenario or bytes generated
/// at run time: no file is read from the disk or committed. The journal keeps its name, type and size, never its content.
/// </summary>
internal sealed partial record ProbeFile
{
    /// <summary>The largest file a step may generate.</summary>
    public const int MaxSize = 64 * 1024 * 1024;

    private readonly string? _text;

    private ProbeFile(string name, int size, string contentType, string? text)
    {
        if (!FileName().IsMatch(name))
        {
            throw new ScenarioException($"File name '{name}' must be letters, digits, dots, hyphens and underscores.");
        }

        if (size < 1 || size > MaxSize)
        {
            throw new ScenarioException($"File '{name}' has {size} bytes, outside 1 to {MaxSize}.");
        }

        Name = name;
        Size = size;
        ContentType = contentType;
        _text = text;
    }

    /// <summary>The file name of the part.</summary>
    public string Name { get; }

    /// <summary>Its size in bytes.</summary>
    public int Size { get; }

    /// <summary>Its media type.</summary>
    public string ContentType { get; }

    /// <summary>A small text file.</summary>
    public static ProbeFile Text(string name, string content) => new(name, Encoding.UTF8.GetByteCount(content), "text/plain", content);

    /// <summary>A file of <paramref name="size"/> bytes, generated when the request is sent (to reach a size limit).</summary>
    public static ProbeFile Generated(string name, int size) => new(name, size, "application/octet-stream", null);

    /// <summary>The content of the part.</summary>
    public byte[] Bytes()
    {
        if (_text is not null)
        {
            return Encoding.UTF8.GetBytes(_text);
        }

        var bytes = new byte[Size];
        Array.Fill(bytes, (byte)'a');
        return bytes;
    }

    /// <summary>What the plan shows.</summary>
    public string Describe() =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{Name} ({ContentType}, {Size} bytes{(_text is null ? ", generated" : string.Empty)})"
        );

    [GeneratedRegex(@"^[A-Za-z0-9._-]+$")]
    private static partial Regex FileName();
}
