using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// What generated docs show of a function's verify row and rule (ADR-0017, #406,
/// #1392): an input bound to a parameter that carries a redacting tag, and
/// each value a successful expectation states of the result of a function
/// whose return carries one, read as <see cref="DocRedaction.Placeholder"/>.
/// The doc model's rows and a caller quote of a row both read it here, so a
/// quote never shows what the caller's own page hides. A rejection is no
/// returned value; values at tagged fields are <see cref="DocTaggedFields"/>'.
/// </summary>
internal static class DocRowDisclosure
{
    /// <summary>The written inputs of <paramref name="row"/> that the typed
    /// row binds to a redacting parameter of <paramref name="function"/>, or
    /// every position of one when the row's typing is not known; null when
    /// none is tagged.</summary>
    public static HashSet<int>? RedactedInputs(
        FunctionDecl? function,
        IReadOnlyCollection<string> redactingTagNames,
        VerifyAssertion row,
        Func<AstNode, RowSlot?>? rowSlotOf)
    {
        if (function is null)
            return null;
        var redacting = RedactingParameters(function, redactingTagNames);
        if (redacting.Count == 0)
            return null;
        HashSet<int>? indexes = null;
        for (var i = 0; i < row.Inputs.Count; i++)
        {
            var named = rowSlotOf is null
                ? i < function.Params.Count && redacting.Contains(function.Params[i].Name)
                : rowSlotOf(row.Inputs[i]) is { Kind: RowSlotKind.Parameter } slot && redacting.Contains(slot.Name);
            if (named)
                (indexes ??= []).Add(i);
        }
        return indexes;
    }

    /// <summary>The names of <paramref name="function"/>'s parameters that
    /// carry a redacting tag.</summary>
    public static HashSet<string> RedactingParameters(FunctionDecl function, IReadOnlyCollection<string> redactingTagNames) =>
        new(function.Params
            .Where(parameter => DocRedaction.ShouldRedact(parameter.Tags, redactingTagNames))
            .Select(parameter => parameter.Name), StringComparer.Ordinal);

    /// <summary>The declared-parameter protection of calls in the original row.
    /// A payload-only root names a form; only its nested calls can bind function parameters.</summary>
    public static Func<CallExpr, IReadOnlyCollection<int>?> ProtectedArguments(
        VerifyAssertion row, bool transitionRows, ModuleAnalysis analysis, IReadOnlyCollection<string> redactingTagNames)
    {
        var forms = new HashSet<AstNode>(
            ExpressionRootEnumerator.RootsOf(row, transitionRows).Where(root => root.PayloadOnly).Select(root => root.Node),
            RejectionSites.ReferenceComparer<AstNode>.Instance);
        return call => forms.Contains(call) ? null : ProtectedArguments(call, analysis, redactingTagNames);
    }

    /// <summary>The index <see cref="ProtectedArguments"/> gives a receiver
    /// written before the function's name (<c>v.Check()</c>).</summary>
    public const int Receiver = -1;

    /// <summary>
    /// The arguments of <paramref name="call"/> bound to a parameter of the
    /// function it calls that carries a redacting tag, read from the
    /// declaration the binder resolves the call to, even when caller typing
    /// declines its type: by position, or by name
    /// for a named argument. A receiver written first fills the first
    /// parameter, so the written arguments sit one slot over
    /// (<see cref="ModuleAnalysis.DeclaredReceiverCallParameters"/>), and a tagged
    /// first parameter hides the receiver (<see cref="Receiver"/>). Null when
    /// the call names no function, or its arguments do not fill its slots.
    /// </summary>
    public static List<int>? ProtectedArguments(CallExpr call, ModuleAnalysis analysis, IReadOnlyCollection<string> redactingTagNames)
    {
        var offset = call.Target is MemberAccessExpr ? 1 : 0;
        var slots = call.Target is MemberAccessExpr member
            ? analysis.DeclaredReceiverCallParameters(member) is { } withReceiver && withReceiver.Count == call.Arguments.Count + 1 ? withReceiver : null
            : analysis.DeclaredCallParameters(call.Target);
        if (slots is null)
            return null;
        bool Hides(ParamDecl? parameter) => parameter is not null && DocRedaction.ShouldRedact(parameter.Tags, redactingTagNames);
        var hidden = new List<int>();
        if (offset == 1 && Hides(slots[0]))
            hidden.Add(Receiver);
        for (var i = 0; i < call.Arguments.Count; i++)
        {
            var parameter = call.Arguments[i] is FieldAssignment { Key: null, Path: [var name] }
                ? slots.Skip(offset).FirstOrDefault(slot => slot?.Name == name)
                : i + offset < slots.Count ? slots[i + offset] : null;
            if (Hides(parameter))
                hidden.Add(i);
        }
        return hidden;
    }

