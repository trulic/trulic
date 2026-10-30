using System.Collections.Generic;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Where a module converts a civil label UP to the timeline, and what that
/// conversion can reject with (#797, ADR-0029).
/// <para>
/// The single owner of "does this call site reject". Three consumers ask it and
/// none of them repeats the answer: <see cref="TypeChecker"/> turns an
/// unhandled one into
/// <see cref="Diagnostics.DiagnosticCodes.UnhandledRejection"/>,
/// <see cref="ContractValidator"/> turns it into the rejection kinds a contract
/// owes a <c>verify</c> row for, and <see cref="ScalarLiteralOperands.EmitMaps"/>
/// hands it to the emitter, which wraps the call in the caller's <c>Result</c>
/// channel. A consumer that decided for itself would disagree with the emitter
/// about one program.
/// </para>
/// <para>
/// The two tiers need different KEYS for the same decision, so one walk answers
/// in both. Analysis holds the AST it walked, so it keys on node identity. The
/// emitter runs over a rewritten tree, so it keys on the span the node
/// occupied. <c>TemporalConversionOwnerTests</c> holds that the two views name
/// the same sites and that the shape map agrees with them.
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
    /// <summary>
    /// One decision in two views. <paramref name="ByNode"/> keys on the call
    /// node's IDENTITY, so two textually identical conversions in one body are
    /// two sites. <paramref name="ByLocation"/> keys on the span the call
    /// occupies and carries the union it rejects with — the reading the
    /// emitter needs, because the tree it lowers is not the tree analysis
    /// walked.
    /// </summary>
    public readonly record struct Sites(
        IReadOnlyDictionary<CallExpr, TemporalMembers.Member> ByNode,
        IReadOnlyDictionary<TemporalMembers.Site, string> ByLocation);

    /// <summary>Every rejecting conversion in <paramref name="module"/>.</summary>
    public static Sites Collect(ModuleDecl module, ModuleAnalysis analysis)
    {
        var byNode = new Dictionary<CallExpr, TemporalMembers.Member>(
            RejectionSites.ReferenceComparer<CallExpr>.Instance);
        var byLocation = new Dictionary<TemporalMembers.Site, string>();
        if (module is null) return new Sites(byNode, byLocation);

        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            foreach (var site in BoundSites.Collect(root, analysis, IsMemberCall))
            {
                var call = (CallExpr)site.Node;
                if (RejectingMember(call, site.Scope, analysis) is not { } member) continue;
                byNode[call] = member;
                byLocation[new TemporalMembers.Site(call.Location, call.End, 0)] = member.Rejects!;
            }
        }
        return new Sites(byNode, byLocation);
    }

    /// <summary>
    /// The rejecting conversion <paramref name="call"/> makes under
    /// <paramref name="scope"/>, or null. The per-site half of
    /// <see cref="Collect"/>, which <see cref="UfcsRewriter"/> also asks when
    /// it types a <c>match</c> subject, so the handling form and the
    /// obligation read one answer.
    /// </summary>
    public static TemporalMembers.Member? RejectingMember(
        CallExpr call, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (!IsMemberCall(call)) return null;
        if (TemporalMembers.CalledMember(call, scope, analysis) is not { } target) return null;
        var receiver = ExpressionTypes.BaseTypeOf(target.Object, scope, analysis);
        if (TemporalMembers.Of(receiver, target.MemberName) is not { Rejects: not null } member)
            return null;
        if (member.Arity != call.Arguments.Count) return null;
        return analysis.MemberDeclaredTypeName(receiver!, target.MemberName) is null ? member : null;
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
            && TemporalMembers.CallNames.Contains(member.MemberName)
        || node is CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: >= 2 } path }
            && TemporalMembers.CallNames.Contains(path.Parts[^1]);
}
