using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Docs;

public static partial class DocSystemBuilder
{
    private static List<DocCheck> Checks(ModuleScope scope, IReadOnlyList<BoundCheck> checks, string anchorBase, string? aliasName, BoundFunctionDecl? function = null)
    {
        var built = new List<DocCheck>(checks.Count);
        for (var index = 0; index < checks.Count; index++)
        {
            var check = checks[index];
            var condition = scope.Context.Redaction.HidesCondition(scope.Hir, function, check) ? DocRedaction.Placeholder : scope.Disclose(check.Condition);
            string? rejection = null, message = null;
            if (aliasName is not null && check.RejectionForm is { } form)
            {
                rejection = form.Owner is null ? $"{aliasName}.{form.Variant}" : form.Owner + "." + form.Variant;
                message = check.Message;
            }
            built.Add(new DocCheck(
                check.Label,
                CheckAnchor.Fragment(anchorBase, check.Label, index),
                condition,
                scope.Rejection(check.Rejects),
                rejection,
                message,
                check.Because)
            {
                DecisionTarget = Attached(scope, check.Syntax),
                Uses = Hides(condition) ? [] : scope.Context.Code.Uses(scope.Hir, [check.Condition]),
            });
        }
        return built;
    }

    private sealed record RowHost(
        string Target,
        string Owner,
        Func<string, string, int, int, string> EntryName,
        bool TransitionRows,
        BoundDecl? TransitionHost = null,
        BoundTransitions? Transitions = null,
        Dictionary<string, DocValue.Shown>? Literals = null,
        IReadOnlyList<string>? Capabilities = null);

    private static DocVerification Verification(
        ModuleScope scope,
        BoundVerify block,
        RowHost host,
        BoundFunctionDecl? function,
        Func<DisclosedRow, DocNotAllowed?>? notAllowed)
    {
        string? start = null;
        return new(block.Name,
            Docs(block.Doc),
            ResultOf(scope, host.Target, DocVerificationStatus.Verify, block.Location),
            [.. block.Rows.Select((row, index) =>
            {
                var reference = new DocEvidenceReference(host.Target,
                    host.EntryName(host.Owner, block.Name, index, block.Rows.Length), DocEvidenceReferenceKind.Row);
                var query = row.ObservationIn(scope.Hir);
                var assertion = Assertion(scope, row, query ?? function, row.ContinuesHistory ? null : notAllowed,
                    Taken(scope, reference), host.TransitionRows && query is null, host.TransitionHost, host.Transitions);
                if (!row.ContinuesHistory)
                    start = assertion.StartKind;
                else if (query is null)
                    assertion = assertion with { StartKind = start == "assumed" ? start : "demonstrated" };
                string Participant(BoundExpr value) => scope.Context.Redaction.ProtectsFlows
                    ? DocRedaction.Placeholder : scope.Disclose(value);
                var location = row.Location;
                var claims = scope.Context.Run.Claims;
                var run = claims?.Rows.TryGetValue((reference, location.Line, location.Column), out var recorded) == true
                    ? recorded : null;
                ClaimResult result = run?.Result ?? (claims is null ? new ClaimResult.NotRun() : new ClaimResult.NoResult());
                return assertion with
                {
                    CommandKey = host.Transitions?.CommandKeyOf(row),
                    History = HistoryOf(block, index) is { } history ? history with { Observation = run?.Observation } : null,
                    Flow = row.GivenCount is { } count ? new DocFlow(
                        host.Transitions is { } machine && machine.EntryCalledBy(row) is { } entry
                            ? TransitionCoverage.CommandKey(machine, entry) : row.CalledTransition!,
                        run?.Deliveries ?? [],
                        [.. row.Participants.Take(count).Select(Participant)],
                        [.. row.Participants.Skip(count).Select(Participant)], run?.FlowTrace) : null,
                    Capabilities = ExampleCapabilities(row, query is null ? host : host with { Capabilities = query.Capabilities }, run is { Execution: not DocExecution.Unknown }
                        ? scope.Context.Run.VerificationDefaults : null),
                    Example = new DocExampleEvidence(reference, location.Line, location.Column, result,
                        run?.Execution ?? DocExecution.Unknown, Observed(host, assertion, run)),
                };
            })],
            block.Fulfills.ToList()) { Because = block.Because, DecisionTarget = Attached(scope, block.Syntax) };
    }

