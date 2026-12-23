using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

internal static class GuardedPaths
{
    internal sealed record Expansion(int PartCount, IReadOnlyList<int> At);

    internal static readonly IReadOnlyDictionary<SourceLocation, Expansion> None =
        new Dictionary<SourceLocation, Expansion>();

    internal static Dictionary<SourceLocation, (int PartCount, List<int> Segments)> FindCandidates(
        ParsedModule module, IReadOnlyList<ParsedModule> modules, TransitionFold? fold = null) =>
        FindCandidates(OptionPresence.Roots(module, modules, fold));

    internal static Dictionary<SourceLocation, (int PartCount, List<int> Segments)> FindCandidates(
        IEnumerable<(BoundNode Root, IReadOnlyList<BoundExpr> Facts, ISet<BoundExpr>? ByName)> roots)
    {
        var found = new Dictionary<SourceLocation, (int, List<int>)>();
        foreach (var (root, facts, byName) in roots)
        {
            if (facts.Count == 0 && !ComparesWithAnOption(root)) continue;
            GuardFlow.Walk(root, facts, new Collector(found, byName));
        }
        return found;
    }

    private static bool ComparesWithAnOption(BoundNode root)
    {
        foreach (var node in HirWalk.DescendantsAndSelf(root))
        {
            if (node is BoundBinary { Operator: "==" or "!=" } comparison
                && (IsOptionLiteral(comparison.Left) || IsOptionLiteral(comparison.Right)))
                return true;
        }
        return false;
    }

    private static bool IsOptionLiteral(BoundExpr expr) =>
        HirBinder.Unwrap(expr) is BoundNone or BoundSome or BoundLiteral { Kind: LiteralKind.None };

    private sealed class Collector(
        Dictionary<SourceLocation, (int, List<int>)> found, ISet<BoundExpr>? byName) : GuardFlow.Visitor
    {
        public override void Node(BoundNode node, IReadOnlyList<BoundExpr> facts)
        {
            if (facts.Count == 0 || DottedPartsOf(node) is not { Parts.Count: >= 2 } dotted) return;
            var segments = new List<int>();
            for (var index = 1; index < dotted.Parts.Count; index++)
            {
                if (dotted.Parts[index] is "Value" or "Text") continue;
                var prefix = dotted.Parts.Take(index).ToArray();
                if (OptionPresence.ProvesPath(prefix, facts, byName)) segments.Add(index);
            }
            if (segments.Count > 0) found[dotted.Location] = (dotted.Parts.Count, segments);
        }

        public override IEnumerable<BoundExpr> Bound(BoundLet let, IReadOnlyList<BoundExpr> facts) =>
            OptionPresence.HoldsValue(let, facts, byName);
    }

    internal static Dictionary<SourceLocation, Expansion> Typed(
        ParsedModule module, ModuleAnalysis analysis,
        Dictionary<SourceLocation, (int PartCount, List<int> Segments)> candidates)
    {
        var expansions = new Dictionary<SourceLocation, Expansion>();
        if (candidates.Count == 0) return expansions;

        var hir = HirBinder.BindOver(module, analysis);
        foreach (var node in hir.AllNodes())
        {
            if (DottedPartsOf(node) is not { Parts.Count: >= 2 } dotted
                || !candidates.TryGetValue(dotted.Location, out var candidate)
                || candidate.PartCount != dotted.Parts.Count
                || expansions.ContainsKey(dotted.Location))
                continue;

            var parts = dotted.Parts.ToList();
            var at = new List<int>();
            var scope = hir.ScopeAt(node);
            var targetNode = node is BoundCall call ? (BoundNode)HirBinder.Unwrap(call.Callee) : node;
            foreach (var segment in candidate.Segments)
            {
                var index = segment + at.Count;
                var type = PrefixType(targetNode, parts, index, segment, at.Count == 0, hir, scope, analysis);
                if (type is null
                    || analysis.ResolveBaseType(type) is not
                        { AliasHops: 0, Base: { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var payload] } }
                    || !Answers(payload, parts[index], analysis))
                    continue;
                parts.Insert(index, "Value");
                at.Add(index);
            }
            if (at.Count > 0) expansions[dotted.Location] = new Expansion(dotted.Parts.Count, at);
        }
        return expansions;
    }

    private static BoundType? PrefixType(
        BoundNode node,
        List<string> parts,
        int index,
        int originalSegment,
        bool noInsertionsYet,
        BoundModule hir,
        BoundScope? scope,
        ModuleAnalysis analysis)
    {
        if (noInsertionsYet && hir.PathPrefixTypeAt(node, originalSegment) is { } known)
            return known;

        BoundType? current = null;
        var start = 0;
        if (scope is not null && NamedType(scope, parts[0], analysis) is { } head)
        {
            current = head;
            start = 1;
        }
        else if (parts[0] == "self" && index >= 2 && scope is not null && NamedType(scope, parts[1], analysis) is { } selfField)
        {
            current = selfField;
            start = 2;
        }
        else if (node is BoundPath boundPath && hir.PathValueRootOf(boundPath) is { } root && root.Parts <= index)
        {
            current = root.Type;
            start = root.Parts;
        }
        else if (hir.PathPrefixTypeAt(node, 1) is { } first)
        {
            current = first;
            start = 1;
        }

        for (var i = start; i < index && current is not null; i++)
        {
            if (parts[i] == "Value"
                && analysis.ResolveBaseType(current) is
                    { AliasHops: 0, Base: { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var payload] } })
            {
                current = payload;
            }
            else
            {
                current = hir.MemberTypeOf(current, parts[i]);
            }
        }
        return current;
    }

    private static BoundType? NamedType(BoundScope scope, string name, ModuleAnalysis analysis) =>
        scope.BoundTypes.TryGetValue(name, out var bound) ? bound
        : scope.Types.TryGetValue(name, out var written) ? analysis.BindType(written)
        : null;

    private static (IReadOnlyList<string> Parts, SourceLocation Location)? DottedPartsOf(BoundNode node) => node switch
    {
        BoundPath path => (path.Parts, path.Location),
        BoundFieldReference { WrittenPath: { Count: >= 2 } parts } field => (parts, field.Location),
        BoundMemberAccess { WrittenPath: { Count: >= 2 } parts } member => (parts, member.Location),
        BoundCall { WrittenCallPath: { Count: >= 2 } parts } call =>
            (parts, call.DottedTarget?.Location ?? call.Callee.Location),
        _ => null,
    };

    private static bool Answers(BoundType payload, string member, ModuleAnalysis analysis) =>
        analysis.MemberTypeOf(payload, member) is not null
        || (analysis.ResolveBaseType(payload)?.Base.Identity is BoundTypeIdentity.BuiltIn builtIn
            && IntrinsicReceivers.MembersOf(builtIn.Name).Contains(member, StringComparer.Ordinal));
}
