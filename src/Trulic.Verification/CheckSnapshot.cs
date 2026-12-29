using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;

namespace Trulic.Verification;

internal enum SnapshotLoadStatus
{
    Ok,
    Missing,
    Corrupt,
}

internal readonly record struct SnapshotLoadResult
{
    public SnapshotLoadStatus Status { get; }

    public CheckSnapshot? Snapshot { get; }

    private SnapshotLoadResult(SnapshotLoadStatus status, CheckSnapshot? snapshot)
    {
        Status = status;
        Snapshot = snapshot;
    }

    public static SnapshotLoadResult Loaded(CheckSnapshot snapshot) => new(SnapshotLoadStatus.Ok, snapshot);

    public static SnapshotLoadResult Missing { get; } = new(SnapshotLoadStatus.Missing, null);

    public static SnapshotLoadResult Corrupt { get; } = new(SnapshotLoadStatus.Corrupt, null);
}

internal enum SnapshotTrustKind
{
    Trusted,
    Missing,
    Corrupt,
    PartialCoverage,
    ToolchainChanged,
    GlobalizationChanged,
    ConfigChanged,
    ExternImplChanged,
    StructureUncertain,
}

internal enum CheckInvalidationKind
{
    Reused,
    ChangedLogicHash,
    EditedExample,
    ChangedSettings,
    NewToolchain,
    MissingResult,
    ForcedFresh,
    Unknown,
}

internal sealed record CheckTrustPolicy(
    Func<SnapshotTrustKind, bool> MustWiden,
    Func<SnapshotTrustKind, string> WideningReason,
    Func<SnapshotTrustKind, bool, CheckInvalidationKind>? ClassifyGlobalInvalidation = null,
    Func<bool, bool, bool, bool, bool, bool, bool, bool, CheckInvalidationKind>? ClassifyEntryInvalidation = null,
    Func<CheckInvalidationKind, string>? InvalidationReasonText = null);

internal sealed record CheckExampleExplanation(
    string EntryKey,
    string DisplayLabel,
    string OwnerDecl,
    string SourceFile,
    int Line,
    int Column,
    VerificationState State,
    CheckInvalidationKind Kind,
    string Reason,
    IReadOnlyList<string> DependencyPath,
    bool IsProtected = false);

internal sealed record CachedCheckEntry(
    [property: JsonRequired] string EntryName,
    [property: JsonRequired] string TargetFunction,
    [property: JsonRequired] string OwnerDecl,
    [property: JsonRequired] string BlockName,
    [property: JsonRequired] string SourceFile,
    [property: JsonRequired] int Line,
    [property: JsonRequired] int Column,
    [property: JsonRequired] ulong RowHash,
    [property: JsonRequired] ulong RowOwnHash,
    [property: JsonRequired] VerificationState State,
    string? DisplayTitle = null,
    string? Message = null,
    string? Actual = null,
    string? Expected = null,
    string? Help = null,
    [property: JsonRequired] bool HasLandingDiagnostic = false,
    bool IsProtected = false,
    bool SubjectRejected = false,
    string[]? ProtectedPatterns = null,
    ulong? TargetHash = null,
    ulong? DirectRowOwnHash = null,
    Dictionary<string, ulong>? DependencyOwnHashes = null,
    Dictionary<string, ulong>? ReferencedExampleHashes = null,
    int[]? SelectedSites = null);

internal sealed class CheckSnapshot
{
    public const int CurrentVersion = 9;

    [JsonRequired]
    public int Version { get; init; } = CurrentVersion;

    [JsonRequired]
    public string IntegrityDigest { get; set; } = "";

    [JsonRequired]
    public bool Complete { get; init; }

    [JsonRequired]
    public bool HasOwnDiagnostics { get; init; }

    // A narrow check can leave failures from different sets of tags in the same snapshot.
    public string? PrintedTagKey { get; init; }

    public string[] TaggedModules { get; init; } = [];

    [JsonRequired]
    public bool HasFlowParticipations { get; init; }

