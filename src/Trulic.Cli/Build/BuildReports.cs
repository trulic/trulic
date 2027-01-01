using Spectre.Console;
using Trulic.Cli.BuildPolicy;
using Trulic.Cli.ReportPolicy;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Trulic.Verification.Mutation;
using BuildProblemKind = Trulic.Verification.VerificationPolicy.BuildProblemKind;
using ClaimKind = Trulic.Verification.VerificationPolicy.ClaimKind;
using ReportKind = Trulic.Cli.CliPolicy.ReportKind;

namespace Trulic.Cli.Build;

internal sealed class BuildReports(IReadOnlyList<ReportRequest> files)
{
    private readonly List<VerificationResult> _rows = [];
    private readonly List<BuildProblem> _problems = [];
    private readonly Dictionary<string, int> _names = new(StringComparer.Ordinal);

    /// <summary>The diagnostics of the build, or null when no report asks for them.</summary>
    public DiagnosticsReport? Diagnostics { get; } =
        files.Any(f => f.Kind is ReportKind.Variants.Diagnostics) ? new DiagnosticsReport() : null;

    private void Add(BuildProblem problem)
    {
        var occurrence = _names.GetValueOrDefault(problem.Name) + 1;
        _names[problem.Name] = occurrence;
        _problems.Add(occurrence == 1 ? problem : problem with { Name = $"{problem.Name} #{occurrence}" });
    }

    public void Error(string name, string file, string? detail = null) =>
        Add(new(name, file, 0, 0, detail ?? name, BuildProblemKind.Error));

    public void Abort(string cause, string file, IReadOnlyList<AttributedDiagnostic> errors,
        IReadOnlyList<ParsedModule>? modules = null)
    {
        var location = errors.Count == 0 ? new SourceLocation(0, 0) : errors[0].Diagnostic.Location;
        var redaction = new DocDiagnosticRedaction(modules ?? []);
        var lines = errors.Select(e =>
        {
            var diagnostic = redaction.ToDocDiagnostic(e.Diagnostic, e.ModuleName, e.SourceFile);
            return $"{diagnostic.Code}: {diagnostic.Message}" + DiagnosticOutput.Location(e.Diagnostic, e.SourceFile);
        });
        Add(new("trulic compile (aborted)", file, location.Line, location.Column,
            $"Build aborted: {cause}.\n" + string.Join("\n", lines), BuildProblemKind.Aborted));
    }

    public void Project(VerifyRun run, IReadOnlyList<AttributedDiagnostic> errors, string configFile,
        FailOn failOn)
    {
        var bound = HirBinder.Bind(run.Modules);
        var redaction = DocDiagnosticRedaction.ForBoundModules(bound);
        var names = run.ModuleFiles.ToLookup(p => p.Value, p => p.Key, ProjectFolders.Comparer);
        var claims = new HashSet<VerificationResult>(ReferenceEqualityComparer.Instance);
        foreach (var item in errors)
        {
            var diagnostic = item.Diagnostic;
            var at = diagnostic.Location;
            var owner = item.Owner;
            if (owner is null && item.ModuleName is not null
                && diagnostic.Code is DiagnosticCodes.MissingHappyPathVerification or DiagnosticCodes.MissingRejectionVerification)
            {
                owner = run.Modules.Where(m => m.Name == item.ModuleName).SelectMany(CheckOwners.Of)
                    .FirstOrDefault(o => o.Location == at)?.Target;
            }
            // The diagnostic explains this claim. Counting both would report one obligation twice.
            if (item.Claim is { } claim) claims.Add(claim);
            Diagnostic(item with { Owner = owner }, redaction, configFile);
        }

        foreach (var result in run.Results)
        {
            var row = redaction.ProtectsImplementation(result.TargetFunction) ? result with
            {
                EntryName = redaction.Entry(result.TargetFunction, result.EntryName, result.Line, result.Column),
            } : result;
            var state = row.State.ToPolicy();
            var route = ReportPolicyFunctions.Route(state, VerificationStatePolicy.ClaimKindOf(row), claims.Contains(result),
                BuildPolicyFunctions.RejectsClaim(failOn, state, row.SampledCases is not null), ReasonOf(row));
            if (route == RowRoute.DiagnosticOnly) continue;
            var module = names[row.SourceFile].FirstOrDefault();
            var hide = HideResult(row, module, redaction, bound);
            var message = hide ? DocRedaction.Placeholder : row.Message;
            if (route == RowRoute.Excluded)
            {
                Add(new(row.EntryName, row.SourceFile, row.Line, row.Column,
                    $"{row.State} excluded by verify.failOn. {message}", BuildProblemKind.Excluded));
                continue;
            }
            if (route == RowRoute.Error)
            {
                Add(new(row.EntryName, row.SourceFile, row.Line, row.Column,
                    $"{row.TargetFunction} ({row.State}): {message}", BuildProblemKind.Error));
                continue;
            }

            _rows.Add(hide ? row with { Message = message, Actual = null, Expected = null } : row);
            if (route == RowRoute.RejectRefused) Reject(row, "refused");
            if (route == RowRoute.RejectSampled) Reject(row, "sampled");
        }
    }

    internal static bool HideResult(VerificationResult row, string? module, DocDiagnosticRedaction redaction,
        IReadOnlyList<BoundModule> bound) =>
        redaction.ProtectsImplementation(row.TargetFunction)
        || redaction.ProtectsResult(module, new SourceLocation(row.Line, row.Column), row.Message, row.Actual, row.Expected,
            DocClaimStatusMap.SubjectRejected(row, bound),
            generated: row.State == VerificationState.Unverified || VerificationStatePolicy.ClaimKindOf(row) != ClaimKind.Verify);

