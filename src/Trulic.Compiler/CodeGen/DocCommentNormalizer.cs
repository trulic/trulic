namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Shared normalization for <c>///</c> doc-comment text. Used by both the
/// JSON and Markdown documentation emitters so their output stays in lockstep.
/// </summary>
internal static class DocCommentNormalizer
{
    /// <summary>
    /// Normalizes a multi-line doc comment into a single cleaned string:
    /// CRLF converted to LF, per-line leading whitespace stripped, and
    /// leading/trailing whitespace on the whole block trimmed.
    /// </summary>
    public static string Normalize(string text) =>
        string.Join(
            "\n",
            text.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimStart()))
            .Trim();
}