    [JsonRequired]
    public List<string> FlowModules { get; init; } = [];

    [JsonRequired]
    public string ToolchainKey { get; init; } = "";

    [JsonRequired]
    public string Globalization { get; init; } = "";

    [JsonRequired]
    public string ConfigFingerprint { get; init; } = "";

    [JsonRequired]
    public string LibraryCsFingerprint { get; init; } = "";

    [JsonRequired]
    public Dictionary<string, string> ImplStamps { get; init; } = new(StringComparer.Ordinal);

    [JsonRequired]
    public Dictionary<string, string> FileHashes { get; init; } = new(StringComparer.Ordinal);

    [JsonRequired]
    public Dictionary<string, string> FileToModule { get; init; } = new(StringComparer.Ordinal);

    [JsonRequired]
    public Dictionary<string, List<string>> ModuleLinks { get; init; } = new(StringComparer.Ordinal);

    [JsonRequired]
    public Dictionary<string, List<CitedFile>> CitedFiles { get; init; } = new(StringComparer.Ordinal);

    [JsonRequired]
    public Dictionary<string, List<string>> OwnModuleDeclarations { get; init; } = new(StringComparer.Ordinal);

    [JsonRequired]
    public Dictionary<string, List<string>> AllModuleDeclarations { get; init; } = new(StringComparer.Ordinal);

    [JsonRequired]
    public Dictionary<string, List<string>> ReferenceEdges { get; init; } = new(StringComparer.Ordinal);

    [JsonRequired]
    public Dictionary<string, CachedCheckEntry> Entries { get; init; } = new(StringComparer.Ordinal);
}