    /// <summary>
    /// Whether <paramref name="node"/> itself, not its children, reads a value
    /// the docs hide: a name of <paramref name="names"/> (a redacting
    /// parameter, or a name a pattern binds at a hidden position), a member
    /// that some type tags (<see cref="DocTaggedFields"/>), or a call to one of
    /// <paramref name="functions"/>, whose return carries a redacting tag. The
    /// caller walks the children, with the names each scope binds.
    /// </summary>
    public static bool ReadsHiddenAt(AstNode node, ISet<string> names, ISet<string> functions)
    {
        var fields = DocTaggedFields.Current;
        return node switch
        {
            IdentifierExpr id => names.Contains(id.Name),
            QualifiedIdentifierExpr q => q.Parts.Count > 0
                && (names.Contains(q.Parts[0]) || q.Parts.Skip(1).Any(part => fields?.Contains(part) == true)),
            MemberAccessExpr member => fields?.Contains(member.MemberName) == true,
            CallExpr { Target: IdentifierExpr callee } => functions.Contains(callee.Name),
            CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: > 0 } qualified } => functions.Contains(qualified.Parts[^1]),
            CallExpr { Target: MemberAccessExpr method } => functions.Contains(method.MemberName),
            _ => false,
        };
    }

    /// <summary>Whether each row of <paramref name="function"/> hides the
    /// result it expects: its return carries a redacting tag.</summary>
    public static bool RedactsResult(FunctionDecl? function, IReadOnlyCollection<string> redactingTagNames) =>
        function is not null && DocRedaction.ShouldRedact(function.ReturnTags, redactingTagNames);

    /// <summary>
    /// <paramref name="row"/> with each input at <paramref name="inputs"/>
    /// (the value, for a named input) and, when <paramref name="result"/>,
    /// each value a comparison or a pattern states of the result read as the
    /// placeholder. The operator, the <c>is</c> spelling, the events, the
    /// tags and a rejection stay.
    /// </summary>
    public static VerifyAssertion Shown(VerifyAssertion row, IReadOnlyCollection<int>? inputs, bool result)
    {
        if ((inputs is null || inputs.Count == 0) && !result)
            return row;
        var expected = row.Expected;
        return row with
        {
            Inputs = inputs is null
                ? row.Inputs
                : [.. row.Inputs.Select((input, i) => !inputs.Contains(i) ? input
                    : input is FieldAssignment named ? named with { Value = Placeholder(named.Value) }
                    : Placeholder(input))],
            Expected = !result ? expected : expected with
            {
                EqualityValue = expected.EqualityValue is { } value ? Placeholder(value) : null,
                PatternItems = expected.PatternItems is { } items
                    ? [.. items.Select(item => item.Field is { } field ? item with { Field = field with { Value = Placeholder(field.Value) } }
                        : item.Predicate is { } predicate ? item with { Predicate = Placeholder(predicate) }
                        : item)]
                    : null,
            },
        };
    }

    /// <summary>Whether <paramref name="value"/> is the placeholder, which no
    /// source can write.</summary>
    public static bool IsPlaceholder(AstNode value) => value is IdentifierExpr { Name: DocRedaction.Placeholder };

    private static IdentifierExpr Placeholder(AstNode at) => new(DocRedaction.Placeholder, at.Location);
}
