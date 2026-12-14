using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

internal static class OptionPresence
{
    internal static ISet<AstNode> PresentReads(ModuleDecl module, IReadOnlyList<ModuleDecl> modules)
    {
        var present = new HashSet<AstNode>(ByIdentity.Instance);
        foreach (var (root, facts, byName) in Roots(module, modules))
            GuardFlow.Walk(root.Node, facts, new Collector(present, byName));
        return present;
    }

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var (root, entry, byName) in Roots(module, analysis.BuiltOver))
        {
            var factsAt = new Dictionary<AstNode, IReadOnlyList<AstNode>>(ByIdentity.Instance);
            GuardFlow.Walk(root.Node, entry, new FactsAtValueReads(factsAt, byName));
            if (factsAt.Count == 0) continue;
            // A read of `.Value` through `self` reads a field by its name, which no entry guard's presence test
            // states as the read it is; it is not checked here.
            var readsByName = GuardFlow.EntryGuardsReadSelfFieldsByName(root);
            foreach (var site in HirReader.After.Collect(
                         root, analysis, node => factsAt.ContainsKey(node) && !(readsByName && ReadsThroughSelf(node))))
            {
                if (MemberSpellings.ReadsAfterASpellingReport(
                        site.Node, called => IntrinsicCallAnalyzer.QualifiedCallReadsAValue(called, site, analysis)))
                    continue;
                foreach (var (wrapper, receiver, at) in ValueReads(site, analysis))
                    if (wrapper != "Option" || !Proves(receiver, factsAt[site.Node], byName))
                        diagnostics.Add(UnwrapRefused(wrapper, receiver, at));
            }
        }
        return diagnostics;
    }

    private static IEnumerable<(string Wrapper, AstNode Receiver, SourceLocation At)> ValueReads(
        BoundSite site, ModuleAnalysis analysis)
    {
        switch (site.Node)
        {
            case MemberAccessExpr { MemberName: "Value" } member
                when Wrapper(member.Object, site, analysis) is { } wrapper:
                yield return (wrapper, member.Object, MemberSpellings.NameLocation(member));
                break;
            // A path that also reads a variant `Value` is TRULIC2130's.
            case QualifiedIdentifierExpr path when !ColorColorCalls.VariantAndWrapperMember(
                path.Parts, ValueHeadedQualifiedNames.HeadType(site, path.Parts[0]), analysis):
                for (var index = 1; index < path.Parts.Count; index++)
                {
                    if (path.Parts[index] != "Value") continue;
                    var receiver = index == 1
                        ? (AstNode)new IdentifierExpr(path.Parts[0], path.Location)
                        : new QualifiedIdentifierExpr([.. path.Parts.Take(index)], path.Location);
                    if (Wrapper(receiver, site, analysis) is { } wrapper)
                        yield return (wrapper, receiver, MemberSpellings.NameLocation(path, index));
                }
                break;
        }
    }

    private static string? Wrapper(AstNode receiver, BoundSite site, ModuleAnalysis analysis) =>
        HirReader.After.Read(receiver, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders) is { } type
        && analysis.ResolveBaseType(type) is
            { AliasHops: 0, Base.Identity: BoundTypeIdentity.BuiltIn { Name: "Option" or "Result" } builtIn }
            ? builtIn.Name
            : null;

    internal static Diagnostic UnwrapRefused(string wrapper, AstNode receiver, SourceLocation location)
    {
        var spelled = Formatter.FormatExpression(AstFragmentText.Expression(receiver));
        var message = wrapper != "Option"
            ? $"`{spelled}.Value` throws when `{spelled}` holds an error. A `Result` has no `.Value`; pass it on whole."
            : $"`{spelled}.Value` throws when `{spelled}` is `None`, and no guard rules that out here. "
              + (Parts(receiver) is null
                  ? $"Name it first, as `let x = {spelled};`, then rule out `None` with `if (x == None) {{ return …; }}` "
                    + "and read `x` itself as its value, or match `Some(x)`."
                  : $"Rule it out first, as `if ({spelled} == None) {{ return …; }}`, then read `{spelled}` itself "
                    + "as its value, or match `Some(x)`.");
        return new(DiagnosticCodes.UnwrapRefused, message, DiagnosticSeverity.Error, location);
    }

    /// <summary>Whether one of <paramref name="facts"/> proves that <paramref name="read"/> holds a value. A fact in
    /// <paramref name="byName"/> reads <c>self.Field</c> as the field <c>Field</c>.</summary>
    internal static bool Proves(AstNode read, IReadOnlyList<AstNode> facts, ISet<AstNode>? byName = null) =>
        read is SomeExpr
        || facts.Any(fact => fact is BinaryExpr comparison && Proves(read, comparison, byName?.Contains(fact) == true));

    private static bool Proves(AstNode read, BinaryExpr comparison, bool byName) => comparison.Operator switch
    {
        "!=" => SameRead(comparison.Left, read, byName) && IsNone(comparison.Right)
             || SameRead(comparison.Right, read, byName) && IsNone(comparison.Left),
        "==" => SameRead(comparison.Left, read, byName) && comparison.Right is SomeExpr
             || SameRead(comparison.Right, read, byName) && comparison.Left is SomeExpr,
        _ => false,
    };

    /// <summary>Whether <paramref name="node"/> reads a field through <c>self</c>.</summary>
    private static bool ReadsThroughSelf(AstNode node) =>
        SelfFieldReads.PathOf(node) is not null || AstWalk.Children(node).Any(ReadsThroughSelf);

    private static bool IsNone(AstNode node) => node is NoneExpr or LiteralExpr { Kind: LiteralKind.None };

    private static bool SameRead(AstNode fact, AstNode read, bool byName) =>
        Parts(fact, byName) is { } left && Parts(read) is { } right && left.SequenceEqual(right);

    private static IReadOnlyList<string>? Parts(AstNode node, bool byName = false) => node switch
    {
        _ when byName && SelfFieldReads.PathOf(node) is { } field => field,
        IdentifierExpr id => [id.Name],
        QualifiedIdentifierExpr path => path.Parts,
        MemberAccessExpr member when Parts(member.Object, byName) is { } head => [.. head, member.MemberName],
        _ => null,
    };

    /// <summary>Each expression root of <paramref name="module"/> with the facts that hold on entry to it, and those
    /// of them that read <c>self.Field</c> as the field <c>Field</c>.</summary>
    internal static IEnumerable<(ExpressionRoot Root, IReadOnlyList<AstNode> Facts, ISet<AstNode>? ByName)> Roots(
        ModuleDecl module, IReadOnlyList<ModuleDecl> modules)
    {
        var codeRoots = CodeRootEnumerator.Enumerate(module, modules, boundaryParser: true).ToList();
        var filters = ClaimFilters(module);
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, modules))
        {
            var facts = GuardFlow.EntryGuards(root, codeRoots);
            var byName = GuardFlow.EntryGuardsReadSelfFieldsByName(root) && facts.Count > 0
                ? new HashSet<AstNode>(facts, ByIdentity.Instance)
                : null;
            if (filters.TryGetValue(root.Node, out var where))
                facts = GuardFlow.Concat(facts, GuardFlow.FactsOf(where));
            yield return (root, facts, byName);
        }
    }

    private static Dictionary<AstNode, AstNode> ClaimFilters(ModuleDecl module)
    {
        var filters = new Dictionary<AstNode, AstNode>(ByIdentity.Instance);
        var blocks = module.Declarations.SelectMany(declaration => declaration switch
        {
            FunctionDecl function => function.ForallBlocks,
            ShapeDecl { Transitions: { } transitions } => transitions.ForallBlocks,
            EntityDecl { Transitions: { } transitions } => transitions.ForallBlocks,
            UnionDecl { Transitions: { } transitions } => transitions.ForallBlocks,
            _ => (IReadOnlyList<ForallBlock>)[],
        });
        foreach (var block in blocks)
        {
            if (block.Where is null) continue;
            foreach (var assertion in block.Assertions)
                foreach (var root in ExpressionRootEnumerator.RootsOf(assertion))
                    filters[root.Node] = block.Where;
        }
        return filters;
    }

    private sealed class Collector(ISet<AstNode> present, ISet<AstNode>? byName) : GuardFlow.Visitor
    {
        public override void Node(AstNode node, IReadOnlyList<AstNode> facts)
        {
            if (node is IdentifierExpr or QualifiedIdentifierExpr or MemberAccessExpr
                && facts.Count > 0 && Proves(node, facts, byName))
                present.Add(node);
        }

        public override IEnumerable<AstNode> Bound(LetStatement let, IReadOnlyList<AstNode> facts) =>
            HoldsValue(let, facts, byName);
    }

    internal static IEnumerable<AstNode> HoldsValue(
        LetStatement let, IReadOnlyList<AstNode> facts, ISet<AstNode>? byName = null) =>
        Proves(let.Value, facts, byName)
            ? [new BinaryExpr(new IdentifierExpr(let.Name, let.Location), "!=", new NoneExpr(let.Location), let.Location)]
            : [];

    private sealed class FactsAtValueReads(
        Dictionary<AstNode, IReadOnlyList<AstNode>> factsAt, ISet<AstNode>? byName) : GuardFlow.Visitor
    {
        public override void Node(AstNode node, IReadOnlyList<AstNode> facts)
        {
            if (node is MemberAccessExpr { MemberName: "Value" }
                || node is QualifiedIdentifierExpr path && path.Parts.Skip(1).Contains("Value"))
                factsAt[node] = facts;
        }

        public override IEnumerable<AstNode> Bound(LetStatement let, IReadOnlyList<AstNode> facts) =>
            HoldsValue(let, facts, byName);
    }

    private sealed class ByIdentity : IEqualityComparer<AstNode>
    {
        public static readonly ByIdentity Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
