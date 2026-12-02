using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;
using Trulic.Verification.Mutation;
using Policy = Trulic.Lsp.MutationFeedbackPolicy;

namespace Trulic.Lsp.Verification;

/// <summary>
/// What the last <c>trulic compile</c> measured about a declaration's
/// mutants (#922), read from <c>.trulic/mutation-results.json</c> under the
/// workspace root, and combined on hover with live rows-only editor mutation
/// evidence (#1463) through <c>MutationFeedbackPolicy.ResolveFeedback</c>. A
/// stored build result counts only while its Logic Hash and rows hash match
/// the declaration as the editor has it now (and has not been superseded by a
/// host C# or config change). The TRULIC3017 diagnostics and the quick fix on
/// them read only the build's results file.
/// </summary>
internal static class MutationStatus
{
    /// <summary>The current hashes of one analyzed module list. A reanalysis
    /// makes a new list, so a cached entry never outlives the text it hashed.</summary>
    private static readonly ConditionalWeakTable<IReadOnlyList<ModuleDecl>, IReadOnlyDictionary<string, MutationRatchet.Entry>> Hashes = new();

    /// <summary>Where each variant of a module of one analyzed module list
    /// starts now, by its identity within its declaration, generated on first
    /// use per module.</summary>
    private static readonly ConditionalWeakTable<IReadOnlyList<ModuleDecl>, ConcurrentDictionary<string, IReadOnlyDictionary<(string Target, string Op, string Edit, int Occurrence), (SourceLocation Location, MutationSubjectKind SubjectKind)>>> Sites = new();

    private sealed record ReadFile(string Path, System.DateTime Written, long Length, IReadOnlyDictionary<string, MutationResults.Declaration> Results);

    // A reference, so a request on another thread sees one whole read or the next.
    private static ReadFile? _lastRead;

    /// <summary>The results file under <paramref name="root"/>, read again
    /// only when it changed: the code action handler asks once per function.</summary>
    private static IReadOnlyDictionary<string, MutationResults.Declaration> Results(string root)
    {
        var path = Path.Combine(root, MutationResults.RelativePath);
        var before = new FileInfo(path);
        if (!before.Exists) return MutationResults.Read(root);
        var last = _lastRead;
        if (last is not null && last.Path == path && last.Written == before.LastWriteTimeUtc && last.Length == before.Length)
            return last.Results;
        if (!MutationResults.TryRead(root, out var results))
            return new Dictionary<string, MutationResults.Declaration>();
        // The stamp is taken again after the read: a build that rewrote the
        // file meanwhile leaves it unequal, and the read is not kept, so the
        // next request reads the new file instead of keeping a torn one.
        var after = new FileInfo(path);
        if (after.Exists && after.LastWriteTimeUtc == before.LastWriteTimeUtc && after.Length == before.Length)
            _lastRead = new ReadFile(path, after.LastWriteTimeUtc, after.Length, results);
        return results;
    }

    /// <summary>A stored result, and whether the declaration still has the
    /// hashes it was measured at.</summary>
    internal sealed record Measured(MutationResults.Declaration Result, bool Current);

    /// <summary>The last-write timestamp and byte length of
    /// <c>.trulic/mutation-results.json</c> under <paramref name="rootPath"/>,
    /// or null when the file does not exist.</summary>
    internal static (System.DateTime WrittenUtc, long Length)? BuildResultsFileStamp(string? rootPath)
    {
        if (string.IsNullOrEmpty(rootPath)) return null;
        var info = new FileInfo(Path.Combine(rootPath, MutationResults.RelativePath));
        return info.Exists ? (info.LastWriteTimeUtc, info.Length) : null;
    }

