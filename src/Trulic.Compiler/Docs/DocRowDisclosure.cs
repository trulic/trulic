using System.Collections.Immutable;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Tree;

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
        BoundModule hir, IReadOnlyCollection<string> redactingTagNames, DocTaggedFields fields,
        AstSyntaxMap? syntaxMap = null)
    {
        var map = syntaxMap ?? hir.Syntax.SyntaxTree?.AstMap;
        var taggedRedacted = fields.CollectRedacted(row, ProtectedArguments(row, transitionRows, hir, redactingTagNames));
        var shownRedacted = AddShownRedactions(row, taggedRedacted, redacted, result);
        DisclosedValue Disclosed(BoundExpr display, BoundExpr bound) =>
            new(shownRedacted is not null && (shownRedacted.Contains(display.Syntax) || shownRedacted.Contains(HirBinder.Unwrap(display).Syntax))
                ? null
                : DocBoundSpelling.Format(display, shownRedacted, map), bound);
        DisclosedValue DisclosedExpr(BoundExpr bound) => Disclosed(bound, bound);

        var inputs = row.Inputs.Select(input => HirBinder.Unwrap(input.Value) switch
        {
            BoundFieldInit { IsMapEntry: false } named => new DisclosedInput(
                string.Join(".", named.Path), DisclosedExpr(named.Value), DisclosedExpr(named.Value)),
            BoundFieldInit named => new DisclosedInput(
                null, Disclosed(input.Value, named.Value), DisclosedExpr(named.Value)),
            _ => new DisclosedInput(null, DisclosedExpr(input.Value), DisclosedExpr(input.Value)),
        }).ToList();

        var bound = row.Expectation;
        var from = row.HasFromState ? row.Inputs[1].Value : null;
        (string, string)? notAllowed =
            bound.RejectsNotAllowed
            && row.Inputs.Length == 1
            && row.CalledTransition is { } entryName
            && HirBinder.Unwrap(row.Inputs[0].Value) is BoundCall { Arguments.Length: > 0 } call
                ? (entryName, DocBoundSpelling.Format(call.Arguments[0], taggedRedacted, map))
                : null;
        return new DisclosedRow(
            inputs,
            from is null ? null : DocBoundSpelling.Format(from, taggedRedacted, map),
            bound.Equality is { } equality ? DisclosedExpr(equality) : null,
            bound.Emits is { } emits ? emits.Select(v => DocBoundSpelling.Format(v, shownRedacted, map)).ToList() : null,
            bound.TaggedWith is { } tagged ? tagged.Select(t => DocBoundSpelling.FormatTag(t, shownRedacted, map)).ToList() : null,
            bound.PatternItems is { } items
                ? items.Select(item => item switch
                {
                    { Field: { } field } => ((string?)string.Join(".", field.Path), DisclosedExpr(field.Value)),
                    { Predicate: { } predicate } => (null, DisclosedExpr(predicate)),
                    _ => throw new InvalidOperationException("a pattern item is a field or a predicate"),
                }).ToList()
                : null,
            bound.Rejects is { } rejected ? DisclosedExpr(rejected) : null,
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

    public static Func<BoundCall, IReadOnlyCollection<int>?> ProtectedArguments(
        BoundVerifyRow row, bool transitionRows, BoundModule hir, IReadOnlyCollection<string> redactingTagNames)
    {
        var transitionHead = transitionRows && row.CalledTransition is not null && row.Inputs.Length > 0
            ? HirBinder.Unwrap(row.Inputs[0].Value) as BoundCall
            : null;
        var rejectsHead = row.Expectation.Rejects is { } rejects
            ? HirBinder.Unwrap(rejects) as BoundCall
            : null;
        return call =>
            (transitionHead is not null && ReferenceEquals(call.Syntax, transitionHead.Syntax))
            || (rejectsHead is not null && ReferenceEquals(call.Syntax, rejectsHead.Syntax))
                ? null
                : ProtectedArguments(call, hir, redactingTagNames);
    }

    public static List<int>? ProtectedArguments(BoundCall call, BoundModule hir, IReadOnlyCollection<string> redactingTagNames)
    {
        var isMemberReceiver = call.Callee.WrittenMemberAccess is not null;
        var offset = isMemberReceiver ? 1 : 0;
        if (call.Target is BoundDeclarationSymbol symbol
            && hir.Analysis.FunctionIn(symbol.Module, symbol.Name) is { } declared
            && hir.Declaring(declared.Module).Declaration<BoundFunctionDecl>(declared.Name) is { } function)
        {
            if (isMemberReceiver && function.Parameters.Length != call.Arguments.Length + 1)
                return null;
            return HiddenCallArguments(call, function.Parameters, offset, redactingTagNames);
        }
        if (call.Target is BoundIntrinsicSymbol or BoundVariantSymbol)
            return null;
        var slots = isMemberReceiver && call.Callee.Syntax is MemberAccessExpr member
            ? hir.Analysis.DeclaredReceiverCallParameters(member) is { } withReceiver && withReceiver.Count == call.Arguments.Length + 1 ? withReceiver : null
            : hir.Analysis.DeclaredCallParameters(call.Callee.Syntax);
        return slots is null ? null : HiddenCallArguments(call, slots, offset, redactingTagNames);
    }

    private static List<int> HiddenCallArguments(
        BoundCall call, ImmutableArray<BoundParameter> parameters, int offset, IReadOnlyCollection<string> redactingTagNames)
    {
        bool Hides(BoundParameter? parameter) => parameter is not null && DocRedaction.ShouldRedact(parameter.Tags, redactingTagNames);
        var hidden = new List<int>();
        if (offset == 1 && parameters.Length > 0 && Hides(parameters[0]))
            hidden.Add(Receiver);
        for (var i = 0; i < call.Arguments.Length; i++)
        {
            var parameter = HirBinder.Unwrap(call.Arguments[i]) is BoundFieldInit { IsMapEntry: false, Path.Length: 1 } named
                ? parameters.Skip(offset).FirstOrDefault(slot => slot.Name == named.Path[0])
                : i + offset < parameters.Length ? parameters[i + offset] : null;
            if (Hides(parameter))
                hidden.Add(i);
        }
        return hidden;
    }

    private static List<int> HiddenCallArguments(
        BoundCall call, IReadOnlyList<ParamDecl?> slots, int offset, IReadOnlyCollection<string> redactingTagNames)
    {
        bool Hides(ParamDecl? parameter) => parameter is not null && DocRedaction.ShouldRedact(parameter.Tags, redactingTagNames);
        var hidden = new List<int>();
        if (offset == 1 && slots.Count > 0 && Hides(slots[0]))
            hidden.Add(Receiver);
        for (var i = 0; i < call.Arguments.Length; i++)
        {
            var parameter = HirBinder.Unwrap(call.Arguments[i]) is BoundFieldInit { IsMapEntry: false, Path.Length: 1 } named
                ? slots.Skip(offset).FirstOrDefault(slot => slot?.Name == named.Path[0])
                : i + offset < slots.Count ? slots[i + offset] : null;
            if (Hides(parameter))
                hidden.Add(i);
        }
        return hidden;
    }

    public const int Receiver = -1;

    public static bool ReadsHiddenAt(BoundNode node, ISet<string> names, ISet<string> functions, DocTaggedFields? fields = null) =>
        node switch
        {
            BoundFieldReference field => names.Contains(field.Name)
                || (field.WrittenWithSelf && (names.Contains("self") || fields?.Contains(field.Name) == true)),
            BoundReference reference => names.Contains(reference.Name),
            BoundPath path => path.Parts.Length > 0
                && (names.Contains(path.Parts[0]) || path.Parts.Skip(1).Any(part => fields?.Contains(part) == true)),
            BoundMemberAccess member => fields?.Contains(member.Member) == true,
            BoundCall call => (call.Target is BoundDeclarationSymbol target && functions.Contains(target.Name))
                || HirBinder.Unwrap(call.Callee) switch
                {
                    BoundReference callee => functions.Contains(callee.Name),
                    BoundPath { Parts.Length: > 0 } qualified => functions.Contains(qualified.Parts[qualified.Parts.Length - 1]),
                    BoundMemberAccess method => functions.Contains(method.Member),
                    _ => false,
                },
            _ => false,
        };

    public static HashSet<AstNode>? AddShownRedactions(
        BoundVerifyRow row, HashSet<AstNode>? existing, IReadOnlyCollection<int>? inputs, bool result)
    {
        if ((inputs is null || inputs.Count == 0) && !result)
            return existing;
        var combined = existing is null
            ? new HashSet<AstNode>(RejectionSites.ReferenceComparer<AstNode>.Instance)
            : new HashSet<AstNode>(existing, RejectionSites.ReferenceComparer<AstNode>.Instance);
        if (inputs is not null)
        {
            for (var i = 0; i < row.Inputs.Length; i++)
            {
                if (!inputs.Contains(i)) continue;
                var value = HirBinder.Unwrap(row.Inputs[i].Value);
                combined.Add(value is BoundFieldInit named ? named.Value.Syntax : value.Syntax);
            }
        }
        if (result)
        {
            var expected = row.Expectation;
            if (expected.Equality is { } value)
                combined.Add(value.Syntax);
            if (expected.PatternItems is { } items)
            {
                foreach (var item in items)
                {
                    if (item.Field is { } field)
                        combined.Add(field.Value.Syntax);
                    else if (item.Predicate is { } predicate)
                        combined.Add(predicate.Syntax);
                }
            }
        }
        return combined;
    }
}
