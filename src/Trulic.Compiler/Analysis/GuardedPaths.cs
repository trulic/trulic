using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// A member read on a guarded <c>Option</c> reads the payload's member
/// (#1360): under <c>s != None</c>, <c>s.Length</c> is <c>s.Value.Length</c>
/// and <c>s.contains("a")</c> is <c>s.Value.contains("a")</c>. A dotted path
/// is one node, so the typer's narrowing of a bare read does not reach a
/// segment inside it; this pass finds each such segment, and
/// <see cref="UfcsRewriter"/> writes the <c>Value</c> in, so every later
/// phase reads the spelling it already handles.
/// <para>
/// A segment is expanded only where the prefix before it is an
/// <c>Option</c> itself that a guard proves holds a value, the segment is
/// not one of the <c>Option</c>'s own members (<c>Value</c>, <c>Text</c>),
/// and the payload answers it: a field it declares, or an intrinsic member
/// its built-in base carries. So over <c>Status: Option&lt;Status&gt;</c>,
/// <c>Status.Draft</c> still reads the variant.
/// </para>
/// </summary>
internal static class GuardedPaths
{
    /// <summary>Where <c>Value</c> goes in one path: the path's part count
    /// as written, and each index, ascending, that the inserted part takes
    /// in the expanded path.</summary>
    internal sealed record Expansion(int PartCount, IReadOnlyList<int> At)
    {
        /// <summary>The expanded path, or null when <paramref name="path"/>
        /// is no longer the one written (already expanded).</summary>
        internal QualifiedIdentifierExpr? Apply(QualifiedIdentifierExpr path)
        {
            if (path.Parts.Count != PartCount) return null;
            var parts = path.Parts.ToList();
            var spans = path.PartSpans?.ToList();
            foreach (var index in At)
            {
                parts.Insert(index, "Value");
                // The inserted part takes the place of the part it reads:
                // a report about it points at the member written.
                spans?.Insert(index, spans[index]);
            }
            return path with { Parts = parts, PartSpans = spans };
        }
    }

    internal static readonly IReadOnlyDictionary<SourceLocation, Expansion> None =
        new Dictionary<SourceLocation, Expansion>();

    /// <summary>The expansions in <paramref name="module"/>. A module whose
    /// guards prove no path prefix pays one syntactic walk; the rest are
    /// typed over a first rewrite, as <see cref="BareVariants"/> are.</summary>
    internal static IReadOnlyDictionary<SourceLocation, Expansion> Resolve(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits)
    {
        var lookup = moduleLookup
            ?? (allModules is not null ? UfcsRewriter.BuildModuleLookup(allModules) : null);
        IReadOnlyList<ModuleDecl> scope = allModules
            ?? lookup?.Values.ToList()
            ?? (IReadOnlyList<ModuleDecl>)[module];
        if (!scope.Any(m => ReferenceEquals(m, module)))
            scope = [module, .. scope.Where(m => !string.Equals(m.Name, module.Name, StringComparison.Ordinal))];

        var candidates = FindCandidates(module, scope);
        if (candidates.Count == 0) return None;

        var table = new SymbolTable(module.Name);
        table.Register(module);
        if (lookup is not null)
        {
            foreach (var import in module.Imports)
            {
                if (string.Equals(import.ModulePath, module.Name, StringComparison.Ordinal)
                    || !lookup.TryGetValue(import.ModulePath, out var imported))
                    continue;
                var source = new SymbolTable(imported.Name);
                source.Register(imported);
                table.ImportFrom(source, import);
            }
        }
        var rewritten = UfcsRewriter.RewriteModule(
            module, table, allModules: scope, moduleLookup: lookup, calleeEmits: calleeEmits);
        var analysis = ModuleAnalysis.Build(
            rewritten, scope.Select(m => ReferenceEquals(m, module) ? rewritten : m).ToList());
        return Typed(rewritten, analysis, candidates);
    }

    /// <summary>Each path with a segment after a prefix that a guard proves
    /// holds a value, keyed by its location: the part count and the indices
    /// of those segments, as written.</summary>
    internal static Dictionary<SourceLocation, (int PartCount, List<int> Segments)> FindCandidates(
        ModuleDecl module, IReadOnlyList<ModuleDecl> modules)
    {
        var found = new Dictionary<SourceLocation, (int, List<int>)>();
        var roots = ExpressionRootEnumerator.Enumerate(module, modules).ToList();
        if (!roots.Any(root => ComparesWithAnOption(root.Node))) return found;
        var visitor = new Collector(found);
        foreach (var (root, facts) in OptionPresence.Roots(module, modules))
            GuardFlow.Walk(root.Node, facts, visitor);
        return found;
    }

