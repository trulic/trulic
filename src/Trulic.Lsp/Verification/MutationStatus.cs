using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax.Views;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;
using Policy = Trulic.Lsp.MutationFeedbackPolicy;
using Trulic.Compiler.Syntax;
// MutationRatchet, MutationVariantGenerator and LogicHasher take Ast modules (phase 3 of #1651).

namespace Trulic.Lsp.Verification;

internal static class MutationStatus
{
    private static readonly ConditionalWeakTable<IReadOnlyList<ParsedModule>, IReadOnlyDictionary<string, MutationRatchet.Entry>> Hashes = new();

    private static readonly ConditionalWeakTable<IReadOnlyList<ParsedModule>, ConcurrentDictionary<string, Lazy<IReadOnlyDictionary<(string Target, string Op, string Edit, int Occurrence), (SourceLocation Location, MutationSubjectKind SubjectKind)>>>> Sites = new();

    private sealed record ReadFile(FileStamp Stamp, MutationResults.ResultsFile Results);

    // A reference, so a request on another thread sees one whole read or the next.
    private static ReadFile? _lastRead;

    private static MutationResults.ResultsFile? Results(string root)
    {
        var path = Path.Combine(root, MutationResults.RelativePath);
        if (FileStamp.Of(path) is not { } stamp) return null;
        if (_lastRead is { } last && last.Stamp == stamp) return last.Results;
        var settled = stamp.IsSettled;
        if (!MutationResults.TryRead(root, out var results))
            return null;
        if (settled && FileStamp.Of(path) == stamp)
            _lastRead = new ReadFile(stamp, results);
        return results;
    }

    internal sealed record Measured(DocMutationCounts? Verdicts, bool Current, bool Skipped = false);

    internal static (System.DateTime WrittenUtc, long Length)? BuildResultsFileStamp(string? rootPath) =>
        !string.IsNullOrEmpty(rootPath) && FileStamp.Of(Path.Combine(rootPath, MutationResults.RelativePath)) is { } stamp
            ? (stamp.WrittenUtc, stamp.Length) : null;

    internal static (Measured? Build, LiveMutationSnapshot? Live) ForDisplay(
        TrulicWorkspace workspace, string moduleName, string name, MutationSubjectKind kind,
        VerificationStateStore? states, LiveMutationCoordinator? coordinator)
    {
        var build = Find(workspace, moduleName, name, kind);
        var live = coordinator?.GetLiveEvidence(workspace, moduleName, name, states, kind);
        if (build is { Current: true }
            && (Policy.MutationFeedbackPolicyFunctions.SupersedesBuild(live?.State ?? Policy.LiveEvidenceState.Unmeasured)
                || coordinator?.IsBuildResultSuperseded(workspace, moduleName, name) == true))
            build = build with { Current = false };
        return (build, live);
    }

