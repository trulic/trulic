using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Runtime.Verification;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Verification;

public sealed class IncrementalDriver : IIncrementalDriver, IMutationBaselineSource
{
    private readonly List<ModuleSnapshot> _modules;
    private IReadOnlyDictionary<string, ulong> _targetHashes;
    private IReadOnlyList<EntryDescriptor> _entries;
    private readonly Microsoft.CodeAnalysis.MetadataReference[] _references;
    private readonly string? _cacheRoot;
    private readonly bool _collectProofEvidence;
    private readonly Func<Trulic.Compiler.Config.TrulicProjectConfig?> _configuredSeverities;

    private LoadedStage? _loaded;
    private int _loadCount;
    private bool _stale = true;

    internal int BaselineLoadCount => Volatile.Read(ref _loadCount);

    int IMutationBaselineSource.BaselineLoadCount => BaselineLoadCount;

    private IncrementalDriver(
        List<ModuleSnapshot> modules,
        string? cacheRoot,
        bool collectProofEvidence,
        Func<Trulic.Compiler.Config.TrulicProjectConfig?>? configuredSeverities)
    {
        _modules = modules;
        _cacheRoot = cacheRoot;
        _collectProofEvidence = collectProofEvidence;
        _configuredSeverities = configuredSeverities ?? (static () => null);
        _references = VerificationPipeline.BuildReferences();
        _targetHashes = LogicHasher.ComputeTargetHashes(_modules.Select(m => m.Module).ToList());
        _entries = BuildEntries(_modules, _targetHashes, _collectProofEvidence);
    }

