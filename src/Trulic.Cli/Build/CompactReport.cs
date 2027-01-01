using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli.BuildPolicy;
using Trulic.Cli.Output;
using Trulic.Cli.ReportPolicy;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Verification;
using Trulic.Verification.Coverage;
using Trulic.Verification.Smt;

namespace Trulic.Cli.Build;

public abstract class DiagnosticSettings : CommandSettings
{
    [CommandOption("--compact"), Description("Print findings, repeat commands and totals without progress")]
    public bool Compact { get; init; }

    [CommandOption("--json"), Description("Print one versioned JSON report without progress")]
    public bool Json { get; init; }

    internal CompactReport? Output { get; private set; }

    internal CompactReport? Begin(string command) =>
        Output = Json || Compact ? new CompactReport(command, Json) : null;
}

internal sealed class CompactReport : IDisposable
{
    private sealed record Repeat(string[] Arguments, string Scope)
    {
        public string Command { get; } = "trulic";
    }

    private sealed record Finding(string Kind, string Severity, string Message,
        string? Code = null, string? File = null, int? Line = null, int? Column = null, int? Length = null,
        string? Rule = null, int? Row = null, string? State = null, string? Expected = null, string? Actual = null,
        string[]? DecisionIds = null, Repeat? Rerun = null, string? Unavailable = null);

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _command;
    private readonly bool _json;
    private readonly IAnsiConsole _console = AnsiConsole.Console;
    private readonly List<Finding> _findings = [];
    private readonly Dictionary<VerificationState, int> _counts = [];
    private int _reused;
    private int _skipped;
    private int _sampled;
    private string? _replay;
    private string? _target;
    private string _prefix = "";
    private string _root = CommandInput.StartDirectory;
    private IReadOnlyList<string> _omitted = [];
    private readonly Dictionary<string, IReadOnlyList<string>> _memberOmissions = [];
    private bool _executed;
    internal int Outside { get; set; }
    internal DiagnosticsReport Diagnostics { get; set; } = new();

