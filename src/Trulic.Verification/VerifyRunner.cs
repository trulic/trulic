using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Internal;
using Trulic.Verification.Smt;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Verification;

/// <summary>
/// End-to-end runner the <c>trulic compile</c> CLI consumes. Reads
/// <c>.trulic</c> files from a directory, runs the full pipeline
/// (parse → semantic analysis → emit → Roslyn compile → manifest load
/// → execute) entirely in process, and returns a
/// <see cref="VerifyRun"/> aggregating compiler diagnostics and
/// per-entry verification results.
/// </summary>
public static class VerifyRunner
{
    private static readonly AsyncLocal<Action<AssemblyLoadContext>?> LoadContextObserver = new();

    /// <summary>
    /// Test-only hook: inside the returned scope, <paramref name="observer"/>
    /// gets the collectible <see cref="AssemblyLoadContext"/> of each
    /// <see cref="RunFiles"/> call, before <c>Unload</c>. The scope follows the
    /// async flow, so a run in a parallel test collection does not reach it.
    /// </summary>
    internal static IDisposable ObserveLoadContextsForTests(Action<AssemblyLoadContext> observer)
    {
        var previous = LoadContextObserver.Value;
        LoadContextObserver.Value = observer;
        return new ObserverScope(() => LoadContextObserver.Value = previous);
    }

    /// <summary>
    /// Runs the full verification pipeline over every <c>.trulic</c>
    /// file recursively found under <paramref name="inputDir"/>.
    /// <paramref name="config"/> carries the project's <c>trulic.json</c>
    /// settings (e.g. <c>namespace_prefix</c>, #306) into emission.
    /// </summary>
    public static VerifyRun Run(
        string inputDir,
        string? cacheRoot = null,
        Trulic.Compiler.Config.TrulicProjectConfig? config = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputDir);