    public static IncrementalDriver Create(
        IReadOnlyList<(string FilePath, ModuleDecl Module)> modules,
        Func<Trulic.Compiler.Config.TrulicProjectConfig?>? configuredSeverities,
        string? cacheRoot = null,
        bool collectProofEvidence = false)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var snapshots = modules
            .Select(p => new ModuleSnapshot(p.FilePath, p.Module))
            .ToList();
        return new IncrementalDriver(snapshots, cacheRoot, collectProofEvidence, configuredSeverities);
    }

    public void ApplyEdit(string filePath, ModuleDecl newModule)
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
        _entries = BuildEntries(_modules, _targetHashes, _collectProofEvidence);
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
        if (!EnsureStageLoaded(moduleList, pathList, severities, diagnostics, out _, cancellationToken))
            return new DriverRun(diagnostics, results) { StoppedBy = StoppedBy(diagnostics, severities) };

        var stage = _loaded!.Stage;
        var manifestEntries = stage.DiscoverManifestEntries();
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
            {
                var verifiedProofs = VerifyRunner.BuildVerifiedProofIndex(propOutput.Results);
                var witnessResults = results;
                var alreadyExecuted = new HashSet<(string, string)>(
                    filteredVerify.Select(e => (e.Name, e.TargetFunction)));
                var witnessEntries = manifestEntries
                    .Where(e => requestedVcModules.Contains(ModuleOf(e.TargetFunction)) &&
                                !alreadyExecuted.Contains((e.Name, e.TargetFunction)))
                    .ToList();
                if (witnessEntries.Count > 0)
                {
                    witnessResults = new List<VerificationResult>(results);
                    witnessResults.AddRange(stage.Execute(witnessEntries, cancellationToken));
                }
                var witnessedVariants = RejectionWitnessIndex.Build(moduleList, witnessResults);
                DischargeRequestedModuleVcs(verifiedProofs, witnessedVariants, cache);
            }
        }
        else if (requestedModuleVcKeys.Count > 0)
        {
            DischargeRequestedModuleVcs();
        }

        results.AddRange(deadReports.SelectMany(report => report.OperationalLosses));
        return new DriverRun(diagnostics, results)
        {
            DeadOutcomes = deadReports,
            ClaimOutcomes = claimOutcomes,
            BranchTables = _loaded.BranchTables,
        };
    }

    private List<DeadOutcomeReport> AskDeadOutcomes(
        List<EntryDescriptor> requested,
        List<ModuleDecl> moduleList,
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
            rows.AddRange(loaded.Stage.Execute(pending, cancellationToken));
        var rowOutcomes = Coverage.RowOutcomes.Of(rows, loaded.BranchTables);
        var output = DeadOutcomeRule.Run(
            moduleList, VerifyRunner.OutcomesTakenByRows(rows, loaded.BranchTables),
            maxParallelSmt: 1, targets, cancellationToken);
        var reports = new List<DeadOutcomeReport>(requested.Count);
        var transitionHosts = TransitionDecoration.Expand(moduleList).SelectMany(TransitionOwners.Of)
            .GroupBy(owner => owner.Target, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Host, StringComparer.Ordinal);
        var losses = DeadOutcomeRule.ResourceResults(output, moduleList, pathList);
        foreach (var descriptor in requested)
        {
            var findings = output.Findings
                .Where(f => string.Equals(transitionHosts.GetValueOrDefault(
                    CheckOwners.Target(moduleList[f.ModuleIndex], f.Function), CheckOwners.Target(moduleList[f.ModuleIndex], f.Function)),
                    descriptor.TargetFunction, StringComparison.Ordinal))
                .ToList();
            var function = moduleList
                .Select((module, i) => (module, i))
                .Where(m => string.Equals(pathList[m.i], descriptor.SourceFile, StringComparison.Ordinal))
                .SelectMany(m => CheckOwners.Functions(m.module)
                    .Where(f => string.Equals(CheckOwners.Target(m.module, f), descriptor.TargetFunction, StringComparison.Ordinal)))
                .FirstOrDefault();
            reports.Add(new DeadOutcomeReport(
                descriptor.Name, descriptor.TargetFunction, descriptor.SourceFile, descriptor.LogicHash,
                function is null ? 0UL : DeadOutcomeRule.Fingerprint(function), findings)
            {
                Rows = [.. rowOutcomes.Where(r => string.Equals(r.Row.TargetFunction, descriptor.TargetFunction, StringComparison.Ordinal))],
                Sites = loaded.BranchTables,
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
        var evidenceLocationFingerprint = collectProofEvidence
            ? EvidenceLocationFingerprint.Compute(modules.Select(module => module.Module).ToList())
            : (ulong?)null;
        foreach (var snapshot in modules)
        {
            var module = snapshot.Module;
            foreach (var decl in module.Declarations)
            {
                switch (decl)
                {
                    case FunctionDecl fn:
                        AddVerifyEntries(entries, snapshot.FilePath, module.Name, fn.Name, fn.VerifyBlocks, targetHashes);
                        AddProofConjectureEntries(entries, snapshot.FilePath, module.Name, fn.Name, fn.ForallBlocks,
                            targetHashes, evidenceLocationFingerprint);
                        break;
                    case TypeAliasDecl alias when alias.VerifyBlocks.Count > 0:
                        AddAliasVerifyEntries(
                            entries, snapshot.FilePath, module.Name, alias, targetHashes);
                        break;

                    case ShapeDecl s when s.Transitions is { } st:
                        if (st.VerifyBlocks.Count > 0)
                            AddVerifyEntries(entries, snapshot.FilePath, module.Name, s.Name, st.VerifyBlocks, targetHashes);
                        AddProofConjectureEntries(entries, snapshot.FilePath, module.Name, s.Name, st.ForallBlocks,
                            targetHashes, evidenceLocationFingerprint);
                        break;
                    case EntityDecl e when e.Transitions is { } et:
                        if (et.VerifyBlocks.Count > 0)
                            AddVerifyEntries(entries, snapshot.FilePath, module.Name, e.Name, et.VerifyBlocks, targetHashes);
                        AddProofConjectureEntries(entries, snapshot.FilePath, module.Name, e.Name, et.ForallBlocks,
                            targetHashes, evidenceLocationFingerprint);
                        break;
                    case UnionDecl u when u.Transitions is { } ut:
                        if (ut.VerifyBlocks.Count > 0)
                            AddVerifyEntries(entries, snapshot.FilePath, module.Name, u.Name, ut.VerifyBlocks, targetHashes);
                        AddProofConjectureEntries(entries, snapshot.FilePath, module.Name, u.Name, ut.ForallBlocks,
                            targetHashes, evidenceLocationFingerprint);
                        break;
                }
            }
        }

        AddModuleVcEntries(entries, modules, targetHashes);
        AddDeadOutcomeEntries(entries, modules, targetHashes);
        return entries;
    }

    public static string DeadOutcomeEntryName(string function) => $"dead_outcomes_{function}";

    private static void AddDeadOutcomeEntries(
        List<EntryDescriptor> entries,
        IReadOnlyList<ModuleSnapshot> modules,
        IReadOnlyDictionary<string, ulong> targetHashes)
    {
        var rowHashes = BuildFunctionVerifyHashes(modules.Select(s => s.Module));
        foreach (var snapshot in modules)
        {
            var functionEntries = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var fn in CheckOwners.Functions(snapshot.Module))
            {
                if (fn.Body is null) continue;
                var fqn = CheckOwners.Target(snapshot.Module, fn);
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
            foreach (var (name, block, location) in TransitionRowOwners(snapshot.Module))
            {
                var fqn = $"{snapshot.Module.Name}.{name}";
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

    internal static IEnumerable<(string Name, TransitionsBlock Block, SourceLocation Location)> TransitionRowOwners(
        ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            var (name, block) = decl switch
            {
                ShapeDecl s => (s.Name, s.Transitions),
                EntityDecl e => (e.Name, e.Transitions),
                UnionDecl u => (u.Name, u.Transitions),
                _ => (null, null),
            };
            if (name is not null && block is not null)
                yield return (name, block, decl.Location);
        }
    }

    private static ulong TransitionRowsHash(
        IReadOnlyDictionary<string, ulong> targetHashes, string owner, TransitionsBlock block)
    {
        targetHashes.TryGetValue(owner, out var hash);
        foreach (var verify in block.VerifyBlocks)
            foreach (var assertion in verify.Assertions)
                hash = LogicHasher.Combine(
                    LogicHasher.FoldReferencedDependencies(hash, assertion, owner, targetHashes),
                    LogicHasher.NodeHash(assertion));
        return LogicHasher.Combine(hash, EvidenceLocationFingerprint.Of(block));
    }

    private static ulong DeadOutcomeHash(
        IReadOnlyDictionary<string, ulong> targetHashes,
        IReadOnlyDictionary<string, ulong> rowHashes,
        string targetFunction,
        FunctionDecl fn)
    {
        targetHashes.TryGetValue(CheckOwners.DeclarationTarget(targetFunction), out var hash);
        hash = LogicHasher.Combine(hash, rowHashes.GetValueOrDefault(targetFunction));
        foreach (var block in fn.VerifyBlocks)
            foreach (var assertion in block.Assertions)
                hash = LogicHasher.FoldReferencedDependencies(hash, assertion, CheckOwners.DeclarationTarget(targetFunction), targetHashes);
        if (!fn.Visibility.EmitsPublic())
            hash = LogicHasher.Combine(hash, (ulong)fn.Visibility);
        return LogicHasher.Combine(hash, DeadOutcomeRule.Fingerprint(fn));
    }

    public static IReadOnlyDictionary<string, ulong> DeadOutcomeHashes(IReadOnlyList<ModuleDecl> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var targetHashes = LogicHasher.ComputeTargetHashes(modules);
        var rowHashes = BuildFunctionVerifyHashes(modules);
        var hashes = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            foreach (var fn in CheckOwners.Functions(module))
                if (fn.Body is not null)
                    hashes.TryAdd(CheckOwners.Target(module, fn), DeadOutcomeHash(targetHashes, rowHashes, CheckOwners.Target(module, fn), fn));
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

    public static ulong? DeadOutcomeEntryHash(IReadOnlyList<ModuleDecl> modules, string targetFunction)
    {
        ArgumentNullException.ThrowIfNull(targetFunction);
        return DeadOutcomeEntryHashes(modules)(targetFunction);
    }

    public static Func<string, ulong?> DeadOutcomeEntryHashes(IReadOnlyList<ModuleDecl> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var hashes = new Lazy<(IReadOnlyDictionary<string, ulong> Targets, IReadOnlyDictionary<string, ulong> Rows)>(
            () => (LogicHasher.ComputeTargetHashes(modules), BuildFunctionVerifyHashes(modules)));
        return targetFunction =>
        {
            ArgumentNullException.ThrowIfNull(targetFunction);
            var functions = modules
                .SelectMany(m => CheckOwners.Functions(m)
                    .Where(f => f.Body is not null
                        && string.Equals(CheckOwners.Target(m, f), targetFunction, StringComparison.Ordinal)))
                .Take(2)
                .ToList();
            if (functions.Count != 1) return null;
            var hash = DeadOutcomeHash(hashes.Value.Targets, hashes.Value.Rows, targetFunction, functions[0]);
            foreach (var module in modules)
                foreach (var (name, block, _) in TransitionRowOwners(module))
                    if (string.Equals($"{module.Name}.{name}", targetFunction, StringComparison.Ordinal))
                        return LogicHasher.Combine(hash, TransitionRowsHash(hashes.Value.Targets, targetFunction, block));
            return hash;
        };
    }

    private static void AddModuleVcEntries(
        List<EntryDescriptor> entries,
        IReadOnlyList<ModuleSnapshot> modules,
        IReadOnlyDictionary<string, ulong> targetHashes)
    {
        try
        {
            var moduleList = modules.Select(m => m.Module).ToList();
            var pathList = modules.Select(m => m.FilePath).ToList();
            var witnessVerifyHashes = BuildFunctionVerifyHashes(modules.Select(s => s.Module));
            foreach (var subject in ModuleVcGenerator.CollectSubjects(moduleList, pathList))
            {
                var logicHash = ResolveModuleVcHash(subject.TargetFunction, targetHashes);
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
#pragma warning disable CA1031 // enumeration must never crash the edit lane; VCs reappear next cycle
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    private static Dictionary<string, ulong> BuildFunctionVerifyHashes(
        IEnumerable<ModuleDecl> modules)
    {
        var map = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            foreach (var fn in CheckOwners.Functions(module))
            {
                ulong hash = 0;
                foreach (var block in fn.VerifyBlocks)
                    foreach (var assertion in block.Assertions)
                        hash = LogicHasher.Combine(hash, LogicHasher.NodeHash(assertion));
                map[CheckOwners.Target(module, fn)] = hash;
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
        IReadOnlyList<VerifyBlock> blocks,
        IReadOnlyDictionary<string, ulong> targetHashes)
    {
        var fqn = $"{moduleName}.{ownerName}";
        targetHashes.TryGetValue(fqn, out var hash);
        foreach (var block in blocks)
        {
            for (int i = 0; i < block.Assertions.Count; i++)
            {
                var assertion = block.Assertions[i];
                entries.Add(new EntryDescriptor(
                    Name: VerifyEntryNaming.EntryName(ownerName, block.Name, i, block.Assertions.Count),
                    SourceFile: file,
                    Line: assertion.Location.Line,
                    Column: assertion.Location.Column,
                    TargetFunction: fqn,
                    Kind: EntryKind.Verify,
                    Tier: VcTier.Instant,
                    LogicHash: LogicHasher.Combine(
                        LogicHasher.FoldReferencedDependencies(hash, assertion, CheckOwners.DeclarationTarget(fqn), targetHashes),
                        LogicHasher.NodeHash(assertion))));
            }
        }
    }

    private static void AddAliasVerifyEntries(
        List<EntryDescriptor> entries, string file, string moduleName,
        TypeAliasDecl alias, IReadOnlyDictionary<string, ulong> targetHashes)
    {
        var fqn = CheckOwners.CheckTarget(moduleName, alias.Name);
        targetHashes.TryGetValue(CheckOwners.DeclarationTarget(fqn), out var hash);
        foreach (var block in alias.VerifyBlocks)
        {
            for (var i = 0; i < block.Assertions.Count; i++)
            {
                var assertion = block.Assertions[i];
                entries.Add(new EntryDescriptor(
                    Name: VerifyEntryNaming.AliasEntryName(
                        alias.Name, block.Name, i, block.Assertions.Count),
                    SourceFile: file,
                    Line: assertion.Location.Line,
                    Column: assertion.Location.Column,
                    TargetFunction: fqn,
                    Kind: EntryKind.Verify,
                    Tier: VcTier.Instant,
                    LogicHash: LogicHasher.Combine(
                        LogicHasher.FoldReferencedDependencies(hash, assertion, CheckOwners.DeclarationTarget(fqn), targetHashes),
                        LogicHasher.NodeHash(assertion))));
            }
        }
    }

    private static void AddProofConjectureEntries(
        List<EntryDescriptor> entries,
        string file,
        string moduleName,
        string owner,
        IReadOnlyList<ForallBlock> blocks,
        IReadOnlyDictionary<string, ulong> targetHashes,
        ulong? evidenceLocationFingerprint)
    {
        var fqn = $"{moduleName}.{owner}";

        foreach (var forall in blocks)
        {
            entries.Add(new EntryDescriptor(
                Name: VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, owner, forall.Name),
                SourceFile: file,
                Line: forall.Location.Line,
                Column: forall.Location.Column,
                TargetFunction: fqn,
                Kind: EntryKind.Forall,
                Tier: VcTier.Fast,
                LogicHash: evidenceLocationFingerprint is ulong locations
                    ? LogicHasher.Combine(ProofClaimKeys.For(moduleName, owner, forall, targetHashes), locations)
                    : ProofClaimKeys.For(moduleName, owner, forall, targetHashes)));
        }
    }

    private bool EnsureStageLoaded(
        List<ModuleDecl> moduleList,
        List<string> pathList,
        Trulic.Compiler.Config.TrulicProjectConfig? severities,
        List<CompilerDiagnostic> diagnostics,
        out bool didCompile,
        CancellationToken cancellationToken)
    {
        didCompile = false;
        if (!_stale && ImplFilesChanged())
            _stale = true;

        if (!_stale && _loaded is { } cached)
        {
            diagnostics.AddRange(cached.Analysis.Diagnostics);
            return !VerificationPipeline.StopTheRun(diagnostics, severities);
        }

        var analysis = SemanticAnalyzer.Analyze(moduleList);
        diagnostics.AddRange(analysis.Diagnostics);
        if (VerificationPipeline.StopTheRun(diagnostics, severities))
            return false;

        DisposeLoadContext();
        var load = ExecutionStage.Load(
            moduleList, pathList, config: null, _references, cancellationToken);
        Interlocked.Increment(ref _loadCount);
        didCompile = true;
        diagnostics.AddRange(load.Diagnostics);
        if (load.Stage is null || VerificationPipeline.StopTheRun(diagnostics, severities))
        {
            load.Stage?.Dispose();
            return false;
        }

        var implStamps = load.ImplStamps is not null
            ? new Dictionary<string, string>(load.ImplStamps, StringComparer.Ordinal)
            : HostSourceStamps.ComputeForPaths(load.ImplFiles);
        _loaded = new LoadedStage(load.Stage, analysis, load.BranchTables, implStamps);
        _stale = false;
        return true;
    }

    internal IMutationBaselineLease? TryAcquireWarmMutationBaselineLease(
        IReadOnlySet<string>? runModuleNames,
        string? configDirectory,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_stale || _loaded is not { } cached || ImplFilesChanged())
            return null;

        var severities = _configuredSeverities();
        var diagnostics = new List<CompilerDiagnostic>(cached.Analysis.Diagnostics);
        if (VerificationPipeline.StopTheRun(diagnostics, severities))
            return null;

        if (!cached.Stage.TryRetain())
            return null;

        var moduleList = _modules.Select(m => m.Module).ToList();
        var pathList = _modules.Select(m => m.FilePath).ToList();
        var moduleNames = moduleList.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        return new RetainedMutationBaselineLease(
            cached.Stage,
            cached.Analysis.Modules,
            pathList,
            cached.BranchTables,
            new Dictionary<string, string>(cached.ImplStamps, StringComparer.Ordinal),
            diagnostics,
            severities,
            configDirectory,
            runModuleNames,
            moduleNames,
            BaselineLoadCount,
            false,
            []);
    }

    internal IMutationBaselineLease AcquireMutationBaselineLease(
        IReadOnlySet<string>? runModuleNames,
        string? configDirectory,
        CancellationToken cancellationToken = default)
    {
        var moduleList = _modules.Select(m => m.Module).ToList();
        var pathList = _modules.Select(m => m.FilePath).ToList();
        var severities = _configuredSeverities();
        var diagnostics = new List<CompilerDiagnostic>();
        var driverModuleNames = moduleList.Select(m => m.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();

        if (!EnsureStageLoaded(moduleList, pathList, severities, diagnostics, out var didCompile, cancellationToken))
        {
            var effectiveDiags = severities is null
                ? diagnostics
                : Trulic.Compiler.Config.TrulicProjectConfigLoader.ApplyOverrides(diagnostics, severities);
            var offenders = effectiveDiags
                .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
                .Select(d => $"{d.Code}: {d.Message}")
                .ToList();
            var unavailable = new WarmMutationBaseline(
                Trulic.Runtime.Result.Error<MutationBaseline, MutationBaselineRejection>(
                    new MutationBaselineRejection("baseline run has error diagnostics", offenders)),
                moduleList,
                HostSourceStamps.ComputeForModules(moduleList, pathList),
                BaselineLoadCount,
                didCompile,
                didCompile ? driverModuleNames : []);
            return new ImmediateMutationBaselineLease(unavailable);
        }

        var loaded = _loaded!;
        ObjectDisposedException.ThrowIf(!loaded.Stage.TryRetain(), typeof(ExecutionStage));

        var moduleNames = moduleList.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        return new RetainedMutationBaselineLease(
            loaded.Stage,
            loaded.Analysis.Modules,
            pathList,
            loaded.BranchTables,
            new Dictionary<string, string>(loaded.ImplStamps, StringComparer.Ordinal),
            diagnostics,
            severities,
            configDirectory,
            runModuleNames,
            moduleNames,
            BaselineLoadCount,
            didCompile,
            didCompile ? driverModuleNames : []);
    }

    internal WarmMutationBaseline CaptureMutationBaseline(
        IReadOnlySet<string>? runModuleNames,
        string? configDirectory,
        CancellationToken cancellationToken = default)
    {
        using var lease = AcquireMutationBaselineLease(runModuleNames, configDirectory, cancellationToken);
        return lease.Execute(cancellationToken);
    }

    IMutationBaselineLease? IMutationBaselineSource.TryAcquireWarmMutationBaselineLease(
        IReadOnlySet<string>? runModuleNames,
        string? configDirectory,
        CancellationToken cancellationToken) =>
        TryAcquireWarmMutationBaselineLease(runModuleNames, configDirectory, cancellationToken);

    IMutationBaselineLease IMutationBaselineSource.AcquireMutationBaselineLease(
        IReadOnlySet<string>? runModuleNames,
        string? configDirectory,
        CancellationToken cancellationToken) =>
        AcquireMutationBaselineLease(runModuleNames, configDirectory, cancellationToken);

    WarmMutationBaseline IMutationBaselineSource.CaptureMutationBaseline(
        IReadOnlySet<string>? runModuleNames,
        string? configDirectory,
        CancellationToken cancellationToken) =>
        CaptureMutationBaseline(runModuleNames, configDirectory, cancellationToken);

    internal static Action<IReadOnlyList<ModuleDecl>>? BeforeWarmBaselineRowsExecuteForTest { get; set; }

    private sealed class ImmediateMutationBaselineLease(WarmMutationBaseline result) : IMutationBaselineLease
    {
        public WarmMutationBaseline Execute(CancellationToken cancellationToken = default) => result;
        public void Dispose() { }
    }

    private sealed class RetainedMutationBaselineLease(
        ExecutionStage stage,
        IReadOnlyList<ModuleDecl> analyzedModules,
        List<string> pathList,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables,
        Dictionary<string, string> implStamps,
        List<CompilerDiagnostic> diagnostics,
        Trulic.Compiler.Config.TrulicProjectConfig? severities,
        string? configDirectory,
        IReadOnlySet<string>? runModuleNames,
        HashSet<string> moduleNames,
        int baselineLoadCount,
        bool didCompile,
        IReadOnlyList<string> compiledModules) : IMutationBaselineLease
    {
        private int _disposed;

        public WarmMutationBaseline Execute(CancellationToken cancellationToken = default)
        {
            BeforeWarmBaselineRowsExecuteForTest?.Invoke(analyzedModules);
            cancellationToken.ThrowIfCancellationRequested();

            var manifestEntries = stage.DiscoverManifestEntries();
            var selectedEntries = runModuleNames is null
                ? manifestEntries
                : manifestEntries.Where(entry => BelongsToModules(entry.TargetFunction, runModuleNames, moduleNames)).ToList();

            var results = selectedEntries.Count > 0
                ? stage.Execute(selectedEntries, cancellationToken, recordCalls: true)
                : Array.Empty<VerificationResult>();

            var verifyRun = new VerifyRun(diagnostics, results)
            {
                Modules = analyzedModules,
                ModulePaths = pathList,
                BranchTables = branchTables,
            };
            var baseline = MutationBaseline.From(
                verifyRun, severities, configDirectory, skipFailedDeclarations: true);
            return new WarmMutationBaseline(
                baseline,
                analyzedModules,
                implStamps,
                baselineLoadCount,
                didCompile,
                compiledModules);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                stage.Release();
        }
    }

    private static bool BelongsToModules(
        string targetFunction,
        IReadOnlySet<string> includedModules,
        HashSet<string> knownModules)
    {
        var moduleName = MutationScope.ResolveModuleName(
            targetFunction, name => includedModules.Contains(name) || knownModules.Contains(name));
        return moduleName is not null && includedModules.Contains(moduleName);
    }

    private void DisposeLoadContext()
    {
        if (_loaded is not null)
        {
            _loaded.Stage.Dispose();
            _loaded = null;
        }
    }

    public void Dispose() => DisposeLoadContext();

    private sealed record ModuleSnapshot(string FilePath, ModuleDecl Module);

    private sealed record LoadedStage(
        ExecutionStage Stage,
        AnalysisResult Analysis,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> BranchTables,
        IReadOnlyDictionary<string, string> ImplStamps);

    private static CompilerDiagnostic? StoppedBy(
        IReadOnlyList<CompilerDiagnostic> diagnostics, Trulic.Compiler.Config.TrulicProjectConfig? severities) =>
        diagnostics.FirstOrDefault(d => VerificationPipeline.StopsTheRun(d, severities))
        ?? diagnostics.FirstOrDefault(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
}

public sealed record DriverRun(
    IReadOnlyList<CompilerDiagnostic> Diagnostics,
    IReadOnlyList<VerificationResult> Results)
{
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
