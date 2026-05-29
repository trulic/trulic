using System.Text;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Canonical naming for the per-assertion <c>verify</c> manifest entries
/// (<c>VerifyEntry.Name</c>). <see cref="ManifestEmitter"/>, the live
/// <c>IncrementalDriver</c>'s descriptor enumeration, and the LSP CodeLens
/// lookups all route through here so the names agree byte-for-byte — a
/// mismatch silently drops assertions from live verification.
/// </summary>
public static class VerifyEntryNaming
{
    /// <summary>
    /// Entry name for one assertion of a verify block belonging to
    /// <paramref name="ownerName"/> (a function, a transition-declaring
    /// shape / entity, or a projection). A block with more than one
    /// assertion suffixes each row with <c>_Case{n}</c> (1-based) so the
    /// sibling rows get distinct names.
    /// </summary>
    public static string EntryName(string ownerName, string blockName, int assertionIndex, int assertionCount)
    {
        var caseSuffix = assertionCount > 1 ? $"_Case{assertionIndex + 1}" : string.Empty;
        return $"{ownerName}_{Sanitize(blockName)}{caseSuffix}";
    }

    /// <summary>
    /// Collapse a human verify-block label into an identifier: keep
    /// letters / digits, turn a run of spaces into a single underscore,
    /// drop other punctuation, and prefix an underscore when the result is
    /// empty or starts with a digit.
    /// </summary>
    public static string Sanitize(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            if (char.IsLetterOrDigit(ch))
                sb.Append(ch);
            else if (ch == ' ' && sb.Length > 0 && sb[^1] != '_')
                sb.Append('_');
        }
        if (sb.Length == 0 || char.IsDigit(sb[0]))
            sb.Insert(0, '_');
        return sb.ToString();
    }
}
