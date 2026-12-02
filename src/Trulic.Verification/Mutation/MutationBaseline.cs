using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Runtime;
using Trulic.Verification.Coverage;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Verification.Mutation;

/// <summary>
/// Why <see cref="MutationBaseline.From"/> refused a run, naming the
/// offenders so the caller can render an actionable rejection instead of a
/// bare "not green".
/// </summary>
/// <param name="Reason">One-line category of the refusal.</param>
/// <param name="Offenders">The offending rows or diagnostics, one line each
/// (entry name + state, or diagnostic code + message).</param>
internal sealed record MutationBaselineRejection(string Reason, IReadOnlyList<string> Offenders)
{
    public override string ToString() =>
        Offenders.Count == 0 ? Reason : $"{Reason}: {string.Join("; ", Offenders)}";
}

/// <summary>
/// The green baseline a mutation run measures against (ADR-0019): the smart
/// constructor <see cref="From"/> REFUSES — Result-style, never an exception
/// — unless the verify run is green: zero <c>Failed</c>/<c>Unverified</c>
/// verify rows and zero error diagnostics. <c>Refused</c> verify rows are
/// permitted but excluded from every oracle; the effective-oracle size
/// (Verified verify rows only) is recorded, because honesty applies to the
/// denominator too. The value carries everything variant runs need — the
/// analyzed modules, their paths, the project config, the full baseline
/// results, and the emission-time branch tables the coverage pre-filter
/// joins against.
/// </summary>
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

    /// <summary>
    /// The declarations whose own verify rows failed or did not run, which a
    /// run assesses no variant of (Q48). Empty unless <see cref="From"/> was
    /// asked to skip them rather than refuse.
    /// </summary>
    public IReadOnlySet<string> SkippedTargets { get; }

    /// <summary>The failed rows, classified by declaration kind in <see cref="MutationOracleIndex"/>.</summary>
    public IReadOnlyList<VerificationResult> SkippedRows { get; }

    /// <summary>Coarse declaration hash keys that contain an owner whose rows failed.</summary>
    public IReadOnlySet<string> SkippedDeclarations { get; }

    /// <summary>
    /// The outcomes TRULIC3005 names in the baseline run, by target (#302):
    /// no row takes them, so a variant inside one survives for the reason
    /// TRULIC3005 already gives. A run assesses no such variant, and the
    /// baseline records nothing for it. The stored rows hash folds these
    /// outcomes in (<see cref="MutationRatchet.Current"/>), so when the set
    /// changes — a row takes one, or the project switches TRULIC3005 off —
    /// the declaration is measured again.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlySet<OutcomeKey>> UntakenOutcomes { get; private init; } =
        new Dictionary<string, IReadOnlySet<OutcomeKey>>(StringComparer.Ordinal);

    private readonly Lazy<IReadOnlyDictionary<string, ulong>> _targetHashes;

    /// <summary>The baseline's transitive Logic Hash per target, as the
    /// baseline run computed it. The forall tier re-samples a variant's
    /// claims under these, so each claim keeps the seed it was sampled with
    /// at baseline (ADR-0019) and the variant is judged on the same cases.</summary>
    public IReadOnlyDictionary<string, ulong> TargetHashes => _targetHashes.Value;

    /// <summary>The analyzed modules of the green run (resolved identities).</summary>
    public IReadOnlyList<ModuleDecl> Modules { get; }

    /// <summary>Originating <c>.trulic</c> path per module, aligned with <see cref="Modules"/>.</summary>
    public IReadOnlyList<string> ModulePaths { get; }

    /// <summary>Full paths per module, for re-analysis of substituted sets.</summary>
    public IReadOnlyList<string> AbsolutePaths { get; }

    /// <summary>The project config the baseline ran under; variant runs reuse it.</summary>
    public Trulic.Compiler.Config.TrulicProjectConfig? Config { get; }

    /// <summary>The directory anchoring folder-derived module identity
    /// (ADR-0014), threaded into every variant re-analysis so a substituted
    /// module set resolves the same identities the baseline did.</summary>
    public string? ConfigDirectory { get; }

    /// <summary>Every baseline result row — verify, forall, and module-VC.
    /// The forall tier reads its baseline-Verified claims here.</summary>
    public IReadOnlyList<VerificationResult> Results { get; }

    /// <summary>The effective oracle: the baseline's Verified verify rows.
    /// Refused rows are excluded (they declined to judge the original and
    /// cannot judge a variant); forall claims and module VCs are
    /// different tiers and never enter a variant's row oracle.</summary>
    public IReadOnlyList<VerificationResult> OracleRows { get; }

    /// <summary>Verified verify rows available to oracles — the reported
    /// denominator honesty figure.</summary>
    public int EffectiveOracleSize => OracleRows.Count;

    /// <summary>Baseline verify rows that Refused, permitted but excluded
    /// from every oracle.</summary>
    public int RefusedVerifyRowCount { get; }

    /// <summary>Emission-time branch tables (target FQN → instrumented
    /// decision points) the coverage pre-filter joins row branch paths against.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> BranchTables { get; }

    /// <summary>Run the baseline verify over <paramref name="filePaths"/>
    /// (full <see cref="VerifyRunner"/> pipeline, no proof cache) and gate it
    /// through <see cref="From"/>.</summary>
    public static Result<MutationBaseline, MutationBaselineRejection> Run(
        IReadOnlyList<string> filePaths,
        Trulic.Compiler.Config.TrulicProjectConfig? config = null,
        string? configDirectory = null,
        System.Threading.CancellationToken cancellationToken = default)
    {
        var run = VerifyRunner.RunFiles(filePaths, cacheRoot: null, config, configDirectory, cancellationToken);
        return From(run, config, configDirectory);
    }

    /// <summary>
    /// Gate an already-executed verify run. Green = zero error diagnostics
    /// (after <paramref name="config"/>'s severity overrides) other than the
    /// untaken outcomes TRULIC3005 names, which become
    /// <see cref="UntakenOutcomes"/>, and zero <c>Failed</c>/<c>Unverified</c>
    /// verify rows; anything else refuses with the offenders named. Failed forall claims or module VCs do not
    /// block — they are not row oracles — but their diagnostics do when they
    /// carry error severity.
    /// <para>With <paramref name="skipFailedDeclarations"/>, a failed or
    /// unverified verify row does not refuse: its declaration joins
    /// <see cref="SkippedTargets"/>, and its rows stay out of the oracle like
    /// every row that is not Verified (Q48).</para>
    /// <para><paramref name="config"/> has no default: a caller passes the
    /// config the run was made under (null for a run made without one), so
    /// a caller that forgets it fails to compile instead of gating a
    /// configured run by raw severities.</para>
    /// </summary>
    public static Result<MutationBaseline, MutationBaselineRejection> From(
        VerifyRun run,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        string? configDirectory = null,
        bool skipFailedDeclarations = false)
    {
        ArgumentNullException.ThrowIfNull(run);

        // The severities the system configured (trulic.json `diagnostics`):
        // an error the system lowered, such as a dead outcome it keeps
        // (TRULIC3022, #1276), does not refuse the baseline.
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
        });
    }

    private static readonly IReadOnlyDictionary<string, IReadOnlySet<OutcomeKey>> NoOutcomes =
        new Dictionary<string, IReadOnlySet<OutcomeKey>>(StringComparer.Ordinal);

    /// <summary>Whether a TRULIC3005 survives <paramref name="config"/>: a
    /// project that switched the code off names no untaken outcome, so every
    /// variant is generated and the coverage pre-filter classifies them.</summary>
    private static bool NamesUntakenOutcomes(Trulic.Compiler.Config.TrulicProjectConfig? config) =>
        config is null
        || Trulic.Compiler.Config.TrulicProjectConfigLoader.TryApplyOverride(
            new CompilerDiagnostic(
                Trulic.Compiler.Diagnostics.DiagnosticCodes.UntakenOutcome, "",
                Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error,
                new SourceLocation(1, 1)),
            config, out _);

    /// <summary>
    /// The declarations whose own verify rows failed or did not run in
    /// <paramref name="run"/>: the targets a run that skips them leaves out
    /// (Q48), and whose logic no passing row measured.
    /// </summary>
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

    /// <summary>
    /// The module, its source path and the function that a target FQN
    /// (<c>Module.Name</c>) names. Null when no module of the baseline has
    /// that name; the function is null when the module declares no function
    /// of that name.
    /// </summary>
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
