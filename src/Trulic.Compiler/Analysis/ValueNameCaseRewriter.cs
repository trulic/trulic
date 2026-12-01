using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The <c>compile fix</c> rename for a PascalCase value name
/// (<see cref="DiagnosticCodes.PascalCaseValueName"/>, #1241, D16):
/// <c>Status: Status</c> becomes <c>status: Status</c>, and every read of the
/// parameter follows it.
/// <para>
/// The declarations are the analyzer's (<see cref="ValueNameCase.Sites"/>).
/// The reads are the typing pass's: a name is renamed exactly where the typed
/// table says it resolves to that parameter, lambda parameter or
/// <c>forall</c> binding (<see cref="TypedModule.SymbolOf"/>), and a member
/// path is renamed at its head where the table reads it as a member of a
/// value and the emitter reads its head as that value
/// (<see cref="ValueHeadedQualifiedNames"/>), so a Color Color head that keeps
/// the static reading (<c>Zone.Utc</c> over <c>Zone: Zone</c>) stays the type.
/// A same-spelled type, variant or field is therefore left alone,
/// which a token search could not promise for <c>Status.Active</c> beside a
/// parameter <c>Status</c>.
/// </para>
/// <para>
/// A rename declines for a whole declaration when the new spelling is
/// already a value name there, because the rename would capture it, and
/// when <see cref="ValueNameCase.Suggest"/> has no spelling (a keyword).
/// It declines for the whole system when a source does not parse. The edit
/// is surgical over the original text, and is made only where the text at
/// the location is the old name.
/// </para>
/// </summary>
public static class ValueNameCaseRewriter
{
    /// <summary>The outcome of one source: the rewritten text, or the input
    /// unchanged when nothing applied.</summary>
    public sealed record RewriteResult(string Output, int Applied);

    /// <summary>The rename over a system of one module.</summary>
    public static RewriteResult Rewrite(string source) => Rewrite([source])[0];

    /// <summary>The rename over a whole system, one result per source in
    /// order. The analysis inputs are a system build's.</summary>
    public static IReadOnlyList<RewriteResult> Rewrite(
        IReadOnlyList<string> sources,
        Config.TrulicProjectConfig? config = null,
        IReadOnlyList<string>? paths = null,
        string? configDirectory = null)
    {
        if (sources is null) throw new ArgumentNullException(nameof(sources));
        var unchanged = sources.Select(s => new RewriteResult(s, 0)).ToList();

        var modules = new List<ModuleDecl>();
        foreach (var source in sources)
        {
            var (module, _) = TrulicParser.TryParse(source);
            if (module is null)
                return unchanged;
            modules.Add(module);
        }

        // Nothing to rename: skip the analysis, which is the expensive part.
        var flagged = modules
            .Select(m => ValueNameCase.Sites(m).Where(s => !ValueNameCase.IsValueName(s.Name)).ToList())
            .ToList();
        if (flagged.All(f => f.Count == 0))
            return unchanged;

        // The analysis keeps one rewritten module per source, in order.
        var analyses = SemanticAnalyzer.AnalyzeWithoutPreconditionAdvice(modules, config, paths, configDirectory).Analyses!;
        return sources
            .Select((source, i) => flagged[i].Count == 0
                ? unchanged[i]
                : Apply(source, Edits(modules[i], analyses.Modules[i], analyses.For(analyses.Modules[i]))))
            .ToList();
    }

