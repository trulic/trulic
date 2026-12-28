using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Verification;

public sealed class IncrementalDriver : IIncrementalDriver
{
    private readonly List<ModuleSnapshot> _modules;
    private IReadOnlyDictionary<string, ulong> _targetHashes;
    private IReadOnlyList<EntryDescriptor> _entries;
    private readonly Microsoft.CodeAnalysis.MetadataReference[] _references;
    private readonly string? _cacheRoot;
    private readonly bool _collectProofEvidence;
    private readonly Func<Trulic.Compiler.Config.TrulicProjectConfig?> _configuredSeverities;

    private LoadedStage? _loaded;
    private bool _stale = true;

    private readonly DriverProjectRules? _projectRules;

    private IncrementalDriver(
        List<ModuleSnapshot> modules,
        string? cacheRoot,
        bool collectProofEvidence,
        Func<Trulic.Compiler.Config.TrulicProjectConfig?>? configuredSeverities,
        DriverProjectRules? projectRules = null)
    {
        _projectRules = projectRules;
        _modules = modules;
        _cacheRoot = cacheRoot;
        _collectProofEvidence = collectProofEvidence;
        _configuredSeverities = configuredSeverities ?? (static () => null);
        _references = VerificationPipeline.BuildReferences();
        _targetHashes = LogicHasher.ComputeTargetHashes(_modules.Select(m => m.Module).ToList());
        _entries = Measured(BuildEntries(_modules, _targetHashes, _collectProofEvidence));
    }

