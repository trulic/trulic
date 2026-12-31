using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Verification.Coverage;

namespace Trulic.Verification;

internal sealed record FailedExample(string Title, VerificationResult Display, bool HidesValues)
{
    // The logical rule can stay the same when source locations and decision markers change.
    internal int[]? SelectedSites { get; init; }

    internal static bool IsBranch(SyntaxNode node) =>
        node.Kind is SyntaxKind.MatchArm or SyntaxKind.TableRow
        || node.Kind == SyntaxKind.Block && node.Parent?.Kind is SyntaxKind.IfStatement or SyntaxKind.ElseClause;

    internal static IEnumerable<SyntaxNode> DecisionSites(SyntaxNode block) =>
        block.Parent?.DescendantNodes().Where(n => IsBranch(n)
            || n.Kind is SyntaxKind.LetStatement or SyntaxKind.ReturnStatement or SyntaxKind.RejectStatement) ?? [];

    private static void RecordSites(SyntaxNode block, HashSet<SourceLocation> branches, int lastLine, HashSet<int> selected)
    {
        // Several returns can share a line. Only the first on the observed path can end this call.
        foreach (var (index, node) in DecisionSites(block).Index())
        {
            if (IsBranch(node))
            {
                if (branches.Contains(node.Location)) selected.Add(index);
                continue;
            }
            if (node.Kind == SyntaxKind.LetStatement)
            {
                if (node.Location.Line <= lastLine) selected.Add(index);
                continue;
            }
            if (lastLine != node.Location.Line) continue;
            var parent = node.Parent;
            while (parent is not null && (!IsBranch(parent) || branches.Contains(parent.Location)))
                parent = parent.Parent;
            if (parent is not null) continue;
            selected.Add(index);
            lastLine = 0;
        }
    }

    internal static string Label(IReadOnlyList<BoundModule> modules, VerificationResult row)
    {
        var name = CheckOwners.LocalTarget(CheckOwners.DeclarationTarget(row.TargetFunction));
        return CallerRows.Locate(modules, row) is { } at
            ? $"{name} \"{ShownText.Visible(at.Block.Name)}\" row {at.Block.Rows.IndexOf(at.Row) + 1}"
            : $"{name} row";
    }

