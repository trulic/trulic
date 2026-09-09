using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

internal static class IntrinsicOperations
{
    internal readonly record struct Site(SourceLocation Location, SourceLocation? End);

    internal sealed record Found(
        IntrinsicCallSignature Signature,
        ResolvedIntrinsicReceiver Receiver,
        IReadOnlyList<TypeRef?> ArgumentSlots);

    public static IReadOnlyDictionary<Site, Found> Collect(
        ModuleDecl module, ModuleAnalysis analysis)
    {
        var found = new Dictionary<Site, Found>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
        {
            foreach (var site in BoundSites.CollectMemberOperations(root, analysis, IsCandidate))
            {
                Record(site, analysis, found);
            }
        }
        return found;
    }

    private static bool IsCandidate(AstNode node) => node is
        MemberAccessExpr
        or QualifiedIdentifierExpr { Parts.Count: >= 2 }
        or CallExpr { Target: MemberAccessExpr or QualifiedIdentifierExpr { Parts.Count: >= 2 } };

    private static void Record(
        BoundSite site,
        ModuleAnalysis analysis,
        Dictionary<Site, Found> found)
    {
        var (target, arguments, called) = site.Node switch
        {
            CallExpr call => (call.Target, call.Arguments, true),
            _ => (site.Node, (IReadOnlyList<AstNode>)Array.Empty<AstNode>(), false),
        };
        var member = ExpressionTypes.ResolveMemberPath(target, site.Scope, site.Types, analysis);
        if (member is null) return;
        var signature = IntrinsicCallSignatures.Named(member.MemberName)
            .FirstOrDefault(candidate => candidate.Arity == arguments.Count);
        if (signature is null || !called && !signature.AllowsProperty) return;
        var declared = ExpressionTypes.ResolveDeclaredTypeRef(
            member.Object, site.Scope, site.Types, analysis);
        var receiver = declared is null
            ? IntrinsicCallSignatures.ResolveLiteralReceiver(signature, member.Object)
            : IntrinsicCallSignatures.ResolveReceiver(signature, declared, analysis);
        if (receiver is null) return;
        found[new Site(site.Node.Location, site.Node.End)] = new Found(
            signature,
            receiver,
            IntrinsicCallSignatures.ArgumentSlots(signature, receiver));
    }
}