    private static ProblemReason ReasonOf(VerificationResult? row) => row?.Reason switch
    {
        VerificationFailureReason.OperationalResourceFailure => ProblemReason.OperationalResourceFailure,
        VerificationFailureReason.EncoderError => ProblemReason.EncoderError,
        VerificationFailureReason.TimeoutInDischarge => ProblemReason.TimeoutInDischarge,
        VerificationFailureReason.ToolchainDisagreement => ProblemReason.ToolchainDisagreement,
        _ => ProblemReason.Other,
    };

    private void Reject(VerificationResult row, string state) =>
        Add(new($"verify.failOn {state} {row.EntryName}", row.SourceFile, row.Line, row.Column,
            $"verify.failOn rejects a {state} claim on {row.TargetFunction}.", BuildProblemKind.Failure));

    private void Diagnostic(AttributedDiagnostic item, DocDiagnosticRedaction redaction, string configFile)
    {
        var diagnostic = item.Diagnostic;
        var at = diagnostic.Location;
        var name = $"{diagnostic.Code} {item.Owner ?? item.ModuleName ?? item.SourceFile}";
        if (at.Line > 0) name += $" ({at.Line},{at.Column})";
        var message = redaction.ToDocDiagnostic(diagnostic, item.ModuleName, item.SourceFile).Message;
        if (item.Claim is { } claim)
            message = $"{redaction.Entry(claim.TargetFunction, claim.EntryName, claim.Line, claim.Column)} ({claim.State}): {message}";
        var reason = diagnostic.Code switch
        {
            DiagnosticCodes.ToolchainDisagreement => ProblemReason.ToolchainDisagreement,
            DiagnosticCodes.EncoderInternalFailure => ProblemReason.EncoderError,
            _ => ReasonOf(item.Claim),
        };
        Add(new(name, item.SourceFile ?? configFile, at.Line, at.Column, message, ReportPolicyFunctions.Problem(reason)));
    }

    public void Exploration(string name, string file, int line, int column, string detail, bool toolchain) =>
        Add(new(name, file, line, column, detail,
            ReportPolicyFunctions.Problem(toolchain ? ProblemReason.ToolchainDisagreement : ProblemReason.Other)));

    public void Exploration(IReadOnlyList<AttributedDiagnostic> errors, VerifyRun run, string project)
    {
        if (errors.Count == 0) return;
        var redaction = new DocDiagnosticRedaction(run.Modules);
        foreach (var item in errors)
            Diagnostic(item, redaction, project);
    }

    public void Mutation(MutationGateResult mutation, VerifyRun run, string project)
    {
        var redaction = new DocDiagnosticRedaction(run.Modules);
        if (mutation.ErrorDiagnostics is { Count: > 0 } errors)
        {
            foreach (var item in errors)
                Diagnostic(item, redaction, project);
        }
        if (mutation.Failure is { } failure)
            Error("Mutation analysis failed", project, failure);
        if (mutation.SkippedTargets is not { Count: > 0 } targets) return;
        foreach (var row in MutationBaseline.SkippedRowsOf(run).DistinctBy(r => r.TargetFunction))
            if (targets.Contains(row.TargetFunction))
                Add(new($"Mutation skipped {row.TargetFunction}", row.SourceFile, row.Line, row.Column,
                    $"Mutation analysis skipped because {redaction.Entry(row.TargetFunction, row.EntryName, row.Line, row.Column)} was {row.State}.", BuildProblemKind.Failure));
    }

    internal Action<string>? ReportWriteFailure { get; set; }

    public int Write(string? protectedRoot = null)
    {
        var written = new List<ReportRequest>();
        foreach (var file in files)
        {
            if (protectedRoot is not null && ProjectFolders.IsAtOrBelow(protectedRoot, ProjectFolders.CanonicalOrParent(file.Path)))
                continue;
            if (TryWrite(file)) written.Add(file);
        }
        // A later destination can fail after its sibling has already published a pass.
        if (protectedRoot is null && written.Count != files.Count)
            foreach (var file in written) TryWrite(file);
        return files.Count - written.Count;
    }

    private bool TryWrite(ReportRequest file)
    {
        try
        {
            var (format, content) = file.Kind switch
            {
                ReportKind.Variants.Trx => ("TRX", TrxExporter.ToTrx(_rows, _problems)),
                ReportKind.Variants.Junit => ("JUnit XML", JUnitExporter.ToJUnitXml(_rows, _problems)),
                ReportKind.Variants.Diagnostics => ("Diagnostics", Diagnostics!.ToJson()),
                _ => throw new ArgumentOutOfRangeException(nameof(file), file.Name, null),
            };
            Directory.CreateDirectory(Path.GetDirectoryName(file.Path)!);
            using (var output = new StreamWriter(file.Path))
                output.Write(content);
            AnsiConsole.MarkupLine($"[dim]{format} written:[/] {Markup.Escape(file.Path)}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            ReportWriteFailure?.Invoke($"Cannot write {file.Name}. Check the report path and permissions.");
            Error($"Cannot write {file.Name}", file.Path);
            AnsiConsole.MarkupLine($"[red]Cannot write {file.Name}:[/] {Markup.Escape(ex.Message)}");
            return false;
        }
    }
}