    /// <summary>Every edit in one module: for each top-level declaration that
    /// declares a PascalCase value name, the declaration and its reads, each
    /// paired with the name it renames.</summary>
    private static List<(SourceLocation At, string From, string To)> Edits(
        ModuleDecl original, ModuleDecl rewritten, ModuleAnalysis analysis)
    {
        var edits = new List<(SourceLocation, string, string)>();
        // The emitter's own answer to which dotted names a value heads: a
        // Color Color head that keeps the static reading (`Zone.Utc.Text`
        // over `Zone: Zone`) names the type, and stays as it is.
        var valueHeads = new HashSet<SourceLocation>(
            ValueHeadedQualifiedNames.Collect(rewritten, analysis).Select(site => site.Location));
        List<ExpressionRoot>? moduleRoots = null;
        for (var d = 0; d < original.Declarations.Count && d < rewritten.Declarations.Count; d++)
        {
            var declaration = original with { Declarations = [original.Declarations[d]] };
            var sites = ValueNameCase.Sites(declaration);
            var taken = new HashSet<string>(sites.Select(s => s.Name), StringComparer.Ordinal);
            var renames = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var site in sites.Where(s => !ValueNameCase.IsValueName(s.Name)))
            {
                if (renames.ContainsKey(site.Name)
                    || ValueNameCase.Suggest(site.Name) is not { } to
                    || taken.Contains(to))
                    continue;
                // A spelling chosen here is taken from then on: `ID` and `Id`
                // both suggest `id`, and only the first gets it. The second
                // keeps its TRULIC2165 for the author to name.
                renames[site.Name] = to;
                taken.Add(to);
            }
            if (renames.Count == 0)
                continue;
            foreach (var site in sites)
                if (renames.TryGetValue(site.Name, out var to))
                    edits.Add((site.Location, site.Name, to));
            foreach (var root in DeclarationRoots(moduleRoots ??= ExpressionRootEnumerator.Enumerate(rewritten, analysis.BuiltOver).ToList(),
                         rewritten, rewritten.Declarations[d]))
                Reads(root.Node, analysis.Typed, root.Scope,
                    SubjectMemberBindings.FieldNames(root.PredicateSubject, analysis), valueHeads, renames, edits);
        }
        return edits;
    }

    /// <summary>The roots of <paramref name="declaration"/>, each in the
    /// scope the whole module gives it over <paramref name="modules"/>: a
    /// transition pattern over a union another declaration of the module
    /// declares binds its names there (#744), which the declaration read
    /// alone could not resolve.</summary>
    internal static IEnumerable<ExpressionRoot> DeclarationRoots(ModuleDecl module, AstNode declaration, IReadOnlyList<ModuleDecl> modules) =>
        DeclarationRoots(ExpressionRootEnumerator.Enumerate(module, modules).ToList(), module, declaration);

    private static IEnumerable<ExpressionRoot> DeclarationRoots(
        IReadOnlyList<ExpressionRoot> moduleRoots, ModuleDecl module, AstNode declaration)
    {
        // Which roots are the declaration's is read off the declaration
        // alone; their scopes come from the module's.
        var mine = new HashSet<AstNode>(
            ExpressionRootEnumerator.Enumerate(module with { Declarations = [declaration] }).Select(root => root.Node),
            ByReference.Instance);
        return moduleRoots.Where(root => mine.Contains(root.Node));
    }

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private static void Reads(
        AstNode node, TypedModule typed, IReadOnlyDictionary<string, string> scope,
        ISet<string> subjectFields, HashSet<SourceLocation> valueHeads, IReadOnlyDictionary<string, string> renames,
        List<(SourceLocation, string, string)> edits)
    {
        switch (node)
        {
            case IdentifierExpr id
                when renames.TryGetValue(id.Name, out var to) && IsValue(typed.SymbolOf(id), id.Name, scope):
                edits.Add((id.Location, id.Name, to));
                break;
            case QualifiedIdentifierExpr path
                when renames.TryGetValue(path.Parts[0], out var to)
                     && typed.SymbolOf(path) is Symbol.Member
                     && valueHeads.Contains(path.Location)
                     && !subjectFields.Contains(path.Parts[0]):
                edits.Add((path.Location, path.Parts[0], to));
                break;
        }
        foreach (var child in AstWalk.Children(node))
            Reads(child, typed, scope, subjectFields, valueHeads, renames, edits);
    }

    /// <summary>Whether a read is of a value the rename follows. A parameter
    /// is read only where the root's scope holds it: a verify row's predicate
    /// does not, and a name there that a field of the row's subject spells is
    /// that field (<c>is { V.contains("a") }</c>), at the head of a dotted name
    /// too, whatever the parameter is spelled.</summary>
    private static bool IsValue(Symbol? symbol, string name, IReadOnlyDictionary<string, string> scope) =>
        symbol is Symbol.LambdaParam or Symbol.ForallBinder or Symbol.Let or Symbol.ArmBinder
        || symbol is Symbol.Parameter && scope.ContainsKey(name);

    private static RewriteResult Apply(string source, IEnumerable<(SourceLocation At, string From, string To)> edits)
    {
        var lineStarts = new List<int> { 0 };
        for (var i = 0; i < source.Length; i++)
            if (source[i] == '\n')
                lineStarts.Add(i + 1);

        var starts = new SortedDictionary<int, (string From, string To)>();
        foreach (var (at, from, to) in edits)
        {
            if (at.Line < 1 || at.Line > lineStarts.Count || at.Column < 1)
                continue;
            var start = lineStarts[at.Line - 1] + at.Column - 1;
            // The word as written may be decomposed; it names `from` in NFC,
            // and the edit replaces its own width.
            if (WordAt(source, start) is { } word && Syntax.TrulicIdentifier.Canonicalize(word) == from)
                starts[start] = (word, to);
        }
        if (starts.Count == 0)
            return new RewriteResult(source, 0);

        var builder = new StringBuilder(source);
        foreach (var edit in starts.Reverse())
            builder.Remove(edit.Key, edit.Value.From.Length).Insert(edit.Key, edit.Value.To);
        return new RewriteResult(builder.ToString(), starts.Count);
    }

    /// <summary>The identifier that starts at <paramref name="start"/>, or
    /// null when none does there.</summary>
    private static string? WordAt(string source, int start)
    {
        if (start >= source.Length || !IsWordChar(source[start])
            || (start > 0 && IsWordChar(source[start - 1])))
            return null;
        var end = start;
        while (end < source.Length && IsWordChar(source[end]))
            end++;
        return source.Substring(start, end - start);
    }

    private static bool IsWordChar(char c) => Syntax.TrulicIdentifier.IsContinue(c);
}
