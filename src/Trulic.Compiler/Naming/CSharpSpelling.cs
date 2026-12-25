using System.Text;
using Trulic.Runtime.Internal;

namespace Trulic.Compiler.Naming;

/// <summary>How generated C# spells a Trulic name or literal: escapes, casing, and runtime calls.</summary>
public static class CSharpSpelling
{
    /// <summary>The body of a literal. C# reads each escape that Trulic writes.</summary>
    public static string EscapeStringLiteral(string value)
    {
        var literal = LiteralText.Quote(value);
        return literal.Substring(1, literal.Length - 2);
    }

    public static string CapabilityReference(string capability) =>
        EscapeCSharpIdentifier(ToCamelCase(capability));

    internal static string OrderingCall(string? type, string left, string right) =>
        type is null
            ? $"{EmittedTypeNames.TrulicOrdering}.Compare({left}, {right})"
            : $"{EmittedTypeNames.TrulicOrdering}.Compare<{type}>({left}, {right})";

    internal static string OrderingComparer(string type) =>
        $"{EmittedTypeNames.TrulicOrdering}.ComparerOf<{type}>()";

    private static readonly HashSet<string> ReservedKeywords = new()
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char",
        "checked", "class", "const", "continue", "decimal", "default", "delegate",
        "do", "double", "else", "enum", "event", "explicit", "extern", "false",
        "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit",
        "in", "int", "interface", "internal", "is", "lock", "long", "namespace",
        "new", "null", "object", "operator", "out", "override", "params", "private",
        "protected", "public", "readonly", "ref", "return", "sbyte", "sealed",
        "short", "sizeof", "stackalloc", "static", "string", "struct", "switch",
        "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked",
        "unsafe", "ushort", "using", "virtual", "void", "volatile", "while",
    };

    /// <summary>Keywords only in some positions, such as a lambda or an expression.</summary>
    private static readonly HashSet<string> ContextualKeywords = new()
    {
        "async", "await", "dynamic", "from", "nameof", "var", "yield",
    };

    /// <summary>True when C# never reads <paramref name="name"/> as an identifier.</summary>
    internal static bool IsReservedKeyword(string name) => ReservedKeywords.Contains(name);

    public static string EscapeCSharpIdentifier(string name) =>
        ReservedKeywords.Contains(name) || ContextualKeywords.Contains(name) ? $"@{name}" : name;

    public static string ToCamelCase(string name) =>
        string.IsNullOrEmpty(name) ? name : char.ToLowerInvariant(name[0]) + name[1..];

    public static string ToPascalCase(string name) =>
        string.IsNullOrEmpty(name) ? name : char.ToUpperInvariant(name[0]) + name[1..];
}
