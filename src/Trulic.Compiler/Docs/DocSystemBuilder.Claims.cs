using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Docs;

/// <summary>The checks, verify blocks, forall claims and rows of the model.</summary>
public static partial class DocSystemBuilder
{
    /// <summary>
    /// The check clauses of a scope. A labelled check anchors on its label
    /// (<c>#/types/Age/check/at-least-18</c>) and an unlabelled one on its
    /// place (<c>#/types/Age/check/0</c>). #751: an alias's, a shape's or an
    /// entity's check (<paramref name="aliasName"/>) names a real rejection,
    /// scoped to the type when the name is its own, and the text after it is
    /// a message.
    /// </summary>
    private static List<DocCheck> Checks(IReadOnlyList<CheckClause> checks, string anchorBase, string? aliasName)
    {
        var built = new List<DocCheck>(checks.Count);
        for (var index = 0; index < checks.Count; index++)
        {
            var check = checks[index];
            string? rejection = null, message = null;
            if (aliasName is not null && RejectionForms.Resolve(check.RejectsExpr) is { } form)
            {
                rejection = form.Owner is null ? $"{aliasName}.{form.Variant}" : form.Owner + "." + form.Variant;
                message = AliasRejectionKinds.MessageOf(check);
            }
            built.Add(new DocCheck(
                check.Label,
                CheckAnchor.Fragment(anchorBase, check.Label, index),
                TrulicExpressionFormatter.Format(check.Condition),
                TrulicExpressionFormatter.Format(check.RejectsExpr),
                rejection,
                message,
                check.Because));
        }
        return built;
    }

    /// <summary>A verify block, with the outcome the build filed under
    /// <paramref name="target"/>. <paramref name="redactedFor"/> names the
    /// inputs of a row that hold a redacting parameter's value;
    /// <paramref name="notAllowed"/> reads a transitions block's row that
    /// expects the block's own refusal.</summary>
    private static DocVerification Verification(
        ModuleScope scope,
        VerifyBlock block,
        string target,
        Func<VerifyAssertion, IReadOnlyCollection<int>?>? redactedFor,
        Func<VerifyAssertion, DocNotAllowed?>? notAllowed) =>
        new(block.Name,
            Docs(block.Doc),
            StatusOf(scope, target, DocVerificationStatus.Verify, block.Location)?.Status,
            [.. block.Assertions.Select(assertion => Assertion(scope, assertion, redactedFor?.Invoke(assertion), notAllowed))],
            block.Fulfills.ToList());

    /// <summary>A <c>verify … forall</c> claim. A <c>sampled(N)</c> badge is
    /// the <see cref="DocClaimStatus.Sampled"/> status with its case count.</summary>
    private static DocForallClaim Forall(
        ModuleScope scope, ForallBlock block, string target, Func<VerifyAssertion, IReadOnlyCollection<int>?>? redactedFor)
    {
        var status = StatusOf(scope, target, DocVerificationStatus.Forall, block.Location);
        string? evidence = null;
        scope.Context.Run.VerificationStatus?.TryGetValue(
            DocVerificationStatus.EvidenceKeyFor(target, DocVerificationStatus.Forall, block.Location.Line, block.Location.Column),
            out evidence);
        return new DocForallClaim(
            block.Name,
            status?.Status,
            status?.Cases,
            evidence,
            [.. block.Bindings.Select(binding => new DocBinding(binding.Name, binding.Type?.Format()))],
            block.Where is null ? null : TrulicExpressionFormatter.Format(block.Where),
            [.. block.Assertions.Select(assertion => Assertion(scope, assertion, redactedFor?.Invoke(assertion), notAllowed: null))],
            block.Fulfills.ToList());
    }

    /// <summary>The outcome the build filed for a claim, or null when the
    /// build ran no claims or has no entry for it (#407).</summary>
    private static (DocClaimStatus Status, int? Cases)? StatusOf(
        ModuleScope scope, string target, string claimKind, SourceLocation location) =>
        scope.Context.Run.VerificationStatus is { } statuses
        && statuses.TryGetValue(DocVerificationStatus.KeyFor(target, claimKind, location.Line, location.Column), out var status)
            ? ParseStatus(status)
            : null;

    /// <summary>
    /// One row: its inputs as written, the state a row of facts folds from,
    /// the type of each input, and its expected outcome. A value written at
    /// a tagged field reads as the placeholder (ADR-0017, review N20), and an
    /// input at <paramref name="redacted"/> holds a redacting parameter's
    /// value, which never reaches the model (#406).
    /// </summary>
    private static DocAssertion Assertion(
        ModuleScope scope, VerifyAssertion assertion, IReadOnlyCollection<int>? redacted, Func<VerifyAssertion, DocNotAllowed?>? notAllowed)
    {
        if (DocTaggedFields.Current is { } tagged)
            assertion = tagged.Redact(assertion);

        bool IsRedacted(int index) => redacted is not null && redacted.Contains(index);

        // A row of facts that names its starting state (#744): its one
        // input is the sequence.
        var from = TransitionFacts.FromStateOf(assertion);
        var inputs = from is null ? assertion.Inputs : [assertion.Inputs[0]];
        var written = inputs
            .Select((input, i) => IsRedacted(i) ? RedactedInput(input) : TrulicExpressionFormatter.Format(input))
            .ToList();

        // #1241 (D5): the type the typing pass gives each input, one for
        // each, or none when the table holds none for one.
        var inputTypes = inputs.Select(scope.TypeOf).ToList();

        // #1241 (D5): each value whose text does not name its type, with
        // that type, as the page shows it.
        var expected = assertion.Expected;
        var inferred = assertion.Inputs
            .Where((_, i) => !IsRedacted(i))
            .Append(expected.EqualityValue)
            .Append(expected.RejectsValue)
            .Where(value => value is not null)
            .Select(value => value is FieldAssignment named ? named.Value : value!)
            .Select(value => scope.InferredOf(value) is { } type
                ? new DocInferredValue(TrulicExpressionFormatter.Format(value), type)
                : null)
            .OfType<DocInferredValue>()
            .Distinct()
            .ToList();

        return new DocAssertion(
            written,
            from is null ? null : TrulicExpressionFormatter.Format(from),
            inputTypes.All(type => type is not null) ? inputTypes.Select(type => type!).ToList() : null,
            Expected(scope, expected),
            inferred,
            // Read from the redacted row: its subject can hold a tagged field's value.
            notAllowed?.Invoke(assertion));
    }

