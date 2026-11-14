using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits an <c>enum</c> declaration (#353) as a C# <c>enum</c> plus the static
/// companion <c>{Name}Boundary</c> that carries what a C# enum cannot hold:
/// the accumulating boundary parsers (<c>Parse</c> / <c>ParseDraft</c> /
/// <c>ParseAt</c>), the total text conversion <c>Format</c>, and the total
/// <c>TryParse</c> that answers an <c>Option</c>.
/// </summary>
public static class EnumEmitter
{
    /// <summary>
    /// The names an enum cannot take (TRULIC2169): a C# <c>enum</c> inherits
    /// <c>Equals</c>, <c>GetHashCode</c>, <c>ToString</c>, <c>GetType</c>,
    /// <c>MemberwiseClone</c>, <c>ReferenceEquals</c> and <c>Finalize</c>,
    /// and inside it, where the companion's code names the enum, the member
    /// would hide the type (CS0119). <c>HostMemberNameTests</c> compiles each
    /// against the emitted enum.
    /// </summary>
    internal static readonly IReadOnlyCollection<string> ReservedNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "Equals", "GetHashCode", "ToString", "GetType", "MemberwiseClone", "ReferenceEquals", "Finalize",
    };

    /// <summary>
    /// The member names the <c>Boundary</c> companion declares. Inside it a
    /// type of one of these names, the enum itself among them, means the
    /// member, so it is spelled from <c>global::</c>.
    /// </summary>
    internal static readonly IReadOnlyCollection<string> EmittedMemberNames =
        ["Format", "TryParse", "Parse", "ParseDraft", "ParseAt"];

    /// <summary>The enum as its <c>Boundary</c> companion names it: from
    /// <c>global::</c> where a member of the companion has its name. A member
    /// it inherits from <c>object</c> stays in <see cref="ReservedNames"/>.</summary>
    internal static string SelfInBoundary(EnumDecl decl) =>
        EmittedMemberNames.Contains(decl.Name) ? ExpressionEmitter.QualifiedInEmittingModule(decl.Name) : decl.Name;

    public static string Emit(
        EnumDecl decl,
        ParserEmitter.Registry? parserRegistry = null,
        IReadOnlyDictionary<string, string>? docCrefs = null)
    {
        if (decl is null) throw new System.ArgumentNullException(nameof(decl));

        var sb = new StringBuilder();
        sb.Append(CommonEmitter.EmitDocComment(decl.Doc, crefs: docCrefs));
        sb.AppendLine($"{decl.Visibility.CSharpAccessibility()} enum {decl.Name}");
        sb.AppendLine("{");
        foreach (var member in decl.Members)
        {
            sb.Append(CommonEmitter.EmitDocComment(member.Doc, "    ", docCrefs));
            if (member.Alias is not null)
                sb.AppendLine($"    [{EmittedTypeNames.TrulicEnumAliasAttribute}({Quote(member.Alias)})]");
            sb.Append("    ").Append(member.Name);
            if (member.Discriminant is { } discriminant)
                sb.Append(" = ").Append(discriminant.ToString(System.Globalization.CultureInfo.InvariantCulture));
            sb.AppendLine(",");
        }
        sb.AppendLine("}");

        sb.AppendLine();
        sb.AppendLine("/// <summary>");
        sb.AppendLine($"/// Boundary parsers and text conversions for <see cref=\"{decl.Name}\"/>. A C# enum");
        sb.AppendLine("/// holds no members, so they live beside it.");
        sb.AppendLine("/// </summary>");
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"{decl.Visibility.CSharpAccessibility()} static class {EmittedTypeNames.ForEnumBoundary(decl.Name)}");
        sb.AppendLine("{");
        EmitFormat(sb, decl);
        sb.AppendLine();
        EmitTryParse(sb, decl);
        if (parserRegistry is not null)
        {
            sb.AppendLine();
            sb.Append(ParserEmitter.EmitMembers(decl, parserRegistry));
        }
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static string Quote(string s) => "\"" + CommonEmitter.EscapeStringLiteral(s) + "\"";

    private static void EmitFormat(StringBuilder sb, EnumDecl decl)
    {
        var self = SelfInBoundary(decl);
        sb.AppendLine("    /// <summary>The wire string of <paramref name=\"value\"/>: its declared alias, else its member name.</summary>");
        sb.AppendLine($"    public static string Format({self} value) => value switch");
        sb.AppendLine("    {");
        foreach (var member in decl.Members)
            sb.AppendLine($"        {self}.{member.Name} => {Quote(member.WireString)},");
        // A value no member declares reaches here only through a host cast,
        // which the Trulic surface never performs (§3.5.2): a defect, not a
        // rejection.
        sb.AppendLine($"        _ => throw new {EmittedFrameworkTypeNames.InvalidOperationException}(");
        sb.AppendLine($"            $\"Value {{(long)value}} is not a declared member of {decl.Name}.\"),");
        sb.AppendLine("    };");
    }

    private static void EmitTryParse(StringBuilder sb, EnumDecl decl)
    {
        var self = SelfInBoundary(decl);
        sb.AppendLine("    /// <summary>The member whose name or alias is <paramref name=\"text\"/>, or <c>None</c>.</summary>");
        sb.AppendLine($"    public static {EmittedTypeNames.Option}<{self}> TryParse(string text) => text switch");
        sb.AppendLine("    {");
        foreach (var member in decl.Members)
        {
            sb.AppendLine($"        {Quote(member.Name)} => {EmittedTypeNames.Option}.Some<{self}>({self}.{member.Name}),");
            if (member.Alias is not null && !string.Equals(member.Alias, member.Name, System.StringComparison.Ordinal))
                sb.AppendLine($"        {Quote(member.Alias)} => {EmittedTypeNames.Option}.Some<{self}>({self}.{member.Name}),");
        }
        sb.AppendLine($"        _ => {EmittedTypeNames.Option}.None<{self}>(),");
        sb.AppendLine("    };");
    }
}
