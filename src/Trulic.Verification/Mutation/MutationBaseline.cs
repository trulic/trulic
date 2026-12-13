using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Runtime;
using Trulic.Verification.Coverage;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Verification.Mutation;

internal sealed record MutationBaselineRejection(string Reason, IReadOnlyList<string> Offenders)
{
    public override string ToString() =>
        Offenders.Count == 0 ? Reason : $"{Reason}: {string.Join("; ", Offenders)}";
}

internal sealed class MutationBaseline
{
    private MutationBaseline(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        IReadOnlyList<string> absolutePaths,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        string? configDirectory,
        IReadOnlyList<VerificationResult> results,
        IReadOnlyList<VerificationResult> oracleRows,
        int refusedVerifyRowCount,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables,
        IReadOnlyList<VerificationResult> skippedRows)
    {
        SkippedRows = skippedRows;
        SkippedTargets = skippedRows.Select(row => row.TargetFunction).ToHashSet(StringComparer.Ordinal);
        SkippedDeclarations = SkippedTargets.Select(CheckOwners.DeclarationTarget).ToHashSet(StringComparer.Ordinal);
        Modules = modules;
        ModulePaths = modulePaths;
        AbsolutePaths = absolutePaths;
        Config = config;
        ConfigDirectory = configDirectory;
        Results = results;
        OracleRows = oracleRows;
        RefusedVerifyRowCount = refusedVerifyRowCount;
        BranchTables = branchTables;
        _targetHashes = new Lazy<IReadOnlyDictionary<string, ulong>>(
            () => LogicHasher.ComputeTargetHashes(Modules));
    }

    public IReadOnlySet<string> SkippedTargets { get; }

    public IReadOnlyList<VerificationResult> SkippedRows { get; }

    public IReadOnlySet<string> SkippedDeclarations { get; }

    public IReadOnlyDictionary<string, IReadOnlySet<OutcomeKey>> UntakenOutcomes { get; private init; } =
        new Dictionary<string, IReadOnlySet<OutcomeKey>>(StringComparer.Ordinal);

    private readonly Lazy<IReadOnlyDictionary<string, ulong>> _targetHashes;

    public IReadOnlyDictionary<string, ulong> TargetHashes => _targetHashes.Value;

    public IReadOnlyList<ModuleDecl> Modules { get; }

    /// <summary>The parsed text of each module, by module name, when the run kept it.</summary>
    public IReadOnlyDictionary<string, SourceModule> Sources { get; private init; } = new Dictionary<string, SourceModule>();

    /// <summary>The parsed text of <paramref name="module"/>, or null.</summary>
    public SourceModule? SourceOf(ModuleDecl module) => Sources.TryGetValue(module.Name, out var source) ? source : null;

    public IReadOnlyList<string> ModulePaths { get; }

    public IReadOnlyList<string> AbsolutePaths { get; }

    public Trulic.Compiler.Config.TrulicProjectConfig? Config { get; }

    public string? ConfigDirectory { get; }

    /// <summary>The modules of referenced projects (ADR-0050). A variant changes none of them, and their
    /// diagnostics are their own compile's, so no variant analysis is judged by them.</summary>
    public IReadOnlySet<string> ReferenceModules { get; private init; } = new HashSet<string>();

    /// <summary>The diagnostics of <paramref name="analysis"/> that judge a variant: not a reference module's.</summary>
    public IReadOnlyList<CompilerDiagnostic> Judging(AnalysisResult analysis) =>
        ReferenceModules.Count == 0 ? analysis.Diagnostics : Judging(analysis.ModuleDiagnostics);

    public IReadOnlyList<CompilerDiagnostic> Judging(IReadOnlyList<ModuleDiagnostic> diagnostics) =>
        [.. diagnostics
            .Where(md => md.ModuleName is null || !ReferenceModules.Contains(md.ModuleName))
            .Select(md => md.Diagnostic)];

    public IReadOnlyList<VerificationResult> Results { get; }

    public IReadOnlyList<VerificationResult> OracleRows { get; }

    public int EffectiveOracleSize => OracleRows.Count;

    public int RefusedVerifyRowCount { get; }

    public IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> BranchTables { get; }

    public static Result<MutationBaseline, MutationBaselineRejection> Run(
        IReadOnlyList<string> filePaths,
        Trulic.Compiler.Config.TrulicProjectConfig? config = null,
        string? configDirectory = null,
        System.Threading.CancellationToken cancellationToken = default)
    {
        var run = VerifyRunner.RunFiles(filePaths, cacheRoot: null, config, configDirectory, cancellationToken);
        return From(run, config, configDirectory);
    }

