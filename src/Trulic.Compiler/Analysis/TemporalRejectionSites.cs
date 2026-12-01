using System.Collections.Generic;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Decides which temporal calls can reject at their site (ADR-0045).
/// <c>TemporalConversionOwnerTests</c> checks analysis and emission against that decision.
/// </summary>
internal static class TemporalRejectionSites
{
    internal readonly record struct SiteDecision(TemporalMembers.Member Member, string? NarrowedBy)
    {
        public string Shape => NarrowedBy is null ? Member.Shape : $"({Member.Shape}).Value";
    }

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
        IReadOnlyDictionary<TemporalMembers.Site, string> ByLocation,
        IReadOnlyDictionary<CallExpr, SiteDecision> Decisions);

    /// <summary>Every site of a temporal member that declares a channel.</summary>
    public static Sites Collect(ModuleDecl module, ModuleAnalysis analysis)
    {
        var byNode = new Dictionary<CallExpr, TemporalMembers.Member>(
            RejectionSites.ReferenceComparer<CallExpr>.Instance);
        var byLocation = new Dictionary<TemporalMembers.Site, string>();
        var decisions = new Dictionary<CallExpr, SiteDecision>(RejectionSites.ReferenceComparer<CallExpr>.Instance);
        if (module is null) return new Sites(byNode, byLocation, decisions);

        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            foreach (var (call, decision) in InRoot(root, analysis))
            {
                decisions[call] = decision;
                if (decision.NarrowedBy is not null) continue;
                byNode[call] = decision.Member;
                byLocation[LocationOf(call)] = decision.Member.Rejects!;
            }
        }
        return new Sites(byNode, byLocation, decisions);
    }

    internal static TemporalMembers.Site LocationOf(CallExpr call) => new(call.Location, call.End, 0);

    internal static IEnumerable<(CallExpr Call, SiteDecision Decision)> InRoot(
        ExpressionRoot root, ModuleAnalysis analysis)
    {
        foreach (var site in BoundSites.Collect(root, analysis, IsMemberCall))
        {
            var call = (CallExpr)site.Node;
            if (Decide(call, site.Scope, analysis) is { } decision)
                yield return (call, decision);
        }
    }

    /// <summary>
    /// The rejecting conversion <paramref name="call"/> makes under
    /// <paramref name="scope"/>, or null. The per-site half of
    /// <see cref="Collect"/>, which <see cref="UfcsRewriter"/> also asks when
    /// it types a <c>match</c> subject, so the handling form and the
    /// obligation read one answer.
    /// </summary>
    public static TemporalMembers.Member? RejectingMember(
        CallExpr call, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        Decide(call, scope, analysis) is { NarrowedBy: null } decision ? decision.Member : null;

    private static SiteDecision? Decide(
        CallExpr call, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (!IsMemberCall(call)) return null;
        if (TemporalMembers.CalledMember(call, scope, analysis) is not { } target) return null;
        var receiver = ExpressionTypes.BaseTypeOf(target.Object, scope, analysis);
        if (TemporalMembers.Of(receiver, target.MemberName) is not { Rejects: not null } member)
            return null;
        if (member.Arity != call.Arguments.Count) return null;
        return analysis.MemberDeclaredTypeName(receiver!, target.MemberName) is null
            ? new SiteDecision(member, NarrowingConstructor(member, call.Arguments[0], analysis.Typed))
            : null;
    }

    internal static AstNode InitializerOf(AstNode argument, TypedModule typed)
    {
        while (argument is IdentifierExpr && typed.LetReadBy(argument) is { } binding)
            argument = binding.Value;
        return argument;
    }

    internal static string Explain(CallExpr call, TemporalMembers.Member member, ModuleAnalysis analysis)
    {
        var typed = analysis.Typed;
        var argument = InitializerOf(call.Arguments[0], typed);
        if (NarrowingConstructor(member, argument, typed) is { } constructor)
            return $"`{constructor}` rules out every kind of `{member.Rejects}` at this call.";

        var head = argument is CallExpr invoked ? invoked.Target : argument;
        var reason = (argument, typed.SymbolOf(head)) switch
        {
            (_, Symbol.BuiltIn { Name: "Zone.Of" }) => "`Zone.Of` reads the bundled time-zone data, whose transitions can change.",
            (_, Symbol.BuiltIn { Name: "CalendarDuration.Of" }) => "`CalendarDuration.Of` requires a literal `0` in both the year and month positions to rule out rejection.",
            (_, Symbol.BuiltIn { Name: var name }) => $"`{name}` does not rule out a month shift.",
            (CallExpr, _) => "A function result can carry any value of its type.",
            (MemberAccessExpr or QualifiedIdentifierExpr, _) => "A field can carry any value of its type.",
            (IdentifierExpr, _) => "A parameter or other input can carry any value of its type.",
            _ => "This argument does not name a constructor that rules out rejection.",
        };
        var forms = member.Argument == "Zone"
            ? "`Zone.Utc` and `Zone.FixedOffset(hours, minutes)` rule out both kinds."
            : "`CalendarDuration.Days(days)` and `CalendarDuration.Of(0, 0, days)` rule out `NoSuchDayInMonth`.";
        return $"This call can reject with `{member.Rejects}`. {reason} {forms}";
    }

    private static string? NarrowingConstructor(TemporalMembers.Member member, AstNode argument, TypedModule typed)
    {
        argument = InitializerOf(argument, typed);
        var constructor = argument is CallExpr call ? call.Target : argument;
        if (typed.SymbolOf(constructor) is not Symbol.BuiltIn { Name: var name }
            || constructor is not QualifiedIdentifierExpr { Parts: [var type, var memberName] }
            || BuiltInConstructors.Named(type, memberName) is not { } entry
            || (argument is CallExpr invocation ? entry.IsValue || entry.Arity != invocation.Arguments.Count : !entry.IsValue))
            return null;

        var zeroMonthCounts = argument is CallExpr
        {
            Arguments: [var years, var months, _],
        } && WholeNumberConstants.TryLiteral(years, out var yearCount) && yearCount.IsZero
          && WholeNumberConstants.TryLiteral(months, out var monthCount) && monthCount.IsZero;
        if (!TemporalRejectionPolicy.TemporalRejectionPolicyFunctions.RulesOutRejection(member.Rejects!, name, zeroMonthCounts))
            return null;
        return zeroMonthCounts ? name + "(0, 0, …)" : name;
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
