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
        var qualifiers = UfcsRewriter.ModuleQualifiers(module);
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
        {
            foreach (var site in BoundSites.CollectMemberOperations(root, analysis, IsCandidate))
            {
                if (ParenlessMember(site.Node, qualifiers) is { } parenless)
                    CheckParenless(site, parenless, analysis, diagnostics);
                else
                    Check(site, analysis, diagnostics);
            }
        }
        return diagnostics;
    }

    /// <summary>
    /// The first member of a parenless spelling that names an intrinsic which
    /// needs parentheses, or null. A qualified name is read segment by
    /// segment after its head, and after any import qualifier it starts with,
    /// because every such segment is a member access.
    /// </summary>
    private static string? ParenlessMember(AstNode node, HashSet<string> qualifiers)
    {
        switch (node)
        {
            case MemberAccessExpr member:
                return NeedsParentheses(member.MemberName) ? member.MemberName : null;
            case QualifiedIdentifierExpr { Parts.Count: >= 2 } path:
                var first = 1;
                for (var i = 1; i <= path.Parts.Count; i++)
                {
                    if (qualifiers.Contains(string.Join(".", path.Parts.Take(i)))) first = i;
                }
                return path.Parts.Skip(first).FirstOrDefault(NeedsParentheses);
            default:
                return null;
        }
    }

    private static bool NeedsParentheses(string name) =>
        IntrinsicMemberCalls.IsReserved(name) && !IntrinsicMemberCalls.ZeroArgument(name);

    /// <summary>
    /// Refuses a parenless intrinsic that needs parentheses (#834, #830). The
    /// call form is syntactic, so every receiver shape is judged. A typed
    /// receiver that does not carry the member stays TRULIC2122's, a byte
    /// string stays TRULIC2118's, and a path from a built-in constructor stays
    /// TRULIC2110's. One mistake earns one report.
    /// </summary>
    private static void CheckParenless(
        BoundSite site, string member, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        if (IntrinsicReceivers.WouldRefuse(site.Node, site.Scope, analysis)) return;
        if (BytesMembers.AsMemberPath(site.Node, site.Scope) is { } path
            && BytesMembers.ReceiverIsAByteString(path.Object, site.Scope, analysis))
        {
            return;
        }
        if (ConstructorPathRoot(site.Node) is { } root
            && BuiltInConstructors.Of(root) is not null
            && !site.Binders.Contains(root))
        {
            return;
        }

        var end = site.Node.End;
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.IntrinsicCallTypeMismatch,
            ParenlessMessage(member),
            DiagnosticSeverity.Error,
            site.Node.Location)
        {
            Length = end is not null && site.Node.Location.Line == end.Line
                ? Math.Max(1, end.Column - site.Node.Location.Column)
                : 1,
        });
    }

    /// <summary>
    /// The head of a path that starts at a built-in type name, such as
    /// <c>Zone</c> in <c>Zone.Utc.in</c>. <see cref="BuiltInConstructorAnalyzer"/>
    /// refuses every member read off such a path (TRULIC2110), so this rule
    /// does not report it a second time.
    /// </summary>
    private static string? ConstructorPathRoot(AstNode node) => node switch
    {
        QualifiedIdentifierExpr path => path.Parts[0],
        MemberAccessExpr member => ConstructorPathRoot(member.Object),
        CallExpr call => ConstructorPathRoot(call.Target),
        _ => null,
    };

    /// <summary>
    /// Names the member and what it takes: the argument type a time member
    /// declares, or the argument count and a call that completes it.
    /// </summary>
    private static string ParenlessMessage(string member)
    {
        var takes = TemporalMembers.ArgumentOf(member) is { } argument
            ? $": it takes a `{argument}`"
            : IntrinsicReceivers.CompletionsFor(member) is [var way, ..] && way.Arity > 0
                ? $": it takes {way.Arity} {Arguments(way.Arity)}, such as `{member}{way.Arguments}`"
                : "";
        return $"`{member}` must be called with parentheses{takes}.";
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
        var arguments = attempt.Arguments;

        if (IntrinsicCallSignatures.IsCollatedSort(member.MemberName, arguments.Count))
        {
            if (!IntrinsicReceivers.WouldRefuse(site.Node, site.Scope, analysis))
                CheckCollatedSort(site, analysis, attempt, diagnostics);
            return;
        }
        if (named.Count == 0) return;

        var receiver = attempt.Receiver;
        if (receiver is not null
            && analysis.ResolveBaseType(receiver)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "Bytes" })
        {
            return;
        }

        // Subtract the whole site when TRULIC2122 will report it. Arity and
        // parentheses are this rule's only on a kind that carries the member.
        if (IntrinsicReceivers.WouldRefuse(site.Node, site.Scope, analysis))
            return;

        var signature = attempt.Signature;
        if (signature is null)
        {
            var expected = string.Join(" or ", named.Select(candidate => candidate.Arity));
            Add($"`{member.MemberName}` takes {expected} {Arguments(named[0].Arity)}, and this call passes {arguments.Count}.");
            return;
        }
        var resolvedReceiver = attempt.ResolvedReceiver;
        if (receiver is not null && resolvedReceiver is null)
        {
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

    private static void CheckCollatedSort(
        BoundSite site,
        ModuleAnalysis analysis,
        IntrinsicOperations.Attempt attempt,
        List<Diagnostic> diagnostics)
    {
        var receiver = attempt.ResolvedCollectionReceiver;
        string? message = null;
        if (receiver?.Element is not { } element)
        {
            message = "`sort` with a collation requires a `List` receiver.";
        }
        else if (attempt.Arguments[0] is not LambdaExpr selector
                 || ExpressionTypes.CollectionLambdaResult(selector, element, site, analysis) is not { } result
                 || analysis.ResolveBaseType(result)?.Base.Identity is not BoundTypeIdentity.BuiltIn { Name: "String" })
        {
            message = "`sort` with a collation requires a selector that returns `String`.";
        }
        else if (attempt.Arguments[1] is not IdentifierExpr { Name: "Collation" }
                 || attempt.ArgumentTypes[1] is not { } capability
                 || analysis.ResolveBaseType(capability)?.Base.Identity is not BoundTypeIdentity.BuiltIn { Name: "Collation" })
        {
            message = "`sort` with a collation requires the declared `Collation` capability.";
        }

        if (message is null) return;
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

    private static string Arguments(int count) => count == 1 ? "argument" : "arguments";
}
