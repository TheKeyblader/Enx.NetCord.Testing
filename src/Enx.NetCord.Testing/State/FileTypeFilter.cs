namespace Enx.NetCord.Testing.State;

/// <summary>
/// The <c>file_types</c> of a file upload component and of an <c>ATTACHMENT</c> command option (<c>reference.mdx</c>, "File Type Filtering"): the end
/// of a file name, whatever its case, must be an extension of the list or of a group it names. Neither the content nor the media type is read.
/// </summary>
internal static class FileTypeFilter
{
    // The preset groups, as the pinned documentation lists them. It asks bots not to hardcode them, as they are "subject to change"; the fake
    // has no other source, so it may lag behind Discord: to compare at each synchronization.
    private static readonly Dictionary<string, string[]> Groups = new(StringComparer.Ordinal)
    {
        ["image"] = [".png", ".gif", ".jpg", ".jpeg", ".jfif", ".webp", ".avif"],
        ["video"] = [".mp4", ".mov", ".qt", ".webm"],
        ["audio"] = [".mp3", ".m4a", ".wav", ".ogg", ".opus", ".flac"],
    };

    /// <summary>
    /// Whether a value may be declared in <c>file_types</c>: the name of a group, in lowercase, or a dot-prefixed extension.
    /// </summary>
    /// <param name="value">The declared value.</param>
    /// <returns><see langword="true"/> for a group name or a dot followed by at least one character.</returns>
    internal static bool IsDeclarable(string value) => Groups.ContainsKey(value) || (value.Length > 1 && value.StartsWith('.'));

    /// <summary>
    /// The form Discord keeps a declared value in: "Extensions are case-insensitive and are normalized to lowercase". A group name is already in
    /// lower case.
    /// </summary>
    /// <param name="value">A declarable value.</param>
    /// <returns>The value in lower case.</returns>
    internal static string Normalize(string value) => value.ToLowerInvariant();

    /// <summary>Checks a file name against <c>file_types</c>; an empty list takes every file.</summary>
    /// <param name="fileTypes">The groups and extensions, as the bot declared them.</param>
    /// <param name="fileName">The name of the submitted file.</param>
    /// <param name="subject">What declares them, at the start of the message: <c>The file upload 'files'</c>.</param>
    /// <param name="owner">What the test may change instead of the name: <c>component</c> or <c>option</c>.</param>
    /// <param name="method">The method of the request that names the file.</param>
    /// <exception cref="InvalidOperationException">The file is not accepted: the test's fault.</exception>
    internal static void Check(IReadOnlyCollection<string> fileTypes, string fileName, string subject, string owner, string method)
    {
        List<string> extensions = [.. fileTypes.SelectMany(type => Groups.TryGetValue(type, out var group) ? group : [type])];
        if (extensions.Count == 0 || extensions.Exists(extension => fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        var groups = Quote(fileTypes.Where(Groups.ContainsKey));
        throw new InvalidOperationException(
            $"{subject} does not take the file '{fileName}': its file_types ({Quote(fileTypes)}) accept only names ending with "
                + $"{string.Join(", ", extensions)}, whatever the case. Give {method} such a file name, or add the extension to the file_types "
                + $"of the {owner}."
                + (
                    groups.Length == 0
                        ? string.Empty
                        : $" The extensions of {groups} come from the Discord documentation the fake follows and may lag behind Discord."
                )
        );
    }

    private static string Quote(IEnumerable<string> values) => string.Join(", ", values.Select(value => $"'{value}'"));
}
