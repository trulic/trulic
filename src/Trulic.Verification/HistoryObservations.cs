using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Hir;
using Trulic.Runtime;
using Trulic.Runtime.Internal;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification.Internal;
using Trulic.Verification.Smt;

namespace Trulic.Verification;

internal static class HistoryObservations
{
    internal static Action<VerificationResult, CapturingRunContext>? Recorder(IReadOnlyList<BoundModule> modules)
    {
        var rows = new Dictionary<(string, int, int), (BoundDecl Owner, BoundTransitions Block, BoundVerifyRow Row)>();
        foreach (var module in modules)
        foreach (var owner in module.Declarations)
        {
            var block = owner switch
            {
                BoundRecordDecl r => r.Transitions,
                BoundUnionDecl u => u.Transitions,
                _ => null,
            };
            if (block is null || block.Verify.IsEmpty || ConjectureSampler.UsesRedactingTag(module)) continue;
            foreach (var verify in block.Verify)
            for (var i = 0; i < verify.Rows.Length; i++)
            {
                var row = verify.Rows[i];
                if (!row.ContinuesHistory && (i + 1 == verify.Rows.Length || !verify.Rows[i + 1].ContinuesHistory)) continue;
                rows[(module.Name + "." + owner.Name, row.Location.Line, row.Location.Column)] = (owner, block, row);
            }
        }
        return rows.Count == 0 ? null : Observe;

        void Observe(VerificationResult result, CapturingRunContext context)
        {
            if (!rows.TryGetValue((result.TargetFunction, result.Line, result.Column), out var at)
                || result.Subject is not { } span || result.Calls is not { } calls
                || DocClaimStatusMap.SubjectCall(result, modules) is not { Exit: not null } call) return;
            var roots = Enumerable.Range(span.From, span.To - span.From).Where(i => calls[i].Parent < 0).ToArray();
            var creation = at.Block.EntryCalledBy(at.Row)?.IsCreation == true;
            var before = !creation && context.ArgumentsAt(roots[0]) is [var receiver, ..] ? receiver : null;
            var rejected = call.Exit == CallExit.Rejected;
            var query = at.Row.Query is not null;
            var returned = call.Exit == CallExit.Returned ? context.ResultAt(roots[^1]) : null;
            var after = call.Exit == CallExit.Threw ? null : rejected || query ? before : returned;
            const string prefix = "mismatch at ";
            var mismatch = result.State == VerificationState.Failed && result.Expected == "<pattern>"
                && result.Actual?.StartsWith(prefix, StringComparison.Ordinal) == true ? result.Actual[prefix.Length..] : null;
            result.Step = Capture(at.Owner, at.Block, before, after, rejected || query && call.Exit == CallExit.Returned ? call.Result : null,
                call.Exit == CallExit.Returned ? roots.SelectMany(context.EventsAt) : [], mismatch, returned);
        }
    }

    internal static DocStepObservation Document(RecordedStep step) => new(step.Before, step.After, step.Outcome,
        [.. step.Changes.Select(c => new DocPathValue(c.Path, c.Value))], step.Events, step.Mismatch, step.MismatchValue);

    internal static RecordedStep Capture(BoundDecl owner, BoundTransitions block, object? before, object? after,
        string? outcome, IEnumerable<IDomainEvent> events, string? mismatch, object? compared = null)
    {
        var changes = new List<(string, string)>();
        if (owner is BoundRecordDecl record && after is not null && !ReferenceEquals(before, after))
            foreach (var field in record.Fields)
            {
                var value = Field(after, field.Name);
                var old = Field(before, field.Name);
                // Entity equality compares identity alone, even if a nested field changed.
                if (before is null || !ReferenceEquals(old, value) && (!Equals(old, value) || Show(old) != Show(value)))
                    changes.Add((field.Name, Show(value)));
            }
        var path = mismatch?.Split(' ', 3) is [var fieldPath, ">" or "<" or ">=" or "<=" or "==" or "!=", _]
            ? fieldPath : mismatch;
        var observed = path is not null && compared is not null
            ? path.Split('.').Aggregate((object?)compared, Field) : null;
        return new(State(block, before), State(block, after), outcome is null ? null : ShownText.Value(outcome),
            changes, [.. events.Select(Show)], mismatch, observed is null ? null : Show(observed));
    }

    internal static string? State(BoundTransitions block, object? value)
    {
        if (block.WholeRecord) return null;
        var state = Status(block, value);
        return state switch
        {
            EvaluatedEnum e => e.Member,
            Enum e => e.ToString(),
            EvaluatedCase c => c.CaseName,
            EvaluatedTypeUnion u => u.CaseTag,
            IDeclaredVariant variant => variant.GetType().Name,
            _ => Field(state, "Case") as string,
        };
    }

    /// <summary>The value that names the state of <paramref name="value"/>.</summary>
    internal static object? Status(BoundTransitions block, object? value) =>
        block.TargetField is { } name ? Field(value, name) : value;

    private static object? Field(object? value, string name) => value switch
    {
        null => null,
        string text when name == "Length" => TrulicString.Length(text),
        EvaluatedRecord r => r.IndexOf(name) is >= 0 and var i ? r.Values[i] : null,
        _ => value.GetType().GetProperty(name)?.GetValue(value),
    };

    internal static string Show(object? value) => ShownText.Value(TrulicRender.Describe(value) ?? TrulicRender.Absent);
}
