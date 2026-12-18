using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Coverage;

namespace Trulic.Verification;

internal sealed record FailedExample(string Title, VerificationResult Display)
{
    internal static string Label(IReadOnlyList<BoundModule> modules, VerificationResult row)
    {
        var name = CheckOwners.LocalTarget(CheckOwners.DeclarationTarget(row.TargetFunction));
        return CallerRows.Locate(modules, row) is { } at
            ? $"{name} \"{at.Block.Name}\" row {at.Block.Rows.IndexOf(at.Row) + 1}"
            : $"{name} row";
    }

    internal static Dictionary<VerificationResult, FailedExample> Describe(
        IReadOnlyList<ParsedModule> modules, IReadOnlyList<VerificationResult> results,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> sites)
    {
        var examples = new Dictionary<VerificationResult, FailedExample>(ReferenceEqualityComparer.Instance);
        var failures = results.Where(r => r.State == VerificationState.Failed && RowOutcomes.Ran(r)).ToList();
        if (failures.Count == 0) return examples;

        var bound = HirBinder.Bind(modules);
        var redaction = DocDiagnosticRedaction.ForBoundModules(bound);
        var owners = bound.SelectMany(module => BoundCheckOwner.Of(module).Select(fn => (module, fn)))
            .GroupBy(pair => pair.fn.Target, StringComparer.Ordinal).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
        var decisions = new Dictionary<string, OutcomeObligationRule.Decisions>(StringComparer.Ordinal);
        foreach (var execution in RowOutcomes.Of(failures, sites))
        {
            var row = execution.Row;
            var located = CallerRows.Locate(bound, row);
            var hide = located is null || redaction.ProtectsResult(located.Value.Module.Name,
                new SourceLocation(row.Line, row.Column), row.Message, row.Actual, row.Expected);
            var title = Label(bound, row);
            var selected = new List<(string Name, string What, SourceLocation At)>();
            var calls = row.Calls ?? [];
            var subject = TrulicCoverage.SubjectCalls(row);
            var arguments = new List<string>();
            for (var i = 0; i < calls.Count; i++)
            {
                var call = calls[i];
                if (!owners.TryGetValue(call.Function, out var owner)) continue;
                var (module, fn) = owner;
                hide |= redaction.ProtectsResult(module.Name, fn.Location, null, call.Result, null)
                    || call.Arguments.Any(arg => redaction.ProtectsResult(null, fn.Location, arg, null, null));
                if (!subject[i]) continue;
                if (row.Subject?.From == i && call.Function == row.TargetFunction
                    && fn.Inputs.Length == call.Arguments.Count)
                    arguments.AddRange(fn.Inputs.Zip(call.Arguments, (input, value) => $"{input.Name} = {value}"));
                if (execution.CallTaken[i].Count == 0) continue;
                if (!decisions.TryGetValue(fn.Target, out var index))
                    decisions[fn.Target] = index = OutcomeObligationRule.Decisions.Of(fn, module);
                foreach (var key in execution.CallTaken[i])
                {
                    if (index.Describe(key) is not { } arm) continue;
                    var name = module.Name == located?.Module.Name ? fn.Name : fn.Target;
                    selected.Add((name, arm.What, arm.At));
                }
            }

            if (arguments.Count > 0)
                title += $" ({(hide ? DocRedaction.Placeholder : string.Join(", ", arguments))})";
            else if (!hide && located is { Function: false }
                && CallerRows.RowText(bound, row, new CallSiteSecrets(bound), out _) is { } written)
                title += $" `{written}`";
            var details = string.Join(". ", selected.Distinct().Select(arm =>
                $"{arm.Name} selected {(hide ? DocRedaction.Placeholder : arm.What)} at {arm.At.Line}:{arm.At.Column}"));
            if (!hide && row.Message is { Length: > 0 } reason)
                details = details.Length == 0 ? reason : $"{details}. {reason}";
            var boolean = owners.TryGetValue(row.TargetFunction, out var target) && target.fn.Function?.SuccessType.Head == "Boolean";
            string? Show(string? value) => value is null ? null : hide ? DocRedaction.Placeholder
                : boolean && value is "True" or "False" ? value.ToLowerInvariant() : value;
            var bindings = !hide && row.Trace is { } trace
                ? trace.Bindings.Where(b => !arguments.Contains($"{b.Name} = {b.RenderedValue}")).ToArray() : [];
            examples.Add(row, new FailedExample(title, row with
            {
                Actual = Show(row.Actual),
                Expected = Show(row.Expected),
                Message = details.Length == 0 ? null : details,
                Help = hide ? null : row.Help,
                Trace = bindings.Length == 0 ? null : new ExecutionTrace(bindings, []),
            }));
        }
        return examples;
    }
}