internal static class CheckSnapshotStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly Lazy<string> CachedGlobalization = new(MutationOutcomeCache.GlobalizationIdentity);

    internal static string CurrentGlobalization => CachedGlobalization.Value;

    public static string SnapshotPath(string rootDir)
    {
        ArgumentNullException.ThrowIfNull(rootDir);
        return Path.Combine(rootDir, ".trulic", "check-cache", "snapshot.json");
    }

    /// <summary>What the project in <paramref name="rootDir"/> is configured to be. The folder counts, as a citation is a
    /// path in it.</summary>
    public static string ComputeConfigFingerprint(string rootDir, TrulicProjectConfig? config, ProjectBoundaries? projects = null)
    {
        var sb = new StringBuilder(256);
        sb.Append("root:").Append(ProjectFolders.Canonical(rootDir)).Append('\0');
        AppendConfig(sb, config, includeReferenceDerivedMaps: projects is null);
        if (projects is not null)
        {
            foreach (var refProj in projects.Projects
                         .Skip(1)
                         .OrderBy(p => ProjectFolders.Canonical(p.Directory), StringComparer.Ordinal))
            {
                sb.Append("refproj:").Append(ProjectFolders.Canonical(refProj.Directory)).Append('\0');
                AppendConfig(sb, refProj.Config, includeReferenceDerivedMaps: false);
                foreach (var directRef in refProj.DirectReferences
                             .Select(ProjectFolders.Canonical)
                             .OrderBy(d => d, StringComparer.Ordinal))
                {
                    sb.Append("refedge:").Append(directRef).Append('\0');
                }
            }
        }
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private static void AppendConfig(StringBuilder sb, TrulicProjectConfig? config, bool includeReferenceDerivedMaps)
    {
        if (config is null)
        {
            sb.Append("null\0");
            return;
        }

        sb.Append("layout=").Append((int)config.Layout).Append('\0');
        sb.Append("ns=").Append(config.NamespacePrefix ?? "").Append('\0');
        sb.Append("lang=").Append(config.TrulicLang ?? "").Append('\0');
        sb.Append("casing=").Append((int)config.Boundary.Casing).Append('\0');
        if (config.ModuleNames is { } mn)
            sb.Append("mn=").Append((int)mn.Mode).Append('|').Append(mn.Root ?? "").Append('|').Append(mn.Prefix ?? "").Append('\0');
        if (config.Complexity?.Max is { } maxCc)
            sb.Append("cc=").Append(maxCc.ToString(CultureInfo.InvariantCulture)).Append('\0');
        foreach (var kv in config.Trackers.OrderBy(k => k.Key, StringComparer.Ordinal))
            sb.Append("t:").Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
        foreach (var kv in config.Diagnostics.OrderBy(k => k.Key, StringComparer.Ordinal))
            sb.Append("d:").Append(kv.Key).Append('=').Append((int)kv.Value).Append('\0');
        var failOn = config.Verify?.FailOn ?? VerifyConfig.DefaultFailOn;
        foreach (var state in failOn.OrderBy(s => s, StringComparer.Ordinal))
            sb.Append("f:").Append(state).Append('\0');
        foreach (var r in config.References.OrderBy(s => s, StringComparer.Ordinal))
            sb.Append("ref:").Append(r).Append('\0');
        foreach (var ex in config.Exclude.Select(e => e.Pattern).OrderBy(s => s, StringComparer.Ordinal))
            sb.Append("ex:").Append(ex).Append('\0');
        if (includeReferenceDerivedMaps)
        {
            if (config.ReferencePrefixes is { } refPrefixes)
                foreach (var kv in refPrefixes.OrderBy(k => k.Key, StringComparer.Ordinal))
                    sb.Append("rp:").Append(kv.Key).Append('=').Append(kv.Value ?? "").Append('\0');
            if (config.ReferenceBoundaries is { } refBounds)
                foreach (var kv in refBounds.OrderBy(k => k.Key, StringComparer.Ordinal))
                    sb.Append("rb:").Append(kv.Key).Append('=').Append((int)kv.Value.Casing).Append('\0');
        }
    }

    public static string? ComputeLibraryCsFingerprint(
        string projectDirectory, TrulicProjectConfig? config, IReadOnlyList<string>? claimedSubdirectories)
    {
        if (config is not { Layout: ProjectLayout.Library })
            return "";
        try
        {
            if (Directory.EnumerateFiles(projectDirectory, "*.csproj", SearchOption.TopDirectoryOnly).Any())
                return "csproj";
            var csFiles = TrulicSources.ScanCSharpFiles(projectDirectory, config.Exclude, claimedSubdirectories)
                .Select(ProjectFolders.CanonicalOrParent)
                .OrderBy(p => p, StringComparer.Ordinal)
                .ToList();
            if (csFiles.Count == 0)
                return "none";
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', csFiles))));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Returning null prevents two unreadable states from comparing equal as trusted.
            return null;
        }
    }

    private static readonly byte[] IntegrityPrefixBytes =
        Encoding.UTF8.GetBytes($"{{\"Version\":{CheckSnapshot.CurrentVersion},\"IntegrityDigest\":\"");

    public static SnapshotLoadResult Load(string rootDir)
    {
        var path = SnapshotPath(rootDir);
        if (!File.Exists(path))
            return SnapshotLoadResult.Missing;
        try
        {
            var bytes = File.ReadAllBytes(path);
            var snapshot = JsonSerializer.Deserialize<CheckSnapshot>(bytes, JsonOptions);
            if (snapshot is null)
                return SnapshotLoadResult.Corrupt;
            // EvaluateTrust refuses a snapshot of another toolchain, whose digest this one cannot repeat.
            if (IsOfThisToolchain(snapshot) && !VerifyIntegrityDigest(bytes, snapshot))
                return SnapshotLoadResult.Corrupt;
            return SnapshotLoadResult.Loaded(snapshot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return SnapshotLoadResult.Corrupt;
        }
    }

    internal static bool IsOfThisToolchain(CheckSnapshot snapshot) =>
        snapshot.Version == CheckSnapshot.CurrentVersion
        && string.Equals(snapshot.ToolchainKey, TrulicVersion.ProofCacheKey, StringComparison.Ordinal);

    private static bool VerifyIntegrityDigest(byte[] rawBytes, CheckSnapshot snapshot)
    {
        var expected = snapshot.IntegrityDigest;
        if (expected is { Length: 64 }
            && rawBytes.Length > IntegrityPrefixBytes.Length + 64
            && rawBytes.AsSpan(0, IntegrityPrefixBytes.Length).SequenceEqual(IntegrityPrefixBytes)
            && rawBytes[IntegrityPrefixBytes.Length + 64] == (byte)'"')
        {
            var digestStart = IntegrityPrefixBytes.Length;
            var digestEnd = digestStart + 64;
            var prefixMatches = true;
            for (var i = 0; i < 64; i++)
            {
                if (rawBytes[digestStart + i] != expected[i])
                {
                    prefixMatches = false;
                    break;
                }
            }
            if (prefixMatches)
            {
                Span<byte> hash = stackalloc byte[32];
                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                hasher.AppendData(rawBytes.AsSpan(0, digestStart));
                hasher.AppendData(rawBytes.AsSpan(digestEnd));
                hasher.GetHashAndReset(hash);
                if (string.Equals(expected, Convert.ToHexStringLower(hash), StringComparison.Ordinal))
                    return true;
            }
        }
        return string.Equals(expected, ComputeIntegrityDigest(snapshot), StringComparison.Ordinal);
    }

    // The digest covers every field, so a loaded snapshot is one that Save wrote.
    private static string ComputeIntegrityDigest(CheckSnapshot snapshot)
    {
        var written = snapshot.IntegrityDigest;
        snapshot.IntegrityDigest = "";
        try
        {
            return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(snapshot, JsonOptions)));
        }
        finally
        {
            snapshot.IntegrityDigest = written;
        }
    }

    public static void Save(string rootDir, CheckSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(rootDir);
        ArgumentNullException.ThrowIfNull(snapshot);
        snapshot.IntegrityDigest = "";
        var canonicalBytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, JsonOptions);
        var digest = Convert.ToHexStringLower(SHA256.HashData(canonicalBytes));
        snapshot.IntegrityDigest = digest;

        byte[] outputBytes;
        if (canonicalBytes.Length > IntegrityPrefixBytes.Length
            && canonicalBytes.AsSpan(0, IntegrityPrefixBytes.Length).SequenceEqual(IntegrityPrefixBytes)
            && canonicalBytes[IntegrityPrefixBytes.Length] == (byte)'"')
        {
            var insertAt = IntegrityPrefixBytes.Length;
            outputBytes = new byte[canonicalBytes.Length + digest.Length];
            Buffer.BlockCopy(canonicalBytes, 0, outputBytes, 0, insertAt);
            Encoding.ASCII.GetBytes(digest, outputBytes.AsSpan(insertAt, digest.Length));
            Buffer.BlockCopy(canonicalBytes, insertAt, outputBytes, insertAt + digest.Length, canonicalBytes.Length - insertAt);
        }
        else
        {
            outputBytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, JsonOptions);
        }

        var path = SnapshotPath(rootDir);
        var dir = Path.GetDirectoryName(path)!;
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(temp, outputBytes);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // A snapshot that cannot write costs only warm speed on the next call, never this run's verdict.
        }
        finally
        {
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    public static SnapshotTrustKind EvaluateTrust(
        SnapshotLoadResult loaded,
        bool requireComplete,
        string configFingerprint,
        string? libraryCsFingerprint,
        IReadOnlyDictionary<string, string> implStamps,
        bool structureUncertain)
    {
        if (loaded.Status == SnapshotLoadStatus.Missing)
            return SnapshotTrustKind.Missing;
        if (loaded.Status == SnapshotLoadStatus.Corrupt || loaded.Snapshot is not { } snapshot)
            return SnapshotTrustKind.Corrupt;
        if (!IsOfThisToolchain(snapshot))
            return SnapshotTrustKind.ToolchainChanged;
        if (!string.Equals(snapshot.Globalization, CurrentGlobalization, StringComparison.Ordinal))
            return SnapshotTrustKind.GlobalizationChanged;
        if (!string.Equals(snapshot.ConfigFingerprint, configFingerprint, StringComparison.Ordinal))
            return SnapshotTrustKind.ConfigChanged;
        if (libraryCsFingerprint is null
            || !string.Equals(snapshot.LibraryCsFingerprint, libraryCsFingerprint, StringComparison.Ordinal))
            return SnapshotTrustKind.ExternImplChanged;
        if (!HostSourceStamps.Matches(snapshot.ImplStamps, implStamps))
            return SnapshotTrustKind.ExternImplChanged;
        if (structureUncertain)
            return SnapshotTrustKind.StructureUncertain;
        if (requireComplete && !snapshot.Complete)
            return SnapshotTrustKind.PartialCoverage;
        return SnapshotTrustKind.Trusted;
    }

    /// <summary>Seeds the warm check snapshot from a completed <c>trulic compile</c> run using the exact source and host
    /// implementation inputs that the compile consumed. <c>trulic compile</c> never reads this snapshot.</summary>
    public static void SeedFromCompile(
        string rootDir,
        VerifyRun run,
        IReadOnlyDictionary<string, string> compiledFileHashes,
        ProjectBoundaries? projects = null,
        IReadOnlyList<string>? claimedSubdirectories = null,
        IReadOnlyDictionary<VerificationResult, FailedExample>? precomputedFailures = null,
        IReadOnlyDictionary<VerificationResult, VerificationResult>? precomputedWithheld = null)
    {
        ArgumentNullException.ThrowIfNull(rootDir);
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(compiledFileHashes);
        if (run.StoppedBeforeRunning || run.Analysis is null || run.Modules.Count == 0)
            return;
        if (run.Modules.Count != run.ModulePaths.Count)
            return;

        // Require exact compiled impl stamps whenever any module declares an impl so mid-compile edits cannot poison the seed.
        var hasAnyImpl = run.Modules.Any(m => m.ImplPaths.Count > 0);
        if (hasAnyImpl && run.ImplStamps is null)
            return;
        var libraryCs = ComputeLibraryCsFingerprint(rootDir, run.Config, claimedSubdirectories);
        if (libraryCs is null)
            return;

        var boundModules = run.Analysis.Hir;
        var graph = LogicHasher.BuildBoundDeclarationGraph(boundModules);
        var inventory = FocusedCheck.CollectOwnExamples(
            boundModules, run.Modules, run.ModulePaths, run.ReferenceModules, graph.TargetHashes, out var ownExampleHashes);

        var concreteResults = new Dictionary<string, VerificationResult>(StringComparer.Ordinal);
        foreach (var r in run.Results)
        {
            if (VerificationStatePolicy.ClaimKindOf(r) != VerificationPolicy.ClaimKind.Verify)
                continue;
            concreteResults[VerifyRun.ClaimKey(r.TargetFunction, r.EntryName)] = r;
        }

        var landingFailedKeys = run.LandingFailedKeys;

        var failures = precomputedFailures ?? FailedExample.Describe(run.Modules, run.Results, run.BranchTables);
        var withheld = precomputedWithheld ?? FailedExample.WithheldClaims(run.Modules, run.Results);
        var redaction = DocDiagnosticRedaction.ForBoundModules(boundModules);
        var protectedBlocks = FindProtectedBlocks(inventory, redaction, concreteResults, boundModules);

        var entries = new Dictionary<string, CachedCheckEntry>(inventory.Count, StringComparer.Ordinal);
        foreach (var item in inventory)
        {
            if (!concreteResults.TryGetValue(item.EntryKey, out var result))
                continue;
            if (result.Reason == VerificationFailureReason.OperationalResourceFailure)
                continue;
            entries[item.EntryKey] = BuildCachedEntry(
                item, result, failures, withheld, redaction, boundModules, protectedBlocks, graph, ownExampleHashes,
                landingFailedKeys is not null && landingFailedKeys.Contains(item.EntryKey));
        }

        var fileHashes = new Dictionary<string, string>(run.ModulePaths.Count, StringComparer.Ordinal);
        var fileToModule = new Dictionary<string, string>(run.ModulePaths.Count, StringComparer.Ordinal);
        var moduleLinks = new Dictionary<string, List<string>>(run.Modules.Count, StringComparer.Ordinal);
        var ownModuleDecls = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var allModuleDecls = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        for (var i = 0; i < run.Modules.Count; i++)
        {
            var canonical = ProjectFolders.Canonical(run.ModulePaths[i]);
            if (!compiledFileHashes.TryGetValue(canonical, out var hash))
                return; // Never re-read disk after compile; abort seeding if input hash is unavailable.
            fileHashes[canonical] = hash;
            fileToModule[canonical] = run.Modules[i].Name;
            moduleLinks[run.Modules[i].Name] = ExtractLinks(run.Modules[i]);
        }

        foreach (var bound in boundModules)
        {
            var isOwn = !run.ReferenceModules.Contains(bound.Name);
            var decls = new List<string>();
            foreach (var d in bound.Declarations)
                if (LogicHasher.DeclName(d) is { } name)
                    decls.Add($"{bound.Name}.{name}");
            allModuleDecls[bound.Name] = decls;
            if (isOwn)
                ownModuleDecls[bound.Name] = decls;
        }

        var refEdges = new Dictionary<string, List<string>>(graph.References.Count, StringComparer.Ordinal);
        foreach (var (caller, callees) in graph.References)
            if (callees.Count > 0)
                refEdges[caller] = callees.OrderBy(c => c, StringComparer.Ordinal).ToList();

        var implStamps = new Dictionary<string, string>(StringComparer.Ordinal);
        if (run.ImplStamps is { } exactImplStamps)
        {
            foreach (var (path, stamp) in exactImplStamps)
                implStamps[VerificationPipeline.ResolveSourcePath(path)] = stamp;
        }

        var effectiveDiags = TrulicProjectConfigLoader.ApplyOverrides(run.ModuleDiagnostics, run.Config ?? TrulicProjectConfig.Empty).ToList();
        var flowModules = run.Modules
            .Where(m => m.SyntaxTree is { } tree && TransitionFacts.Participates(ModuleSyntax.Of(tree)))
            .Select(m => m.Name)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
        var hasFlowParticipations = flowModules.Count > 0;
        var snapshot = new CheckSnapshot
        {
            Version = CheckSnapshot.CurrentVersion,
            Complete = entries.Count == inventory.Count,
            PrintedTagKey = redaction.PrintedTagKey,
            TaggedModules = TaggedModules(run.Modules),
            HasOwnDiagnostics = effectiveDiags.Count > 0,
            HasFlowParticipations = hasFlowParticipations,
            FlowModules = flowModules,
            ToolchainKey = TrulicVersion.ProofCacheKey,
            Globalization = CurrentGlobalization,
            ConfigFingerprint = ComputeConfigFingerprint(rootDir, run.Config, projects),
            LibraryCsFingerprint = libraryCs,
            ImplStamps = implStamps,
            FileHashes = fileHashes,
            FileToModule = fileToModule,
            ModuleLinks = moduleLinks,
            CitedFiles = new(run.Analysis.Decisions.CitedFiles, StringComparer.Ordinal),
            OwnModuleDeclarations = ownModuleDecls,
            AllModuleDeclarations = allModuleDecls,
            ReferenceEdges = refEdges,
            Entries = entries,
        };
        Save(rootDir, snapshot);
    }

    internal static List<string> ExtractImports(ParsedModule module)
    {
        if (module.SyntaxTree is not { } tree || ModuleSyntax.Of(tree) is not { } syntax)
            return [];
        return syntax.Imports
            .Select(i => i.ModulePath)
            .Where(p => p is not null)
            .Select(p => p!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The modules that <paramref name="module"/> must be analyzed with: its imports and the modules whose
    /// decisions it names.</summary>
    internal static List<string> ExtractLinks(ParsedModule module) =>
        [.. ExtractImports(module).Union(DecisionIndex.LinkedModules(module), StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal)];

    internal static bool HasTags(ParsedModule module) =>
        DocDiagnosticRedaction.HoldsTag(module.SyntaxTree) || module.Declarations.OfType<TagDeclarationSyntax>().Any();

    internal static string[] TaggedModules(IEnumerable<ParsedModule> modules) =>
        [.. modules.Where(HasTags).Select(m => m.Name)];

    internal static HashSet<(string TargetFunction, string BlockName)> FindProtectedBlocks(
        IReadOnlyList<CheckExampleDescriptor> allExamples,
        DocDiagnosticRedaction redaction,
        IReadOnlyDictionary<string, VerificationResult>? resultsByKey = null,
        IReadOnlyList<BoundModule>? boundModules = null,
        IReadOnlyDictionary<string, CachedCheckEntry>? priorEntries = null)
    {
        var blocks = new HashSet<(string TargetFunction, string BlockName)>();
        foreach (var desc in allExamples)
        {
            if (blocks.Contains((desc.TargetFunction, desc.BlockName)))
                continue;
            VerificationResult? result = null;
            resultsByKey?.TryGetValue(desc.EntryKey, out result);
            if (IsOwnProtected(desc, result, redaction, boundModules)
                || (result is null && priorEntries is not null
                    && priorEntries.TryGetValue(desc.EntryKey, out var cached)
                    && cached.RowHash == desc.RowHash && NeedsResultProtection(cached, desc, redaction)))
                blocks.Add((desc.TargetFunction, desc.BlockName));
        }
        return blocks;
    }

    private static bool NeedsResultProtection(
        CachedCheckEntry entry, CheckExampleDescriptor desc, DocDiagnosticRedaction redaction) =>
        (entry.SubjectRejected && redaction.ProtectsResult(desc.ModuleName,
            new SourceLocation(desc.Line, desc.Column), null, null, null, rejected: true))
        || entry.ProtectedPatterns?.Any(redaction.RendersProtected) == true
        || (entry.State != VerificationState.Verified
            && (redaction.RendersProtected(entry.Message) || redaction.RendersProtected(entry.Actual)
                || redaction.RendersProtected(entry.Expected)));

    internal static CachedCheckEntry ApplyBlockProtection(
        CachedCheckEntry entry,
        IReadOnlySet<(string TargetFunction, string BlockName)> protectedBlocks)
    {
        if (!protectedBlocks.Contains((entry.TargetFunction, entry.BlockName)))
            return entry;
        var protectedTitle = string.Equals(entry.DisplayTitle, entry.TargetFunction, StringComparison.Ordinal)
            ? entry.TargetFunction
            : $"{entry.TargetFunction} ({entry.Line},{entry.Column})";
        if (entry.State is VerificationState.Unverified or VerificationState.Refused)
            return entry with
            {
                IsProtected = true, DisplayTitle = protectedTitle,
                Message = null, Actual = null, Expected = null, Help = null,
            };
        if (entry.IsProtected && string.Equals(entry.DisplayTitle, protectedTitle, StringComparison.Ordinal))
            return entry;
        return entry with { IsProtected = true, DisplayTitle = protectedTitle };
    }

    private static bool IsOwnProtected(
        CheckExampleDescriptor descriptor,
        VerificationResult? result,
        DocDiagnosticRedaction redaction,
        IReadOnlyList<BoundModule>? boundModules) =>
        redaction.ProtectsImplementation(descriptor.TargetFunction)
        || redaction.ProtectsResult(
            descriptor.ModuleName,
            new SourceLocation(descriptor.Line, descriptor.Column),
            result?.Message, result?.Actual, result?.Expected,
            rejected: result is not null && boundModules is not null && DocClaimStatusMap.SubjectRejected(result, boundModules));

    private static Dictionary<string, ulong> CaptureDependencyOwnHashes(
        CheckExampleDescriptor descriptor,
        LogicHasher.DeclarationGraph graph)
    {
        var depOwn = new Dictionary<string, ulong>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        void Enqueue(string decl)
        {
            if (depOwn.ContainsKey(decl)) return;
            depOwn[decl] = graph.OwnHashes.TryGetValue(decl, out var own) ? own : 0UL;
            queue.Enqueue(decl);
        }

        Enqueue(descriptor.OwnerDecl);
        foreach (var dep in descriptor.RowReferences)
            Enqueue(dep);

        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (!graph.References.TryGetValue(cur, out var callees)) continue;
            foreach (var callee in callees)
                Enqueue(callee);
        }
        return depOwn;
    }

    private static Dictionary<string, ulong>? CaptureReferencedExampleHashes(
        CheckExampleDescriptor descriptor,
        IReadOnlyDictionary<string, ulong> exampleHashes)
    {
        if (descriptor.ExampleOwners.Count == 0)
            return null;
        var map = new Dictionary<string, ulong>(descriptor.ExampleOwners.Count, StringComparer.Ordinal);
        foreach (var owner in descriptor.ExampleOwners)
            if (exampleHashes.TryGetValue(owner, out var hash))
                map[owner] = hash;
        return map.Count > 0 ? map : null;
    }

    internal static CachedCheckEntry BuildCachedEntry(
        CheckExampleDescriptor descriptor,
        VerificationResult result,
        IReadOnlyDictionary<VerificationResult, FailedExample> failures,
        IReadOnlyDictionary<VerificationResult, VerificationResult> withheld,
        DocDiagnosticRedaction redaction,
        IReadOnlyList<BoundModule> boundModules,
        IReadOnlySet<(string TargetFunction, string BlockName)> protectedBlocks,
        LogicHasher.DeclarationGraph graph,
        IReadOnlyDictionary<string, ulong> exampleHashes,
        bool hasLandingDiagnostic = false)
    {
        var isProtected = protectedBlocks.Contains((descriptor.TargetFunction, descriptor.BlockName));
        failures.TryGetValue(result, out var failed);
        var hidesValues = isProtected || failed?.HidesValues == true || withheld.ContainsKey(result);
        var patterns = hidesValues && (result.Message ?? result.Actual ?? result.Expected) is not null
            ? redaction.MatchingPatterns(result.Message, result.Actual, result.Expected) : null;
        var title = isProtected
            ? redaction.ProtectsImplementation(result.TargetFunction)
                ? result.TargetFunction
                : $"{descriptor.TargetFunction} ({descriptor.Line},{descriptor.Column})"
            : failed?.Title;
        var safe = failed?.Display;
        if (safe is null && !isProtected && result.State != VerificationState.Verified)
            safe = withheld.GetValueOrDefault(result, result);

        return new CachedCheckEntry(
            descriptor.EntryName,
            descriptor.TargetFunction,
            descriptor.OwnerDecl,
            descriptor.BlockName,
            descriptor.SourceFile,
            descriptor.Line,
            descriptor.Column,
            descriptor.RowHash,
            descriptor.RowOwnHash,
            result.State,
            DisplayTitle: title,
            Message: safe?.Message,
            Actual: safe?.Actual,
            Expected: safe?.Expected,
            Help: safe?.Help,
            SelectedSites: hidesValues ? null : failed?.SelectedSites,
            HasLandingDiagnostic: hasLandingDiagnostic,
            IsProtected: isProtected,
            SubjectRejected: isProtected && DocClaimStatusMap.SubjectRejected(result, boundModules),
            ProtectedPatterns: patterns is { Length: > 0 } ? patterns : null,
            TargetHash: graph.TargetHashes.TryGetValue(descriptor.OwnerDecl, out var targetHash) ? targetHash : null,
            DirectRowOwnHash: descriptor.ContinuesHistory ? descriptor.DirectRowOwnHash : null,
            DependencyOwnHashes: CaptureDependencyOwnHashes(descriptor, graph),
            ReferencedExampleHashes: CaptureReferencedExampleHashes(descriptor, exampleHashes));
    }
}
