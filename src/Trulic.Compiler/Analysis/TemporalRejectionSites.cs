using System.Collections.Generic;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Where a module converts a civil label UP to the timeline, and what that
/// conversion can reject with (#797, ADR-0029).
/// <para>
/// The single owner of "does this call site reject". Four consumers ask it and
/// none of them repeats the answer: <see cref="TypeChecker"/> turns an
/// unhandled one into
/// <see cref="Diagnostics.DiagnosticCodes.UnhandledRejection"/>,
/// <see cref="ContractValidator"/> turns it into the rejection kinds a
/// contract owes a <c>verify</c> row for, <see cref="RejectionSites"/> reads it
/// for reject-capability, and <c>ExpressionEmitter</c> reads it to wrap the
/// call in the caller's <c>Result</c> channel. A consumer that decided for
/// itself would disagree with the emitter about one program.
/// </para>
/// <para>
/// A site is recorded only when its RECEIVER types to one the table has a
/// rejecting row for, so this is a positive determination. A member call the
/// binder cannot type is not a conversion here — over-approximating would put a
/// false obligation on a legal program, reported on every build, and it would
/// also make <see cref="TypeChecker"/> demand a <c>rejects</c> clause the
/// program has no reason to carry, which IS an error.
/// </para>
/// </summary>
internal static class TemporalRejectionSites
{
    /// <summary>Every rejecting conversion in <paramref name="module"/>, keyed
    /// on the call node's IDENTITY: two textually identical conversions in one
    /// body are two sites.</summary>
    public static IReadOnlyDictionary<CallExpr, TemporalMembers.Member> Collect(
        ModuleDecl module, ModuleAnalysis analysis)
    {
        var sites = new Dictionary<CallExpr, TemporalMembers.Member>(
            RejectionSites.ReferenceComparer<CallExpr>.Instance);
        if (module is null) return sites;

        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
        {
            foreach (var site in BoundSites.Collect(
                root.Node, root.Scope, analysis, [], IsMemberCall))
            {
                var call = (CallExpr)site.Node;
                var target = (MemberAccessExpr)call.Target;
                var receiver = ExpressionTypes.BaseTypeOf(target.Object, site.Scope, analysis);
                if (TemporalMembers.Of(receiver, target.MemberName) is not
                    { Rejects: not null } member)
                {
                    continue;
                }
                if (member.Arity != call.Arguments.Count) continue;
                if (analysis.MemberDeclaredTypeName(receiver!, target.MemberName) is not null)
                    continue;
                sites[call] = member;
            }
        }
        return sites;
    }

    /// <summary>
    /// The rejecting conversions under <paramref name="root"/>, via the shared
    /// <see cref="AstWalk.Children"/> surface so one reached through any
    /// expression form is seen. The map already holds only the sites the
    /// emitter lowers, so the wider walk cannot add one.
    /// </summary>
    public static IEnumerable<(CallExpr Call, TemporalMembers.Member Member)> Under(
        AstNode? root, IReadOnlyDictionary<CallExpr, TemporalMembers.Member> sites)
    {
        if (root is null || sites.Count == 0) yield break;
        if (root is CallExpr call && sites.TryGetValue(call, out var member))
            yield return (call, member);
        foreach (var child in AstWalk.Children(root))
            foreach (var nested in Under(child, sites))
                yield return nested;
    }

    private static bool IsMemberCall(AstNode node) =>
        node is CallExpr { Target: MemberAccessExpr member }
        && TemporalMembers.CallNames.Contains(member.MemberName);
}