    private static DocHistory? HistoryOf(BoundVerify block, int index)
    {
        var row = block.Rows[index];
        if (!row.ContinuesHistory && (index + 1 == block.Rows.Length || !block.Rows[index + 1].ContinuesHistory))
            return null;
        var first = index;
        while (first > 0 && block.Rows[first].ContinuesHistory) first--;
        var kind = row.Query is not null ? DocHistoryKind.Query
            : row.IsFactSequence ? DocHistoryKind.Facts : DocHistoryKind.Command;
        return new DocHistory(first + 1, index - first + 1, kind, row.Query ?? row.CalledTransition);
    }

    private static DocExampleCapability[] ExampleCapabilities(
        BoundVerifyRow row, RowHost host, IReadOnlyDictionary<string, string>? defaults)
    {
        if (host.Capabilities is not { Count: > 0 } names || row.Inputs.Any(input => input.Slot is null)) return [];
        return names.Select(name =>
        {
            for (var i = 0; i < row.Inputs.Length; i++)
                if (row.Inputs[i].Slot is { Kind: BoundRowSlotKind.Capability } slot && slot.Name == name)
                    return new DocExampleCapability(name, row.Query is null ? i : i - 1, null);
            return new DocExampleCapability(name, null,
                defaults?.TryGetValue(name, out var value) == true ? value : null);
        }).ToArray();
    }

    // A trace can contain protected values. Only publish a scalar literal already disclosed by the rule.
    private static DocValue.Shown? Observed(RowHost host, DocAssertion assertion, DocRowRun? run)
    {
        if (run is not { Execution: DocExecution.Returned, Returned: { } actual }
            || assertion.Expected is DocExpected.Compares { Value: DocValue.Redacted }
            || assertion.Inputs.Any(input => input.Value is not DocValue.Shown v || v.Text.Contains(DocRedaction.Placeholder)))
            return null;
        return host.Literals?.TryGetValue(actual, out var value) == true ? value : null;
    }