    /// <summary>Whether any comparison names <c>None</c> or a
    /// <c>Some(…)</c>: no guard proves anything without one.</summary>
    private static bool ComparesWithAnOption(AstNode node) =>
        node is BinaryExpr { Operator: "==" or "!=" } comparison
        && (comparison.Left is NoneExpr or SomeExpr or LiteralExpr { Kind: LiteralKind.None }
            || comparison.Right is NoneExpr or SomeExpr or LiteralExpr { Kind: LiteralKind.None })
        || AstWalk.Children(node).Any(ComparesWithAnOption);

    private sealed class Collector(Dictionary<SourceLocation, (int, List<int>)> found) : GuardFlow.Visitor
    {
        public override void Node(AstNode node, IReadOnlyList<AstNode> facts)
        {
            if (facts.Count == 0 || PathOf(node) is not { Parts.Count: >= 2 } path) return;
            var segments = new List<int>();
            for (var index = 1; index < path.Parts.Count; index++)
            {
                if (path.Parts[index] is "Value" or "Text") continue;
                var prefix = index == 1
                    ? (AstNode)new IdentifierExpr(path.Parts[0], path.Location)
                    : path.Prefix(index);
                if (OptionPresence.Proves(prefix, facts)) segments.Add(index);
            }
            if (segments.Count > 0) found[path.Location] = (path.Parts.Count, segments);
        }

        public override IEnumerable<AstNode> Bound(LetStatement let, IReadOnlyList<AstNode> facts) =>
            OptionPresence.HoldsValue(let, facts);
    }

    /// <summary>The candidates the analysis confirms: the prefix is an
    /// <c>Option</c> itself and its payload answers the segment.</summary>
    internal static Dictionary<SourceLocation, Expansion> Typed(
        ModuleDecl module, ModuleAnalysis analysis,
        Dictionary<SourceLocation, (int PartCount, List<int> Segments)> candidates)
    {
        var expansions = new Dictionary<SourceLocation, Expansion>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        foreach (var site in BoundSites.Collect(root, analysis, node =>
                     PathOf(node) is { } path
                     && candidates.TryGetValue(path.Location, out var candidate)
                     && candidate.PartCount == path.Parts.Count))
        {
            var path = PathOf(site.Node)!;
            if (expansions.ContainsKey(path.Location)) continue;
            var parts = path.Parts.ToList();
            var at = new List<int>();
            foreach (var segment in candidates[path.Location].Segments)
            {
                var index = segment + at.Count;
                var prefix = index == 1
                    ? (AstNode)new IdentifierExpr(parts[0], path.Location)
                    : new QualifiedIdentifierExpr([.. parts.Take(index)], path.Location);
                if (ExpressionTypes.Read(prefix, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders)
                        is not { } type
                    || analysis.ResolveBaseType(type) is not
                        { AliasHops: 0, Base: { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var payload] } }
                    || !Answers(payload, parts[index], analysis))
                    continue;
                parts.Insert(index, "Value");
                at.Add(index);
            }
            if (at.Count > 0) expansions[path.Location] = new Expansion(path.Parts.Count, at);
        }
        return expansions;
    }

    /// <summary>A dotted path read, or the dotted target of a call
    /// (<c>s.contains("a")</c>), which the walks reach through its call.</summary>
    private static QualifiedIdentifierExpr? PathOf(AstNode node) => node switch
    {
        QualifiedIdentifierExpr path => path,
        CallExpr { Target: QualifiedIdentifierExpr target } => target,
        _ => null,
    };

    /// <summary>Whether a value of <paramref name="payload"/> answers
    /// <paramref name="member"/>: a field it declares, or an intrinsic member
    /// its built-in base carries.</summary>
    private static bool Answers(BoundType payload, string member, ModuleAnalysis analysis) =>
        analysis.MemberTypeOf(payload, member) is not null
        || ExpressionTypes.BuiltInBaseName(payload, analysis) is { } builtIn
           && IntrinsicReceivers.MembersOf(builtIn).Contains(member, StringComparer.Ordinal);
}
