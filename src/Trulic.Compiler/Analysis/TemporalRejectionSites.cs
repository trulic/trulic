using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

internal static class TemporalRejectionSites
{
    internal readonly record struct SiteDecision(TemporalMembers.Member Member, string? NarrowedBy)
    {
        public string Shape => NarrowedBy is null ? Member.Shape : $"({Member.Shape}).Value";
    }

    public readonly record struct Sites(
        IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> ByNode,
        IReadOnlyDictionary<TemporalMembers.Site, string> ByLocation,
        IReadOnlyDictionary<CallExpressionSyntax, SiteDecision> Decisions);

    public static Sites Collect(ModuleDecl module, ModuleAnalysis analysis)
    {
        var byNode = new Dictionary<CallExpressionSyntax, TemporalMembers.Member>();
        var byLocation = new Dictionary<TemporalMembers.Site, string>();
        var decisions = new Dictionary<CallExpressionSyntax, SiteDecision>();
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

    internal static TemporalMembers.Site LocationOf(CallExpressionSyntax call) => new(call.Location, call.End, 0);

    internal static IEnumerable<(CallExpressionSyntax Call, SiteDecision Decision)> InRoot(
        ExpressionRoot root, ModuleAnalysis analysis)
    {
        foreach (var site in HirReader.After.Collect(root, analysis, IsMemberCall))
        {
            var call = (CallExpressionSyntax)site.Node;
            if (Decide(call, site.Scope, analysis) is { } decision)
                yield return (call, decision);
        }
    }

    public static TemporalMembers.Member? RejectingMember(
        CallExpressionSyntax call, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        RejectingMember(call, scope, analysis, typed: null);

    internal static TemporalMembers.Member? RejectingMember(
        CallExpressionSyntax call, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis, BoundFacts? typed) =>
        Decide(call, scope, analysis, typed) is { NarrowedBy: null } decision ? decision.Member : null;

    private static SiteDecision? Decide(
        CallExpressionSyntax call, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis, BoundFacts? typed = null)
    {
        if (!IsMemberCall(call)) return null;
        if (TemporalMembers.CalledMember(call, scope, analysis) is not { Object: { } obj, MemberName: { } memberName })
            return null;
        var receiver = HirReader.After.BaseTypeOf(obj, scope, analysis);
        if (TemporalMembers.Of(receiver, memberName) is not { Rejects: not null } member)
            return null;
        if (member.Arity != call.Arguments.Count) return null;
        return analysis.MemberDeclaredTypeName(receiver!, memberName) is null
            ? new SiteDecision(member, NarrowingConstructor(member, call.Arguments[0], typed ?? analysis.Facts))
            : null;
    }

    /// <summary>Whether the argument of <paramref name="call"/> names a constructor that rules out every kind
    /// <paramref name="member"/> rejects with.</summary>
    internal static bool RulesOut(TemporalMembers.Member member, CallExpressionSyntax call, BoundFacts typed) =>
        call.Arguments.Count > 0 && NarrowingConstructor(member, call.Arguments[0], typed) is not null;

    /// <summary>Whether the argument of <paramref name="call"/> names a constructor that rules out every kind
    /// <paramref name="member"/> rejects with.</summary>
    internal static bool RulesOut(TemporalMembers.Member member, BoundCall call, BoundFacts typed) =>
        call.Arguments.Length > 0 && NarrowingConstructor(member, call.Arguments[0], typed) is not null;

    internal static SyntaxView InitializerOf(SyntaxView argument, BoundFacts typed)
    {
        while (argument is NameExpressionSyntax && typed.LetReadBy(argument) is { Value: { } value })
            argument = value;
        return argument;
    }

    internal static string Explain(CallExpressionSyntax call, TemporalMembers.Member member, ModuleAnalysis analysis)
    {
        var typed = analysis.Facts;
        var argument = InitializerOf(call.Arguments[0], typed);
        if (NarrowingConstructor(member, argument, typed) is { } constructor)
            return $"`{constructor}` rules out every kind of `{member.Rejects}` at this call.";

        var head = argument is CallExpressionSyntax { Target: { } invokedTarget } ? invokedTarget : argument;
        var reason = (argument, typed.SymbolOf(head)) switch
        {
            (_, Symbol.BuiltIn { Name: "Zone.Of" }) => "`Zone.Of` reads the bundled time-zone data, whose transitions can change.",
            (_, Symbol.BuiltIn { Name: "CalendarDuration.Of" }) => "`CalendarDuration.Of` requires a literal `0` in both the year and month positions to rule out rejection.",
            (_, Symbol.BuiltIn { Name: var name }) => $"`{name}` does not rule out a month shift.",
            (CallExpressionSyntax, _) => "A function result can carry any value of its type.",
            (MemberAccessExpressionSyntax or QualifiedNameExpressionSyntax, _) => "A field can carry any value of its type.",
            (NameExpressionSyntax, _) => "A parameter or other input can carry any value of its type.",
            _ => "This argument does not name a constructor that rules out rejection.",
        };
        var forms = member.Argument == "Zone"
            ? "`Zone.Utc` and `Zone.FixedOffset(hours, minutes)` rule out both kinds."
            : "`CalendarDuration.Days(days)` and `CalendarDuration.Of(0, 0, days)` rule out `NoSuchDayInMonth`.";
        return $"This call can reject with `{member.Rejects}`. {reason} {forms}";
    }

    private static string? NarrowingConstructor(TemporalMembers.Member member, SyntaxView argument, BoundFacts typed)
    {
        argument = InitializerOf(argument, typed);
        var constructor = argument is CallExpressionSyntax call ? call.Target : argument;
        if (constructor is null
            || typed.SymbolOf(constructor) is not Symbol.BuiltIn { Name: var name }
            || constructor is not QualifiedNameExpressionSyntax { Parts: [var type, var memberName] }
            || BuiltInConstructors.Named(type, memberName) is not { } entry
            || (argument is CallExpressionSyntax invocation ? entry.IsValue || entry.Arity != invocation.Arguments.Count : !entry.IsValue))
            return null;

        var zeroMonthCounts = argument is CallExpressionSyntax
        {
            Arguments: [var years, var months, _],
        } && IsZeroWholeLiteral(years) && IsZeroWholeLiteral(months);
        if (!TemporalRejectionPolicy.TemporalRejectionPolicyFunctions.RulesOutRejection(member.Rejects!, name, zeroMonthCounts))
            return null;
        return zeroMonthCounts ? name + "(0, 0, …)" : name;
    }

    private static string? NarrowingConstructor(TemporalMembers.Member member, BoundExpr argument, BoundFacts typed)
    {
        var unwrapped = HirBinder.Unwrap(argument);
        if (!unwrapped.Synthesized && unwrapped.View is { } view)
            return NarrowingConstructor(member, view, typed);

        var constructor = unwrapped is BoundCall invocation ? HirBinder.Unwrap(invocation.Callee) : unwrapped;
        var builtIn = unwrapped is BoundCall invoked
            ? invoked.Target as BoundIntrinsicSymbol ?? BoundModule.SymbolOf(constructor) as BoundIntrinsicSymbol
            : BoundModule.SymbolOf(constructor) as BoundIntrinsicSymbol;
        if (builtIn is not { Name: var name }
            || constructor is not BoundPath { Parts.Length: 2 } path
            || BuiltInConstructors.Named(path.Parts[0], path.Parts[1]) is not { } entry
            || (unwrapped is BoundCall call ? entry.IsValue || entry.Arity != call.Arguments.Length : !entry.IsValue))
            return null;

        var zeroMonthCounts = unwrapped is BoundCall { Arguments.Length: 3 } durationCall
            && IsZeroWholeLiteral(durationCall.Arguments[0])
            && IsZeroWholeLiteral(durationCall.Arguments[1]);
        if (!TemporalRejectionPolicy.TemporalRejectionPolicyFunctions.RulesOutRejection(member.Rejects!, name, zeroMonthCounts))
            return null;
        return zeroMonthCounts ? name + "(0, 0, …)" : name;
    }

    private static bool IsZeroWholeLiteral(SyntaxView? view)
    {
        if (view is ExpressionStatementSyntax statement)
            return IsZeroWholeLiteral(statement.Expression);
        if (view is ParenthesizedExpressionSyntax paren)
            return IsZeroWholeLiteral(paren.Expression);
        if (view is UnaryExpressionSyntax { Operator: "-", Operand: LiteralExpressionSyntax negative })
            return IsZeroWholeLiteral(negative);
        if (view is LiteralExpressionSyntax { LiteralKind: LiteralKind.HexByte, RawValue: { } hex })
        {
            var hexMagnitude = hex.TrimStart('+', '-');
            return hexMagnitude.Length >= 3
                && hexMagnitude.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                && BigInteger.TryParse("0" + hexMagnitude.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsedHex)
                && parsedHex.IsZero;
        }
        return view is LiteralExpressionSyntax { LiteralKind: LiteralKind.Integer, RawValue: { } raw }
            && BigInteger.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed)
            && parsed.IsZero;
    }

    private static bool IsZeroWholeLiteral(BoundExpr expr)
    {
        var unwrapped = HirBinder.Unwrap(expr);
        if (!unwrapped.Synthesized && unwrapped.View is { } view)
            return IsZeroWholeLiteral(view);
        if (unwrapped is BoundBlock { Statements.Length: 0, Result: { } inner })
            return IsZeroWholeLiteral(inner);
        if (unwrapped is BoundUnary { Operator: "-", Operand: BoundLiteral negative })
            return IsZeroWholeLiteral(negative);
        if (unwrapped is BoundLiteral { Kind: LiteralKind.HexByte, Value: var hex })
        {
            var hexMagnitude = hex.TrimStart('+', '-');
            return hexMagnitude.Length >= 3
                && hexMagnitude.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                && BigInteger.TryParse("0" + hexMagnitude.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsedHex)
                && parsedHex.IsZero;
        }
        return unwrapped is BoundLiteral { Kind: LiteralKind.Integer, Value: var raw }
            && BigInteger.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed)
            && parsed.IsZero;
    }

    public static IEnumerable<(CallExpressionSyntax Call, TemporalMembers.Member Member)> Under(
        SyntaxView? root, IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> sites)
    {
        if (root is null || sites.Count == 0) yield break;
        if (root is CallExpressionSyntax call && sites.TryGetValue(call, out var member))
            yield return (call, member);
        foreach (var child in SyntaxWalk.Children(root))
            foreach (var nested in Under(child, sites))
                yield return nested;
    }

    private static bool IsMemberCall(SyntaxView node) =>
        node is CallExpressionSyntax { Target: MemberAccessExpressionSyntax { MemberName: { } member } }
            && TemporalMembers.CallNames.Contains(member)
        || node is CallExpressionSyntax { Target: QualifiedNameExpressionSyntax { Parts: { Count: >= 2 } parts } }
            && TemporalMembers.CallNames.Contains(parts[parts.Count - 1]);
}