    public static IncrementalDriver Create(
        IReadOnlyList<(string FilePath, SourceModule Module)> modules,
        Func<Trulic.Compiler.Config.TrulicProjectConfig?>? configuredSeverities,
        string? cacheRoot = null,
        bool collectProofEvidence = false,
        DriverProjectRules? projectRules = null)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var snapshots = modules
            .Select(p => new ModuleSnapshot(p.FilePath, p.Module))
            .ToList();
        return new IncrementalDriver(snapshots, cacheRoot, collectProofEvidence, configuredSeverities, projectRules);
    }

    private List<EntryDescriptor> Measured(List<EntryDescriptor> entries) =>
        _projectRules is { } rules ? entries.Where(e => rules.Measures(e.SourceFile)).ToList() : entries;

    public void ApplyEdit(string filePath, SourceModule newModule)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(newModule);

        var existing = _modules.FindIndex(m =>
            string.Equals(m.FilePath, filePath, StringComparison.Ordinal));
        if (existing >= 0)
            _modules[existing] = new ModuleSnapshot(filePath, newModule);
        else
            _modules.Add(new ModuleSnapshot(filePath, newModule));

        Reindex();
    }

    public void RemoveModule(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        var idx = _modules.FindIndex(m =>
            string.Equals(m.FilePath, filePath, StringComparison.Ordinal));
        if (idx < 0) return;
        _modules.RemoveAt(idx);
        Reindex();
    }

    private void Reindex()
    {
        _targetHashes = LogicHasher.ComputeTargetHashes(_modules.Select(m => m.Module).ToList());
        _entries = Measured(BuildEntries(_modules, _targetHashes, _collectProofEvidence));
        _stale = true;
    }

    private bool ImplFilesChanged() =>
        _loaded is { ImplStamps.Count: > 0 } loaded && !HostSourceStamps.MatchesOnDisk(loaded.ImplStamps);

    public IReadOnlyList<EntryDescriptor> ListEntries() => _entries;

    public IReadOnlyDictionary<string, ulong> CurrentTargetHashes() => _targetHashes;

    public DriverRun ExecuteEntries(
        IEnumerable<EntryDescriptor> requested,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requested);
        var requestedList = requested as IReadOnlyCollection<EntryDescriptor> ?? requested.ToList();
        var requestedKeys = new HashSet<(string Name, string Target)>(
            requestedList.Select(d => (d.Name, d.TargetFunction)));
        var moduleByFile = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var snapshot in _modules)
            moduleByFile[snapshot.FilePath] = snapshot.Module.Name;
        string ModuleForDescriptor(EntryDescriptor descriptor) =>
            moduleByFile.TryGetValue(descriptor.SourceFile, out var name)
                ? name : ModuleOf(descriptor.TargetFunction);

        var requestedModules = new HashSet<string>(
            requestedList.Where(d => d.Kind != EntryKind.DeadOutcomes).Select(ModuleForDescriptor),
            StringComparer.Ordinal);
        var requestedDead = requestedList.Where(d => d.Kind == EntryKind.DeadOutcomes).ToList();
        var deadReports = new List<DeadOutcomeReport>();
        var requestedModuleVcKeys = new HashSet<(string Name, string Target)>(
            requestedList.Where(d => d.Kind == EntryKind.ModuleVc)
                .Select(d => (d.Name, d.TargetFunction)));
        var requestedVcModules = new HashSet<string>(
            requestedList.Where(d => d.Kind == EntryKind.ModuleVc).Select(ModuleForDescriptor),
            StringComparer.Ordinal);
        var wantsAsync = requestedList.Any(d => d.Tier != VcTier.Instant);

        var diagnostics = new List<CompilerDiagnostic>();
        var results = new List<VerificationResult>();

        var moduleList = _modules.Select(m => m.Module).ToList();
        var pathList = _modules.Select(m => m.FilePath).ToList();

        var severities = _configuredSeverities();
        // A finding only the project's analysis sees, such as an import across projects that references do not
        // allow, stops the run as trulic compile stops it.
        if (_projectRules?.Blocker([.. requestedList.Select(d => d.SourceFile).Distinct(StringComparer.Ordinal)]) is { } blocker)
            return new DriverRun(diagnostics, results) { StoppedBy = blocker };
        if (!EnsureStageLoaded(moduleList, pathList, severities, diagnostics, cancellationToken))
            return new DriverRun(diagnostics, results) { StoppedBy = StoppedBy(diagnostics, severities) };

        var stage = _loaded!.Rows;
        var manifestEntries = stage.Entries;
        var filteredVerify = manifestEntries
            .Where(e => requestedKeys.Contains((e.Name, e.TargetFunction)))
            .ToList();
        if (filteredVerify.Count > 0)
            results.AddRange(stage.Execute(filteredVerify, cancellationToken));

        IReadOnlyDictionary<string, IReadOnlyList<Coverage.OutcomeKey>> claimOutcomes =
            new Dictionary<string, IReadOnlyList<Coverage.OutcomeKey>>(StringComparer.Ordinal);

        void DischargeRequestedModuleVcs(
            IReadOnlyDictionary<string, VerificationResult>? verifiedProofs = null,
            IReadOnlySet<string>? witnessedVariants = null,
            ProofCache? proofCache = null)
        {
            var landingCache = proofCache is not null ? new LandingProofCache(proofCache, _targetHashes) : null;
            var subjects = ModuleVcGenerator
                .CollectSubjects(moduleList, pathList, requestedVcModules, landingCache, cancellationToken)
                .Where(s => requestedModuleVcKeys.Contains((s.EntryName, s.TargetFunction)))
                .ToList();
            if (subjects.Count == 0) return;
            var output = ModuleVcGenerator.Discharge(
                subjects, verifiedProofs, witnessedVariants,
                maxParallelSmt: 1, cancellationToken);
            if (landingCache is not null)
            {
                landingCache.Commit();
                proofCache!.Flush();
            }
            diagnostics.AddRange(output.Diagnostics);
            results.AddRange(output.Results);
        }

        // A passing row of the function witnesses its declared rejection. A request can name the claim without the rows
        // that witness it, so the rows of that function that this request did not run, run here on the current text.
        IReadOnlySet<string> WitnessedVariants()
        {
            var witnessTargets = requestedList
                .Where(d => d.Claim == ModuleVcClaim.RejectionCompleteness)
                .Select(d => d.TargetFunction)
                .ToHashSet(StringComparer.Ordinal);
            var alreadyExecuted = new HashSet<(string, string)>(
                filteredVerify.Select(e => (e.Name, e.TargetFunction)));
            var witnessEntries = manifestEntries
                .Where(e => witnessTargets.Contains(e.TargetFunction) &&
                            !alreadyExecuted.Contains((e.Name, e.TargetFunction)))
                .ToList();
            if (witnessEntries.Count == 0)
                return RejectionWitnessIndex.Build(moduleList, results);
            var witnessResults = new List<VerificationResult>(results);
            witnessResults.AddRange(stage.Execute(witnessEntries, cancellationToken));
            return RejectionWitnessIndex.Build(moduleList, witnessResults);
        }

        if (wantsAsync && requestedDead.Count > 0)
            deadReports.AddRange(AskDeadOutcomes(
                requestedDead, moduleList, pathList, manifestEntries, results, filteredVerify, cancellationToken));

        if (wantsAsync && requestedModules.Count > 0)
        {

            var cache = _cacheRoot is not null ? ProofCache.ForRoot(_cacheRoot) : null;
            var propOutput = ProofConjectureDispatcher.Run(
                moduleList, pathList, cache, _targetHashes, requestedModules,
                _collectProofEvidence, maxParallelSmt: 1, cancellationToken: cancellationToken);
            cache?.Flush();
            diagnostics.AddRange(propOutput.Diagnostics);
            results.AddRange(propOutput.Results.Where(r => requestedKeys.Contains((r.EntryName, r.TargetFunction))));
            claimOutcomes = propOutput.ClaimOutcomes;

            if (requestedModuleVcKeys.Count > 0)
                DischargeRequestedModuleVcs(
                    VerifyRunner.BuildVerifiedProofIndex(propOutput.Results), WitnessedVariants(), cache);
        }
        else if (requestedModuleVcKeys.Count > 0)
        {
            DischargeRequestedModuleVcs(witnessedVariants: WitnessedVariants());
        }

        results.AddRange(deadReports.SelectMany(report => report.OperationalLosses));
        return new DriverRun(diagnostics, results)
        {
            DeadOutcomes = deadReports,
            ClaimOutcomes = claimOutcomes,
            BranchTables = _loaded.Rows.BranchTables,
            Failures = FailedExample.Describe(moduleList, results, _loaded.Rows.BranchTables),
            Withheld = FailedExample.WithheldClaims(moduleList, results),
        };
    }

    private List<DeadOutcomeReport> AskDeadOutcomes(
        List<EntryDescriptor> requested,
        List<ParsedModule> moduleList,
        List<string> pathList,
        IReadOnlyList<VerifyEntry> manifestEntries,
        List<VerificationResult> results,
        List<VerifyEntry> alreadyExecuted,
        CancellationToken cancellationToken)
    {
        var targets = requested.Select(d => d.TargetFunction).ToHashSet(StringComparer.Ordinal);
        var executed = alreadyExecuted.Select(e => (e.Name, e.TargetFunction)).ToHashSet();
        var rows = results.Where(r => targets.Contains(r.TargetFunction)).ToList();
        var pending = manifestEntries
            .Where(e => targets.Contains(e.TargetFunction) && !executed.Contains((e.Name, e.TargetFunction)))
            .ToList();
        var loaded = _loaded!;
        if (pending.Count > 0)
            rows.AddRange(loaded.Rows.Execute(pending, cancellationToken));
        var rowOutcomes = Coverage.RowOutcomes.Of(rows, loaded.Rows.BranchTables);
        var output = DeadOutcomeRule.Run(
            moduleList, VerifyRunner.OutcomesTakenByRows(rows, loaded.Rows.BranchTables),
            maxParallelSmt: 1, targets, cancellationToken: cancellationToken);
        var reports = new List<DeadOutcomeReport>(requested.Count);
        var transitionHosts = TransitionOwners.Targets(moduleList)
            .GroupBy(owner => owner.Target, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Host, StringComparer.Ordinal);
        var losses = DeadOutcomeRule.ResourceResults(output, moduleList, pathList);
        var boundModules = HirBinder.Bind(moduleList);
        foreach (var descriptor in requested)
        {
            var findings = output.Findings
                .Where(f => string.Equals(transitionHosts.GetValueOrDefault(
                    f.Owner.Target, f.Owner.Target),
                    descriptor.TargetFunction, StringComparison.Ordinal))
                .ToList();
            var function = boundModules
                .Select((module, i) => (module, i))
                .Where(m => string.Equals(pathList[m.i], descriptor.SourceFile, StringComparison.Ordinal))
                .SelectMany(m => BoundCheckOwner.Of(m.module)
                    .Where(owner => string.Equals(owner.Target, descriptor.TargetFunction, StringComparison.Ordinal)))
                .FirstOrDefault();
            reports.Add(new DeadOutcomeReport(
                descriptor.Name, descriptor.TargetFunction, descriptor.SourceFile, descriptor.LogicHash,
                function is null ? 0UL : DeadOutcomeRule.Fingerprint(function.AsBoundFunction()), findings)
            {
                Rows = [.. rowOutcomes.Where(r => string.Equals(r.Row.TargetFunction, descriptor.TargetFunction, StringComparison.Ordinal))],
                Sites = loaded.Rows.BranchTables,
                OperationalLosses = losses.Where(loss => transitionHosts.GetValueOrDefault(loss.TargetFunction, loss.TargetFunction) == descriptor.TargetFunction).ToArray(),
                Dead = output.Dead.GetValueOrDefault(descriptor.TargetFunction) ?? new HashSet<Coverage.OutcomeKey>(),
                OwnerDead = output.Dead.Where(pair => transitionHosts.GetValueOrDefault(pair.Key) == descriptor.TargetFunction)
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
            });
        }
        return reports;
    }

    private static string ModuleOf(string targetFunction)
    {
        targetFunction = CheckOwners.DeclarationTarget(targetFunction);
        var lastDot = targetFunction.LastIndexOf('.');
        return lastDot > 0 ? targetFunction.Substring(0, lastDot) : targetFunction;
    }

    private static List<EntryDescriptor> BuildEntries(
        IReadOnlyList<ModuleSnapshot> modules,
        IReadOnlyDictionary<string, ulong> targetHashes,
        bool collectProofEvidence)
    {
        var entries = new List<EntryDescriptor>();
        var boundModules = HirBinder.Bind([.. modules.Select(module => module.Module)]);
        var evidenceLocationFingerprint = collectProofEvidence
            ? EvidenceLocationFingerprint.Compute(boundModules)
            : (ulong?)null;
        for (var i = 0; i < modules.Count; i++)
        {
            var snapshot = modules[i];
            var module = boundModules[i];
            foreach (var decl in module.Declarations)
            {
                switch (decl)
                {
                    case BoundFunctionDecl fn:
                        AddVerifyEntries(entries, snapshot.FilePath, module.Name, fn.Name, fn.Verify, targetHashes);
                        AddProofConjectureEntries(entries, snapshot.FilePath, module.Name, fn.Name, fn.Forall,
                            targetHashes, evidenceLocationFingerprint, fn);
                        break;
                    case BoundTypeAliasDecl alias when alias.Verify.Length > 0:
                        AddAliasVerifyEntries(
                            entries, snapshot.FilePath, module.Name, alias, targetHashes);
                        break;

                    case BoundRecordDecl r when r.Transitions is { } rt:
                        if (rt.Verify.Length > 0)
                            AddVerifyEntries(entries, snapshot.FilePath, module.Name, r.Name, rt.Verify, targetHashes);
                        AddProofConjectureEntries(entries, snapshot.FilePath, module.Name, r.Name, rt.Forall,
                            targetHashes, evidenceLocationFingerprint, transitions: rt);
                        break;
                    case BoundUnionDecl u when u.Transitions is { } ut:
                        if (ut.Verify.Length > 0)
                            AddVerifyEntries(entries, snapshot.FilePath, module.Name, u.Name, ut.Verify, targetHashes);
                        AddProofConjectureEntries(entries, snapshot.FilePath, module.Name, u.Name, ut.Forall,
                            targetHashes, evidenceLocationFingerprint, transitions: ut);
                        break;
                }
            }
        }

        AddModuleVcEntries(entries, modules, boundModules, targetHashes);
        AddDeadOutcomeEntries(entries, modules, boundModules, targetHashes);
        return entries;
    }

    public static string DeadOutcomeEntryName(string function) => $"dead_outcomes_{function}";

    private static void AddDeadOutcomeEntries(
        List<EntryDescriptor> entries,
        IReadOnlyList<ModuleSnapshot> modules,
        IReadOnlyList<BoundModule> boundModules,
        IReadOnlyDictionary<string, ulong> targetHashes)
    {
        var rowHashes = BuildFunctionVerifyHashes(boundModules, targetHashes);
        for (var i = 0; i < modules.Count; i++)
        {
            var snapshot = modules[i];
            var module = boundModules[i];
            var functionEntries = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var fn in BoundCheckOwner.Of(module))
            {
                if (!fn.Evaluates) continue;
                var fqn = fn.Target;
                functionEntries.TryAdd(fqn, entries.Count);
                entries.Add(new EntryDescriptor(
                    Name: DeadOutcomeEntryName(CheckOwners.LocalTarget(fqn)),
                    SourceFile: snapshot.FilePath,
                    Line: fn.Location.Line,
                    Column: fn.Location.Column,
                    TargetFunction: fqn,
                    Kind: EntryKind.DeadOutcomes,
                    Tier: VcTier.Fast,
                    LogicHash: DeadOutcomeHash(targetHashes, rowHashes, fqn, fn)));
            }
            foreach (var (name, block, location) in TransitionRowOwners(module))
            {
                var fqn = $"{module.Name}.{name}";
                if (functionEntries.TryGetValue(fqn, out var shared))
                {
                    entries[shared] = entries[shared] with
                    {
                        LogicHash = LogicHasher.Combine(entries[shared].LogicHash, TransitionRowsHash(targetHashes, fqn, block)),
                    };
                    continue;
                }
                entries.Add(new EntryDescriptor(
                    Name: DeadOutcomeEntryName(name),
                    SourceFile: snapshot.FilePath,
                    Line: location.Line,
                    Column: location.Column,
                    TargetFunction: fqn,
                    Kind: EntryKind.DeadOutcomes,
                    Tier: VcTier.Fast,
                    LogicHash: TransitionRowsHash(targetHashes, fqn, block)));
            }
        }
    }

    internal static IEnumerable<(string Name, BoundTransitions Block, SourceLocation Location)> TransitionRowOwners(
        BoundModule module)
    {
        foreach (var decl in module.Declarations)
        {
            var block = decl switch
            {
                BoundRecordDecl r => r.Transitions,
                BoundUnionDecl u => u.Transitions,
                _ => null,
            };
            if (block is not null)
                yield return (decl.Name, block, decl.Location);
        }
    }

    private static ulong TransitionRowsHash(
        IReadOnlyDictionary<string, ulong> targetHashes, string owner, BoundTransitions block)
    {
        targetHashes.TryGetValue(owner, out var hash);
        foreach (var verify in block.Verify)
            foreach (var row in verify.Rows)
                hash = LogicHasher.RowHash(hash, row, owner, targetHashes);
        return LogicHasher.Combine(hash, EvidenceLocationFingerprint.Of(block));
    }

    private static ulong DeadOutcomeHash(
        IReadOnlyDictionary<string, ulong> targetHashes,
        IReadOnlyDictionary<string, ulong> rowHashes,
        string targetFunction,
        BoundCheckOwner fn)
    {
        targetHashes.TryGetValue(CheckOwners.DeclarationTarget(targetFunction), out var hash);
        hash = LogicHasher.Combine(hash, rowHashes.GetValueOrDefault(targetFunction));
        if (!fn.Visibility.EmitsPublic())
            hash = LogicHasher.Combine(hash, (ulong)fn.Visibility);
        return LogicHasher.Combine(hash, DeadOutcomeRule.Fingerprint(fn.AsBoundFunction()));
    }

    public static IReadOnlyDictionary<string, ulong> DeadOutcomeHashes(IReadOnlyList<ParsedModule> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var boundModules = HirBinder.Bind(modules);
        var targetHashes = LogicHasher.ComputeTargetHashes(modules);
        var rowHashes = BuildFunctionVerifyHashes(boundModules, targetHashes);
        var hashes = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach (var module in boundModules)
        {
            foreach (var fn in BoundCheckOwner.Of(module))
                if (fn.Evaluates)
                    hashes.TryAdd(fn.Target, DeadOutcomeHash(targetHashes, rowHashes, fn.Target, fn));
            foreach (var (name, block, _) in TransitionRowOwners(module))
            {
                // One entry with a function of the same name (review B8).
                var fqn = $"{module.Name}.{name}";
                var rows = TransitionRowsHash(targetHashes, fqn, block);
                hashes[fqn] = hashes.TryGetValue(fqn, out var function) ? LogicHasher.Combine(function, rows) : rows;
            }
        }
        return hashes;
    }

    public static ulong? DeadOutcomeEntryHash(IReadOnlyList<ParsedModule> modules, string targetFunction)
    {
        ArgumentNullException.ThrowIfNull(targetFunction);
        return DeadOutcomeEntryHashes(modules)(targetFunction);
    }

    public static Func<string, ulong?> DeadOutcomeEntryHashes(IReadOnlyList<ParsedModule> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var boundModules = HirBinder.Bind(modules);
        var hashes = new Lazy<(IReadOnlyDictionary<string, ulong> Targets, IReadOnlyDictionary<string, ulong> Rows)>(
            () =>
            {
                var targets = LogicHasher.ComputeTargetHashes(modules);
                return (targets, BuildFunctionVerifyHashes(boundModules, targets));
            });
        return targetFunction =>
        {
            ArgumentNullException.ThrowIfNull(targetFunction);
            var functions = boundModules
                .SelectMany(m => BoundCheckOwner.Of(m)
                    .Where(owner => owner.Evaluates
                        && string.Equals(owner.Target, targetFunction, StringComparison.Ordinal)))
                .Take(2)
                .ToList();
            if (functions.Count != 1) return null;
            var hash = DeadOutcomeHash(hashes.Value.Targets, hashes.Value.Rows, targetFunction, functions[0]);
            foreach (var module in boundModules)
                foreach (var (name, block, _) in TransitionRowOwners(module))
                    if (string.Equals($"{module.Name}.{name}", targetFunction, StringComparison.Ordinal))
                        return LogicHasher.Combine(hash, TransitionRowsHash(hashes.Value.Targets, targetFunction, block));
            return hash;
        };
    }

    private static void AddModuleVcEntries(
        List<EntryDescriptor> entries,
        IReadOnlyList<ModuleSnapshot> modules,
        IReadOnlyList<BoundModule> boundModules,
        IReadOnlyDictionary<string, ulong> targetHashes)
    {
        var moduleList = modules.Select(m => m.Module).ToList();
        var pathList = modules.Select(m => m.FilePath).ToList();
        var witnessVerifyHashes = BuildFunctionVerifyHashes(boundModules, targetHashes);
        var subjects = new Dictionary<(string Target, ModuleVcClaim Claim), int>();
        foreach (var subject in ModuleVcGenerator.CollectSubjects(moduleList, pathList))
        {
            // A subject's name holds its position, which an edit above it can give to another subject of the function.
            var ordinal = subjects[(subject.TargetFunction, subject.Claim)] =
                subjects.GetValueOrDefault((subject.TargetFunction, subject.Claim)) + 1;
            var logicHash = LogicHasher.Combine(ResolveModuleVcHash(subject.TargetFunction, targetHashes), (ulong)ordinal);
            if (subject.Claim == ModuleVcClaim.RejectionCompleteness &&
                witnessVerifyHashes.TryGetValue(subject.TargetFunction, out var witnessHash))
            {
                logicHash = LogicHasher.Combine(logicHash, witnessHash);
            }
            entries.Add(new EntryDescriptor(
                Name: subject.EntryName,
                SourceFile: subject.SourceFile,
                Line: subject.Line,
                Column: subject.Column,
                TargetFunction: subject.TargetFunction,
                Kind: EntryKind.ModuleVc,
                Tier: subject.Tier,
                LogicHash: logicHash,
                Claim: subject.Claim));
        }
    }

    private static Dictionary<string, ulong> BuildFunctionVerifyHashes(
        IEnumerable<BoundModule> modules, IReadOnlyDictionary<string, ulong> targetHashes)
    {
        var map = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            foreach (var fn in BoundCheckOwner.Of(module))
            {
                ulong hash = 0;
                foreach (var block in fn.VerifyBlocks)
                    foreach (var row in block.Rows)
                        hash = LogicHasher.RowHash(hash, row, CheckOwners.DeclarationTarget(fn.Target), targetHashes);
                map[fn.Target] = hash;
            }
        }
        return map;
    }

    private static ulong ResolveModuleVcHash(
        string target, IReadOnlyDictionary<string, ulong> targetHashes)
    {
        var name = target;
        while (true)
        {
            if (targetHashes.TryGetValue(name, out var hash)) return hash;
            var dot = name.LastIndexOf('.');
            if (dot <= 0) return 0UL;
            name = name.Substring(0, dot);
        }
    }

    private static void AddVerifyEntries(
        List<EntryDescriptor> entries,
        string file,
        string moduleName,
        string ownerName,
        ImmutableArray<BoundVerify> blocks,
        IReadOnlyDictionary<string, ulong> targetHashes)
    {
        var fqn = $"{moduleName}.{ownerName}";
        targetHashes.TryGetValue(fqn, out var hash);
        foreach (var block in blocks)
        {
            var rowHash = hash;
            for (int i = 0; i < block.Rows.Length; i++)
            {
                var assertion = block.Rows[i];
                // A continued history starts from the state its earlier rows leave.
                rowHash = LogicHasher.RowHash(
                    assertion.ContinuesHistory ? rowHash : hash, assertion, CheckOwners.DeclarationTarget(fqn), targetHashes);
                entries.Add(new EntryDescriptor(
                    Name: VerifyEntryNaming.EntryName(ownerName, block.Name, i, block.Rows.Length),
                    SourceFile: file,
                    Line: assertion.Location.Line,
                    Column: assertion.Location.Column,
                    TargetFunction: fqn,
                    Kind: EntryKind.Verify,
                    Tier: VcTier.Instant,
                    LogicHash: rowHash));
            }
        }
    }

    private static void AddAliasVerifyEntries(
        List<EntryDescriptor> entries, string file, string moduleName,
        BoundTypeAliasDecl alias, IReadOnlyDictionary<string, ulong> targetHashes)
    {
        var fqn = CheckOwners.CheckTarget(moduleName, alias.Name);
        targetHashes.TryGetValue(CheckOwners.DeclarationTarget(fqn), out var hash);
        foreach (var block in alias.Verify)
        {
            for (var i = 0; i < block.Rows.Length; i++)
            {
                var assertion = block.Rows[i];
                entries.Add(new EntryDescriptor(
                    Name: VerifyEntryNaming.AliasEntryName(
                        alias.Name, block.Name, i, block.Rows.Length),
                    SourceFile: file,
                    Line: assertion.Location.Line,
                    Column: assertion.Location.Column,
                    TargetFunction: fqn,
                    Kind: EntryKind.Verify,
                    Tier: VcTier.Instant,
                    LogicHash: LogicHasher.RowHash(hash, assertion, CheckOwners.DeclarationTarget(fqn), targetHashes)));
            }
        }
    }

    private static void AddProofConjectureEntries(
        List<EntryDescriptor> entries,
        string file,
        string moduleName,
        string owner,
        ImmutableArray<BoundForall> blocks,
        IReadOnlyDictionary<string, ulong> targetHashes,
        ulong? evidenceLocationFingerprint, BoundFunctionDecl? function = null, BoundTransitions? transitions = null)
    {
        var fqn = $"{moduleName}.{owner}";

        foreach (var forall in blocks)
        {
            var key = function is not null ? ProofClaimKeys.For(moduleName, function, forall, targetHashes).Key
                : transitions is not null ? ProofClaimKeys.For(moduleName, owner, transitions, forall, targetHashes).Key
                : ProofClaimKeys.For(moduleName, owner, forall, targetHashes);
            entries.Add(new EntryDescriptor(
                Name: VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, owner, forall.Name),
                SourceFile: file,
                Line: forall.Location.Line,
                Column: forall.Location.Column,
                TargetFunction: fqn,
                Kind: EntryKind.Forall,
                Tier: VcTier.Fast,
                LogicHash: evidenceLocationFingerprint is ulong locations
                    ? LogicHasher.Combine(key, locations)
                    : key));
        }
    }

    private bool EnsureStageLoaded(
        List<ParsedModule> moduleList,
        List<string> pathList,
        Trulic.Compiler.Config.TrulicProjectConfig? severities,
        List<CompilerDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        if (!_stale && ImplFilesChanged())
            _stale = true;

        if (!_stale && _loaded is { } cached)
        {
            diagnostics.AddRange(cached.Analysis.Diagnostics);
            return !VerificationPipeline.StopTheRun(diagnostics, severities);
        }

        var analysis = SemanticAnalyzer.AnalyzeComponent(moduleList);
        diagnostics.AddRange(analysis.Diagnostics);
        if (VerificationPipeline.StopTheRun(diagnostics, severities))
            return false;

        DisposeLoadContext();
        string? refusal = null;
        if (!moduleList.Any(m => (m.SyntaxTree is { } tree && ModuleSyntax.Of(tree)?.IsExtern == true) || m.ImplPaths.Count > 0)
            && EvaluatedRows.TryRun(analysis, pathList, out refusal, cancellationToken) is { } evaluated)
        {
            EvaluatorRefusal = null;
            _loaded = new LoadedStage(evaluated, analysis, new Dictionary<string, string>(StringComparer.Ordinal));
            _stale = false;
            return true;
        }
        EvaluatorRefusal = refusal;

        var load = ExecutionStage.Load(
            moduleList, pathList, config: null, _references, cancellationToken);
        diagnostics.AddRange(load.Diagnostics);
        if (load.Stage is null || VerificationPipeline.StopTheRun(diagnostics, severities))
        {
            load.Stage?.Dispose();
            return false;
        }

        var implStamps = load.ImplStamps is not null
            ? new Dictionary<string, string>(load.ImplStamps, StringComparer.Ordinal)
            : HostSourceStamps.ComputeForPaths(load.ImplFiles);
        _loaded = new LoadedStage(new CompiledRows(load.Stage, load.BranchTables), analysis, implStamps);
        _stale = false;
        return true;
    }

    /// <summary>Whether the rows of the current load ran on the Core-IR evaluator rather than compiled C#.</summary>
    internal bool RowsOnEvaluator => _loaded?.Rows is EvaluatedRows;

    /// <summary>Why the evaluator did not run the rows of the last load of a closure with no extern module, if it did
    /// not.</summary>
    internal string? EvaluatorRefusal { get; private set; }

    private void DisposeLoadContext()
    {
        if (_loaded is not null)
        {
            _loaded.Rows.Dispose();
            _loaded = null;
        }
    }

    public void Dispose() => DisposeLoadContext();

    private sealed record ModuleSnapshot(string FilePath, SourceModule Source)
    {
        public ParsedModule Module => Source.Module;
    }

    private sealed record LoadedStage(
        IRowStage Rows,
        AnalysisResult Analysis,
        IReadOnlyDictionary<string, string> ImplStamps);

    /// <summary>The verify rows of one load, the branch tables their evidence indexes, and how to run them.</summary>
    private interface IRowStage : IDisposable
    {
        IReadOnlyList<VerifyEntry> Entries { get; }

        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> BranchTables { get; }

        IReadOnlyList<VerificationResult> Execute(IReadOnlyList<VerifyEntry> entries, CancellationToken cancellationToken);
    }

    /// <summary>The rows of the emitted C#, compiled and loaded in a collectible load context.</summary>
    private sealed class CompiledRows(
        ExecutionStage stage,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables) : IRowStage
    {
        private IReadOnlyList<VerifyEntry>? _entries;

        public IReadOnlyList<VerifyEntry> Entries => _entries ??= stage.DiscoverManifestEntries();

        public IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> BranchTables => branchTables;

        public IReadOnlyList<VerificationResult> Execute(
            IReadOnlyList<VerifyEntry> entries, CancellationToken cancellationToken) =>
            stage.Execute(entries, cancellationToken);

        public void Dispose() => stage.Dispose();
    }

    /// <summary>The rows of a closure with no extern module, run once on the Core-IR evaluator when the closure loads
    /// (ADR-0049). Every row runs, in manifest order, so all the evidence of a load indexes one set of branch tables;
    /// a later request reads the results it holds.</summary>
    private sealed class EvaluatedRows : IRowStage
    {
        private readonly Dictionary<VerifyEntry, VerificationResult> _results;

        private EvaluatedRows(
            IReadOnlyList<VerifyEntry> entries,
            Dictionary<VerifyEntry, VerificationResult> results,
            IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables)
        {
            Entries = entries;
            _results = results;
            BranchTables = branchTables;
        }

        public IReadOnlyList<VerifyEntry> Entries { get; }

        public IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> BranchTables { get; }

        public IReadOnlyList<VerificationResult> Execute(
            IReadOnlyList<VerifyEntry> entries, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return entries.Select(entry => _results[entry]).ToList();
        }

        public void Dispose()
        {
        }

        /// <summary>Runs every row of <paramref name="analysis"/> on an evaluator over it. Returns null, with the reason
        /// in <paramref name="refusal"/>, when the evaluator cannot lower the program or refuses a row: the load then
        /// compiles the rows as C#.</summary>
        public static EvaluatedRows? TryRun(
            AnalysisResult analysis, IReadOnlyList<string> modulePaths, out string? refusal, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CoreEvaluator evaluator;
            try
            {
                evaluator = CoreEvaluator.Build(analysis.Modules, modulePaths, config: null, typed: analysis.Analyses);
            }
#pragma warning disable CA1031 // A program the evaluator cannot lower compiles as C#; the reason is kept.
            catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
            {
                refusal = $"the evaluator cannot lower the program: {ex.Message}";
                return null;
            }

            // One row at a time: the first refusal ends the run, and the load compiles.
            var entries = new List<VerifyEntry>(evaluator.Rows.Count);
            var byEntry = new Dictionary<VerifyEntry, VerificationResult>(ReferenceEqualityComparer.Instance);
            foreach (var row in evaluator.Rows)
            {
                var result = VerificationExecutor.Run(
                    [row.Entry], recordCalls: true, captureTraceOnFailure: true, cancellationToken)[0];
                if (row.Refusal is { } reason)
                {
                    refusal = $"{row.Entry.TargetFunction} {row.Entry.Name}: {reason}";
                    return null;
                }
                entries.Add(row.Entry);
                byEntry[row.Entry] = result;
            }

            refusal = null;
            return new EvaluatedRows(entries, byEntry, evaluator.BranchTables);
        }
    }

    private static CompilerDiagnostic? StoppedBy(
        IReadOnlyList<CompilerDiagnostic> diagnostics, Trulic.Compiler.Config.TrulicProjectConfig? severities) =>
        diagnostics.FirstOrDefault(d => VerificationPipeline.StopsTheRun(d, severities))
        ?? diagnostics.FirstOrDefault(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
}

