using System.Text;
using Trulic.Runtime.Verification;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Canonical naming for the manifest's verification rows: the per-assertion
/// <c>verify</c> entries (<c>VerifyEntry.Name</c>, see <see cref="EntryName"/>)
/// and the per-block <c>verify … forall</c> claims
/// (<c>ClaimDescriptor.Name</c>, see <see cref="ClaimEntryName"/>).
/// <see cref="ManifestEmitter"/>, the live <c>IncrementalDriver</c>'s
/// descriptor enumeration, and the LSP CodeLens lookups all route through here
/// so the names agree byte-for-byte — a mismatch silently drops assertions from
/// live verification, and for a claim it means the descriptor a consumer lists
/// as skipped can never be reconciled with the result the verifier reports.
/// </summary>
public static class VerifyEntryNaming
{
    /// <summary>
    /// Entry name for one assertion of a verify block belonging to
    /// <paramref name="ownerName"/> (a function, or a transition-declaring
    /// shape / entity / union). A block with more than one
    /// assertion suffixes each row with <c>_Case{n}</c> (1-based) so the
    /// sibling rows get distinct names.
    /// </summary>
    public static string EntryName(string ownerName, string blockName, int assertionIndex, int assertionCount)
    {
        var caseSuffix = assertionCount > 1 ? $"_Case{assertionIndex + 1}" : string.Empty;
        return $"{ownerName}_{Sanitize(blockName)}{caseSuffix}";
    }

    /// <summary>Entry name for a type-alias construction row. The prefix keeps
    /// it distinct from a same-named function row under the same target FQN.</summary>
    public static string AliasEntryName(
        string ownerName, string blockName, int assertionIndex, int assertionCount) =>
        "type_" + EntryName(ownerName, blockName, assertionIndex, assertionCount);

    /// <summary>The entry that reads an example the build judges in its row
    /// run (#751): <c>example_Account_Good</c>. Lower-case, so no row of a
    /// declaration, whose name is PascalCase, takes it.</summary>
    public static string ExampleEntryName(string ownerName, string exampleName) =>
        $"{ExampleEntryPrefix}{ownerName}_{exampleName}";

    /// <summary>The entry that reads a block's <c>init { … }</c> seed the
    /// build judges in its row run (#751): <c>init_Ledger</c>.</summary>
    public static string SeedEntryName(string ownerName) => $"{SeedEntryPrefix}{ownerName}";

    public const string ExampleEntryPrefix = "example_";

    public const string SeedEntryPrefix = "init_";

    /// <summary>Whether an entry reads an example or a seed rather than
    /// running a row.</summary>
    public static bool IsValueJudgement(string entryName) =>
        entryName.StartsWith(ExampleEntryPrefix, StringComparison.Ordinal)
        || entryName.StartsWith(SeedEntryPrefix, StringComparison.Ordinal);

    /// <summary>
    /// Entry name for one <c>verify … forall</c> claim block on
    /// <paramref name="ownerName"/>. The claim kind prefixes the name so a
    /// forall claim and a verify row that share a label can never
    /// collide in EntryName-keyed output (TRX test name, JUnit case name, CLI
    /// grouping). A claim block yields ONE name however many assertions it
    /// carries — the discharge engine reports per block, not per assertion.
    /// <para>
    /// Only the two tiers the manifest cannot discharge are named here: a
    /// <c>verify</c> row is named by <see cref="EntryName"/> (it carries an
    /// assertion index) and a whole-module VC is synthesised at discharge time
    /// with no owning declaration, so neither has a name to give.
    /// </para>
    /// </summary>
    public static string ClaimEntryName(ClaimKind kind, string ownerName, string blockName)
    {
        var prefix = kind switch
        {
            ClaimKind.Forall => "forall",
            _ => throw new ArgumentOutOfRangeException(
                nameof(kind), kind,
                "Only forall claims are named here: a verify row is named "
                + "by EntryName and a whole-module VC has no owning declaration."),
        };
        return $"{prefix}_{ownerName}_{SanitizeClaimLabel(blockName)}";
    }

    /// <summary>
    /// Collapse a claim label into an identifier by mapping every
    /// non-alphanumeric character to <c>_</c>.
    /// <para>
    /// Deliberately NOT <see cref="Sanitize"/>, which drops punctuation and
    /// collapses runs of spaces: that is the verify-row convention, and the
    /// two were fixed independently before either was written down. Both are
    /// load-bearing in shipped output, so unifying them would orphan every
    /// claim row whose label carries punctuation — the descriptor's name would
    /// stop matching the name the verifier reports the discharged claim under.
    /// </para>
    /// </summary>
    public static string SanitizeClaimLabel(string name)
    {
        if (name is null) return string.Empty;
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
            sb.Append(char.IsLetterOrDigit(ch) ? ch : '_');
        return sb.ToString();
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
