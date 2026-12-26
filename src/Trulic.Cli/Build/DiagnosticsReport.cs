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
        _projects.Add(new Project(run, [.. sources.Select(s => s.Source).OfType<SourceModule>()], projects));

    public void Add(Diagnostic diagnostic, string? sourceFile) =>
        _printed.Add(new Printed(diagnostic, (sourceFile ?? diagnostic.SourceFile ?? _configFile) is { } file
            ? Path.GetFullPath(file, _root) : null));

    public string ToJson() => JsonSerializer.Serialize(
        new ReportFile(SchemaVersion, TrulicVersion.Current, [.. _printed.Select(p => p.Reported ??= Report(p))]), JsonOptions) + "\n";

    private ReportedDiagnostic Report(Printed printed)
    {
        var diagnostic = printed.Diagnostic;
        var file = printed.File is { } path ? Shown(path) : null;
        var canonical = printed.File is { } full ? ProjectFolders.Canonical(full) : null;
        var (owner, module) = _projects
            .Select(project => (Project: project, Module: canonical is null ? -1 : project.IndexOf(canonical)))
            .FirstOrDefault(found => found.Module >= 0);

        // A diagnostic that no module owns can state what any of the modules protects.
        var protectedBy = (owner is null ? _projects : [owner])
            .Select(project => project.Redaction.ToDocDiagnostic(diagnostic, owner?.NameOf(module), file))
            .FirstOrDefault(shown => shown.Message != diagnostic.Message);
        return new ReportedDiagnostic(
            diagnostic.Code,
            diagnostic.Severity switch
            {
                DiagnosticSeverity.Error => "error",
                DiagnosticSeverity.Warning => "warning",
                DiagnosticSeverity.Info => "info",
                _ => throw new ArgumentOutOfRangeException(nameof(printed), diagnostic.Severity, null),
            },
            protectedBy?.Message ?? diagnostic.Message,
            protectedBy is null ? diagnostic.Help : null,
            file,
            diagnostic.Location.Line > 0 ? diagnostic.Location.Line : null,
            diagnostic.Location.Column > 0 ? diagnostic.Location.Column : null,
            DiagnosticLinks.For(diagnostic.Code),
            owner is null || protectedBy is not null ? [] : [.. owner.FixesFor(module, diagnostic).Select(fix => new ReportedFix(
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

    /// <summary>The words by which new text can state a protected value.</summary>
    /// <param name="Modules">The modules whose source the generated documentation withholds.</param>
    /// <param name="Words">The names in the values that a page hides.</param>
    private sealed record ProtectedText(HashSet<string> Modules, HashSet<string> Words)
    {
        public static ProtectedText Of(IReadOnlyList<BoundModule> modules)
        {
            var hidden = new DocHiddenSource(modules);
            return new ProtectedText(DocListing.Withheld(modules, new DocRedaction(modules)),
                [.. modules.SelectMany(module => hidden.Of(module.Syntax)).SelectMany(value => value.DescendantTokens())
                    .Select(token => token.Text).Where(text => TrulicIdentifier.IsStart(text[0]))]);
        }

        /// <summary>A name in a hidden value, or any literal: the source can repeat a hidden literal at a place that no
        /// page hides.</summary>
        public bool IsIn(string module, string text) => Modules.Contains(module) && Lexer.Tokenize(text).Tokens.Any(token =>
            token.Kind is TokenKind.StringLiteral or TokenKind.IntegerLiteral or TokenKind.DecimalLiteral or TokenKind.HexLiteral
            || Words.Contains(token.Value));
    }

    private sealed class Project
    {
        private readonly VerifyRun _run;
        private readonly IReadOnlyList<string> _files;
        private readonly Lazy<FixScope?> _scope;
        private readonly Lazy<DocDiagnosticRedaction> _redaction;
        private readonly Lazy<ProtectedText> _protected;

        public Project(VerifyRun run, IReadOnlyList<SourceModule> sources, ProjectBoundaries? projects)
        {
            _run = run;
            _files = [.. run.ModulePaths.Select(ProjectFolders.Canonical)];
            _redaction = new(() => run.Analysis is { } analysis
                ? DocDiagnosticRedaction.ForBoundModules(analysis.Hir) : new DocDiagnosticRedaction(run.Modules));
            _protected = new(() => ProtectedText.Of(run.Analysis?.Hir ?? []));
            _scope = new(() => run.Analysis is not { } analysis || sources.Count != run.Modules.Count ? null
                : new FixScope(
                    [.. sources.Select((source, i) => new FixModule(source, analysis.Hir[i], Reported(run.Modules[i].Name)))], run.Config)
                {
                    ProjectOf = projects?.ByModule(run.Modules, run.ModulePaths),
                    DeadOutcomeOf = DeadOutcome,
                });
        }

        public DocDiagnosticRedaction Redaction => _redaction.Value;

        /// <summary>The index of the module that the project itself declares in <paramref name="file"/>, or -1.</summary>
        public int IndexOf(string file)
        {
            for (var i = 0; i < _files.Count; i++)
                if (ProjectFolders.SamePath(_files[i], file) && !_run.ReferenceModules.Contains(NameOf(i)))
                    return i;
            return -1;
        }

        public string NameOf(int module) => _run.Modules[module].Name;

        public (string Path, SyntaxTree Tree) FileOf(int module) =>
            (Path.GetFullPath(_run.ModulePaths[module]), _scope.Value!.Modules[module].Source.Tree);

        public IReadOnlyList<DiagnosticFix> FixesFor(int module, Diagnostic diagnostic) =>
            _scope.Value is { } scope
                // A build writes its own files. The files of a referenced project are its own build's.
                ? [.. DiagnosticFixes.For(scope, module, diagnostic)
                    .Where(fix => fix.Edits.All(edit => !_run.ReferenceModules.Contains(NameOf(edit.Module))
                        && !_protected.Value.IsIn(NameOf(edit.Module), edit.Change.NewText)))]
                : [];

        private IReadOnlyList<Diagnostic> Reported(string module) =>
            [.. _run.ModuleDiagnostics.Where(m => m.ModuleName == module).Select(m => m.Diagnostic)];

        private DeadOutcomeRule.Finding? DeadOutcome(Diagnostic diagnostic) => _run.DeadOutcomeFindings.FirstOrDefault(finding =>
            finding.Diagnostic.Location == diagnostic.Location && finding.Diagnostic.Message == diagnostic.Message);
    }
}