/// <summary>How a driver reads modules that belong to projects (ADR-0050).</summary>
/// <param name="Measures">False for a file of a referenced project: the driver lists no entry for it.</param>
/// <param name="Blocker">An error of the projects of the requested entries' files that stops a run, or null.</param>
public sealed record DriverProjectRules(
    Func<string, bool> Measures,
    Func<IReadOnlyList<string>, CompilerDiagnostic?> Blocker);

public sealed record DriverRun(
    IReadOnlyList<CompilerDiagnostic> Diagnostics,
    IReadOnlyList<VerificationResult> Results)
{
    internal Dictionary<VerificationResult, FailedExample> Failures { get; init; } = [];

    internal Dictionary<VerificationResult, VerificationResult> Withheld { get; init; } = [];

    public IReadOnlyList<DeadOutcomeReport> DeadOutcomes { get; init; } = [];

    public IReadOnlyDictionary<string, IReadOnlyList<Coverage.OutcomeKey>> ClaimOutcomes { get; init; } =
        new Dictionary<string, IReadOnlyList<Coverage.OutcomeKey>>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> BranchTables { get; init; } =
        new Dictionary<string, IReadOnlyList<EmittedBranchSite>>(StringComparer.Ordinal);

    public CompilerDiagnostic? StoppedBy { get; init; }
}

public sealed record DeadOutcomeReport(
    string EntryName,
    string TargetFunction,
    string SourceFile,
    ulong LogicHash,
    ulong FunctionFingerprint,
    IReadOnlyList<DeadOutcomeRule.Finding> Findings)
{
    public IReadOnlyList<VerificationResult> OperationalLosses { get; init; } = [];

    public IReadOnlyList<Coverage.RowOutcomes> Rows { get; init; } = [];

    public IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> Sites { get; init; } =
        new Dictionary<string, IReadOnlyList<EmittedBranchSite>>(StringComparer.Ordinal);

    public IReadOnlySet<Coverage.OutcomeKey> Dead { get; init; } = new HashSet<Coverage.OutcomeKey>();

    public IReadOnlyDictionary<string, IReadOnlySet<Coverage.OutcomeKey>> OwnerDead { get; init; } =
        new Dictionary<string, IReadOnlySet<Coverage.OutcomeKey>>(StringComparer.Ordinal);
}