    private static Dictionary<string, DocValue.Shown> DisclosedLiterals(DocRule? rule, string type)
    {
        IEnumerable<DocValue> candidates = rule switch
        {
            DocRule.Formula f => [f.Text],
            DocRule.Conditional c => [c.Then, c.Else],
            DocRule.Table t => t.Rows.Select(r => r.Result),
            DocRule.Cases c => c.Arms.Select(a => a.Result),
            _ => [],
        };
        var literals = new Dictionary<string, DocValue.Shown>(type == "Boolean" ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var value in candidates.OfType<DocValue.Shown>())
        {
            var text = value.Text;
            if (type == "Integer" && long.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign,
                    System.Globalization.CultureInfo.InvariantCulture, out _)
                || type == "Boolean" && text is "true" or "false")
                literals[text] = value;
            else if (type == "String" && text.Length >= 2 && text[0] == '"' && text[text.Length - 1] == '"'
                && !text.Contains(DocRedaction.Placeholder) && text.IndexOfAny(['"', '\\', '\r', '\n'], 1) == text.Length - 1)
                literals[text.Substring(1, text.Length - 2)] = value;
        }
        return literals;
    }

    private static IReadOnlyList<DocOutcomeId>? Taken(ModuleScope scope, DocEvidenceReference row) =>
        scope.Context.Run.Evidence?.Rows.TryGetValue(row, out var taken) == true ? taken : null;

    private static DocForallClaim Forall(
        ModuleScope scope, BoundForall block, string target, BoundDecl host)
    {
        var function = host as BoundFunctionDecl;
        var transitions = host switch
        {
            BoundRecordDecl record => record.Transitions,
            BoundUnionDecl union => union.Transitions,
            _ => null,
        };
        var where = block.Where is not { } filter ? null
            : scope.Context.Redaction.HidesFilter(scope.Hir, host, block) ? DocRedaction.Placeholder : scope.Disclose(filter);
        return new(block.Name,
            Docs(block.Doc),
            ResultOf(scope, target, DocVerificationStatus.Forall, block.Location),
            [.. block.Bindings.Select(binding => new DocBinding(binding.Name, binding.TypeSpelling))],
            where,
            [.. block.Rows.Select(row => Assertion(scope, row, function, notAllowed: null, taken: null, transitionRows: function is null)
                with { CommandKey = transitions?.CommandKeyOf(row) })],
            block.Fulfills.ToList())
        {
            DecisionTarget = Attached(scope, block.Syntax),
            Because = block.Because,
            NarrowedBy = ClaimDomain.NarrowedBy(scope.Hir, block, target, function),
            Line = block.Location.Line,
            BindingUses = [.. block.Bindings.SelectMany(binding => scope.Context.Code.Uses(binding.Type)).Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal)],
            WhereUses = block.Where is { } read && !Hides(where) ? scope.Context.Code.Uses(scope.Hir, [read]) : [],
        };
    }

    private static bool Hides(string? shown) => shown is null || shown.Contains(DocRedaction.Placeholder);

    private static ClaimResult ResultOf(ModuleScope scope, string target, string claimKind, SourceLocation location) =>
        scope.Context.Run.Claims is not { } claims ? new ClaimResult.NotRun()
        : claims.Results.TryGetValue(DocVerificationStatus.KeyFor(target, claimKind, location.Line, location.Column), out var result)
            ? result
            : new ClaimResult.NoResult();

    private static DocAssertion Assertion(
        ModuleScope scope, BoundVerifyRow row, BoundFunctionDecl? function, Func<DisclosedRow, DocNotAllowed?>? notAllowed,
        IReadOnlyList<DocOutcomeId>? taken, bool transitionRows, BoundDecl? transitionHost = null, BoundTransitions? transitions = null)
    {
        var shown = scope.Context.Redaction.Disclose(scope.Hir, function, row, transitionRows);

        var inputs = shown.From is null ? shown.Inputs : [shown.Inputs[0]];
        var written = inputs.Select((input, index) => new DocRowInput(input.Label, Value(scope, input.Shown))
        {
            Parameter = function is not null && row.Inputs[index].Slot is { Kind: BoundRowSlotKind.Parameter or BoundRowSlotKind.Capability } slot
                ? slot.Name : null,
        }).ToList();
        var inputTypes = inputs.Select(input => scope.TypeOf(input.Shown.Bound)).ToList();

        if (row.Query is not null)
        {
            written.RemoveAt(0);
            inputTypes.RemoveAt(0);
        }
        var inferred = shown.Inputs.Skip(row.Query is null ? 0 : 1).Select(input => input.Value)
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

        var given = row.GivenCount ?? 0;
        var hidesFlow = !row.Participants.IsEmpty && scope.Context.Redaction.ProtectsFlows;
        var hidesResult = new[] { shown.Equality, shown.Rejects, shown.Law }.Concat((shown.Items ?? []).Select(item => item.Value))
            .Any(value => value is not null && Hides(value.Spelling)) || shown.Emits?.Any(Hides) == true;
        return new DocAssertion(
            written,
            shown.From,
            inputTypes.All(type => type is not null) ? inputTypes.Select(type => type!).ToList() : null,
            Expected(scope, row.Expectation, shown),
            inferred,
            notAllowed?.Invoke(shown),
            taken)
        {
            StartKind = !row.ContinuesHistory && transitionRows && transitions is not null
                ? ClassifyStartKind(row, shown.From, transitionHost, transitions)
                : null,
            DecisionTarget = Attached(scope, row.Syntax),
            Checks = DocRowChecks.Of(row, function, scope.Hir),
            InputUses = hidesFlow || shown.Inputs.Any(input => Hides(input.Value.Spelling)) ? []
                : scope.Context.Code.Uses(scope.Hir, [.. row.Inputs.Skip(row.Query is null ? 0 : 1), .. row.Participants.Take(given)]),
            ExpectedUses = hidesFlow || hidesResult ? [] : scope.Context.Code.Uses(scope.Hir, [row.Expectation, .. row.Participants.Skip(given)]),
        };
    }

    /// <summary>Classifies how a transition verification row obtained its starting state (#1767):
    /// <c>demonstrated</c> (chained from a prior transition call or <c>Replay</c> from <c>init</c>),
    /// <c>initial</c> (starts directly in the declared <c>init</c> state / creation entry), or
    /// <c>assumed</c> (starts from a non-initial fixture, <c>example</c>, or <c>with</c> edit).</summary>
    private static string? ClassifyStartKind(
        BoundVerifyRow row,
        string? fromState,
        BoundDecl? host,
        BoundTransitions transitions)
    {
        var initState = transitions.InitState;
        if (fromState is not null)
        {
            // Fact replay row: `from State: [Event1, Event2]`.
            if (string.Equals(fromState, DocTransitionGraph.Entry, StringComparison.Ordinal)
                || (initState is not null && string.Equals(fromState, initState, StringComparison.Ordinal)))
                return "demonstrated";
            return "assumed";
        }
        if (row.Inputs.Length == 0)
            return null;

        var callExpr = HirBinder.Unwrap(row.Inputs[0].Value);
        if (callExpr is BoundCall call)
        {
            var calleeName = (call.Callee as BoundReference)?.Name
                ?? (call.Callee as BoundMemberAccess)?.Member;
            // Replay([Pay(...), Ship]) starts from init and demonstrates the full sequence.
            if (string.Equals(calleeName, "Replay", StringComparison.Ordinal))
                return "demonstrated";
            var allArgs = call.AllArguments;
            // Creation transition (`Create(...)` with `init => ...`) starts from init.
            var entry = calleeName is not null ? SelectTransitionEntry(transitions, calleeName, allArgs.Length) : null;
            if (entry is { IsCreation: true })
                return "initial";

            if (allArgs.Length == 0)
                return null;
            var subject = HirBinder.Unwrap(allArgs[0]);
            // If the receiver chain is produced by this machine's own transitions starting from init
            // (e.g. Ship(Pay(Order.Draft, 20.00).unwrap())), it demonstrates the sequence rather than assuming it.
            if (IsDemonstratedReceiver(subject, host, transitions))
                return "demonstrated";

            // Check if the subject is known to start in the declared init state.
            if (initState is not null && StartsInInitState(subject, initState, host, transitions))
                return "initial";

            return "assumed";
        }

        // Fact sequence starting implicitly from init seed (`[Created, Paid]`).
        if (callExpr is BoundList)
            return transitions.InitRecord is not null || initState is not null ? "demonstrated" : "assumed";

        return null;
    }

    private static bool IsDemonstratedReceiver(BoundExpr expr, BoundDecl? host, BoundTransitions transitions)
    {
        var current = UnwrapReceiverWrappers(expr);
        if (current is not BoundCall call)
            return false;

        var callee = HirBinder.Unwrap(call.Callee);
        var sym = BoundModule.SymbolOf(callee) ?? call.Target;

        // Any call bound to an ordinary function/declaration (e.g. `Other.Pay()` or a helper) is not a transition of this machine.
        if (sym is BoundDeclarationSymbol or BoundVariantSymbol or BoundExampleSymbol)
            return false;

        string? transitionName = null;
        if (sym is BoundTransitionSymbol ts)
        {
            if (ts.Owner?.Identity is BoundTypeIdentity.Declared d
                && host is not null
                && !string.Equals(d.Name, host.Name, StringComparison.Ordinal))
                return false;
            transitionName = ts.Name;
        }
        else if (sym is null && callee is BoundReference bare)
        {
            // Bare call inside the transitions block's own verify scope.
            transitionName = bare.Name;
        }
        else if (sym is null && callee is BoundMemberAccess ma
            && host is not null
            && HirBinder.Unwrap(ma.Object) is BoundReference targetRef
            && string.Equals(targetRef.Name, host.Name + "Transitions", StringComparison.Ordinal))
        {
            transitionName = ma.Member;
        }

        if (transitionName is null)
            return false;

        if (string.Equals(transitionName, "Replay", StringComparison.Ordinal))
            return transitions.InitRecord is not null
                || transitions.InitState is not null
                || transitions.Entries.Any(e => e.IsCreation);

        var args = call.AllArguments;
        var entry = SelectTransitionEntry(transitions, transitionName, args.Length);
        var isApply = string.Equals(transitionName, "Apply", StringComparison.Ordinal);
        if (entry is null && !isApply)
            return false;

        if (entry is { IsCreation: true })
            return true;

        if (args.Length == 0)
            return false;
        var prevSubject = HirBinder.Unwrap(args[0]);
        if (transitions.InitState is { } initState && StartsInInitState(prevSubject, initState, host, transitions))
            return true;
        return IsDemonstratedReceiver(prevSubject, host, transitions);
    }

    private static BoundTransitionEntry? SelectTransitionEntry(BoundTransitions transitions, string name, int argCount)
    {
        var capCount = transitions.CapabilitiesInForce.Length;
        BoundTransitionEntry? capMatch = null;
        foreach (var candidate in transitions.Entries)
        {
            if (!string.Equals(candidate.Name, name, StringComparison.Ordinal))
                continue;
            var fixedCount = (candidate.IsCreation ? 0 : 1) + candidate.Parameters.Length;
            if (argCount == fixedCount)
                return candidate;
            if (capMatch is null && argCount > fixedCount && argCount <= fixedCount + capCount)
                capMatch = candidate;
        }
        return capMatch;
    }

    private static BoundExpr UnwrapReceiverWrappers(BoundExpr expr)
    {
        var current = HirBinder.Unwrap(expr);
        while (true)
        {
            if (current is BoundMemberAccess { Member: "Value" or "value" } ma)
            {
                current = HirBinder.Unwrap(ma.Object);
                continue;
            }
            if (current is BoundCall unwrapCall
                && unwrapCall.AllArguments.Length == 1
                && (BoundModule.SymbolOf(HirBinder.Unwrap(unwrapCall.Callee)) ?? unwrapCall.Target) is BoundIntrinsicSymbol { Name: "unwrap" or "Value" })
            {
                current = HirBinder.Unwrap(unwrapCall.AllArguments[0]);
                continue;
            }
            return current;
        }
    }

    private static bool StartsInInitState(BoundExpr subject, string initState, BoundDecl? host, BoundTransitions transitions)
    {
        // Direct variant reference for a governed union: `MarkForReview(NotAttempted)`.
        if (BoundModule.SymbolOf(subject) is BoundVariantSymbol variant)
            return string.Equals(variant.Name, initState, StringComparison.Ordinal);

        // `with` copy: starts in init only if it does not set TargetField to a non-init state and base starts in init.
        if (subject is BoundWith with)
        {
            var tf = transitions.TargetField;
            if (tf is not null)
            {
                var statusUpdate = with.Updates.OfType<BoundFieldInit>()
                    .FirstOrDefault(u => u.Path.Length > 0 && string.Equals(u.Path[0], tf, StringComparison.Ordinal));
                if (statusUpdate is not null)
                    return BoundModule.SymbolOf(HirBinder.Unwrap(statusUpdate.Value)) is BoundVariantSymbol v
                        && string.Equals(v.Name, initState, StringComparison.Ordinal);
            }
            return StartsInInitState(HirBinder.Unwrap(with.Base), initState, host, transitions);
        }

        // Example reference on a governed record: inspect the example's TargetField assignment.
        if ((subject is BoundExampleReference || BoundModule.SymbolOf(subject) is BoundExampleSymbol)
            && host is BoundRecordDecl record
            && transitions.TargetField is { } targetField)
        {
            var exampleName = subject is BoundExampleReference er
                ? er.Name
                : ((BoundExampleSymbol)BoundModule.SymbolOf(subject)!).Name;
            var ex = record.Examples.FirstOrDefault(e => string.Equals(e.Name, exampleName, StringComparison.Ordinal));
            if (ex is not null)
                return InState(ex.Fields, targetField, initState);
        }

        return subject is BoundRecord rec && transitions.TargetField is { } rtf && InState(rec.Fields, rtf, initState);
    }

    /// <summary>Whether <paramref name="fields"/> put a record in <paramref name="state"/>. A record that leaves
    /// <paramref name="governed"/> out is in its initial state.</summary>
    private static bool InState(IEnumerable<BoundFieldInit> fields, string governed, string state)
    {
        var stated = fields.FirstOrDefault(f => f.Path.Length > 0 && string.Equals(f.Path[0], governed, StringComparison.Ordinal));
        return stated is null
            || BoundModule.SymbolOf(HirBinder.Unwrap(stated.Value)) is BoundVariantSymbol variant
            && string.Equals(variant.Name, state, StringComparison.Ordinal);
    }

    /// <summary>The state that <paramref name="example"/> puts its record in, or null when the build cannot compute it.</summary>
    private static string? StateOf(ModuleScope scope, BoundRecordDecl owner, BoundExample example, string governed, string initial)
    {
        var stated = example.Fields.FirstOrDefault(f => f.Path.Length > 0 && string.Equals(f.Path[0], governed, StringComparison.Ordinal));
        if (stated is null)
            return initial;
        var written = HirBinder.Unwrap(stated.Value);
        if ((BoundModule.SymbolOf(written) ?? (written as BoundCall)?.Target) is BoundVariantSymbol variant)
            return variant.Name;
        try
        {
            var module = scope.Context.Evaluator.Program.Modules.First(m => string.Equals(m.Name, scope.Name, StringComparison.Ordinal));
            var type = example.Type?.Type ?? module.Analysis.BindTypeNamed(owner.Name, owner.Location);
            var value = type is null ? null : scope.Context.Evaluator.Example(module, type, owner.Name, example.Name, CancellationToken.None);
            return (value as EvaluatedRecord)?.Field(governed) switch
            {
                EvaluatedCase held => held.CaseName,
                EvaluatedEnum member => member.Member,
                _ => null,
            };
        }
        catch (Exception)
        {
            // A branch, an extern call or a failed check: the page then says nothing about the state.
            return null;
        }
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
        if (expectation.NeverRejects) return new DocExpected.NeverRejects();
        if (shown.Law is { } law)
            return new DocExpected.Law(Value(scope, law));
        if (shown.Equality is { } equality)
            return new DocExpected.Compares(Comparison(expectation.Comparison), Value(scope, equality), shown.Emits?.ToList());
        if (shown.Items is { } items)
            return new DocExpected.Matches([.. items.Select(item => item.Path is { } path
                ? (DocPatternItem)new DocPatternItem.Field(path, Value(scope, item.Value))
                : new DocPatternItem.Predicate(Value(scope, item.Value)))], shown.Emits?.ToList());
        if (shown.Emits is not null)
            throw new InvalidOperationException("an `emits` expectation follows a compared value or a pattern");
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