    internal CompactReport(string command, bool json)
    {
        _command = command;
        _json = json;
        // The build also writes progress and CI annotations through Spectre. Only the report owns stdout.
        AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(TextWriter.Null) });
    }

    public void Dispose() => AnsiConsole.Console = _console;

    internal void Error(string message) => _findings.Add(new("command", "error", message,
        Unavailable: "Correct the request before you repeat it."));

    internal void Replayed(string status, string? target) => (_replay, _target) = (status, target);

    internal void Check(FocusedCheckResult check, string root, TrulicProjectConfig config)
    {
        _root = root;
        Outside += check.UnselectedExampleCount;
        _executed |= check.FreshResults.Count + check.ReusedResults.Count > 0;
        if (_prefix.Length == 0) _omitted = check.OmittedChecks;
        else _memberOmissions[_prefix[..^1]] = check.OmittedChecks;
        if (check.SelectionErrorKind != SelectionErrorKind.None && !check.StoppedBySourceErrors)
            Error($"Cannot select examples ({check.SelectionErrorKind}).");
        if (check.ModuleDiagnostics.Count > 0)
            Diagnostics.Analyzed(new VerifyRun([], [])
            {
                Analysis = check.Analysis, Modules = check.Modules, ModulePaths = check.ModulePaths,
                ReferenceModules = check.ReferenceModules, ModuleDiagnostics = check.ModuleDiagnostics, Config = config,
            }, check.Sources, null);
        var rules = CliPolicyAdapter.FailureRules(config);
        foreach (var row in check.FreshResults)
            Result(row, check.Analysis, rules, check.FreshFailures.GetValueOrDefault(row),
                check.WithheldFresh.ContainsKey(row) || check.ProtectedFreshKeys.Contains(VerifyRun.ClaimKey(row.TargetFunction, row.EntryName)));
        _reused += check.ReusedResults.Count;
        foreach (var entry in check.ReusedResults)
            Result(FocusedCheck.ToMinimalResult(entry), check.Analysis, rules, null, entry.IsProtected, entry.SelectedSites);
    }

    internal void Build(VerifyRun run, string root, TrulicProjectConfig config,
        Dictionary<VerificationResult, FailedExample> failures, Dictionary<VerificationResult, VerificationResult> withheld)
    {
        _root = root;
        _skipped += run.SkippedClaims.Count;
        var rules = CliPolicyAdapter.FailureRules(config);
        var bound = run.Analysis?.Hir ?? [];
        DocDiagnosticRedaction? disclosure = null;
        foreach (var row in run.Results)
        {
            var hidden = row.State != VerificationState.Verified
                && (withheld.ContainsKey(row) || BuildReports.HideResult(row,
                    run.ModuleFiles.FirstOrDefault(pair => ProjectFolders.SamePath(pair.Value, row.SourceFile)).Key,
                    disclosure ??= DocDiagnosticRedaction.ForBoundModules(bound), bound));
            Result(row, run.Analysis, rules, failures.GetValueOrDefault(row), hidden);
        }
    }

    internal void Mutation(MutationGateResult mutation)
    {
        if (mutation.SkippedTargets is { Count: > 0 } skipped)
            _findings.Add(new("mutation", "error", $"Failed or unverified rows prevented mutation analysis of {skipped.Count} declaration(s).",
                Rerun: FullBuild));
        if (mutation.Failure is not null)
            _findings.Add(new("mutation", "error", "Mutation analysis failed. Check mutation-baseline.json and the project settings.",
                Rerun: FullBuild));
    }

    internal void Member(string? folder) => _prefix = folder is null ? "" : folder + "/";

    private string? Relative(string? path) => ResultOutput.Relative(_root, path)?.Replace('\\', '/');

    private string[] Decisions(AnalysisResult? analysis, string rule, SyntaxNode? block, SyntaxNode? row,
        int[]? selectedSites = null, SyntaxNode? transition = null)
    {
        var selected = block is null || selectedSites is not { Length: > 0 } ? null
            : FailedExample.DecisionSites(block).Where((_, i) => selectedSites.Contains(i)).ToHashSet();
        return [.. (analysis?.Decisions.Entries ?? []).Where(d => !d.Restricted && d.Targets.Any(t =>
            t.Module + "." + t.Declaration == rule && Applies(t.Owner, block, row, selected, transition)))
            .Select(d => _prefix + DocSystemBuilder.DecisionId(d))];
    }

    private static bool Applies(SyntaxNode owner, SyntaxNode? block, SyntaxNode? row,
        HashSet<SyntaxNode>? selected, SyntaxNode? transition)
    {
        if (owner == row || owner == block) return true;
        if (owner.Kind is SyntaxKind.VerifyBlock or SyntaxKind.VerifyRow or SyntaxKind.VerifyForallBlock or SyntaxKind.ExampleBlock)
            return false;
        var command = owner.Kind == SyntaxKind.Transition ? owner : owner.FirstAncestor(SyntaxKind.Transition);
        if (command is not null) return command == transition;
        if (owner.Kind is SyntaxKind.IfStatement or SyntaxKind.ElseClause)
            return owner.ChildNode(SyntaxKind.Block) is { } branch && selected?.Contains(branch) == true;
        if (owner.Kind is SyntaxKind.LetStatement or SyntaxKind.ReturnStatement or SyntaxKind.RejectStatement
            && selected?.Contains(owner) != true)
            return false;
        for (var node = owner; node is not null; node = node.Parent)
            if (FailedExample.IsBranch(node) && selected?.Contains(node) != true)
                return false;
        return true;
    }

    private static SyntaxNode? ClaimAt(AnalysisResult? analysis, string rule, SourceLocation location) =>
        analysis?.Hir.Where(m => rule.StartsWith(m.Name + ".", StringComparison.Ordinal))
            .SelectMany(m => m.Declarations.Where(d => m.Name + "." + d.Name == rule))
            .SelectMany(HirWalk.DescendantsAndSelf).OfType<BoundForall>()
            .FirstOrDefault(c => c.Location == location)?.Syntax;

    private void Result(VerificationResult result, AnalysisResult? analysis, FailOn rules,
        FailedExample? failure, bool hidden, int[]? cachedSites = null)
    {
        var state = result.State;
        _counts[state] = _counts.GetValueOrDefault(state) + 1;
        var policyState = state.ToPolicy();
        var rejected = BuildPolicyFunctions.RejectsClaim(rules, policyState, result.SampledCases is not null);
        if (state == VerificationState.Verified)
        {
            if (result.SampledCases is null) return;
            _sampled++;
            if (rejected)
                _findings.Add(new("claim", "error", "The project requires more than a sample.", Rule: result.TargetFunction,
                    File: Relative(result.SourceFile), Line: result.Line, Column: result.Column, State: "sampled", Rerun: FullBuild));
            return;
        }

        var rule = CheckOwners.DeclarationTarget(result.TargetFunction);
        var example = ReportPolicyFunctions.Example(_command == "check", VerificationStatePolicy.ClaimKindOf(result));
        var at = example ? CallerRows.Locate(analysis?.Hir ?? [], result) : null;
        var block = VerificationStatePolicy.IsForall(result)
            ? ClaimAt(analysis, rule, new(result.Line, result.Column)) : at?.Block.Syntax;
        var transition = at is { TransitionRows: true } step
            ? BoundTransitionOwner.Of(step.Module).FirstOrDefault(o => o.Host == rule)?.Block.EntryCalledBy(step.Row)?.Syntax
            : null;
        var shown = failure?.Display ?? result;
        hidden |= analysis is null || shown.Expected == DocRedaction.Placeholder || shown.Actual == DocRedaction.Placeholder;
        var name = state.ToString().ToLowerInvariant();
        var severity = ReportPolicyFunctions.Severity(policyState, example, rejected);
        var line = result.Line.ToString(CultureInfo.InvariantCulture);
        var scope = ReportPolicyFunctions.Repeat(hidden, example, at is not null, _prefix.Length > 0,
            analysis?.Modules.Any(m => m.Name == rule) == true);
        Repeat? rerun = scope switch
        {
            RepeatScope.Hidden => null,
            RepeatScope.Build => FullBuild,
            RepeatScope.AllExamples => new(["check", "--all", "--fresh"], "all examples because the rule has no unique row"),
            RepeatScope.WorkspaceLine => new(["check", "--all", "--line", line, "--fresh"], "all workspace examples on this line"),
            RepeatScope.ProjectLine => new(["check", "--all", "--line", line, "--fresh"], "all project examples on this line"),
            RepeatScope.RuleLine => new(["check", rule, "--line", line, "--fresh"], "all examples of this rule on this line"),
            _ => throw new InvalidOperationException(),
        };
        _findings.Add(new(example ? "example" : "claim", severity,
            hidden ? "Evidence withheld." : shown.Message ?? name, File: Relative(result.SourceFile),
            Line: result.Line, Column: result.Column, Length: hidden ? null : at?.Row.Syntax.Span.Length ?? block?.Span.Length,
            Rule: rule, Row: !hidden && at is { } location ? location.Block.Rows.IndexOf(location.Row) + 1 : null,
            State: name, Expected: hidden ? null : shown.Expected, Actual: hidden ? null : shown.Actual,
            DecisionIds: hidden ? null : Decisions(analysis, rule, block, at?.Row.Syntax, failure?.SelectedSites ?? cachedSites, transition),
            Rerun: rerun, Unavailable: hidden ? "The evidence is protected." : null));
    }

    private static readonly Repeat FullBuild = new(["compile"], "full build with project settings");

    internal void Exploration(VerifyRun run, ExplorationCheck check, string? file)
    {
        var replay = ReportPolicyFunctions.ReplayOf(check.Search.Withheld, file is not null);
        var hidden = replay == ReplayCase.Protected;
        var message = hidden ? "Evidence withheld." : check.Witness is { } witness
            ? ProjectExploration.Failure(witness) ?? "Exploration failed." : "Exploration failed.";
        _findings.Add(new("exploration", "error", message, Rule: check.Target,
            File: hidden ? null : Relative(run.ModuleFiles[check.Target[..check.Target.LastIndexOf('.')]]),
            Line: hidden ? null : check.Location.Line, Column: hidden ? null : check.Location.Column,
            DecisionIds: hidden ? null : Decisions(run.Analysis, check.Target,
                check.Assertion is null ? null : ClaimAt(run.Analysis, check.Target, check.Location), null),
            Rerun: replay == ReplayCase.Saved ? new(["compile", "replay", file!], "reproduce the saved failure") : null,
            Unavailable: replay switch
            {
                ReplayCase.Protected => "The case is protected.",
                ReplayCase.Missing => "No replay case was saved.",
                _ => null,
            }));
    }

    internal void Discovery(IEnumerable<string> faults)
    {
        foreach (var fault in faults)
            _findings.Add(new("command", "warning", fault, Unavailable: "Report the fault with the source of the rule."));
    }

    internal int Write(int exit)
    {
        var repeat = ReportPolicyFunctions.DiagnosticRepeat(_command == "check", _executed) switch
        {
            DiagnosticScope.Build => FullBuild,
            DiagnosticScope.Examples => new Repeat(["check", "--all", "--fresh"], "all examples and source checks"),
            DiagnosticScope.Source => new Repeat(["check", "--errors-only"], "source errors only"),
            _ => throw new InvalidOperationException(),
        };
        foreach (var d in Diagnostics.Findings())
            _findings.Add(new("diagnostic", d.Severity, d.Message, d.Code, d.File, d.Line, d.Column, d.Length, d.Rule,
                Rerun: d.Hidden ? null : repeat,
                Unavailable: d.Hidden ? "The diagnostic is protected." : null));
        var result = ReportPolicyFunctions.Verdict(exit, _replay is null ? default : Trulic.Runtime.Option.Some(_replay));
        if (result == "failed" && !_findings.Any(f => f.Severity == "error"))
            Error("The command could not finish. Check the project and command options.");
        var totals = new
        {
            errors = _findings.Count(f => f.Severity == "error"),
            warnings = _findings.Count(f => f.Severity == "warning"),
            info = _findings.Count(f => f.Severity == "info"),
            verified = _counts.GetValueOrDefault(VerificationState.Verified),
            failed = _counts.GetValueOrDefault(VerificationState.Failed),
            unverified = _counts.GetValueOrDefault(VerificationState.Unverified),
            refused = _counts.GetValueOrDefault(VerificationState.Refused),
            sampled = _sampled, skipped = _skipped,
            fresh = _command == "check" ? _counts.Values.Sum() - _reused : 0, reused = _reused, outside = Outside,
            explorationFailures = _findings.Count(f => f.Kind == "exploration"),
        };
        void Line(string text) => CliOutput.WriteUnwrapped(_console, text);
        if (_json)
            Line(JsonSerializer.Serialize(new
            {
                schemaVersion = "1.0", command = _command, result, exitCode = exit, rule = _target,
                totals, omitted = _omitted, memberOmissions = _memberOmissions.Count > 0 ? _memberOmissions : null,
                findings = _findings,
            }, Options));
        else
        {
            foreach (var f in _findings)
            {
                var location = DiagnosticOutput.Position(f.File, f.Line ?? 0, f.Column ?? 0);
                var title = string.Join(" ", new[] { f.Severity, f.Code ?? f.Kind, location, f.Rule,
                    f.Row is null ? null : $"row {f.Row}", f.State }.Where(s => !string.IsNullOrEmpty(s)));
                Line(f.Message == f.State ? title : $"{title} — {f.Message}");
                if (f.Expected is not null || f.Actual is not null) Line($"  Expected {f.Expected ?? "?"}, actual {f.Actual ?? "?"}");
                if (f.DecisionIds is { Length: > 0 }) Line("  Decisions: " + string.Join(", ", f.DecisionIds));
                if (f.Rerun is { } rerun)
                    Line($"  Repeat ({rerun.Scope}): {rerun.Command} {string.Join(" ", rerun.Arguments.Select(Quote))}");
                else Line($"  No repeat command. {f.Unavailable}");
            }
            if (_omitted.Count > 0) Line("Omitted: " + string.Join(", ", _omitted));
            foreach (var (member, omitted) in _memberOmissions)
                Line($"Omitted in {member}: " + string.Join(", ", omitted));
            var summary = $"{_command} {result}{(_target is null ? "" : " " + _target)} (exit {exit})";
            if (_replay is null)
            {
                summary += $" errors={totals.errors} warnings={totals.warnings} info={totals.info}"
                    + $" verified={totals.verified} failed={totals.failed} unverified={totals.unverified} refused={totals.refused}";
                summary += _command == "check"
                    ? $" fresh={totals.fresh} reused={totals.reused} outside={totals.outside}"
                    : $" sampled={totals.sampled} skipped={totals.skipped} explorationFailures={totals.explorationFailures}";
            }
            Line(summary);
        }
        return exit;
    }

    private static string Quote(string value) => value.All(c => char.IsAsciiLetterOrDigit(c) || "-_./".Contains(c))
        ? value : "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}
