using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

internal static class GuardedPaths
{
    internal sealed record Expansion(int PartCount, IReadOnlyList<int> At)
    {
        internal QualifiedIdentifierExpr? Apply(QualifiedIdentifierExpr path)
        {
            if (path.Parts.Count != PartCount) return null;
            var parts = path.Parts.ToList();
            var spans = path.PartSpans?.ToList();
            foreach (var index in At)
            {
                parts.Insert(index, "Value");
                spans?.Insert(index, spans[index]);
            }
            return path with { Parts = parts, PartSpans = spans };
        }
    }

    internal static readonly IReadOnlyDictionary<SourceLocation, Expansion> None =
        new Dictionary<SourceLocation, Expansion>();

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

    private static QualifiedIdentifierExpr? PathOf(AstNode node) => node switch
    {
        QualifiedIdentifierExpr path => path,
        CallExpr { Target: QualifiedIdentifierExpr target } => target,
        _ => null,
    };

    private static bool Answers(BoundType payload, string member, ModuleAnalysis analysis) =>
        analysis.MemberTypeOf(payload, member) is not null
        || ExpressionTypes.BuiltInBaseName(payload, analysis) is { } builtIn
           && IntrinsicReceivers.MembersOf(builtIn).Contains(member, StringComparer.Ordinal);
}
