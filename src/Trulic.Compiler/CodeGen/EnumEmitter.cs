using Trulic.Compiler.Ast;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes an enum as a C# enum and its boundary companion on an <see cref="IndentedCodeWriter"/>. Its members,
/// in order, come from the declaration's <see cref="CoreEnum"/>; docs, aliases and written discriminants from the typed
/// member each one lowers from.</summary>
public static class EnumEmitter
{
    internal static readonly IReadOnlyCollection<string> EmittedMemberNames =
        ["Format", "TryParse", "Parse", "ParseDraft", "ParseAt"];

    internal static string SelfInBoundary(string name, CodeGenSession? session = null) =>
        EmittedMemberNames.Contains(name)
            ? (session?.Expressions.QualifiedInEmittingModule(name) ?? name)
            : name;

    public static string Emit(
        EnumDecl decl,
        ParserEmitter.Registry? parserRegistry = null,
        IReadOnlyDictionary<string, string>? docCrefs = null)
    {
        if (decl is null) throw new System.ArgumentNullException(nameof(decl));
        var session = CodeGenSession.ForDeclarations(parserRegistry?.Session, [decl]);
        return Emit(session.Declared<BoundEnumDecl>(decl.Name), parserRegistry, docCrefs, session);
    }

    internal static string Emit(
        BoundEnumDecl decl,
        ParserEmitter.Registry? parserRegistry,
        IReadOnlyDictionary<string, string>? docCrefs,
        CodeGenSession session)
    {
        var members = MembersOf(session.CoreDeclaration<CoreEnum>(decl.Name), decl);

        var writer = new IndentedCodeWriter();
        writer.WriteRendered(CommonEmitter.EmitDocText(decl.Doc, crefs: docCrefs));
        using (writer.Block($"{decl.Visibility.CSharpAccessibility()} enum {decl.Name}"))
        {
            foreach (var member in members)
            {
                writer.WriteRendered(CommonEmitter.EmitDocText(member.Doc, writer.CurrentIndent, docCrefs));
                if (member.Alias is not null)
                    writer.WriteLine($"[{EmittedTypeNames.TrulicEnumAliasAttribute}({Quote(member.Alias)})]");
                writer.WriteLine(member.Discriminant is { } discriminant
                    ? $"{member.Name} = {discriminant.ToString(System.Globalization.CultureInfo.InvariantCulture)},"
                    : $"{member.Name},");
            }
        }

        writer.WriteLine();
        writer.WriteLine("/// <summary>");
        writer.WriteLine($"/// Boundary parsers and text conversions for <see cref=\"{decl.Name}\"/>. A C# enum");
        writer.WriteLine("/// holds no members, so they live beside it.");
        writer.WriteLine("/// </summary>");
        writer.WriteLine(CommonEmitter.CoverageExclusionAttribute);
        using (writer.Block($"{decl.Visibility.CSharpAccessibility()} static class {EmittedTypeNames.ForEnumBoundary(decl.Name)}"))
        {
            WriteFormat(writer, decl, members, session);
            writer.WriteLine();
            WriteTryParse(writer, decl, members, session);
            if (parserRegistry is not null)
            {
                writer.WriteLine();
                // The parser emitter still reads the written enum (#1651).
                writer.WriteRendered(ParserEmitter.EmitMembers(decl.Written, parserRegistry) ?? string.Empty);
            }
        }
        return writer.ToString();
    }

    /// <summary>The written members of <paramref name="decl"/>, each paired with the member it lowers to.</summary>
    private static System.Collections.Immutable.ImmutableArray<BoundEnumMember> MembersOf(CoreEnum core, BoundEnumDecl decl)
    {
        if (core.Members.Length != decl.Members.Length)
            throw new System.InvalidOperationException($"'{decl.Name}' declares {decl.Members.Length} members and lowers {core.Members.Length}");
        for (var i = 0; i < core.Members.Length; i++)
            if (!string.Equals(core.Members[i].Name, decl.Members[i].Name, System.StringComparison.Ordinal))
                throw new System.InvalidOperationException($"the member '{decl.Members[i].Name}' of '{decl.Name}' lowers to '{core.Members[i].Name}'");
        return decl.Members;
    }

    private static string Quote(string s) => "\"" + CSharpSpelling.EscapeStringLiteral(s) + "\"";

    private static void WriteFormat(IndentedCodeWriter writer, BoundEnumDecl decl, System.Collections.Immutable.ImmutableArray<BoundEnumMember> members, CodeGenSession session)
    {
        var self = SelfInBoundary(decl.Name, session);
        writer.WriteLine("/// <summary>The wire string of <paramref name=\"value\"/>: its declared alias, else its member name.</summary>");
        writer.WriteLine($"public static string Format({self} value) => value switch");
        using (writer.Block(closingSuffix: ";"))
        {
            foreach (var member in members)
                writer.WriteLine($"{self}.{member.Name} => {Quote(member.WireString)},");
            writer.WriteLine($"_ => throw new {EmittedFrameworkTypeNames.InvalidOperationException}(");
            using (writer.Indent())
                writer.WriteLine($"$\"Value {{(long)value}} is not a declared member of {decl.Name}.\"),");
        }
    }

    private static void WriteTryParse(IndentedCodeWriter writer, BoundEnumDecl decl, System.Collections.Immutable.ImmutableArray<BoundEnumMember> members, CodeGenSession session)
    {
        var self = SelfInBoundary(decl.Name, session);
        writer.WriteLine("/// <summary>The member whose name or alias is <paramref name=\"text\"/>, or <c>None</c>.</summary>");
        writer.WriteLine($"public static {EmittedTypeNames.Option}<{self}> TryParse(string text) => text switch");
        using (writer.Block(closingSuffix: ";"))
        {
            foreach (var member in members)
            {
                writer.WriteLine($"{Quote(member.Name)} => {EmittedTypeNames.Option}.Some<{self}>({self}.{member.Name}),");
                if (member.Alias is not null && !string.Equals(member.Alias, member.Name, System.StringComparison.Ordinal))
                    writer.WriteLine($"{Quote(member.Alias)} => {EmittedTypeNames.Option}.Some<{self}>({self}.{member.Name}),");
            }
            writer.WriteLine($"_ => {EmittedTypeNames.Option}.None<{self}>(),");
        }
    }
}