    public static Result<MutationBaseline, MutationBaselineRejection> From(
        VerifyRun run,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        string? configDirectory = null,
        bool skipFailedDeclarations = false)
    {
        ArgumentNullException.ThrowIfNull(run);
        // A referenced project's modules emit under its own namespace prefix, as the run emitted them.
        if (config is not null && run.Config?.ReferencePrefixes is { } prefixes)
            config = config with { ReferencePrefixes = prefixes };

        var diagnostics = config is null
            ? run.Diagnostics
            : Trulic.Compiler.Config.TrulicProjectConfigLoader.ApplyOverrides(run.Diagnostics, config);
        var errorDiagnostics = diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                && d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.UntakenOutcome)
            .Select(Render)
            .ToList();
        if (errorDiagnostics.Count > 0)
        {
            return Result.Error<MutationBaseline, MutationBaselineRejection>(
                new MutationBaselineRejection("baseline run has error diagnostics", errorDiagnostics));
        }

        var verifyRows = VerifyRows(run);
        var notGreen = NotGreen(verifyRows).Select(r => $"{r.EntryName} [{r.State}]").ToList();
        var skippedRows = skipFailedDeclarations
            ? NotGreen(verifyRows).ToList()
            : new List<VerificationResult>();
        if (!skipFailedDeclarations && notGreen.Count > 0)
        {
            return Result.Error<MutationBaseline, MutationBaselineRejection>(
                new MutationBaselineRejection("baseline verify rows are not green", notGreen));
        }

        if (run.Modules.Count == 0)
        {
            return Result.Error<MutationBaseline, MutationBaselineRejection>(
                new MutationBaselineRejection("baseline run carries no modules", Array.Empty<string>()));
        }

        var oracle = verifyRows.Where(r => r.State == VerificationState.Verified).ToList();
        var refused = verifyRows.Count(r => r.State == VerificationState.Refused);
        var absolute = run.ModulePaths.Select(Internal.VerificationPipeline.ResolveSourcePath).ToList();

        return Result.Ok<MutationBaseline, MutationBaselineRejection>(new MutationBaseline(
            run.Modules, run.ModulePaths, absolute, config, configDirectory,
            run.Results, oracle, refused, run.BranchTables, skippedRows)
        {
            UntakenOutcomes = NamesUntakenOutcomes(config) ? run.UntakenOutcomes : NoOutcomes,
            ReferenceModules = run.ReferenceModules,
            Sources = run.Sources,
        });
    }

    private static readonly IReadOnlyDictionary<string, IReadOnlySet<OutcomeKey>> NoOutcomes =
        new Dictionary<string, IReadOnlySet<OutcomeKey>>(StringComparer.Ordinal);

    private static bool NamesUntakenOutcomes(Trulic.Compiler.Config.TrulicProjectConfig? config) =>
        config is null
        || Trulic.Compiler.Config.TrulicProjectConfigLoader.TryApplyOverride(
            new CompilerDiagnostic(
                Trulic.Compiler.Diagnostics.DiagnosticCodes.UntakenOutcome, "",
                Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error,
                new SourceLocation(1, 1)),
            config, out _);

    public static IReadOnlySet<string> SkippedTargetsOf(VerifyRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in NotGreen(VerifyRows(run)))
        {
            if (row.TargetFunction is { } target)
                targets.Add(target);
        }
        return targets;
    }

    public (ModuleDecl Module, string Path, FunctionDecl? Function)? Locate(string targetFqn)
    {
        var split = targetFqn.LastIndexOf('.');
        if (split <= 0) return null;
        var moduleName = targetFqn[..split];
        var declName = targetFqn[(split + 1)..];
        for (var i = 0; i < Modules.Count && i < ModulePaths.Count; i++)
        {
            if (!string.Equals(Modules[i].Name, moduleName, StringComparison.Ordinal)) continue;
            var function = Modules[i].Declarations.OfType<FunctionDecl>()
                .FirstOrDefault(fn => string.Equals(fn.Name, declName, StringComparison.Ordinal));
            return (Modules[i], ModulePaths[i], function);
        }
        return null;
    }

    private static List<VerificationResult> VerifyRows(VerifyRun run) => run.Results
        .Where(r => VerificationStatePolicy.ClaimKindOf(r) == VerificationPolicy.ClaimKind.Verify)
        .ToList();

    private static IEnumerable<VerificationResult> NotGreen(IEnumerable<VerificationResult> verifyRows) =>
        verifyRows.Where(r => r.State is VerificationState.Failed or VerificationState.Unverified);

    private static string Render(CompilerDiagnostic d) => $"{d.Code}: {d.Message}";
}
