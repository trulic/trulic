using System.Text.Encodings.Web;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Verification;
using Trulic.Verification.Fixes;

namespace Trulic.Cli.Build;

/// <summary>The diagnostics a build prints, with the fixes an editor offers for them:
/// <c>trulic compile --report diagnostics=FILE</c>. <c>docs/spec/diagnostics-report.schema.json</c> states its shape.</summary>
internal sealed class DiagnosticsReport
{
    private const string SchemaVersion = "1.0";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly List<Printed> _printed = [];
    private readonly List<Project> _projects = [];
    private string _root = CommandInput.StartDirectory;
    private string? _configFile;

    private sealed record Printed(Diagnostic Diagnostic, string? File)
    {
        public ReportedDiagnostic? Reported { get; set; }
        public string? Rule { get; set; }
    }

    private sealed record ReportFile(string SchemaVersion, string Toolchain, IReadOnlyList<ReportedDiagnostic> Diagnostics);

    private sealed record ReportedDiagnostic(
        string Code, string Severity, string Message, string? Help, string? File, int? Line, int? Column, Uri Link,
        IReadOnlyList<ReportedFix> Fixes);

    private sealed record ReportedFix(string Title, string Applies, IReadOnlyList<ReportedEdit> Edits);

    private sealed record ReportedEdit(string File, int StartLine, int StartColumn, int EndLine, int EndColumn, string NewText);

    /// <summary>The next diagnostics are those of the build with this configuration file.</summary>
    /// <param name="root">The folder the report names files from.</param>
    public void Enter(string root, string configFile) => (_root, _configFile) = (root, configFile);

    /// <summary>What a project's analysis read, from which the fixes are planned.</summary>
    public void Analyzed(VerifyRun run, IEnumerable<ParsedSource> sources, ProjectBoundaries? projects) =>
        _projects.Add(new Project(run, [.. sources], projects));

    public void Add(Diagnostic diagnostic, string? sourceFile) =>
        _printed.Add(new Printed(diagnostic, (sourceFile ?? diagnostic.SourceFile ?? _configFile) is { } file
            ? Path.GetFullPath(file, _root) : null));

    public string ToJson() => JsonSerializer.Serialize(
        new ReportFile(SchemaVersion, TrulicVersion.Current, [.. _printed.Select(p => p.Reported ??= Report(p))]), JsonOptions) + "\n";

    internal sealed record Finding(string Code, string Severity, string Message, string? File,
        int? Line, int? Column, int? Length, string? Rule, bool Hidden);

    internal IEnumerable<Finding> Findings()
    {
        foreach (var printed in _printed)
        {
            var d = printed.Reported ?? Report(printed, includeFixes: false);
            var restricted = printed.Diagnostic.RestrictedDecision;
            var hidden = restricted || d.Message == DocRedaction.Placeholder;
            yield return new(d.Code, d.Severity, d.Message, restricted ? null : d.File,
                restricted ? null : d.Line, restricted ? null : d.Column,
                hidden || d.Line is null ? null : printed.Diagnostic.Length, hidden ? null : printed.Rule, hidden);
        }
    }

