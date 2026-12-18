using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax.Views;
using Trulic.Verification.Mutation;
using Policy = Trulic.Lsp.MutationFeedbackPolicy;
using Trulic.Compiler.Syntax;
// MutationRatchet, MutationVariantGenerator and LogicHasher take Ast modules (phase 3 of #1651).

namespace Trulic.Lsp.Verification;

internal static class MutationStatus
{
    private static readonly ConditionalWeakTable<IReadOnlyList<ParsedModule>, IReadOnlyDictionary<string, MutationRatchet.Entry>> Hashes = new();

    private static readonly ConditionalWeakTable<IReadOnlyList<ParsedModule>, ConcurrentDictionary<string, Lazy<IReadOnlyDictionary<(string Target, string Op, string Edit, int Occurrence), (SourceLocation Location, MutationSubjectKind SubjectKind)>>>> Sites = new();

    private sealed record ReadFile(string Path, System.DateTime Written, long Length, MutationResults.ResultsFile Results);

    // A reference, so a request on another thread sees one whole read or the next.
    private static ReadFile? _lastRead;

    private static MutationResults.ResultsFile? Results(string root)
    {
        var path = Path.Combine(root, MutationResults.RelativePath);
        var before = new FileInfo(path);
        if (!before.Exists) return null;
        var last = _lastRead;
        if (last is not null && last.Path == path && last.Written == before.LastWriteTimeUtc && last.Length == before.Length)
            return last.Results;
        if (!MutationResults.TryRead(root, out var results))
            return null;
        var after = new FileInfo(path);
        if (after.Exists && after.LastWriteTimeUtc == before.LastWriteTimeUtc && after.Length == before.Length)
            _lastRead = new ReadFile(path, after.LastWriteTimeUtc, after.Length, results);
        return results;
    }

    internal sealed record Measured(MutationResults.Declaration? Result, bool Current);

    internal static (System.DateTime WrittenUtc, long Length)? BuildResultsFileStamp(string? rootPath)
    {
        if (string.IsNullOrEmpty(rootPath)) return null;
        var info = new FileInfo(Path.Combine(rootPath, MutationResults.RelativePath));
        return info.Exists ? (info.LastWriteTimeUtc, info.Length) : null;
    }

    public static Measured? Find(TrulicWorkspace workspace, string moduleName, string declarationName)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        if (workspace.RootPath is not { } root) return null;
        var target = moduleName + "." + declarationName;
        var file = Results(root);
        if (file is null) return null;
        if (file.SkippedTargets?.Contains(target, StringComparer.Ordinal) == true
            || file.SkippedProjects is { } projects && (projects.Contains(".", StringComparer.Ordinal)
                || workspace.GetProjectScopes().Any(scope => scope.Owned.Contains(moduleName)
                    && projects.Contains(Path.GetRelativePath(root, scope.Key), ProjectFolders.Comparer))))
            return new Measured(null, Current: false);
        if (!file.Declarations.TryGetValue(target, out var result)) return null;
        if (workspace.ProjectConfig?.ModuleNames?.Mode == ModuleNamesMode.Folders)
            return new Measured(result, Current: false);
        var current = CurrentHashes(workspace.GetAnalyzedScope(moduleName));
        var isCurrent = current.TryGetValue(target, out var now)
            && result.Matches(now);
        return new Measured(result, isCurrent);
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

    private static MutationSubjectKind SubjectKindOf(DeclarationSyntax declaration) => declaration switch
    {
        FunctionDeclarationSyntax => MutationSubjectKind.Function,
        TypeAliasDeclarationSyntax => MutationSubjectKind.TypeAlias,
        ShapeDeclarationSyntax => MutationSubjectKind.Shape,
        EntityDeclarationSyntax => MutationSubjectKind.Entity,
        UnionDeclarationSyntax => MutationSubjectKind.Union,
        _ => MutationSubjectKind.Unknown,
    };

    private static MutationSubjectKind SubjectKindOf(BoundDecl declaration) => declaration switch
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
        var hasBuildStale = measured is { Current: false, Result: not null };
        var liveState = live?.State ?? Policy.LiveEvidenceState.Unmeasured;
        if (liveState is Policy.LiveEvidenceState.Variants.Current && live?.Counts is null)
            liveState = Policy.LiveEvidenceState.UnavailableCheckFailed;
        var display = Policy.MutationFeedbackPolicyFunctions.ResolveFeedback(
            hasBuildCurrent, measuringNow, hasBuildStale, liveState);

        var description = display switch
        {
            Policy.FeedbackDisplay.Variants.Absent => null,
            Policy.FeedbackDisplay.Variants.BuildCurrent =>
                "mutation " + (measured!.Result!.Verdicts?.Summary ?? "unavailable (incomplete build result)"),
            Policy.FeedbackDisplay.Variants.BuildStale => "mutation unavailable (source changed since build)",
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
        if (measured is { Result: null } && !measuringNow)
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
