using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

public static class IntrinsicCallAnalyzer
{
    internal static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module,
        ModuleAnalysis analysis)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
        {
            foreach (var site in BoundSites.CollectMemberOperations(root, analysis, IsCandidate))
            {
                Check(site, analysis, diagnostics);
            }
        }
        return diagnostics;
    }

    private static bool IsCandidate(AstNode node) => node is
        MemberAccessExpr
        or QualifiedIdentifierExpr { Parts.Count: >= 2 }
        or CallExpr { Target: MemberAccessExpr or QualifiedIdentifierExpr { Parts.Count: >= 2 } };

    private static void Check(
        BoundSite site,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        var attempt = IntrinsicOperations.Resolve(site, analysis);
        if (attempt is null) return;
        var member = attempt.Member;
        var named = attempt.Named;
        if (named.Count == 0) return;
        var arguments = attempt.Arguments;

        var receiver = attempt.Receiver;
        if (receiver is not null
            && analysis.ResolveBaseType(receiver)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "Bytes" })
        {
            return;
        }

        var signature = attempt.Signature;
        if (signature is null)
        {
            var expected = string.Join(" or ", named.Select(candidate => candidate.Arity));
            Add($"`{member.MemberName}` takes {expected} {Arguments(named[0].Arity)}, and this call passes {arguments.Count}.");
            return;
        }
        if (!attempt.Called && !signature.AllowsProperty)
        {
            Add($"`{member.MemberName}` must be called with parentheses.");
            return;
        }

        var resolvedReceiver = attempt.ResolvedReceiver;
        if (receiver is not null && resolvedReceiver is null)
        {
            // A judged built-in that does not carry this member is TRULIC2122's.
            // This rule keeps the shape, arity and argument questions on a
            // kind that does carry it — `flatten` on `List<Integer>` is this
            // code's, `flatten` on `Integer` is not.
            var kind = KindName(receiver, analysis);
            if (kind is not null
                && IntrinsicReceivers.JudgedKinds.Contains(kind)
                && !IntrinsicReceivers.Carries(kind, member.MemberName))
            {
                return;
            }
            Add($"`{signature.Name}` requires a `{signature.ReceiverType}` receiver, and "
                + $"`{ExpressionTypes.DescribeInput(member.Object)}` has type `{receiver.Type.Format()}`.");
            return;
        }

        if (resolvedReceiver is not null && signature.RequiresDeclaredEquality
            && resolvedReceiver.Element is { } element
            && !analysis.HasDeclaredEquality(element))
        {
            Add($"`{signature.Name}` requires an element type with declared equality, and `{element.Type.Format()}` has none.");
            return;
        }

        var argumentSlots = attempt.ArgumentSlots;
        for (var i = 0; i < signature.Arguments.Count; i++)
        {
            var expected = argumentSlots[i];
            var argument = attempt.ArgumentTypes[i];
            if (expected is null || argument is null || analysis.ValueFitsSlot(argument, expected)) continue;
            var position = signature.Arguments.Count > 1 ? $" at position {i + 1}" : string.Empty;
            var requirement = signature.Arguments[i].Kind == IntrinsicArgumentKind.MapKey
                ? $"a `{expected.Type.Format()}` key"
                : $"{ScalarSlotFit.Describe(expected.Type.Name)} argument{position}";
            Add($"`{signature.Name}` requires {requirement}, and "
                + $"`{(arguments[i] is IfExpr or MatchExpr or TableExpr
                    ? ExpressionTypes.DescribeInput(arguments[i])
                    : TrulicExpressionFormatter.Format(arguments[i]))}` has type `{argument.Type.Format()}`.");
        }

        void Add(string message)
        {
            var end = site.Node.End;
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.IntrinsicCallTypeMismatch,
                message,
                DiagnosticSeverity.Error,
                site.Node.Location)
            {
                Length = end is not null && site.Node.Location.Line == end.Line
                    ? Math.Max(1, end.Column - site.Node.Location.Column)
                    : 1,
            });
        }
    }

    private static string Arguments(int count) => count == 1 ? "argument" : "arguments";

    private static string? KindName(BoundType receiver, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(receiver)?.Base.Identity is BoundTypeIdentity.BuiltIn builtIn
            ? builtIn.Name
            : null;
}