    private ReportedDiagnostic Report(Printed printed, bool includeFixes = true)
    {
        var diagnostic = printed.Diagnostic;
        var file = printed.File is { } path ? Shown(path) : null;
        var canonical = printed.File is { } full ? ProjectFolders.Canonical(full) : null;
        var (owner, module) = _projects
            .Select(project => (Project: project, Module: canonical is null ? -1 : project.IndexOf(canonical)))
            .FirstOrDefault(found => found.Module >= 0);

        // A diagnostic that no file owns can state what any of the modules protects.
        var unparsed = canonical is null ? null
            : _projects.Select(project => project.ShownOfUnparsed(canonical, diagnostic)).FirstOrDefault(d => d is not null);
        List<DocBuildDiagnostic> shown = unparsed is not null ? [unparsed]
            : [.. (owner is null ? _projects : [owner]).Select(project => project.Redaction.ToDocDiagnostic(diagnostic, owner?.NameOf(module), file))];
        // A reference error quotes a diagnostic without retaining its originating module.
        if (diagnostic.Code == DiagnosticCodes.ReferenceDoesNotAnalyze && _projects.Any(p => p.HasTaggedSource))
            shown = [DocDiagnosticRedaction.Withhold(shown[0])];
        var message = shown.FirstOrDefault(d => d.Message != diagnostic.Message)?.Message ?? diagnostic.Message;
        var help = shown.Any(d => d.Help != diagnostic.Help) ? null : diagnostic.Help;
        if (owner is not null && diagnostic.Location.Line > 0)
            printed.Rule = owner.RuleAt(module, diagnostic.Location);
        return new ReportedDiagnostic(
            diagnostic.Code,
            diagnostic.Severity switch
            {
                DiagnosticSeverity.Error => "error",
                DiagnosticSeverity.Warning => "warning",
                DiagnosticSeverity.Info => "info",
                _ => throw new ArgumentOutOfRangeException(nameof(printed), diagnostic.Severity, null),
            },
            message,
            help,
            file,
            diagnostic.Location.Line > 0 ? diagnostic.Location.Line : null,
            diagnostic.Location.Column > 0 ? diagnostic.Location.Column : null,
            DiagnosticLinks.For(diagnostic.Code),
            !includeFixes || owner is null || message != diagnostic.Message ? [] : [.. owner.FixesFor(module, diagnostic, $"{message}\n{help}").Select(fix => new ReportedFix(
                fix.Title, fix.Automatic ? "automatic" : "choice", [.. fix.Edits.Select(edit => Edit(owner, edit))]))]);
    }

    private ReportedEdit Edit(Project project, FixEdit edit)
    {
        var (path, tree) = project.FileOf(edit.Module);
        var start = tree.GetLocation(edit.Change.Span.Start);
        var end = tree.GetLocation(edit.Change.Span.End);
        return new ReportedEdit(Shown(path), start.Line, start.Column, end.Line, end.Column, edit.Change.NewText);
    }

    private string Shown(string path) => Path.GetRelativePath(_root, path).Replace('\\', '/');

    private sealed class Project
    {
        private readonly VerifyRun _run;
        private readonly IReadOnlyList<string> _files;
        private readonly Lazy<FixScope?> _scope;
        private readonly Lazy<DocDiagnosticRedaction> _redaction;
        private readonly Lazy<HashSet<string>> _withheld;
        private readonly Dictionary<string, bool> _unparsed;

        public Project(VerifyRun run, IReadOnlyList<ParsedSource> parsed, ProjectBoundaries? projects)
        {
            _run = run;
            var sources = parsed.Select(s => s.Source).OfType<SourceModule>().ToList();
            _unparsed = new(parsed.Where(s => s.Source is null).DistinctBy(s => ProjectFolders.Canonical(s.Path), ProjectFolders.Comparer)
                .Select(s => KeyValuePair.Create(ProjectFolders.Canonical(s.Path), DocDiagnosticRedaction.HoldsTag(s.Tree))), ProjectFolders.Comparer);
            _files = [.. run.ModulePaths.Select(ProjectFolders.Canonical)];
            _redaction = new(() => run.Analysis is { } analysis
                ? DocDiagnosticRedaction.ForBoundModules(analysis.Hir) : new DocDiagnosticRedaction(run.Modules));
            var bound = run.Analysis?.Hir ?? [];
            _withheld = new(() => DocListing.Withheld(bound, DocRedaction.ForBoundModules(bound)));
            _scope = new(() => run.Analysis is not { } analysis || sources.Count != run.Modules.Count ? null
                : new FixScope(
                    [.. sources.Select((source, i) => new FixModule(source, analysis.Hir[i], Reported(run.Modules[i].Name)))], run.Config)
                {
                    ProjectOf = projects?.ByModule(run.Modules, run.ModulePaths),
                    DeadOutcomeOf = DeadOutcome,
                });
        }

        public bool HasTaggedSource => _unparsed.ContainsValue(true)
            || _run.Modules.Any(m => DocDiagnosticRedaction.HoldsTag(m.SyntaxTree));