    /// <summary>The operator a row compares with; null for the default <c>==</c>.</summary>
    private static DocComparison? Comparison(string op) => op switch
    {
        "==" => null,
        "!=" => DocComparison.NotEqual,
        "<" => DocComparison.Less,
        "<=" => DocComparison.LessOrEqual,
        ">" => DocComparison.Greater,
        ">=" => DocComparison.GreaterOrEqual,
        _ => throw new ArgumentOutOfRangeException(nameof(op), op, "not a comparison operator"),
    };

    /// <summary>The expected outcome of a row. Compound forms such as
    /// <c>== x emits [...]</c> set a primary kind and the sidecars beside it.</summary>
    private static DocExpected Expected(ModuleScope scope, VerifyExpectation expected)
    {
        DocExpectedKind kind;
        string? value = null, valueType = null;
        DocComparison? comparisonOp = null;
        List<DocPatternItem>? fields = null;
        if (expected.EqualityValue is { } equality)
        {
            kind = DocExpectedKind.Equality;
            value = TrulicExpressionFormatter.Format(equality);
            valueType = scope.TypeOf(equality);
            comparisonOp = Comparison(expected.ComparisonOp);
        }
        else if (expected.PatternItems is { } items)
        {
            kind = DocExpectedKind.Pattern;
            fields = [.. items.Select(item => item.Field is { } field
                ? new DocPatternItem(string.Join(".", field.Path), TrulicExpressionFormatter.Format(field.Value), null)
                : new DocPatternItem(null, null, TrulicExpressionFormatter.Format(item.Predicate!)))];
        }
        else if (expected.RejectsValue is { } rejects)
        {
            kind = DocExpectedKind.Rejects;
            value = TrulicExpressionFormatter.Format(rejects);
            valueType = scope.TypeOf(rejects);
        }
        else
        {
            kind = DocExpectedKind.Unknown;
        }

        return new DocExpected(
            kind,
            value,
            valueType,
            comparisonOp,
            kind == DocExpectedKind.Equality && expected.SpelledIs,
            fields,
            expected.EmitsValues?.Select(TrulicExpressionFormatter.Format).ToList(),
            // The shared tag formatter keeps a parameterized tag's arguments
            // (`@Owner(Level: 2)`).
            expected.TaggedWith?.Select(TrulicExpressionFormatter.FormatTag).ToList(),
            expected.TaggedWith is not null && expected.NotTagged);
    }

    private static string RedactedInput(AstNode input) => input is FieldAssignment named
        ? $"{string.Join(".", named.Path)}: {DocRedaction.Placeholder}"
        : DocRedaction.Placeholder;

    /// <summary>
    /// The written row input indexes whose typer-owned slots name a
    /// redacting parameter (#406, ADR-0017); null when no parameter is tagged.
    /// </summary>
    private static HashSet<int>? RedactedInputIndexes(
        IReadOnlyList<ParamDecl> parameters,
        IReadOnlyCollection<string> redactingTagNames,
        VerifyAssertion assertion,
        Func<AstNode, RowSlot?> rowSlotOf)
    {
        var redacting = new HashSet<string>(parameters
            .Where(parameter => DocRedaction.ShouldRedact(parameter.Tags, redactingTagNames))
            .Select(parameter => parameter.Name), StringComparer.Ordinal);
        if (redacting.Count == 0)
            return null;
        HashSet<int>? indexes = null;
        for (var i = 0; i < assertion.Inputs.Count; i++)
            if (rowSlotOf(assertion.Inputs[i]) is { Kind: RowSlotKind.Parameter } slot
                && redacting.Contains(slot.Name))
                (indexes ??= []).Add(i);
        return indexes;
    }

    /// <summary>
    /// A row that expects the block's own refusal (#744):
    /// <c>Ship(Draft) rejects NotAllowed</c> refuses <c>Ship</c> in
    /// <c>Draft</c>. On a union's own block (<paramref name="stateUnion"/>)
    /// a subject the union qualifies (<c>Post.Draft</c>) names the state
    /// bare. On a field machine the subject is an example of the record, not
    /// a state. Null for any other row.
    /// </summary>
    private static DocNotAllowed? NotAllowed(VerifyAssertion assertion, string? stateUnion)
    {
        if (assertion.Expected.RejectsValue is not { } rejects
            || !TransitionRejections.NamesNotAllowed(rejects)
            || assertion.Inputs.Count != 1
            || assertion.Inputs[0] is not CallExpr { Target: IdentifierExpr entry, Arguments.Count: > 0 } call)
        {
            return null;
        }
        var subject = TrulicExpressionFormatter.Format(call.Arguments[0]);
        if (stateUnion is null)
            return new DocNotAllowed(entry.Name, null, subject);
        if (subject.StartsWith(stateUnion + ".", StringComparison.Ordinal)
            && subject.IndexOf('.', stateUnion.Length + 1) < 0)
        {
            subject = subject[(stateUnion.Length + 1)..];
        }
        return new DocNotAllowed(entry.Name, subject, null);
    }
}
