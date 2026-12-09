using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Docs;

internal static class DocRowDisclosure
{
    /// <summary>The indexes of a row's inputs that bind a redacting parameter, by the slot each input binds into.</summary>
    public static HashSet<int>? RedactedInputs(
        FunctionDecl? function,
        IReadOnlyCollection<string> redactingTagNames,
        VerifyAssertion row,
        BoundVerifyRow bound) =>
        Redacted(function, redactingTagNames, row,
            input => bound.SlotOf(input) is { Kind: BoundRowSlotKind.Parameter } slot ? slot.Name : null);

    public static HashSet<int>? RedactedInputs(
        FunctionDecl? function,
        IReadOnlyCollection<string> redactingTagNames,
        VerifyAssertion row,
        Func<AstNode, RowSlot?>? rowSlotOf) =>
        Redacted(function, redactingTagNames, row, rowSlotOf is null ? null
            : input => rowSlotOf(input) is { Kind: RowSlotKind.Parameter } slot ? slot.Name : null);

    private static HashSet<int>? Redacted(
        FunctionDecl? function,
        IReadOnlyCollection<string> redactingTagNames,
        VerifyAssertion row,
        Func<AstNode, string?>? parameterOf)
    {
        if (function is null)
            return null;
        var redacting = RedactingParameters(function, redactingTagNames);
        if (redacting.Count == 0)
            return null;
        HashSet<int>? indexes = null;
        for (var i = 0; i < row.Inputs.Count; i++)
        {
            var named = parameterOf is null
                ? i < function.Params.Count && redacting.Contains(function.Params[i].Name)
                : parameterOf(row.Inputs[i]) is { } parameter && redacting.Contains(parameter);
            if (named)
                (indexes ??= []).Add(i);
        }
        return indexes;
    }

    public static HashSet<string> RedactingParameters(FunctionDecl function, IReadOnlyCollection<string> redactingTagNames) =>
        new(function.Params
            .Where(parameter => DocRedaction.ShouldRedact(parameter.Tags, redactingTagNames))
            .Select(parameter => parameter.Name), StringComparer.Ordinal);

    public static Func<CallExpr, IReadOnlyCollection<int>?> ProtectedArguments(
        VerifyAssertion row, bool transitionRows, ModuleAnalysis analysis, IReadOnlyCollection<string> redactingTagNames)
    {
        var forms = new HashSet<AstNode>(
            ExpressionRootEnumerator.RootsOf(row, transitionRows).Where(root => root.PayloadOnly).Select(root => root.Node),
            RejectionSites.ReferenceComparer<AstNode>.Instance);
        return call => forms.Contains(call) ? null : ProtectedArguments(call, analysis, redactingTagNames);
    }

    public const int Receiver = -1;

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

    public static bool ReadsHiddenAt(AstNode node, ISet<string> names, ISet<string> functions, DocTaggedFields? fields = null)
    {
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

    public static bool RedactsResult(FunctionDecl? function, IReadOnlyCollection<string> redactingTagNames) =>
        function is not null && DocRedaction.ShouldRedact(function.ReturnTags, redactingTagNames);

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

    public static bool IsPlaceholder(AstNode value) => value is IdentifierExpr { Name: DocRedaction.Placeholder };

    private static IdentifierExpr Placeholder(AstNode at) => new(DocRedaction.Placeholder, at.Location);
}
