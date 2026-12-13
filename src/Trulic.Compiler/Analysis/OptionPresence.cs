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
        var visitor = new Collector(present);
        foreach (var (root, facts) in Roots(module, modules))
            GuardFlow.Walk(root.Node, facts, visitor);
        return present;
    }

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var (root, entry) in Roots(module, analysis.BuiltOver))
        {
            var factsAt = new Dictionary<AstNode, IReadOnlyList<AstNode>>(ByIdentity.Instance);
            GuardFlow.Walk(root.Node, entry, new FactsAtValueReads(factsAt));
            if (factsAt.Count == 0) continue;
            foreach (var site in HirReader.After.Collect(root, analysis, factsAt.ContainsKey))
            {
                if (MemberSpellings.ReadsAfterASpellingReport(
                        site.Node, called => IntrinsicCallAnalyzer.QualifiedCallReadsAValue(called, site, analysis)))
                    continue;
                foreach (var (wrapper, receiver, at) in ValueReads(site, analysis))
                    if (wrapper != "Option" || !Proves(receiver, factsAt[site.Node]))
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

    internal static bool Proves(AstNode read, IReadOnlyList<AstNode> facts) =>
        read is SomeExpr || facts.Any(fact => fact is BinaryExpr comparison && Proves(read, comparison));

    private static bool Proves(AstNode read, BinaryExpr comparison) => comparison.Operator switch
    {
        "!=" => SameRead(comparison.Left, read) && IsNone(comparison.Right)
             || SameRead(comparison.Right, read) && IsNone(comparison.Left),
        "==" => SameRead(comparison.Left, read) && comparison.Right is SomeExpr
             || SameRead(comparison.Right, read) && comparison.Left is SomeExpr,
        _ => false,
    };

    private static bool IsNone(AstNode node) => node is NoneExpr or LiteralExpr { Kind: LiteralKind.None };

    private static bool SameRead(AstNode a, AstNode b) =>
        Parts(a) is { } left && Parts(b) is { } right && left.SequenceEqual(right);

    private static IReadOnlyList<string>? Parts(AstNode node) => node switch
    {
        IdentifierExpr id => [id.Name],
        QualifiedIdentifierExpr path => path.Parts,
        MemberAccessExpr member when Parts(member.Object) is { } head => [.. head, member.MemberName],
        _ => null,
    };

    internal static IEnumerable<(ExpressionRoot Root, IReadOnlyList<AstNode> Facts)> Roots(
        ModuleDecl module, IReadOnlyList<ModuleDecl> modules)
    {
        var codeRoots = CodeRootEnumerator.Enumerate(module, modules, boundaryParser: true).ToList();
        var filters = ClaimFilters(module);
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, modules))
        {
            var facts = GuardFlow.EntryGuards(root, codeRoots);
            if (filters.TryGetValue(root.Node, out var where))
                facts = GuardFlow.Concat(facts, GuardFlow.FactsOf(where));
            yield return (root, facts);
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

    private sealed class Collector(ISet<AstNode> present) : GuardFlow.Visitor
    {
        public override void Node(AstNode node, IReadOnlyList<AstNode> facts)
        {
            if (node is IdentifierExpr or QualifiedIdentifierExpr or MemberAccessExpr
                && facts.Count > 0 && Proves(node, facts))
                present.Add(node);
        }

        public override IEnumerable<AstNode> Bound(LetStatement let, IReadOnlyList<AstNode> facts) =>
            HoldsValue(let, facts);
    }

    internal static IEnumerable<AstNode> HoldsValue(LetStatement let, IReadOnlyList<AstNode> facts) =>
        Proves(let.Value, facts)
            ? [new BinaryExpr(new IdentifierExpr(let.Name, let.Location), "!=", new NoneExpr(let.Location), let.Location)]
            : [];

    private sealed class FactsAtValueReads(Dictionary<AstNode, IReadOnlyList<AstNode>> factsAt) : GuardFlow.Visitor
    {
        public override void Node(AstNode node, IReadOnlyList<AstNode> facts)
        {
            if (node is MemberAccessExpr { MemberName: "Value" }
                || node is QualifiedIdentifierExpr path && path.Parts.Skip(1).Contains("Value"))
                factsAt[node] = facts;
        }

        public override IEnumerable<AstNode> Bound(LetStatement let, IReadOnlyList<AstNode> facts) =>
            HoldsValue(let, facts);
    }

    private sealed class ByIdentity : IEqualityComparer<AstNode>
    {
        public static readonly ByIdentity Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