    internal static Dictionary<VerificationResult, FailedExample> Describe(
        IReadOnlyList<ParsedModule> modules, IReadOnlyList<VerificationResult> results,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> sites,
        IReadOnlyList<BoundModule>? prebound = null)
    {
        var examples = new Dictionary<VerificationResult, FailedExample>(ReferenceEqualityComparer.Instance);
        var failures = results.Where(r => r.State == VerificationState.Failed && RowOutcomes.Ran(r)).ToList();
        if (failures.Count == 0) return examples;

        var bound = HirBinder.ReuseOrBind(modules, prebound);
        var redaction = DocDiagnosticRedaction.ForBoundModules(bound);
        var owners = bound.SelectMany(module => BoundCheckOwner.Of(module).Select(fn => (module, fn)))
            .GroupBy(pair => pair.fn.Target, StringComparer.Ordinal).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
        var decisions = new Dictionary<string, OutcomeObligationRule.Decisions>(StringComparer.Ordinal);
        foreach (var execution in RowOutcomes.Of(failures, sites))
        {
            var row = execution.Row;
            var located = CallerRows.Locate(bound, row);
            var hide = located is null || redaction.ProtectsImplementation(row.TargetFunction)
                || redaction.ProtectsResult(located.Value.Module.Name,
                    new SourceLocation(row.Line, row.Column), row.Message, row.Actual, row.Expected,
                    DocClaimStatusMap.SubjectRejected(row, bound));
            var title = redaction.Entry(row.TargetFunction, Label(bound, row), row.Line, row.Column);
            var selected = new List<(string Name, string What, SourceLocation At)>();
            var calls = row.Calls ?? [];
            var subject = TrulicCoverage.SubjectCalls(row);
            var insideProtectedCall = new bool[calls.Count];
            var arguments = new List<string>();
            var branches = new HashSet<SourceLocation>();
            var selectedSites = new HashSet<int>();
            for (var i = 0; i < calls.Count; i++)
            {
                var call = calls[i];
                insideProtectedCall[i] = redaction.ProtectsImplementation(call.Function)
                    || call.Parent >= 0 && call.Parent < i && insideProtectedCall[call.Parent];
                if (!owners.TryGetValue(call.Function, out var owner)) continue;
                var (module, fn) = owner;
                hide |= redaction.ProtectsResult(module.Name, fn.Location, null, call.Result, null)
                    || call.Arguments.Any(arg => redaction.ProtectsResult(null, fn.Location, arg, null, null));
                if (!subject[i] || insideProtectedCall[i]) continue;
                if (row.Subject?.From == i && call.Function == row.TargetFunction
                    && fn.Inputs.Length == call.Arguments.Count)
                    arguments.AddRange(fn.Inputs.Zip(call.Arguments, (input, value) => $"{input.Name} = {ShownText.Value(value)}"));
                branches.Clear();
                foreach (var key in execution.CallTaken[i])
                {
                    if (!decisions.TryGetValue(fn.Target, out var index))
                        decisions[fn.Target] = index = OutcomeObligationRule.Decisions.Of(fn, module, redaction);
                    if (index.Describe(key) is not { } arm) continue;
                    var name = module.Name == located?.Module.Name ? fn.Name : fn.Target;
                    selected.Add((name, arm.What, arm.At));
                    branches.Add(arm.At);
                }
                if (!hide && call.Function == row.TargetFunction && located is { } location)
                    RecordSites(location.Block.Syntax, branches, call.LastLine, selectedSites);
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
            if (!hide && row.Actual is { } same && same == row.Expected && same.Contains("<redacted", StringComparison.Ordinal))
                details = (details.Length == 0 ? "" : details + ". ") + "The two differ in a value that a tag hides from their text";
            if (located is { TransitionRows: true } step)
            {
                var index = step.Block.Rows.IndexOf(step.Row);
                var first = index;
                while (first > 0 && step.Block.Rows[first].ContinuesHistory) first--;
                if (index != first || index + 1 < step.Block.Rows.Length && step.Block.Rows[index + 1].ContinuesHistory)
                {
                    var history = new List<string>();
                    for (var i = first; i <= index; i++)
                    {
                        var item = step.Block.Rows[i];
                        var outcome = results.FirstOrDefault(r => r.TargetFunction == row.TargetFunction
                            && r.Line == item.Location.Line && r.Column == item.Location.Column && RowOutcomes.Ran(r));
                        var name = item.Query ?? item.CalledTransition ?? "facts";
                        var state = outcome?.State.ToString().ToLowerInvariant() ?? "no result";
                        history.Add($"Step {i - first + 1} · {name} · {state} (line {item.Location.Line})");
                    }
                    if (details.Length > 0) history.Add(details);
                    details = string.Join("\n", history);
                }
            }
            string? Show(string? value) => value is null ? null : hide ? DocRedaction.Placeholder : ShownText.Value(value);
            // Trace bindings mix local values from every call without their owners.
            var bindings = !hide && !insideProtectedCall.Contains(true)
                && row.Trace is { } trace
                ? trace.Bindings.Select(b => b with { RenderedValue = ShownText.Value(b.RenderedValue) })
                    .Where(b => b.Tags.Count > 0 || !arguments.Contains($"{b.Name} = {b.RenderedValue}")).ToArray() : [];
            examples.Add(row, new FailedExample(title, row with
            {
                Actual = Show(row.Actual),
                Expected = Show(row.Expected),
                Message = details.Length == 0 ? null : details,
                Help = hide ? null : row.Help,
                Trace = bindings.Length == 0 ? null : new ExecutionTrace(bindings, []),
            }, HidesValues: hide)
            {
                SelectedSites = hide || selectedSites.Count == 0 ? null : [.. selectedSites],
            });
        }
        return examples;
    }

    /// <summary>The console and editor display of each <c>forall</c> or module claim, and each unverified row, whose
    /// declaration a protected value decides (<see cref="DocRedaction.ProtectsEvidence"/>). A claim's texts keep their
    /// lead and lose their inputs (<see cref="WithholdInputs"/>). A row's text is what its run threw, which can quote a
    /// value anywhere, so it is withheld whole. The verdict and location stay.</summary>
    internal static Dictionary<VerificationResult, VerificationResult> WithheldClaims(
        IReadOnlyList<ParsedModule> modules, IReadOnlyList<VerificationResult> results,
        IReadOnlyList<BoundModule>? prebound = null)
    {
        var withheld = new Dictionary<VerificationResult, VerificationResult>(ReferenceEqualityComparer.Instance);
        var claims = results.Where(r => (VerificationStatePolicy.ClaimKindOf(r) != VerificationPolicy.ClaimKind.Verify
                || r.State == VerificationState.Unverified)
            && ((r.Message ?? r.Actual ?? r.Expected ?? r.Help ?? r.CrossCheck?.Detail) is not null || r.Trace is not null)).ToList();
        if (claims.Count == 0) return withheld;

        var bound = HirBinder.ReuseOrBind(modules, prebound);
        var redaction = DocDiagnosticRedaction.ForBoundModules(bound);
        foreach (var claim in claims)
        {
            var target = CheckOwners.DeclarationTarget(claim.TargetFunction);
            var module = bound.Select(m => m.Name).Where(name => target.StartsWith(name + ".", StringComparison.Ordinal))
                .MaxBy(name => name.Length);
            if (!redaction.ProtectsResult(module, new SourceLocation(claim.Line, claim.Column), claim.Message, claim.Actual, claim.Expected, generated: true))
                continue;

            // A sample's position can identify its input. An undecided fallback starts with the solver's refusal.
            var check = claim.CrossCheck;
            var hideMessage = VerificationStatePolicy.ClaimKindOf(claim) == VerificationPolicy.ClaimKind.Verify
                || claim.SampledCases is not null && claim.State == VerificationState.Failed
                || claim.Sample is not null && check is not null && claim.Message == check.Detail;
            withheld.Add(claim, claim with
            {
                Message = hideMessage && claim.Message is not null ? DocRedaction.Placeholder : WithholdInputs(claim.Message),
                Actual = claim.Actual is null ? null : DocRedaction.Placeholder,
                Expected = claim.Expected is null ? null : DocRedaction.Placeholder,
                Help = null,
                Trace = null,
                CrossCheck = check is null ? null : check with
                {
                    Detail = claim.Sample is not null ? DocRedaction.Placeholder : WithholdInputs(check.Detail)!,
                },
            });
        }
        return withheld;
    }

    /// <summary>The diagnostic of a withheld claim, with the claim texts it quotes in their withheld form.</summary>
    internal static Diagnostic WithholdIn(Diagnostic diagnostic, VerificationResult claim, VerificationResult shown)
    {
        var message = diagnostic.Message;
        if (claim.Message is { Length: > 0 } text) message = message.Replace(text, shown.Message, StringComparison.Ordinal);
        if (claim.CrossCheck?.Detail is { Length: > 0 } detail)
            message = message.Replace(detail, shown.CrossCheck!.Detail, StringComparison.Ordinal);
        var help = claim.Help is { Length: > 0 } hint && diagnostic.Help?.Contains(hint, StringComparison.Ordinal) == true
            ? null : diagnostic.Help;
        return diagnostic with { Message = message, Help = help };
    }

    /// <summary>A claim text names its inputs after its first <c>": "</c>, as in
    /// <c>assertion row 1 (line 18) is falsifiable — counter-example: n = 5</c>. A producer of claim text keeps
    /// to this form, so that the lead stays readable when <see cref="WithheldClaims"/> drops the inputs. A text
    /// without <c>": "</c> is withheld whole.</summary>
    internal static string? WithholdInputs(string? text) =>
        text?.IndexOf(": ", StringComparison.Ordinal) is >= 0 and var at ? text[..(at + 2)] + DocRedaction.Placeholder
        : text is null ? null : DocRedaction.Placeholder;
}