        public DocDiagnosticRedaction Redaction => _redaction.Value;

        /// <summary>The diagnostic as a page shows it when <paramref name="file"/> does not parse, or null when it does. The
        /// file stands for the module it does not give.</summary>
        public DocBuildDiagnostic? ShownOfUnparsed(string file, Diagnostic diagnostic) =>
            !_unparsed.TryGetValue(file, out var holdsTag) ? null
            : holdsTag ? DocDiagnosticRedaction.Withhold(Redaction.ToDocDiagnostic(diagnostic, file, file))
            : Redaction.ToDocDiagnostic(diagnostic, file, file);

        /// <summary>The index of the module that the project itself declares in <paramref name="file"/>, or -1.</summary>
        public int IndexOf(string file)
        {
            for (var i = 0; i < _files.Count; i++)
                if (ProjectFolders.SamePath(_files[i], file) && !_run.ReferenceModules.Contains(NameOf(i)))
                    return i;
            return -1;
        }

        public string? RuleAt(int index, SourceLocation location)
        {
            if (_run.Analysis is not { } analysis) return null;
            var module = analysis.Hir[index];
            var offset = module.SyntaxTree?.GetOffset(location) ?? -1;
            var declaration = module.Declarations.FirstOrDefault(d => !d.Synthesized && d.Syntax.Span.Contains(offset));
            return declaration is null ? null : module.Name + "." + declaration.Name;
        }

        public string NameOf(int module) => _run.Modules[module].Name;

        public (string Path, SyntaxTree Tree) FileOf(int module) =>
            (Path.GetFullPath(_run.ModulePaths[module]), _scope.Value!.Modules[module].Source.Tree);

        /// <param name="shown">The text of the diagnostic as the report shows it.</param>
        public IReadOnlyList<DiagnosticFix> FixesFor(int module, Diagnostic diagnostic, string shown) =>
            _scope.Value is { } scope
                // A build writes its own files. The files of a referenced project are its own build's.
                ? [.. DiagnosticFixes.For(scope, module, diagnostic)
                    .Where(fix => fix.Edits.All(edit => !_run.ReferenceModules.Contains(NameOf(edit.Module)))
                        && !WritesWithheldSource(scope, fix, shown))]
                : [];

        /// <summary>Whether the fix writes source of a module again whose source a page withholds (<see cref="DocListing"/>), as
        /// the canonical format and a moved block can: a comment, or a word that it replaces and that the diagnostic does not
        /// show. A value that the analysis found is in the diagnostic, which <see cref="Redaction"/> judges.</summary>
        private bool WritesWithheldSource(FixScope scope, DiagnosticFix fix, string shown)
        {
            var withheld = fix.Edits.Where(edit => _withheld.Value.Contains(NameOf(edit.Module))).ToList();
            if (withheld.Any(edit => Lexer.Tokenize(edit.Change.NewText).Trivia.Any(trivia =>
                trivia.Kind is TriviaKind.LineComment or TriviaKind.BlockComment)))
                return true;
            var written = fix.Edits.SelectMany(edit => Words(edit.Change.NewText)).Except(Words(shown)).ToHashSet();
            return withheld.Any(edit =>
                Words(scope.Modules[edit.Module].Source.Tree.Text[edit.Change.Span.Start..edit.Change.Span.End]).Any(written.Contains));
        }

        private static IEnumerable<string> Words(string text) =>
            Lexer.Tokenize(text).Tokens.Where(token => token.Kind is not (TokenKind.Newline or TokenKind.Eof)).Select(token => token.Value);

        private IReadOnlyList<Diagnostic> Reported(string module) =>
            [.. _run.ModuleDiagnostics.Where(m => m.ModuleName == module).Select(m => m.Diagnostic)];

        private DeadOutcomeRule.Finding? DeadOutcome(Diagnostic diagnostic) => _run.DeadOutcomeFindings.FirstOrDefault(finding =>
            finding.Diagnostic.Location == diagnostic.Location && finding.Diagnostic.Message == diagnostic.Message);
    }
}
