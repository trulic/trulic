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

    /// <summary>
    /// What a function's rows hold that the docs never show (#406,
    /// ADR-0017): <see cref="Inputs"/> names the inputs of a row bound to a
    /// redacting parameter, and <see cref="Result"/> is true when the
    /// function's return carries a redacting tag, so each row's expected
    /// result is redacted. A rejection is not a returned value.
    /// </summary>
    private sealed record RowRedaction(Func<VerifyAssertion, IReadOnlyCollection<int>?> Inputs, bool Result);

    /// <summary>A verify block, with the outcome the build filed under
    /// <paramref name="target"/>. <paramref name="redaction"/> is a
    /// function's; <paramref name="notAllowed"/> reads a transitions block's
    /// row that expects the block's own refusal.</summary>
    private static DocVerification Verification(
        ModuleScope scope,
        VerifyBlock block,
        string target,
        RowRedaction? redaction,
        Func<VerifyAssertion, DocNotAllowed?>? notAllowed) =>
        new(block.Name,
            Docs(block.Doc),
            ResultOf(scope, target, DocVerificationStatus.Verify, block.Location),
            [.. block.Assertions.Select(assertion => Assertion(scope, assertion, redaction, notAllowed))],
            block.Fulfills.ToList());

    /// <summary>A <c>verify … forall</c> claim.</summary>
    private static DocForallClaim Forall(
        ModuleScope scope, ForallBlock block, string target, RowRedaction? redaction) =>
        new(block.Name,
            ResultOf(scope, target, DocVerificationStatus.Forall, block.Location),
            [.. block.Bindings.Select(binding => new DocBinding(binding.Name, binding.Type?.Format()))],
            block.Where is null ? null : TrulicExpressionFormatter.Format(block.Where),
            [.. block.Assertions.Select(assertion => Assertion(scope, assertion, redaction, notAllowed: null))],
            block.Fulfills.ToList());

    /// <summary>The result the build's run gave a claim (#407, #1392): not
    /// run when the build ran no claims, and no result when the run answered
    /// it nothing.</summary>
    private static ClaimResult ResultOf(ModuleScope scope, string target, string claimKind, SourceLocation location) =>
        scope.Context.Run.Claims is not { } claims ? new ClaimResult.NotRun()
        : claims.Results.TryGetValue(DocVerificationStatus.KeyFor(target, claimKind, location.Line, location.Column), out var result)
            ? result
            : new ClaimResult.NoResult();

    /// <summary>
    /// One row: its inputs as written, the state a row of facts folds from,
    /// the type of each input, and its expected outcome. A value written at
    /// a tagged field reads as the placeholder (ADR-0017, review N20), and a
    /// value <paramref name="redaction"/> names never reaches the model (#406).
    /// </summary>
    private static DocAssertion Assertion(
        ModuleScope scope, VerifyAssertion assertion, RowRedaction? redaction, Func<VerifyAssertion, DocNotAllowed?>? notAllowed)
    {
        var redacted = redaction?.Inputs(assertion);
        var redactsResult = redaction?.Result == true;
        if (DocTaggedFields.Current is { } tagged)
            assertion = tagged.Redact(assertion);

        bool IsRedacted(int index) => redacted is not null && redacted.Contains(index);

        // A row of facts that names its starting state (#744): its one
        // input is the sequence.
        var from = TransitionFacts.FromStateOf(assertion);
        var inputs = from is null ? assertion.Inputs : [assertion.Inputs[0]];
        var written = inputs
            .Select((input, i) =>
            {
                var (path, value) = input is FieldAssignment { IsMapEntry: false } named
                    ? (string.Join(".", named.Path), named.Value)
                    : (null, input);
                return new DocRowInput(path, IsRedacted(i) ? new DocValue.Redacted() : Value(scope, value));
            })
            .ToList();

        // #1241 (D5): the type the typing pass gives each input, one for
        // each, or none when the table holds none for one.
        var inputTypes = inputs.Select(scope.TypeOf).ToList();

        // #1241 (D5): each value whose text does not name its type, with
        // that type, as the page shows it.
        var expected = assertion.Expected;
        var inferred = assertion.Inputs
            .Where((_, i) => !IsRedacted(i))
            .Append(redactsResult ? null : expected.EqualityValue)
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
            Expected(scope, expected, redactsResult),
            inferred,
            // Read from the redacted row: its subject can hold a tagged field's value.
            notAllowed?.Invoke(assertion));
    }

    /// <summary>The operator a row compares with.</summary>
    private static DocComparison Comparison(string op) => op switch
    {
        "==" => DocComparison.Equal,
        "!=" => DocComparison.NotEqual,
        "<" => DocComparison.Less,
        "<=" => DocComparison.LessOrEqual,
        ">" => DocComparison.Greater,
        ">=" => DocComparison.GreaterOrEqual,
        _ => throw new ArgumentOutOfRangeException(nameof(op), op, "not a comparison operator"),
    };

    /// <summary>
    /// The expected outcome of a row: a comparison, which alone carries the
    /// <c>emits</c> and <c>tagged</c> forms; a pattern; or a rejection. A
    /// form the parser does not produce stops the build. When
    /// <paramref name="redactsResult"/>, each value a comparison or a pattern
    /// states of the returned value is redacted; the operator, the spelling,
    /// the events and the tags stay, and a rejection's payload is no
    /// returned value.
    /// </summary>
    private static DocExpected Expected(ModuleScope scope, VerifyExpectation expected, bool redactsResult)
    {
        DocValue Result(AstNode value) => redactsResult ? new DocValue.Redacted() : Value(scope, value);

        if (expected.EqualityValue is { } equality)
        {
            // The shared tag formatter keeps a parameterized tag's arguments
            // (`@Owner(Level: 2)`).
            var tagged = expected.TaggedWith is { } tags
                ? new DocTagExpectation([.. tags.Select(TrulicExpressionFormatter.FormatTag)], expected.NotTagged)
                : null;
            return new DocExpected.Compares(
                Comparison(expected.ComparisonOp),
                Result(equality),
                // `is value tagged [...]` is written with `is`.
                expected.SpelledIs || tagged is not null,
                expected.EmitsValues?.Select(TrulicExpressionFormatter.Format).ToList(),
                tagged);
        }
        if (expected.EmitsValues is not null || expected.TaggedWith is not null)
            throw new InvalidOperationException("an `emits` or `tagged` expectation needs a compared value");
        if (expected.PatternItems is { } items)
            return new DocExpected.Matches([.. items.Select(item => item switch
            {
                { Field: { } field } => (DocPatternItem)new DocPatternItem.Field(string.Join(".", field.Path), Result(field.Value)),
                { Predicate: { } predicate } => new DocPatternItem.Predicate(Result(predicate)),
                _ => throw new InvalidOperationException("a pattern item is a field or a predicate"),
            })]);
        if (expected.RejectsValue is { } rejects)
            return new DocExpected.Rejects(Value(scope, rejects));
        throw new InvalidOperationException("a verify row's expectation has no form the docs know");
    }

    /// <summary>A value as the model holds it. A whole value at a tagged
    /// field reads as the placeholder (<see cref="DocTaggedFields"/>), which no
    /// source can write, and is <see cref="DocValue.Redacted"/>.</summary>
    private static DocValue Value(ModuleScope scope, AstNode value) =>
        value is IdentifierExpr { Name: DocRedaction.Placeholder } ? new DocValue.Redacted() : Shown(scope, value);

    private static DocValue.Shown Shown(ModuleScope scope, AstNode value) =>
        new(TrulicExpressionFormatter.Format(value), scope.TypeOf(value));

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
