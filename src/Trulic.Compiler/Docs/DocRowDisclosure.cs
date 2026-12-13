using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Docs;

/// <summary>A value of a row as a page shows it: <see cref="Spelling"/> is null when the page hides it, and
/// <see cref="Bound"/> is the value as written, whose type the page shows.</summary>
internal sealed record DisclosedValue(string? Spelling, BoundExpr Bound);

/// <summary>An input of a row as a page shows it: the label of a named input, the input as shown, and the value it
/// passes.</summary>
internal sealed record DisclosedInput(string? Label, DisclosedValue Shown, DisclosedValue Value);

/// <summary>A verify row as a page shows it, each value spelled with the values a page hides replaced.
/// <see cref="From"/> is the state a row of facts starts from; <see cref="NotAllowed"/> is the transition a row that
/// expects <c>NotAllowed</c> calls and the state it calls it on.</summary>
internal sealed record DisclosedRow(
    IReadOnlyList<DisclosedInput> Inputs,
    string? From,
    DisclosedValue? Equality,
    IReadOnlyList<string>? Emits,
    IReadOnlyList<string>? Tagged,
    IReadOnlyList<(string? Path, DisclosedValue Value)>? Items,
    DisclosedValue? Rejects,
    (string Entry, string Subject)? NotAllowed);

internal static class DocRowDisclosure
{
    /// <summary><paramref name="row"/> as a page shows it: the values of the inputs <paramref name="redacted"/> lists
    /// and, with <paramref name="result"/>, the expected value hidden, and every value a tagged field or a protected
    /// argument holds replaced.</summary>
    public static DisclosedRow Disclose(
        BoundVerifyRow row, IReadOnlyCollection<int>? redacted, bool result, bool transitionRows,
        ModuleAnalysis analysis, IReadOnlyCollection<string> redactingTagNames, DocTaggedFields fields)
    {
        // The written row is rewritten with each hidden value replaced, then spelled.
        var written = row.Written;
        var tagged = fields.Redact(written, ProtectedArguments(written, transitionRows, analysis, redactingTagNames));
        var shown = Shown(tagged, redacted, result);
        DisclosedValue Disclosed(AstNode value, BoundExpr bound) =>
            new(IsPlaceholder(value) ? null : TrulicExpressionFormatter.Format(value), bound);
        static BoundExpr ValueOf(BoundRowInput input) => HirBinder.Unwrap(input.Value) is BoundFieldInit named ? named.Value : input.Value;

        var inputs = shown.Inputs.Select((input, i) => input switch
        {
            FieldAssignment { IsMapEntry: false } named => new DisclosedInput(
                string.Join(".", named.Path), Disclosed(named.Value, ValueOf(row.Inputs[i])), Disclosed(named.Value, ValueOf(row.Inputs[i]))),
            FieldAssignment named => new DisclosedInput(
                null, Disclosed(input, ValueOf(row.Inputs[i])), Disclosed(named.Value, ValueOf(row.Inputs[i]))),
            _ => new DisclosedInput(null, Disclosed(input, row.Inputs[i].Value), Disclosed(input, row.Inputs[i].Value)),
        }).ToList();

        var expected = shown.Expected;
        var bound = row.Expectation;
        var from = TransitionFacts.FromStateOf(tagged);
        (string, string)? notAllowed =
            tagged.Expected.RejectsValue is { } rejects && TransitionRejections.NamesNotAllowed(rejects)
            && tagged.Inputs.Count == 1
            && tagged.Inputs[0] is CallExpr { Target: IdentifierExpr entry, Arguments.Count: > 0 } call
                ? (entry.Name, TrulicExpressionFormatter.Format(call.Arguments[0]))
                : null;
        return new DisclosedRow(
            inputs,
            from is null ? null : TrulicExpressionFormatter.Format(from),
            expected.EqualityValue is { } equality ? Disclosed(equality, bound.Equality!) : null,
            expected.EmitsValues?.Select(TrulicExpressionFormatter.Format).ToList(),
            expected.TaggedWith?.Select(TrulicExpressionFormatter.FormatTag).ToList(),
            expected.PatternItems?.Select((item, j) => item switch
            {
                { Field: { } field } => ((string?)string.Join(".", field.Path), Disclosed(field.Value, bound.PatternItems!.Value[j].Field!.Value)),
                { Predicate: { } predicate } => (null, Disclosed(predicate, bound.PatternItems!.Value[j].Predicate!)),
                _ => throw new InvalidOperationException("a pattern item is a field or a predicate"),
            }).ToList(),
            expected.RejectsValue is { } rejected ? Disclosed(rejected, bound.Rejects!) : null,
            notAllowed);
    }

    /// <summary>The indexes of the inputs of <paramref name="row"/>, a row of <paramref name="function"/>, that bind a
    /// parameter whose tags redact it.</summary>
    public static HashSet<int>? RedactedInputs(BoundFunctionDecl? function, IReadOnlyCollection<string> redactingTagNames, BoundVerifyRow row)
    {
        if (function is null)
            return null;
        var redacting = RedactingParameters(function, redactingTagNames);
        if (redacting.Count == 0)
            return null;
        HashSet<int>? indexes = null;
        for (var i = 0; i < row.Inputs.Length; i++)
            if (row.Inputs[i].Slot is { Kind: BoundRowSlotKind.Parameter } slot && redacting.Contains(slot.Name))
                (indexes ??= []).Add(i);
        return indexes;
    }

    public static HashSet<string> RedactingParameters(BoundFunctionDecl function, IReadOnlyCollection<string> redactingTagNames) =>
        new(function.Parameters
            .Where(parameter => DocRedaction.ShouldRedact(parameter.Tags, redactingTagNames))
            .Select(parameter => parameter.Name), StringComparer.Ordinal);

    public static bool RedactsResult(BoundFunctionDecl? function, IReadOnlyCollection<string> redactingTagNames) =>
        function is not null && DocRedaction.ShouldRedact(function.ReturnTags, redactingTagNames);

    /// <summary>The indexes of a row's inputs that bind a redacting parameter, by the slot each input binds into. A row
    /// the typed IR does not hold binds no input to a parameter.</summary>
    public static HashSet<int>? RedactedInputs(
        FunctionDecl? function,
        IReadOnlyCollection<string> redactingTagNames,
        VerifyAssertion row,
        BoundVerifyRow? bound) =>
        Redacted(function, redactingTagNames, row,
            input => bound?.SlotOf(input) is { Kind: BoundRowSlotKind.Parameter } slot ? slot.Name : null);

    private static HashSet<int>? Redacted(
        FunctionDecl? function,
        IReadOnlyCollection<string> redactingTagNames,
        VerifyAssertion row,
        Func<AstNode, string?> parameterOf)
    {
        if (function is null)
            return null;
        var redacting = RedactingParameters(function, redactingTagNames);
        if (redacting.Count == 0)
            return null;
        HashSet<int>? indexes = null;
        for (var i = 0; i < row.Inputs.Count; i++)
        {
            if (parameterOf(row.Inputs[i]) is { } parameter && redacting.Contains(parameter))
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
