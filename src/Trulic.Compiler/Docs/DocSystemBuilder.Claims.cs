using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Docs;

public static partial class DocSystemBuilder
{
    private static List<DocCheck> Checks(Context context, IReadOnlyList<CheckClause> checks, string anchorBase, string? aliasName)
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
                DocRejections.Text(check.RejectsExpr, context.RejectionErrors),
                rejection,
                message,
                check.Because));
        }
        return built;
    }

    private sealed record RowRedaction(Func<VerifyAssertion, IReadOnlyCollection<int>?> Inputs, bool Result);

    private sealed record RowHost(string Target, string Owner, Func<string, string, int, int, string> EntryName, bool TransitionRows);

    private static string HostName(AstNode host) => host switch
    {
        UnionDecl union => union.Name,
        ShapeDecl shape => shape.Name,
        EntityDecl entity => entity.Name,
        _ => throw new ArgumentOutOfRangeException(nameof(host), host, "not a declaration that holds a transitions block"),
    };

    private static DocVerification Verification(
        ModuleScope scope,
        VerifyBlock block,
        RowHost host,
        RowRedaction? redaction,
        Func<VerifyAssertion, DocNotAllowed?>? notAllowed) =>
        new(block.Name,
            Docs(block.Doc),
            ResultOf(scope, host.Target, DocVerificationStatus.Verify, block.Location),
            [.. block.Assertions.Select((assertion, row) => Assertion(scope, assertion, redaction, notAllowed,
                Taken(scope, new DocEvidenceReference(host.Target, host.EntryName(host.Owner, block.Name, row, block.Assertions.Count), DocEvidenceReferenceKind.Row)), host.TransitionRows))],
            block.Fulfills.ToList());

    private static IReadOnlyList<DocOutcomeId>? Taken(ModuleScope scope, DocEvidenceReference row) =>
        scope.Context.Run.Evidence?.Rows.TryGetValue(row, out var taken) == true ? taken : null;

    private static DocForallClaim Forall(
        ModuleScope scope, ForallBlock block, string target, RowRedaction? redaction, bool transitionRows = false) =>
        new(block.Name,
            ResultOf(scope, target, DocVerificationStatus.Forall, block.Location),
            [.. block.Bindings.Select(binding => new DocBinding(binding.Name, binding.Type?.Format()))],
            block.Where is null ? null : TrulicExpressionFormatter.Format(block.Where),
            [.. block.Assertions.Select(assertion => Assertion(scope, assertion, redaction, notAllowed: null, taken: null, transitionRows))],
            block.Fulfills.ToList());

    private static ClaimResult ResultOf(ModuleScope scope, string target, string claimKind, SourceLocation location) =>
        scope.Context.Run.Claims is not { } claims ? new ClaimResult.NotRun()
        : claims.Results.TryGetValue(DocVerificationStatus.KeyFor(target, claimKind, location.Line, location.Column), out var result)
            ? result
            : new ClaimResult.NoResult();

    private static DocAssertion Assertion(
        ModuleScope scope, VerifyAssertion assertion, RowRedaction? redaction, Func<VerifyAssertion, DocNotAllowed?>? notAllowed,
        IReadOnlyList<DocOutcomeId>? taken, bool transitionRows)
    {
        // Slots resolve on the row as written: the typing table holds its nodes.
        var redacted = redaction?.Inputs(assertion);
        assertion = scope.Context.TaggedFields.Redact(assertion, DocRowDisclosure.ProtectedArguments(
            assertion, transitionRows, scope.Analysis, scope.Context.RedactingTagNames));
        var shown = DocRowDisclosure.Shown(assertion, redacted, redaction?.Result == true);

        var from = TransitionFacts.FromStateOf(assertion);
        var written = (from is null ? shown.Inputs : [shown.Inputs[0]])
            .Select(input => input is FieldAssignment { IsMapEntry: false } named
                ? new DocRowInput(string.Join(".", named.Path), Value(scope, named.Value))
                : new DocRowInput(null, Value(scope, input)))
            .ToList();

        var inputTypes = (from is null ? assertion.Inputs : [assertion.Inputs[0]]).Select(scope.TypeOf).ToList();

        var expected = shown.Expected;
        var inferred = shown.Inputs
            .Append(expected.EqualityValue)
            .Append(expected.RejectsValue)
            .Where(value => value is not null)
            .Select(value => value is FieldAssignment named ? named.Value : value!)
            .Where(value => !DocRowDisclosure.IsPlaceholder(value))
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
            notAllowed?.Invoke(assertion),
            taken);
    }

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

    private static DocExpected Expected(ModuleScope scope, VerifyExpectation expected)
    {
        if (expected.EqualityValue is { } equality)
        {
            var tagged = expected.TaggedWith is { } tags
                ? new DocTagExpectation([.. tags.Select(TrulicExpressionFormatter.FormatTag)], expected.NotTagged)
                : null;
            return new DocExpected.Compares(
                Comparison(expected.ComparisonOp),
                Value(scope, equality),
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
                { Field: { } field } => (DocPatternItem)new DocPatternItem.Field(string.Join(".", field.Path), Value(scope, field.Value)),
                { Predicate: { } predicate } => new DocPatternItem.Predicate(Value(scope, predicate)),
                _ => throw new InvalidOperationException("a pattern item is a field or a predicate"),
            })]);
        if (expected.RejectsValue is { } rejects)
            return new DocExpected.Rejects(Value(scope, rejects));
        throw new InvalidOperationException("a verify row's expectation has no form the docs know");
    }

    private static DocValue Value(ModuleScope scope, AstNode value) =>
        DocRowDisclosure.IsPlaceholder(value)
            ? new DocValue.Redacted()
            : new DocValue.Shown(TrulicExpressionFormatter.Format(value), scope.TypeOf(value));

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
