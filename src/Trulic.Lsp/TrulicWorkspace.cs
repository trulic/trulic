using System.IO;
using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp;

public sealed class TrulicWorkspace
{
    private readonly Dictionary<string, DocumentState> _documents = new();

    private readonly object _gate = new();

    public string? RootPath { get; private set; }

    public string? WorkspaceFolder { get; set; }

    private Trulic.Compiler.Config.TrulicProjectConfig? _projectConfig;

    public Trulic.Compiler.Config.TrulicProjectConfig? ProjectConfig
    {
        get
        {
            lock (_gate)
            {
                return _projectConfig;
            }
        }
        set
        {
            lock (_gate)
            {
                _projectConfig = value;
                if (_documents.Count > 0)
                    ReanalyzeAll();
            }
        }
    }

    public IReadOnlyList<Trulic.Compiler.Config.SourceGlob> Exclude { get; private set; } = [];

    public IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> InitializeRoot(
        string rootPath,
        IReadOnlyList<Trulic.Compiler.Config.SourceGlob>? exclude = null,
        string? configPath = null)
    {
        lock (_gate)
        {
            _symbolGraph = null;
            RootPath = Path.GetFullPath(rootPath);
            Exclude = exclude ?? [];

            var scan = Directory.Exists(RootPath)
                ? Trulic.Compiler.Config.TrulicSources.Scan(RootPath, Exclude, configPath)
                : new Trulic.Compiler.Config.SourceScan([], []);

            var sources = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in scan.Sources)
            {
                string content;
                try
                {
                    content = File.ReadAllText(file);
                }
                catch (IOException)
                {
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }

                var uri = PathToUri(file);
                sources.Add(uri);

                // Don't clobber a document the editor already has open
                if (_documents.TryGetValue(uri, out var existing) && existing.IsOpen)
                    continue;

                _documents[uri] = ParseAndAnalyze(content, isOpen: false, version: null, diskContent: content);
            }

            foreach (var uri in _documents.Where(d => !d.Value.IsOpen && !sources.Contains(d.Key)).Select(d => d.Key).ToList())
                _documents.Remove(uri);

            ReanalyzeAll();
            return scan.Diagnostics;
        }
    }

    public bool IsSourcePath(string path)
    {
        lock (_gate)
        {
            if (RootPath is null)
                return true;
            var relative = Trulic.Compiler.Config.TrulicSources.RelativeToRoot(RootPath, path);
            return relative is not null && Trulic.Compiler.Config.TrulicSources.IsSource(relative, Exclude);
        }
    }

    public void LoadDiskDocument(string uri, string content)
    {
        lock (_gate)
        {
            _symbolGraph = null;
            // Don't clobber a document the editor already has open
            if (_documents.TryGetValue(uri, out var existing) && existing.IsOpen)
                return;

            _documents[uri] = ParseAndAnalyze(content, isOpen: false, version: null, diskContent: content);
            ReanalyzeAll();
        }
    }

    public bool IsOpenDocument(string uri)
    {
        lock (_gate)
        {
            return _documents.TryGetValue(uri, out var state) && state.IsOpen;
        }
    }

    public bool IsInWorkspaceRoot(string uri)
    {
        lock (_gate)
        {
            if (RootPath is null)
                return false;

            var path = UriToPath(uri);
            if (path is null)
                return false;

            var root = Path.TrimEndingDirectorySeparator(RootPath) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(path).StartsWith(root, PathComparison.ForPaths);
        }
    }

    public int? GetDocumentVersion(string uri)
    {
        lock (_gate)
        {
            return _documents.TryGetValue(uri, out var state) ? state.Version : null;
        }
    }

    public IReadOnlyList<string> GetAllDocumentUris()
    {
        lock (_gate)
        {
            return _documents.Keys.ToList();
        }
    }

    public static string? UriToPath(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || !parsed.IsFile)
            return null;

        return Path.GetFullPath(parsed.LocalPath);
    }

    public static string PathToUri(string path) =>
        OmniSharp.Extensions.LanguageServer.Protocol.DocumentUri.From(Path.GetFullPath(path)).ToString();

    public void OpenDocument(string uri, string content, int? version = null)
    {
        lock (_gate)
        {
            _symbolGraph = null;
            var diskContent = _documents.TryGetValue(uri, out var existing) ? existing.DiskContent : null;

            _documents[uri] = ParseAndAnalyze(content, isOpen: true, version, diskContent);
            ReanalyzeAll();
        }
    }

    public void UpdateDocument(string uri, string content, int? version = null)
    {
        lock (_gate)
        {
            _symbolGraph = null;
            var diskContent = _documents.TryGetValue(uri, out var existing) ? existing.DiskContent : null;

            _documents[uri] = ParseAndAnalyze(content, isOpen: true, version, diskContent);
            ReanalyzeAll();
        }
    }

    public void MarkDocumentSaved(string uri)
    {
        lock (_gate)
        {
            if (_documents.TryGetValue(uri, out var state) && state.IsOpen)
                _documents[uri] = state with { DiskContent = state.Content };
        }
    }

    public void DeleteDocument(string uri)
    {
        lock (_gate)
        {
            _symbolGraph = null;
            if (_documents.TryGetValue(uri, out var state) && state.IsOpen)
            {
                _documents[uri] = state with { DiskContent = null };
            }
            else
            {
                _documents.Remove(uri);
            }

            if (_documents.Count > 0)
                ReanalyzeAll();
        }
    }

    public void CloseDocument(string uri)
    {
        lock (_gate)
        {
            _symbolGraph = null;
            if (_documents.TryGetValue(uri, out var state) && state.DiskContent is not null)
            {
                _documents[uri] = ParseAndAnalyze(
                    state.DiskContent, isOpen: false, version: null, diskContent: state.DiskContent);
            }
            else
            {
                _documents.Remove(uri);
            }

            if (_documents.Count > 0)
                ReanalyzeAll();
        }
    }

    public IReadOnlyList<Diagnostic> GetDiagnostics(string uri)
    {
        lock (_gate)
        {
            return _documents.TryGetValue(uri, out var state) ? state.Diagnostics : [];
        }
    }

    public ModuleDecl? GetDocumentModule(string uri)
    {
        lock (_gate)
        {
            return _documents.TryGetValue(uri, out var state) ? state.Module : null;
        }
    }

    internal (string Source, ModuleDecl Module, IReadOnlyList<PreconditionRewrite> Rewrites)? PreconditionsOf(string uri)
    {
        lock (_gate)
        {
            return _documents.TryGetValue(uri, out var state) && state.Module is { } module
                ? (state.Content, module, state.PreconditionRewrites)
                : null;
        }
    }

    public SymbolTable? GetSymbolTable(string uri)
    {
        lock (_gate)
        {
            return _documents.TryGetValue(uri, out var state) ? state.SymbolTable : null;
        }
    }

    public IReadOnlyList<Token> GetTokens(string uri)
    {
        lock (_gate)
        {
            return _documents.TryGetValue(uri, out var state) ? state.Tokens : [];
        }
    }

    public string? GetDocumentContent(string uri)
    {
        lock (_gate)
        {
            return _documents.TryGetValue(uri, out var state) ? state.Content : null;
        }
    }

    public IReadOnlyList<ModuleDecl> GetAllModules()
    {
        lock (_gate)
        {
            return _documents.Values
                .Where(s => s.Module is not null)
                .Select(s => s.Module!)
                .ToList();
        }
    }

    public SymbolGraph GetSymbolGraph()
    {
        lock (_gate)
        {
            return _symbolGraph ??= SymbolGraph.Build(this);
        }
    }

    private SymbolGraph? _symbolGraph;

    public IReadOnlyList<ModuleDecl> GetAnalyzedModules()
    {
        lock (_gate)
        {
            return _analyzedModules;
        }
    }

    private IReadOnlyList<ModuleDecl> _analyzedModules = [];
    private IReadOnlyList<string> _analyzedUris = [];

    internal sealed record WorkspaceAnalysisSnapshot(
        string? RootPath,
        Trulic.Compiler.Config.TrulicProjectConfig? ProjectConfig,
        IReadOnlyList<ModuleDecl> AnalyzedModules,
        IReadOnlyList<string> ModuleUris,
        IReadOnlyDictionary<string, IReadOnlyList<Diagnostic>> DiagnosticsByUri);

    internal WorkspaceAnalysisSnapshot CaptureAnalysisSnapshot()
    {
        lock (_gate)
        {
            var diags = new Dictionary<string, IReadOnlyList<Diagnostic>>(_documents.Count, StringComparer.Ordinal);
            foreach (var (uri, state) in _documents)
                diags[uri] = state.Diagnostics;
            return new WorkspaceAnalysisSnapshot(
                RootPath,
                _projectConfig,
                _analyzedModules,
                _analyzedUris,
                diags);
        }
    }

    internal T? ReadTyped<T>(string uri, Func<ModuleDecl, ModuleAnalysis, T?> read) where T : class
    {
        lock (_gate)
        {
            return _documents.TryGetValue(uri, out var state) && state.Typed is { } typed
                ? read(typed.Module, typed.Analysis)
                : null;
        }
    }

    public string? GetUriForModule(string moduleName)
    {
        lock (_gate)
        {
            foreach (var (uri, state) in _documents)
            {
                if (state.Module?.Name == moduleName)
                    return uri;
            }
            return null;
        }
    }

    private static DocumentState ParseAndAnalyze(
        string content, bool isOpen, int? version, string? diskContent)
    {
        // Tokenize once for the token list (needed by semantic tokens, completions, etc.)
        var lexResult = Lexer.Tokenize(content);

        var (module, parseDiags) = TrulicParser.TryParse(content);

        return new DocumentState(content, module, lexResult.Tokens, parseDiags, null, isOpen, version, diskContent);
    }

    private void ReanalyzeAll()
    {
        var modules = _documents.Values
            .Where(s => s.Module is not null)
            .Select(s => s.Module!)
            .ToList();

        if (modules.Count == 0)
        {
            _analyzedModules = [];
            _analyzedUris = [];
            return;
        }
        var moduleUris = _documents.Where(d => d.Value.Module is not null).Select(d => d.Key).ToList();

        // Build per-module symbol tables with import resolution
        var tables = new Dictionary<string, SymbolTable>();
        var injectedErrors = ExternContracts.InjectedErrors(modules);
        foreach (var module in modules)
        {
            var table = new SymbolTable(module.Name);
            table.ShareInjectedErrors(injectedErrors);
            table.Register(module);
            tables[module.Name] = table;
        }

        foreach (var module in modules)
        {
            var table = tables[module.Name];
            foreach (var import in module.Imports)
            {
                if (tables.TryGetValue(import.ModulePath, out var sourceTable))
                {
                    table.ImportFrom(sourceTable, import);
                }
            }
        }

        var analysisResult = SemanticAnalyzer.Analyze(modules, _projectConfig);
        _analyzedModules = analysisResult.Modules;
        _analyzedUris = moduleUris;
        var typedByUri = new Dictionary<string, (ModuleDecl, ModuleAnalysis)>(StringComparer.Ordinal);
        if (analysisResult.Analyses is { } analyses && analyses.Modules.Count == moduleUris.Count)
            for (var i = 0; i < moduleUris.Count; i++)
                typedByUri[moduleUris[i]] = (analyses.Modules[i], analyses.For(analyses.Modules[i]));

        var rewritesByUri = new Dictionary<string, IReadOnlyList<PreconditionRewrite>>(StringComparer.Ordinal);
        if (analysisResult.PreconditionRewrites is { } rewrites)
            for (var i = 0; i < moduleUris.Count; i++)
                rewritesByUri[moduleUris[i]] = rewrites[i];

        var diagsByModule = new Dictionary<string, List<Diagnostic>>();
        foreach (var module in modules)
            diagsByModule[module.Name] = new List<Diagnostic>();

        foreach (var moduleDiagnostic in analysisResult.ModuleDiagnostics)
        {
            if (moduleDiagnostic.ModuleName is not null
                && diagsByModule.TryGetValue(moduleDiagnostic.ModuleName, out var moduleDiags))
            {
                moduleDiags.Add(moduleDiagnostic.Diagnostic);
                continue;
            }

            if (modules.Count == 1)
            {
                diagsByModule[modules[0].Name].Add(moduleDiagnostic.Diagnostic);
                continue;
            }

            foreach (var diagnostics in diagsByModule.Values)
                diagnostics.Add(moduleDiagnostic.Diagnostic);
        }

        var uris = _documents.Keys.ToList();
        foreach (var uri in uris)
        {
            var state = _documents[uri];
            if (state.Module is null)
                continue;

            var moduleName = state.Module.Name;
            var combinedDiags = new List<Diagnostic>();

            // Keep parse/lex diagnostics from the per-document parse
            combinedDiags.AddRange(state.Diagnostics.Where(IsParseDiagnostic));

            // Add semantic diagnostics
            if (diagsByModule.TryGetValue(moduleName, out var semanticDiags))
                combinedDiags.AddRange(semanticDiags);

            var symbolTable = tables.TryGetValue(moduleName, out var t) ? t : null;

            _documents[uri] = state with
            {
                Diagnostics = combinedDiags,
                SymbolTable = symbolTable,
                Typed = typedByUri.TryGetValue(uri, out var typed) ? typed : null,
                PreconditionRewrites = rewritesByUri.GetValueOrDefault(uri) ?? [],
            };
        }
    }

    private static bool IsParseDiagnostic(Diagnostic d) =>
        d.Code is DiagnosticCodes.UnexpectedToken
            or DiagnosticCodes.UnterminatedString
            or DiagnosticCodes.InvalidLiteral
            or DiagnosticCodes.ExpectedDeclaration;

    private sealed record DocumentState(
        string Content,
        ModuleDecl? Module,
        IReadOnlyList<Token> Tokens,
        IReadOnlyList<Diagnostic> Diagnostics,
        SymbolTable? SymbolTable,
        bool IsOpen,
        int? Version,
        string? DiskContent)
    {
        public (ModuleDecl Module, ModuleAnalysis Analysis)? Typed { get; init; }
        public IReadOnlyList<PreconditionRewrite> PreconditionRewrites { get; init; } = [];
    }
}