    public static Measured? Find(TrulicWorkspace workspace, string moduleName, string declarationName,
        MutationSubjectKind kind = MutationSubjectKind.Unknown)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        if (workspace.RootPath is not { } root) return null;
        var target = moduleName + "." + declarationName;
        var file = Results(root);
        if (file is null) return null;
        if (file.SkippedTargets?.Any(s => s.Target == target && (s.Kind == kind || s.Kind == MutationSubjectKind.Unknown)) == true
            || file.SkippedProjects is { } projects && (projects.Contains(".", StringComparer.Ordinal)
                || workspace.GetProjectScopes().Any(scope => scope.Owned.Contains(moduleName)
                    && projects.Contains(Path.GetRelativePath(root, scope.Key), ProjectFolders.Comparer))))
            return new Measured(null, Current: false, Skipped: true);
        if (!file.Declarations.TryGetValue(target, out var result)) return null;
        if (workspace.ProjectConfig?.ModuleNames?.Mode == ModuleNamesMode.Folders)
            return new Measured(result.Verdicts, Current: false);
        var current = CurrentHashes(workspace.GetAnalyzedScope(moduleName));
        var isCurrent = current.TryGetValue(target, out var now)
            && result.Matches(now);
        var counts = isCurrent && kind != MutationSubjectKind.Unknown && result.Details is { } variants
            ? CountsFor(target, kind == MutationSubjectKind.Function, variants, result.Verdicts)
            : result.Verdicts;
        return new Measured(counts, isCurrent);
    }

    // Only the function uses the bare name. Type checks, transitions and fact groups have their own owner keys.
    internal static DocMutationCounts? CountsFor(string target, bool function, IReadOnlyList<DocMutationVariant> variants, DocMutationCounts? total)
    {
        bool Own(DocMutationVariant variant) => variant.Owners.Contains(target, StringComparer.Ordinal) == function;
        return variants.All(Own) ? total : DocMutationCounts.Of(variants.Where(Own));
    }

    internal sealed record Placed(string Target, MutationSubjectKind SubjectKind, MutationResults.Survivor Survivor, Diagnostic Diagnostic);

    public static IReadOnlyList<Placed> Survivors(TrulicWorkspace workspace, string uri)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(uri);
        if (workspace.RootPath is not { } root || workspace.GetDocumentModule(uri) is not { } module) return [];
        var results = Results(root)?.Declarations;
        if (results is null || results.Count == 0) return [];
        var modules = workspace.GetAnalyzedScope(module.Name);
        var current = CurrentHashes(modules);
        var placed = new List<Placed>();
        var declarations = module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax
            ? syntax.Declarations.Select(d => (Name: SyntaxDeclName(d), Kind: SubjectKindOf(d)))
            : HirBinder.Bind(module, [module]).Declarations.Select(d => (Name: LogicHasher.DeclName(d), Kind: SubjectKindOf(d)));
        foreach (var (name, subjectKind) in declarations)
        {
            if (name is null) continue;
            var target = module.Name + "." + name;
            if (!results.TryGetValue(target, out var result)) continue;
            if (!current.TryGetValue(target, out var now)
                || !result.Matches(now))
                continue;
            foreach (var survivor in result.Survivors)
            {
                if (survivor.Message is null
                    || !Enum.TryParse<DiagnosticSeverity>(survivor.Severity, out var severity)
                    || !SitesOf(modules, module.Name).TryGetValue(
                        (target, survivor.Op, survivor.Edit, survivor.Occurrence), out var site)
                    || site.SubjectKind != subjectKind)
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

    private static string? SyntaxDeclName(DeclarationSyntax decl) => decl switch
    {
        FunctionDeclarationSyntax or RecordDeclarationSyntax or UnionDeclarationSyntax
            or EnumDeclarationSyntax or ErrorDeclarationSyntax or TraitDeclarationSyntax
            or TypeAliasDeclarationSyntax => decl.Name,
        _ => null,
    };

    internal static MutationSubjectKind SubjectKindOf(DeclarationSyntax? declaration) => declaration switch
    {
        FunctionDeclarationSyntax => MutationSubjectKind.Function,
        TypeAliasDeclarationSyntax => MutationSubjectKind.TypeAlias,
        ShapeDeclarationSyntax => MutationSubjectKind.Shape,
        EntityDeclarationSyntax => MutationSubjectKind.Entity,
        UnionDeclarationSyntax => MutationSubjectKind.Union,
        _ => MutationSubjectKind.Unknown,
    };

    internal static MutationSubjectKind SubjectKindOf(BoundDecl declaration) => declaration switch
    {
        BoundFunctionDecl => MutationSubjectKind.Function,
        BoundTypeAliasDecl => MutationSubjectKind.TypeAlias,
        BoundShapeDecl => MutationSubjectKind.Shape,
        BoundEntityDecl => MutationSubjectKind.Entity,
        BoundUnionDecl => MutationSubjectKind.Union,
        _ => MutationSubjectKind.Unknown,
    };

    private static IReadOnlyDictionary<(string Target, string Op, string Edit, int Occurrence), (SourceLocation Location, MutationSubjectKind SubjectKind)> SitesOf(
        IReadOnlyList<ParsedModule> modules, string moduleName) =>
        Sites.GetValue(modules, _ => new(StringComparer.Ordinal))
            .GetOrAdd(moduleName, name => new Lazy<IReadOnlyDictionary<(string Target, string Op, string Edit, int Occurrence), (SourceLocation Location, MutationSubjectKind SubjectKind)>>(() =>
            {
                var module = modules.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.Ordinal));
                if (module is null) return new Dictionary<(string, string, string, int), (SourceLocation, MutationSubjectKind)>();
                var variants = MutationRatchet.InRunOrder(MutationVariantGenerator.Generate(module, modules));
                var identities = MutationRatchet.Identities(variants);
                return variants.ToDictionary(
                    v => (v.TargetFqn, identities[v].Op, identities[v].Edit, identities[v].Occurrence),
                    v => (v.Location, v.SubjectKind));
            }, LazyThreadSafetyMode.ExecutionAndPublication))
            .Value;

    internal static (string Logic, string Rows)? CurrentHashes(IReadOnlyList<ParsedModule> modules, string target) =>
        CurrentHashes(modules).TryGetValue(target, out var entry) ? (entry.Logic, entry.Rows) : null;

    internal static IReadOnlyDictionary<string, MutationRatchet.Entry> CurrentHashes(IReadOnlyList<ParsedModule> modules) =>
        Hashes.GetValue(modules, m => MutationRatchet.Current(m));

    public static string? Describe(Measured? measured, bool measuringNow = false) =>
        Describe(measured, measuringNow, live: null);

    internal static string? Describe(Measured? measured, bool measuringNow, LiveMutationSnapshot? live)
    {
        var hasBuildCurrent = measured is { Current: true };
        var hasBuildStale = measured is { Current: false, Skipped: false };
        var liveState = Policy.MutationFeedbackPolicyFunctions.DisplayState(
            live?.State ?? Policy.LiveEvidenceState.Unmeasured, shared: false, hasCounts: live?.Counts is not null);
        var display = Policy.MutationFeedbackPolicyFunctions.ResolveFeedback(
            hasBuildCurrent, measuringNow, hasBuildStale, liveState);

        var description = display switch
        {
            Policy.FeedbackDisplay.Variants.Absent => null,
            Policy.FeedbackDisplay.Variants.BuildCurrent =>
                "mutation " + (measured!.Verdicts?.Summary ?? "unavailable (incomplete build result)"),
            Policy.FeedbackDisplay.Variants.InputsChanged => "mutation unavailable (inputs changed)",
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
        if (measured is { Skipped: true } && !measuringNow)
            return "mutation skipped by build" + (description is null ? "" : " · " + description);
        return description;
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