    /// <summary>The stored result of <paramref name="moduleName"/>.<paramref name="declarationName"/>,
    /// or null when there is no root, no results file, or no result for it.</summary>
    public static Measured? Find(TrulicWorkspace workspace, string moduleName, string declarationName)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        if (workspace.RootPath is not { } root) return null;
        var target = moduleName + "." + declarationName;
        if (!Results(root).TryGetValue(target, out var result)) return null;
        if (workspace.ProjectConfig?.ModuleNames?.Mode == ModuleNamesMode.Folders)
            return new Measured(result, Current: false);
        var current = CurrentHashes(workspace.GetAnalyzedModules());
        var isCurrent = current.TryGetValue(target, out var now)
            && string.Equals(now.Logic, result.Logic, StringComparison.Ordinal)
            && string.Equals(now.Rows, result.Rows, StringComparison.Ordinal);
        return new Measured(result, isCurrent);
    }

    /// <summary>A survivor's TRULIC3017 as the last build reported it, placed
    /// in the document as it is now.</summary>
    internal sealed record Placed(string Target, MutationSubjectKind SubjectKind, MutationResults.Survivor Survivor, Diagnostic Diagnostic);

    /// <summary>
    /// The TRULIC3017 the last build reported for each survivor in the
    /// document at <paramref name="uri"/>, at the severity the build gave it,
    /// while its declaration has the hashes it was measured at. A survivor
    /// the build reported nothing for has none. The hashes
    /// do not cover positions or comments, so each is placed where the
    /// variant with its identity starts in the text as it is now.
    /// </summary>
    public static IReadOnlyList<Placed> Survivors(TrulicWorkspace workspace, string uri)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(uri);
        if (workspace.RootPath is not { } root || workspace.GetDocumentModule(uri) is not { } module) return [];
        var results = Results(root);
        if (results.Count == 0) return [];
        var modules = workspace.GetAnalyzedModules();
        var current = CurrentHashes(modules);
        var placed = new List<Placed>();
        foreach (var declaration in module.Declarations)
        {
            if (LogicHasher.DeclName(declaration) is not { } name) continue;
            var target = module.Name + "." + name;
            if (!results.TryGetValue(target, out var result)) continue;
            if (!current.TryGetValue(target, out var now)
                || !string.Equals(now.Logic, result.Logic, StringComparison.Ordinal)
                || !string.Equals(now.Rows, result.Rows, StringComparison.Ordinal))
                continue;
            foreach (var survivor in result.Survivors)
            {
                if (survivor.Message is null
                    || !Enum.TryParse<DiagnosticSeverity>(survivor.Severity, out var severity)
                    || !SitesOf(modules, module.Name).TryGetValue(
                        (target, survivor.Op, survivor.Edit, survivor.Occurrence), out var site)
                    || site.SubjectKind != MutationVariantGenerator.SubjectKindOf(declaration))
                    continue;
                placed.Add(new Placed(target, site.SubjectKind, survivor, new Diagnostic(
                    DiagnosticCodes.IndistinguishableMutationVariant,
                    survivor.Message,
                    severity,
                    new SourceLocation(site.Location.Line, site.Location.Column))));
            }
        }
        return placed;
    }

    /// <summary>Where each variant of <paramref name="moduleName"/> starts in
    /// <paramref name="modules"/>, by the identity the build stored it under.</summary>
    private static IReadOnlyDictionary<(string Target, string Op, string Edit, int Occurrence), (SourceLocation Location, MutationSubjectKind SubjectKind)> SitesOf(
        IReadOnlyList<ModuleDecl> modules, string moduleName) =>
        Sites.GetValue(modules, _ => new(StringComparer.Ordinal)).GetOrAdd(moduleName, name =>
        {
            var module = modules.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.Ordinal));
            if (module is null) return new Dictionary<(string, string, string, int), (SourceLocation, MutationSubjectKind)>();
            var variants = MutationRatchet.InRunOrder(MutationVariantGenerator.Generate(module, modules));
            var identities = MutationRatchet.Identities(variants);
            return variants.ToDictionary(
                v => (v.TargetFqn, identities[v].Op, identities[v].Edit, identities[v].Occurrence),
                v => (v.Location, v.SubjectKind));
        });

    /// <summary>The Logic Hash and rows hash the build would store for
    /// <paramref name="target"/> in these modules, or null when it hashes no
    /// such declaration.</summary>
    internal static (string Logic, string Rows)? CurrentHashes(IReadOnlyList<ModuleDecl> modules, string target) =>
        CurrentHashes(modules).TryGetValue(target, out var entry) ? (entry.Logic, entry.Rows) : null;

    /// <summary>The hashes the build would store for these modules, cached by
    /// analyzed module list identity.</summary>
    internal static IReadOnlyDictionary<string, MutationRatchet.Entry> CurrentHashes(IReadOnlyList<ModuleDecl> modules) =>
        Hashes.GetValue(modules, m => MutationRatchet.Current(m));

    /// <summary>
    /// The hover mutation status combining build evidence, running build
    /// progress, and optional live editor evidence through the dogfooded
    /// <c>MutationFeedbackPolicy.ResolveFeedback</c> policy.
    /// </summary>
    public static string? Describe(Measured? measured, bool measuringNow = false) =>
        Describe(measured, measuringNow, live: null);

    internal static string? Describe(Measured? measured, bool measuringNow, LiveMutationSnapshot? live)
    {
        var hasBuildCurrent = measured is { Current: true };
        var hasBuildStale = measured is { Current: false };
        var liveState = live?.State ?? Policy.LiveEvidenceState.Unmeasured;
        if (liveState is Policy.LiveEvidenceState.Variants.Current && live?.Counts is null)
            liveState = Policy.LiveEvidenceState.Pending;
        var display = Policy.MutationFeedbackPolicyFunctions.ResolveFeedback(
            hasBuildCurrent, measuringNow, hasBuildStale, liveState);

        return display switch
        {
            Policy.FeedbackDisplay.Variants.Absent => null,
            Policy.FeedbackDisplay.Variants.BuildCurrent =>
                "mutation " + (measured!.Result.Verdicts?.Summary ?? "pending"),
            Policy.FeedbackDisplay.Variants.BuildMeasuring => "mutation measuring now",
            Policy.FeedbackDisplay.Variants.LiveCurrent =>
                "mutation current (rows only): " + LiveSummary(live!.Counts!),
            Policy.FeedbackDisplay.Variants.Pending => "mutation pending",
            Policy.FeedbackDisplay.Variants.Checking => "mutation checking (rows only)",
            Policy.FeedbackDisplay.Variants.UnavailableNoRoot =>
                "mutation unavailable (no workspace root)",
            Policy.FeedbackDisplay.Variants.UnavailableFolderModuleNames =>
                "mutation unavailable (folder-derived module names)",
            Policy.FeedbackDisplay.Variants.UnavailableClosureErrors =>
                "mutation unavailable (errors in import closure)",
            Policy.FeedbackDisplay.Variants.UnavailableOwnRowsFailed =>
                "mutation unavailable (own verify rows do not pass)",
            Policy.FeedbackDisplay.Variants.UnavailableCheckFailed =>
                "mutation unavailable (live check failed)",
            _ => throw new InvalidOperationException($"Unexpected feedback display: {display}"),
        };
    }

    internal static string LiveSummary(DocMutationCounts? counts)
    {
        if (counts is null || counts.Variants == 0)
            return "no variants";
        return $"{counts.Variants} variants · " + DocBuckets.Nonzero(
            (counts.ByRow, "by rows"),
            (counts.ByDefect, "by defect"),
            (counts.ByAnalysis, "by analysis"),
            (counts.Survivors, "not told apart by rows"),
            (counts.NoIndependentOracle, "no independent oracle"),
            (counts.Unassessed, "unassessed"));
    }
}
