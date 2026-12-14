using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Docs;

public static partial class DocSystemBuilder
{
    private static List<DocCheck> Checks(Context context, IReadOnlyList<BoundCheck> checks, string anchorBase, string? aliasName)
    {
        var built = new List<DocCheck>(checks.Count);
        for (var index = 0; index < checks.Count; index++)
        {
            var check = checks[index];
            string? rejection = null, message = null;
            if (aliasName is not null && check.RejectionForm is { } form)
            {
                rejection = form.Owner is null ? $"{aliasName}.{form.Variant}" : form.Owner + "." + form.Variant;
                message = check.Message;
            }
            built.Add(new DocCheck(
                check.Label,
                CheckAnchor.Fragment(anchorBase, check.Label, index),
                check.Condition.Spelling,
                DocRejections.Text(check.Rejects, context.RejectionErrors),
                rejection,
                message,
                check.Because));
        }
        return built;
    }

    private sealed record RowRedaction(Func<BoundVerifyRow, IReadOnlyCollection<int>?> Inputs, bool Result);

    private sealed record RowHost(string Target, string Owner, Func<string, string, int, int, string> EntryName, bool TransitionRows);

    private static DocVerification Verification(
        ModuleScope scope,
        BoundVerify block,
        RowHost host,
        RowRedaction? redaction,
        Func<DisclosedRow, DocNotAllowed?>? notAllowed) =>
        new(block.Name,
            Docs(block.Doc),
            ResultOf(scope, host.Target, DocVerificationStatus.Verify, block.Location),
            [.. block.Rows.Select((row, index) => Assertion(scope, row, redaction, notAllowed,
                Taken(scope, new DocEvidenceReference(host.Target, host.EntryName(host.Owner, block.Name, index, block.Rows.Length), DocEvidenceReferenceKind.Row)), host.TransitionRows))],
            block.Fulfills.ToList());

    private static IReadOnlyList<DocOutcomeId>? Taken(ModuleScope scope, DocEvidenceReference row) =>
        scope.Context.Run.Evidence?.Rows.TryGetValue(row, out var taken) == true ? taken : null;

    private static DocForallClaim Forall(
        ModuleScope scope, BoundForall block, string target, RowRedaction? redaction, bool transitionRows = false) =>
        new(block.Name,
            ResultOf(scope, target, DocVerificationStatus.Forall, block.Location),
            [.. block.Bindings.Select(binding => new DocBinding(binding.Name, binding.TypeSpelling))],
            block.Where?.Spelling,
            [.. block.Rows.Select(row => Assertion(scope, row, redaction, notAllowed: null, taken: null, transitionRows))],
            block.Fulfills.ToList());

    private static ClaimResult ResultOf(ModuleScope scope, string target, string claimKind, SourceLocation location) =>
        scope.Context.Run.Claims is not { } claims ? new ClaimResult.NotRun()
        : claims.Results.TryGetValue(DocVerificationStatus.KeyFor(target, claimKind, location.Line, location.Column), out var result)
            ? result
            : new ClaimResult.NoResult();

    private static DocAssertion Assertion(
        ModuleScope scope, BoundVerifyRow row, RowRedaction? redaction, Func<DisclosedRow, DocNotAllowed?>? notAllowed,
        IReadOnlyList<DocOutcomeId>? taken, bool transitionRows)
    {
        var shown = DocRowDisclosure.Disclose(
            row, redaction?.Inputs(row), redaction?.Result == true, transitionRows,
            scope.Hir, scope.Context.RedactingTagNames, scope.Context.TaggedFields, scope.SyntaxMap);

        var inputs = shown.From is null ? shown.Inputs : [shown.Inputs[0]];
        var written = inputs.Select(input => new DocRowInput(input.Label, Value(scope, input.Shown))).ToList();
        var inputTypes = inputs.Select(input => scope.TypeOf(input.Shown.Bound)).ToList();

        var inferred = shown.Inputs.Select(input => input.Value)
            .Append(shown.Equality)
            .Append(shown.Rejects)
            .OfType<DisclosedValue>()
            .Where(value => value.Spelling is not null)
            .Select(value => scope.InferredOf(value.Bound) is { } type
                ? new DocInferredValue(value.Spelling!, type)
                : null)
            .OfType<DocInferredValue>()
            .Distinct()
            .ToList();

        return new DocAssertion(
            written,
            shown.From,
            inputTypes.All(type => type is not null) ? inputTypes.Select(type => type!).ToList() : null,
            Expected(scope, row.Expectation, shown),
            inferred,
            notAllowed?.Invoke(shown),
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

    private static DocExpected Expected(ModuleScope scope, BoundExpectation expectation, DisclosedRow shown)
    {
        if (shown.Equality is { } equality)
        {
            var tagged = shown.Tagged is { } tags ? new DocTagExpectation([.. tags], expectation.NotTagged) : null;
            return new DocExpected.Compares(
                Comparison(expectation.Comparison),
                Value(scope, equality),
                // `is value tagged [...]` is written with `is`.
                expectation.SpelledIs || tagged is not null,
                shown.Emits?.ToList(),
                tagged);
        }
        if (shown.Emits is not null || shown.Tagged is not null)
            throw new InvalidOperationException("an `emits` or `tagged` expectation needs a compared value");
        if (shown.Items is { } items)
            return new DocExpected.Matches([.. items.Select(item => item.Path is { } path
                ? (DocPatternItem)new DocPatternItem.Field(path, Value(scope, item.Value))
                : new DocPatternItem.Predicate(Value(scope, item.Value)))]);
        if (shown.Rejects is { } rejects)
            return new DocExpected.Rejects(Value(scope, rejects));
        throw new InvalidOperationException("a verify row's expectation has no form the docs know");
    }

    private static DocValue Value(ModuleScope scope, DisclosedValue value) =>
        value.Spelling is { } spelling
            ? new DocValue.Shown(spelling, scope.TypeOf(value.Bound))
            : new DocValue.Redacted();

    private static DocNotAllowed? NotAllowed(DisclosedRow row, string? stateUnion)
    {
        if (row.NotAllowed is not { } call)
            return null;
        var (entry, subject) = call;
        if (stateUnion is null)
            return new DocNotAllowed(entry, null, subject);
        if (subject.StartsWith(stateUnion + ".", StringComparison.Ordinal)
            && subject.IndexOf('.', stateUnion.Length + 1) < 0)
        {
            subject = subject[(stateUnion.Length + 1)..];
        }
        return new DocNotAllowed(entry, subject, null);
    }
}