        var files = Directory.GetFiles(inputDir, "*.trulic", SearchOption.AllDirectories);
        var configPath = Trulic.Compiler.Config.TrulicProjectConfigLoader.FindConfigFile(inputDir);
        var configDirectory = configPath is not null ? Path.GetDirectoryName(configPath) : null;
        return RunFiles(files, cacheRoot, config, configDirectory, cancellationToken);
    }

    internal static VerifyRun RunWithProofQueries(
        IReadOnlyList<string> filePaths,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        string? configDirectory,
        Action<VerifiedProofQuery> verifiedProofQuerySink,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        ArgumentNullException.ThrowIfNull(verifiedProofQuerySink);

        return RunFilesCore(
            filePaths, cacheRoot: null, config, configDirectory, verifiedProofQuerySink, cancellationToken);
    }

    /// <summary>
    /// Runs the pipeline on an explicit set of source file paths.
    /// Exposed primarily for tests.
    /// <para>
    /// When <paramref name="cacheRoot"/> is supplied, the forall
    /// discharge cache (#207) is read and written under
    /// <c>&lt;cacheRoot&gt;/.trulic/proof-cache/</c>; a cache hit skips
    /// re-discharge. When null (the default, and what direct callers / tests
    /// use), discharge always runs and nothing is written to disk.
    /// </para>
    /// </summary>
    public static VerifyRun RunFiles(
        IReadOnlyList<string> filePaths,
        string? cacheRoot = null,
        Trulic.Compiler.Config.TrulicProjectConfig? config = null,
        string? configDirectory = null,
        CancellationToken cancellationToken = default)
        => RunFilesCore(filePaths, cacheRoot, config, configDirectory, verifiedProofQuerySink: null, cancellationToken);

    private static VerifyRun RunFilesCore(
        IReadOnlyList<string> filePaths,
        string? cacheRoot,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        string? configDirectory,
        Action<VerifiedProofQuery>? verifiedProofQuerySink,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filePaths);

        var sources = new List<ParsedSource>(filePaths.Count);
        foreach (var path in filePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (module, fileDiagnostics) = TrulicParser.TryParse(File.ReadAllText(path));
            sources.Add(new ParsedSource(path, module, fileDiagnostics));
        }
        return RunParsedCore(sources, cacheRoot, config, configDirectory, verifiedProofQuerySink, cancellationToken);
    }

    /// <summary>
    /// <see cref="RunFiles"/> over sources the caller has already parsed, so
    /// <c>trulic compile</c> parses each file once. A non-null
    /// <paramref name="verifiedProofQuerySink"/> receives every verified proof's
    /// SMT query, and the run then discharges without the proof cache, because a
    /// cache hit has no query to give. The supplied root still stores advisory
    /// <see cref="CallerContext"/> history.
    /// </summary>
    internal static VerifyRun RunParsed(
        IReadOnlyList<ParsedSource> sources,
        string? cacheRoot,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        string? configDirectory,
        Action<VerifiedProofQuery>? verifiedProofQuerySink,
        CancellationToken cancellationToken,
        bool execute = true)
    {
        ArgumentNullException.ThrowIfNull(sources);
        return RunParsedCore(
            sources, cacheRoot,
            config, configDirectory, verifiedProofQuerySink, cancellationToken, execute);
    }

    private static VerifyRun RunParsedCore(
        IReadOnlyList<ParsedSource> sources,
        string? cacheRoot,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        string? configDirectory,
        Action<VerifiedProofQuery>? verifiedProofQuerySink,
        CancellationToken cancellationToken,
        bool execute = true)
    {
        var diagnostics = new List<CompilerDiagnostic>();
        // Diagnostics paired with their owning module (when known), plus a
        // module → file map, so `trulic compile` can attribute each semantic
        // diagnostic to its source file. Locations carry only line/column,
        // which collide across files; without this every semantic error would
        // print an ambiguous bare (line,col).
        var moduleDiagnostics = new List<ModuleDiagnostic>();
        var moduleFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        var parsedModules = new List<ModuleDecl>();
        var modulePaths = new List<string>();
        var absolutePaths = new List<string>();

        void AddDiagnostics(string? moduleName, IEnumerable<CompilerDiagnostic> newDiagnostics)
        {
            foreach (var d in newDiagnostics)
            {
                diagnostics.Add(d);
                moduleDiagnostics.Add(new ModuleDiagnostic(moduleName, d));
            }
        }

        void AddAttributedDiagnostics(IEnumerable<ModuleDiagnostic> attributed)
        {
            foreach (var md in attributed)
            {
                diagnostics.Add(md.Diagnostic);
                moduleDiagnostics.Add(md);
            }
        }

        IReadOnlyDictionary<string, IReadOnlyList<Trulic.Compiler.CodeGen.EmittedBranchSite>> branchTables =
            new Dictionary<string, IReadOnlyList<Trulic.Compiler.CodeGen.EmittedBranchSite>>();

        IReadOnlyList<SkippedClaim> skippedClaims = Array.Empty<SkippedClaim>();
        AnalysisResult? analysisResult = null;
        IReadOnlyDictionary<string, IReadOnlyList<Coverage.OutcomeKey>> claimOutcomes =
            new Dictionary<string, IReadOnlyList<Coverage.OutcomeKey>>();
        IReadOnlyDictionary<string, IReadOnlySet<Coverage.OutcomeKey>> deadOutcomes =
            new Dictionary<string, IReadOnlySet<Coverage.OutcomeKey>>();
        IReadOnlyDictionary<string, IReadOnlySet<Coverage.OutcomeKey>> untakenOutcomes =
            new Dictionary<string, IReadOnlySet<Coverage.OutcomeKey>>();
        IReadOnlyList<RowSuggestion.Suggested> suggestedRows = [];

        // Set once the execution stage ran the program (#1276 pass 8, B12):
        // a run that carries verify rows or claims and never reached this is
        // one nothing ran in, whatever the diagnostics now say.
        var executed = false;

        VerifyRun MakeRun(IReadOnlyList<VerificationResult> results) =>
            new(diagnostics, results)
            {
                Config = config,
                StoppedBeforeRunning = StoppedBeforeRunning(
                    execute, parsedModules.Any(m => ManifestEmitter.EmitsManifest(m, parsedModules)), executed),
                ModuleDiagnostics = moduleDiagnostics,
                ModuleFiles = moduleFiles,
                Modules = parsedModules,
                ModulePaths = modulePaths,
                BranchTables = branchTables,
                SkippedClaims = skippedClaims,
                Analysis = analysisResult,
                ClaimOutcomes = claimOutcomes,
                DeadOutcomes = deadOutcomes,
                UntakenOutcomes = untakenOutcomes,
                SuggestedRows = suggestedRows,
            };

        // Phase 1: Parse. Track the originating file path alongside each
        // module so the emitter can stamp it on every VerifyEntry —
        // failure renderers, TRX descriptions, and JUnit `file` attrs all
        // depend on this for IDE/CI navigation.
        foreach (var (path, module, fileDiagnostics) in sources)
        {
            // A file that fails to parse has no module name to attribute its
            // diagnostics to, and a file-less diagnostic is a bare (line,col)
            // that is ambiguous across a multi-file project.
            // The attribution key is opaque to consumers (they only use it to
            // look up ModuleFiles), so key the parse diagnostics by the file
            // path itself and map that key to the file.
            var attributionKey = module?.Name ?? path;
            AddDiagnostics(attributionKey, fileDiagnostics);
            moduleFiles[attributionKey] = path;
            if (module is not null)
            {
                parsedModules.Add(module);
                modulePaths.Add(path);
                absolutePaths.Add(Path.GetFullPath(path));
            }
        }

        // Phase 2: Analyze. We deliberately do NOT stop at parse errors before
        // analysing: the source generator reports parse + semantic diagnostics
        // together (it analyses whatever modules parsed), so stopping here would
        // make `trulic compile` and the build-time generator surface different
        // diagnostics for the same broken input. Analysing the best-effort
        // partial AST keeps the two consumption paths in diagnostic parity (#234).
        // Emit/compile/execute are still gated on errors below, so a broken
        // program is never run.
        if (parsedModules.Count > 0)
        {
            var analysis = SemanticAnalyzer.Analyze(parsedModules, config, absolutePaths, configDirectory);
            analysisResult = analysis;
            AddAttributedDiagnostics(analysis.ModuleDiagnostics);
            // Emit/verify on the resolved identities (folder mode rewrites
            // names, ADR-0014); keep moduleFiles addressable by derived name.
            parsedModules = analysis.Modules.ToList();
            for (var i = 0; i < parsedModules.Count && i < absolutePaths.Count; i++)
                moduleFiles[parsedModules[i].Name] = modulePaths[i];
        }
        // A test seam stops here: the CLI's tests render docs without running
        // the claims, which no public option offers. The gate reads each
        // error at the severity trulic.json gives it (#1276): a lowered or
        // silenced code does not stop the run, so a project that lowers
        // TRULIC3001 still runs its other rows and fails on a wrong one. The
        // run's Diagnostics stay as analysis reported them; every consumer
        // applies the overrides to what it prints.
        if (HasErrors(diagnostics, config) || !execute) return MakeRun(Array.Empty<VerificationResult>());

        // Phases 3–6 are the promoted ExecutionStage (ADR-0019 §Layout):
        // emit C# (domain + manifests + extern impl ingest, ADR-0005),
        // compile in-memory into a collectible AssemblyLoadContext (purity
        // gate TRULIC3011 over the impl trees), discover the manifest, and
        // execute — the cold runner selects every entry (no filter). The
        // stage owns the ALC lifecycle: unload always, and discovery +
        // execution stay off this stack frame (NoInlining) so the JIT can't
        // keep loaded-ALC references alive past Unload.
        var references = VerificationPipeline.BuildReferences();
        var fragment = ExecutionStage.Run(
            parsedModules, modulePaths, config, references,
            entryFilter: null,
            cancellationToken,
            loadContextObserver: alc => LoadContextObserver.Value?.Invoke(alc));
        branchTables = fragment.BranchTables;
        AddDiagnostics(null, fragment.Diagnostics);
        if (!fragment.Executed || HasErrors(diagnostics, config))
            return MakeRun(Array.Empty<VerificationResult>());
        executed = true;

        IReadOnlyList<VerificationResult> results = fragment.Results;

        // Phase 7b: the dead-outcome rule (TRULIC3022, #1276). An outcome a
        // row took is reachable, so only the untaken ones are asked of Z3.
        var maxParallelSmt = SmtParallelism.Resolve(config?.Verify?.MaxParallelSmt);
        var deadOutput = DeadOutcomeRule.Run(
            parsedModules, OutcomesTakenByRows(results, branchTables), maxParallelSmt, cancellationToken: cancellationToken);
        results = results.Concat(deadOutput.OperationalLosses.Select(loss => new VerificationResult(
            "vc.outcomes." + loss.Function.Name, modulePaths[loss.ModuleIndex],
            loss.Function.Location.Line, loss.Function.Location.Column, VerificationState.Unverified,
            loss.Message, TargetFunction: parsedModules[loss.ModuleIndex].Name + "." + loss.Function.Name,
            Reason: VerificationFailureReason.OperationalResourceFailure))).ToArray();
        deadOutcomes = deadOutput.Dead;
        AddAttributedDiagnostics(deadOutput.Findings.Select(f =>
            new ModuleDiagnostic(parsedModules[f.ModuleIndex].Name, f.Diagnostic)));

        // Phase 8: Property-based verification (#200, #268). Walk every
        // `verify … forall` attached to a function and discharge it
        // through the SMT engine, falling back to the randomised sampler
        // when Z3 refuses (#922). Results join the manifest-derived list so every
        // outcome flows through the same four-state pipeline downstream;
        // the parallel diagnostic stream carries the TRULIC3006/7/8 codes
        // so trulic.json severity overrides and LSP consumers see them.
        // The transitive Logic Hash per target keys the discharge cache and
        // seeds the sampler reproducibly; it is computed even when
        // caching is off so sampling outcomes don't depend on the cache flag.
        var targetHashes = LogicHasher.ComputeTargetHashes(parsedModules);
        var cache = cacheRoot is not null && verifiedProofQuerySink is null ? ProofCache.ForRoot(cacheRoot) : null;
        // A function whose own verify row failed skips its proofs and
        // conjectures (Q48): the row already fails the run. An Unverified row
        // is not a failure, so its function's claims still run.
        var rowsFailed = FunctionsWithFailedRows(results);
        // The cold runner discharges the whole workspace, so no limitToModules
        // filter — pass the token by name past the new optional parameter.
        var propertyOutput = verifiedProofQuerySink is null
            ? ProofConjectureDispatcher.Run(
                parsedModules, modulePaths, cache, targetHashes,
                collectProofEvidence: config?.Verify?.CollectProofEvidence ?? false,
                maxParallelSmt: maxParallelSmt,
                cancellationToken: cancellationToken,
                skipTargets: rowsFailed)
            : ProofConjectureDispatcher.RunWithProofQueries(
                parsedModules, modulePaths, cache, targetHashes,
                collectProofEvidence: config?.Verify?.CollectProofEvidence ?? false,
                verifiedProofQuerySink,
                maxParallelSmt,
                skipTargets: rowsFailed,
                cancellationToken: cancellationToken);
        cache?.Flush();
        skippedClaims = propertyOutput.Skipped;
        claimOutcomes = propertyOutput.ClaimOutcomes;
        AddDiagnostics(null, propertyOutput.Diagnostics);
        if (propertyOutput.Results.Count > 0)
        {
            var merged = new List<VerificationResult>(results.Count + propertyOutput.Results.Count);
            merged.AddRange(results);
            merged.AddRange(propertyOutput.Results);
            results = merged;
        }

        // Phase 8b: the outcome obligation (TRULIC3005, #302). Every outcome
        // of every recorded decision has a row, a proof or a sample that meets
        // it, so it is judged once the rows, the claims and the dead-outcome
        // rule have answered.
        // Each untaken outcome carries the row Z3's inputs make (#1276 Q2).
        var outcomeCoverage = Coverage.TrulicCoverage.Compute(MakeRun(results));
        var callerContext = cacheRoot is null ? null : CallerContext.ForRoot(cacheRoot);
        callerContext?.Update(parsedModules, outcomeCoverage);
        var obligation = OutcomeObligationRule.Check(
            parsedModules, outcomeCoverage, suggest: true, cancellationToken: cancellationToken, config: config, callerContext: callerContext);
        AddAttributedDiagnostics(obligation.Select(f =>
            new ModuleDiagnostic(parsedModules[f.ModuleIndex].Name, f.Diagnostic)));
        untakenOutcomes = UntakenByTarget(obligation);
        suggestedRows = [.. obligation.Where(f => f.Row is not null).Select(f => f.Row!)];

        // Phase 9: Whole-module verification conditions (#201, ADR-0003).
        // Walk every module and synthesize VCs across the four claim families
        // (rejection completeness, invariant preservation, check
        // satisfiability, match exhaustiveness under guards). Results join
        // the existing pipeline; TRULIC8xxx tool-internal-error diagnostics
        // ride the same channel as TRULIC3xxx outcomes. The verified-proof
        // index lets each claim family cite proof conclusions as axioms
        // (ADR-0003 §Proofs as axioms — verified only).
        var verifiedProofs = BuildVerifiedProofIndex(propertyOutput.Results);
        // ADR-0010: rejection-completeness discharges witness-first. Row
        // execution (phases 6-8 above) has already run, so the passing verify
        // rows in `results` are available as concrete witnesses here.
        var witnessedVariants = RejectionWitnessIndex.Build(parsedModules, results);
        // Cold runner generates VCs for the whole workspace, so no
        // limitToModules filter — pass the token by name past the new parameter.
        // The landing proof gate (#751) replays a landing's answer from the
        // per-function proof cache while its root's Logic Hash is unchanged.
        var landingCache = cache is not null ? new LandingProofCache(cache, targetHashes) : null;
        var moduleVcOutput = ModuleVcGenerator.Run(
            parsedModules, modulePaths, verifiedProofs,
            witnessedVariants: witnessedVariants,
            maxParallelSmt: maxParallelSmt,
            cancellationToken: cancellationToken,
            landingCache: landingCache);
        cache?.Flush();
        AddAttributedDiagnostics(AttributeLandingDiagnostics(
            moduleVcOutput, parsedModules, modulePaths));
        AddAttributedDiagnostics(LandingRunFailures(
            results, moduleVcOutput, parsedModules, modulePaths));
        if (moduleVcOutput.Results.Count > 0)
        {
            var merged = new List<VerificationResult>(results.Count + moduleVcOutput.Results.Count);
            merged.AddRange(results);
            merged.AddRange(moduleVcOutput.Results);
            results = merged;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (cacheRoot is not null) callerContext?.Save(cacheRoot);
        return MakeRun(results);
    }

    /// <summary>
    /// Attribute each unproven-landing error and each sure failure of a
    /// carried landing (#751) to the module its row names, so it prints with
    /// its file as any analysis error does. A landing's row (and a generic
    /// seed's) stands where its error does; an arrow's error stands at its
    /// update while its row stands at the arrow, so an arrow's error is found
    /// by its row's message, which is the error's and its help (review N1).
    /// Every other module-VC diagnostic stays unattributed, as before.
    /// </summary>
    internal static IEnumerable<ModuleDiagnostic> AttributeLandingDiagnostics(
        ModuleVcGenerator.Output output,
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths)
    {
        var rows = output.Results
            .Where(r => r.Claim == ModuleVcClaim.AliasLanding && r.State != VerificationState.Verified)
            .ToList();
        var arrows = output.Results
            .Where(r => r.Claim == ModuleVcClaim.InvariantPreservation && r.State != VerificationState.Verified)
            .ToList();
        foreach (var diagnostic in output.Diagnostics)
        {
            string? module = null;
            if (diagnostic.Code is DiagnosticCodes.UnprovenLanding or DiagnosticCodes.SureLandingFailure)
            {
                var at = rows.FindIndex(r =>
                    r.Line == diagnostic.Location.Line && r.Column == diagnostic.Location.Column);
                if (at >= 0)
                {
                    var file = modulePaths.ToList().IndexOf(rows[at].SourceFile);
                    module = file >= 0 ? modules[file].Name : null;
                    rows.RemoveAt(at);
                }
                else if (diagnostic.Code == DiagnosticCodes.UnprovenLanding)
                {
                    var shown = diagnostic.Help is null ? diagnostic.Message : diagnostic.Message + "\n" + diagnostic.Help;
                    var arrow = arrows.FindIndex(r => string.Equals(r.Message, shown, StringComparison.Ordinal));
                    if (arrow >= 0)
                    {
                        var file = modulePaths.ToList().IndexOf(arrows[arrow].SourceFile);
                        module = file >= 0 ? modules[file].Name : null;
                        arrows.RemoveAt(arrow);
                    }
                }
            }
            yield return new ModuleDiagnostic(module, diagnostic);
        }
    }

    private static readonly System.Text.RegularExpressions.Regex ThrownLanding = new(
        @"^Value '.*' is not a valid (?<alias>[A-Za-z_][A-Za-z0-9_]*)\b|`.*` lands as a (?<alias>[A-Za-z_][A-Za-z0-9_]*) and fails"
        // A record's guard (#751): RecordValidationException.
        + @"|^Not a valid (?<alias>[A-Za-z_][A-Za-z0-9_]*)\b",
        System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// A landing that threw when a row or the sampler ran (R2.4, #751), read
    /// by one rule wherever rows run, the command line and the editor alike;
    /// an alias's throw and a record's guard ("Not a valid T") alike.
    /// A row whose own input fails the alias of the parameter it is passed to
    /// fails on every run, before the function does anything: a sure failure
    /// at that input (TRULIC2173), as a constant that fails its alias is. A
    /// throw in the function is the soundness alarm (TRULIC3021) only where
    /// the gate proved that function's landings of that alias, every one of
    /// them: then the proof and the run disagree. Where one is unproven, its
    /// TRULIC3020 already explains the throw, and where the gate proved none,
    /// there is no proof to accuse; neither adds anything. A constant that
    /// fails its alias never gets here: the build judges it.
    /// </summary>
    internal static IEnumerable<ModuleDiagnostic> LandingRunFailures(
        IReadOnlyList<VerificationResult> results,
        ModuleVcGenerator.Output output,
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths) =>
        LandingRunFailures(results, output.Results, modules, modulePaths);

    /// <summary>
    /// The same reading over the gate's rows <paramref name="landings"/>. The
    /// editor holds the rows of whichever tiers have answered, so a throw
    /// before the gate answered raises nothing there yet.
    /// </summary>
    internal static IEnumerable<ModuleDiagnostic> LandingRunFailures(
        IReadOnlyList<VerificationResult> results,
        IReadOnlyList<VerificationResult> landings,
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths)
    {
        var paths = modulePaths.ToList();
        foreach (var result in results)
        {
            if (result.Claim == ModuleVcClaim.None
                && VerifyEntryNaming.IsValueJudgement(result.EntryName))
            {
                if (ValueJudgementFailure(result, modules, paths) is { } judged)
                    yield return judged;
                continue;
            }
            if (result.Claim != ModuleVcClaim.None
                || result.State == VerificationState.Verified
                || result.Message is null
                || ThrownLanding.Match(result.Message) is not { Success: true } thrown)
                continue;
            var file = paths.IndexOf(result.SourceFile);
            if (file < 0)
                continue;
            var module = modules[file];
            var alias = thrown.Groups["alias"].Value;
            var target = result.TargetFunction;
            var row = new SourceLocation(result.Line, result.Column);
            if (module.Declarations.OfType<TypeAliasDecl>()
                .Any(a => string.Equals($"{module.Name}.{a.Name}", target, StringComparison.Ordinal)))
            {
                // An alias's own row: its input is the value that lands.
                yield return new ModuleDiagnostic(module.Name, new CompilerDiagnostic(
                    DiagnosticCodes.SureLandingFailure,
                    $"`{result.EntryName}` lands a value that is not a valid {alias}: {result.Message}. "
                    + "The value fails on every path, so a declared rejection does not make it valid.",
                    DiagnosticSeverity.Error, row));
                continue;
            }
            if (RowInputAt(
                module, target, row, alias, ModuleAnalysis.Build(module, modules).Typed) is { } input)
            {
                yield return new ModuleDiagnostic(module.Name, new CompilerDiagnostic(
                    DiagnosticCodes.SureLandingFailure,
                    $"`{result.EntryName}` passes `{LandingProofGenerator.Describe(input.Value)}` as `{input.Parameter}`, "
                    + $"which is not a valid {alias}: {result.Message}. The row's own input fails on every run, "
                    + "before the function does anything.",
                    DiagnosticSeverity.Error, input.Value.Location)
                {
                    Help = $"give the row an input the checks of {alias} accept.",
                });
                continue;
            }
            var proved = landings
                .Where(r => r.Claim == ModuleVcClaim.AliasLanding
                    && string.Equals(r.TargetFunction, target, StringComparison.Ordinal)
                    && r.EntryName.Contains($".{alias}.", StringComparison.Ordinal))
                .ToList();
            if (proved.Count == 0 || proved.Any(r => r.State != VerificationState.Verified))
                continue;
            yield return new ModuleDiagnostic(module.Name, new CompilerDiagnostic(
                DiagnosticCodes.LandingSoundnessAlarm,
                $"`{result.EntryName}` threw at a landing the gate proved valid: {result.Message}. "
                + "The proof and the run disagree; report it as a soundness defect of the landing gate.",
                DiagnosticSeverity.Error, row));
        }
    }

    /// <summary>
    /// What the build's read of an example or a seed found (#751, plan H):
    /// nothing when it built, <c>TRULIC2173</c> at the value when the record's
    /// guard refused it ("Not a valid T"), since the value fails on every
    /// read, and <c>TRULIC3020</c> when it threw anything else or could not
    /// be read, since then nothing shows the value is valid.
    /// </summary>
    private static ModuleDiagnostic? ValueJudgementFailure(
        VerificationResult result, IReadOnlyList<ModuleDecl> modules, List<string> paths)
    {
        if (result.State == VerificationState.Verified)
            return null;
        var file = paths.IndexOf(result.SourceFile);
        if (file < 0)
            return null;
        var module = modules[file];
        var owner = result.TargetFunction.StartsWith(module.Name + ".", StringComparison.Ordinal)
            ? result.TargetFunction[(module.Name.Length + 1)..]
            : result.TargetFunction;
        var what = result.EntryName.StartsWith(VerifyEntryNaming.SeedEntryPrefix, StringComparison.Ordinal)
            ? "the `init { … }` seed"
            : $"example `{result.EntryName[(VerifyEntryNaming.ExampleEntryPrefix.Length + owner.Length + 1)..]}`";
        var at = new SourceLocation(result.Line, result.Column);
        var message = result.Message ?? "";
        if (ThrownLanding.Match(message) is { Success: true } thrown)
        {
            var type = thrown.Groups["alias"].Value;
            return new ModuleDiagnostic(module.Name, new CompilerDiagnostic(
                DiagnosticCodes.SureLandingFailure,
                $"{what} is not a valid {type}: {WhyNotValid(message, type, module, modules)}. The build read it, "
                + "and it fails on every read, so a declared rejection does not make it valid.",
                DiagnosticSeverity.Error, at)
            {
                Help = $"build a {type} its checks accept.",
            });
        }
        return new ModuleDiagnostic(module.Name, new CompilerDiagnostic(
            DiagnosticCodes.UnprovenLanding,
            $"{what} could not be evaluated when the build ran: {message}",
            DiagnosticSeverity.Error, at)
        {
            Help = $"build the {owner} from values the build can read, such as constants and calls that do not throw.",
        });
    }

    /// <summary>
    /// Why a record's guard refused a value, after "is not a valid T: " (review
    /// N5): the check's message, which the guard's own "Not a valid T: …"
    /// carries; else, for a record with one check, the check and its
    /// rejection; else that it fails one of the record's checks.
    /// </summary>
    private static string WhyNotValid(string thrown, string type, ModuleDecl module, IReadOnlyList<ModuleDecl> modules)
    {
        var prefix = $"Not a valid {type}";
        if (!thrown.StartsWith(prefix, StringComparison.Ordinal))
            return thrown;
        var said = thrown[prefix.Length..].TrimEnd('.');
        if (said.StartsWith(": ", StringComparison.Ordinal) && said.Length > 2)
            return said[2..];
        // The guard says the record only by its name, so a name two modules
        // declare says no one record's check (the sweep after Codex P2 on
        // #1286).
        var named = new[] { module }.Concat(modules)
            .SelectMany(m => m.Declarations)
            .Select(d => d switch
            {
                ShapeDecl shape when shape.Name == type => shape.Checks,
                EntityDecl entity when entity.Name == type => entity.Checks,
                _ => null,
            })
            .Where(found => found is not null)
            .Distinct()
            .ToList();
        var checks = named.Count == 1 ? named[0] : null;
        if (checks is not { Count: 1 })
            return $"it fails one of {type}'s checks";
        var rejection = LandingConstantJudge.RejectionSpelling(checks[0], type);
        return $"it fails `{Trulic.Verification.Smt.LandingProofGenerator.Describe(checks[0].Condition)}`"
            + (rejection is null ? "" : $" ({rejection})");
    }

    /// <summary>
    /// The input of the row at <paramref name="row"/> that is passed to a
    /// parameter of type <paramref name="alias"/> and is no constant: the
    /// value whose conversion threw, since a constant there is the build's
    /// (TRULIC2173 before any row runs). Null where the row passes no such
    /// input, so the throw came from the function.
    /// </summary>
    private static (AstNode Value, string Parameter)? RowInputAt(
        ModuleDecl module, string target, SourceLocation row, string alias,
        Trulic.Compiler.Analysis.Binding.TypedModule? typed)
    {
        var function = module.Declarations.OfType<FunctionDecl>()
            .FirstOrDefault(f => string.Equals($"{module.Name}.{f.Name}", target, StringComparison.Ordinal));
        var assertion = function?.VerifyBlocks
            .SelectMany(block => block.Assertions)
            .FirstOrDefault(a => a.Location.Line == row.Line && a.Location.Column == row.Column);
        if (function is null || assertion is null || typed is null)
            return null;
        foreach (var slot in typed.RowSlotsOf(assertion))
        {
            if (slot.Kind != Trulic.Compiler.Analysis.Binding.RowSlotKind.Parameter
                || slot.Declared is null
                || !string.Equals(slot.Declared.Name.Split('.')[^1], alias, StringComparison.Ordinal)
                || LandingConstantJudge.ConstantOf(slot.Input, isDecimal: false) is not null)
                continue;
            return (slot.Input, slot.Name);
        }
        return null;
    }

    /// <summary>
    /// Build the index that ModuleVcGenerator consumes for proofs-as-axioms.
    /// Only Verified forall rows participate — Failed / Unverified / Refused
    /// proofs cannot be cited as axioms without poisoning the cluster
    /// (ADR-0003 §Proofs as axioms — verified only).
    ///
    /// <para>The key is qualified by <c>TargetFunction</c> (module-qualified
    /// <c>Module.Function</c>) so multi-module runs with same-named proofs
    /// in different modules don't collide and overwrite each other.</para>
    /// <para>The cold runner and <see cref="IncrementalDriver"/> both build
    /// the index here, so the two cannot disagree about what is an axiom.</para>
    /// </summary>
    internal static Dictionary<string, VerificationResult> BuildVerifiedProofIndex(
        IReadOnlyList<VerificationResult> propertyResults)
    {
        var map = new Dictionary<string, VerificationResult>(StringComparer.Ordinal);
        foreach (var r in propertyResults)
        {
            // ProofConjectureDispatcher prefixes every forall row's EntryName
            // with `forall_`. The cluster only promotes claims Z3 proved to
            // axioms — a sampled claim is intentionally excluded (it held over
            // finitely many cases, it is not proven).
            if (!VerificationStatePolicy.IsProven(r)) continue;
            // Qualify with TargetFunction (Module.Function) so two modules
            // can each host a `forall_MyFn_MyClaim` without one overwriting
            // the other.
            map[VerifyRun.ClaimKey(r.TargetFunction, r.EntryName)] = r;
        }
        return map;
    }

    /// <summary>
    /// The outcomes the executed verify rows took, by the target whose body
    /// holds each (a row of one function takes its callees' outcomes too),
    /// joined to the emitted branch table by branch id.
    /// </summary>
    internal static IReadOnlyDictionary<string, IReadOnlySet<Coverage.OutcomeKey>> OutcomesTakenByRows(
        IReadOnlyList<VerificationResult> results,
        IReadOnlyDictionary<string, IReadOnlyList<Trulic.Compiler.CodeGen.EmittedBranchSite>> branchTables)
    {
        var taken = new Dictionary<string, HashSet<Coverage.OutcomeKey>>(StringComparer.Ordinal);
        foreach (var row in Coverage.RowOutcomes.Of(results, branchTables))
        {
            foreach (var (target, keys) in row.Taken)
            {
                if (!taken.TryGetValue(target, out var set))
                    taken[target] = set = new HashSet<Coverage.OutcomeKey>();
                set.UnionWith(keys);
            }
        }
        return taken.ToDictionary(kv => kv.Key, kv => (IReadOnlySet<Coverage.OutcomeKey>)kv.Value, StringComparer.Ordinal);
    }

    /// <summary>The outcomes the obligation findings name, by target.</summary>
    internal static IReadOnlyDictionary<string, IReadOnlySet<Coverage.OutcomeKey>> UntakenByTarget(
        IEnumerable<OutcomeObligationRule.Finding> findings) =>
        findings
            .Where(f => f.Key is not null)
            .GroupBy(f => f.Target, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlySet<Coverage.OutcomeKey>)g.Select(f => f.Key!.Value).ToHashSet(),
                StringComparer.Ordinal);

    /// <summary>The functions (<c>Module.Function</c>) with a verify row that failed.</summary>
    private static HashSet<string> FunctionsWithFailedRows(IReadOnlyList<VerificationResult> rows)
    {
        var failed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row.State == VerificationState.Failed
                && row.TargetFunction is { } target
                && VerificationStatePolicy.ClaimKindOf(row) == VerificationPolicy.ClaimKind.Verify)
            {
                failed.Add(target);
            }
        }
        return failed;
    }

    /// <summary>
    /// Whether a run stopped before it ran anything it carries: execution
    /// was asked for, the program carries a verify row or claim, and the
    /// execution stage did not run it. Such a run proves nothing (#1276
    /// pass 8, B12). What stops a run is an error the project leaves one,
    /// and a code that means nothing could run is locked
    /// (<see cref="Trulic.Compiler.Config.TrulicProjectConfigLoader.TryApplyOverride"/>),
    /// so the build rejects every such run on its diagnostics.
    /// </summary>
    public static bool StoppedBeforeRunning(bool executionAsked, bool carriesVerifications, bool executed) =>
        executionAsked && carriesVerifications && !executed;

    private static bool HasErrors(
        IEnumerable<CompilerDiagnostic> diagnostics, Trulic.Compiler.Config.TrulicProjectConfig? config) =>
        VerificationPipeline.StopTheRun(diagnostics, config);

    private sealed class ObserverScope(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }
}

/// <summary>A source file the caller has read and parsed, with its parse diagnostics.</summary>
/// <param name="Path">The file's path.</param>
/// <param name="Module">The parsed module, or null when the file did not parse.</param>
/// <param name="Diagnostics">The parse diagnostics.</param>
internal sealed record ParsedSource(string Path, ModuleDecl? Module, IReadOnlyList<CompilerDiagnostic> Diagnostics);
