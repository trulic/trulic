using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

internal static class ValueHeadedQualifiedNames
{
    internal readonly record struct Site(
        SourceLocation Location, SourceLocation? End, string Head);

    internal static IReadOnlyCollection<Site> Collect(
        ModuleDecl module,
        ModuleAnalysis analysis)
    {
        var sites = new HashSet<Site>();
        foreach (var root in ExpressionRootEnumerator.EmittedRoots(module, analysis.BuiltOver))
        {
            foreach (var site in HirReader.After.Collect(
                         root, analysis, static node => node is QualifiedNameExpressionSyntax))
            {
                var qualified = (QualifiedNameExpressionSyntax)site.Node;
                if (qualified.Parts.Count > 0 && site.Binders.Contains(qualified.Parts[0])
                    && !KeepsTheStaticReading(qualified, site, analysis))
                {
                    sites.Add(new Site(
                        qualified.Location, qualified.End, qualified.Parts[0]));
                }
            }
        }
        return sites;
    }

    private static bool KeepsTheStaticReading(
        QualifiedNameExpressionSyntax qualified, BoundSite site, ModuleAnalysis analysis) =>
        KeepsTheStaticReading(qualified.Parts, HeadType(site, qualified.Parts[0]), analysis);

    internal static ScopeType? HeadType(BoundSite site, string head) =>
        ScopeType.In(head, site.Types, site.BoundTypes)
        ?? (site.Scope.TryGetValue(head, out var name) ? ScopeType.Of(WrittenType.Simple(name)) : null);

    internal static bool KeepsTheStaticReading(
        IReadOnlyList<string> parts, ScopeType? headType, ModuleAnalysis analysis) =>
        parts.Count >= 2
        && ColorColorCalls.StaticReading(parts[0], parts[1], headType, analysis)
            is ColorColorCalls.StaticMember.Value or ColorColorCalls.StaticMember.Variant;

    internal static bool IsColorColorVariant(
        IReadOnlyList<string> parts, ScopeType? headType, ModuleAnalysis analysis) =>
        WrapsItsUnion(parts, headType, analysis) is { } wrapper
        && (wrapper == Wrapping.Same || !ColorColorCalls.WrapperMember(parts[0], parts[1], headType!, analysis));

    internal enum Wrapping
    {
        Same,
        Wrapper,
    }

    internal static Wrapping? WrapsItsUnion(
        IReadOnlyList<string> parts, ScopeType? headType, ModuleAnalysis analysis)
    {
        if (parts.Count < 2 || headType is null
            || !analysis.VisibleUnionDeclaresVariant(parts[0], parts[1]))
            return null;
        if (headType.Head == parts[0])
            return Wrapping.Same;
        return headType.Bind(analysis) is { } bound
               && analysis.BindType(WrittenType.Simple(parts[0], headType.Location)) is { } union
               && ReachesInArguments(bound, union, analysis, depth: 0)
            ? Wrapping.Wrapper
            : null;
    }

    private static bool ReachesInArguments(BoundType type, BoundType union, ModuleAnalysis analysis, int depth)
    {
        if (depth > 16 || analysis.ResolveBaseType(type)?.Base is not { } resolved)
            return false;
        return resolved.TypeArguments.Any(argument =>
            ModuleAnalysis.SameType(argument, union)
            || analysis.ResolveBaseType(argument)?.Base is { } argumentBase
               && ModuleAnalysis.SameType(argumentBase, union)
            || ReachesInArguments(argument, union, analysis, depth + 1));
    }
}
