using System.Text;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Compiler.CodeGen;

public static class VerifyEntryNaming
{
    public static string EntryName(string ownerName, string blockName, int assertionIndex, int assertionCount)
    {
        var caseSuffix = assertionCount > 1 ? $"_Case{assertionIndex + 1}" : string.Empty;
        return $"{ownerName}_{Sanitize(blockName)}{caseSuffix}";
    }

    public static string AliasEntryName(
        string ownerName, string blockName, int assertionIndex, int assertionCount) =>
        "type_" + EntryName(ownerName, blockName, assertionIndex, assertionCount);

    public static string ExampleEntryName(string ownerName, string exampleName) =>
        $"{ExampleEntryPrefix}{ownerName}_{exampleName}";

    public static string SeedEntryName(string ownerName) => $"{SeedEntryPrefix}{ownerName}";

    public const string ExampleEntryPrefix = "example_";

    public const string SeedEntryPrefix = "init_";

    public static bool IsValueJudgement(string entryName) =>
        entryName.StartsWith(ExampleEntryPrefix, StringComparison.Ordinal)
        || entryName.StartsWith(SeedEntryPrefix, StringComparison.Ordinal);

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

    public static string SanitizeClaimLabel(string name)
    {
        if (name is null) return string.Empty;
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
            sb.Append(char.IsLetterOrDigit(ch) ? ch : '_');
        return sb.ToString();
    }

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
