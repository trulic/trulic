using System.IO;
using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp;

/// <summary>
/// Manages open documents, caches parse/analysis results, and provides
/// diagnostics, symbol tables, and tokens for the LSP server.
///
/// Documents come from two sources: the editor (open documents, tracked with
/// versions) and the filesystem (disk documents loaded from the workspace
/// root). Disk documents make workspace-wide refactoring correct — a rename
/// must rewrite references in files the user never opened.
/// </summary>
public sealed class TrulicWorkspace
{
    private readonly Dictionary<string, DocumentState> _documents = new();

    /// <summary>
    /// Guards <see cref="_documents"/>, <see cref="_symbolGraph"/>, and
    /// <see cref="RootPath"/>. LSP requests run concurrently with debounced
    /// document updates, so every read and write of workspace state takes this
    /// lock. Monitor re-entrancy keeps <see cref="SymbolGraph.Build"/> (which
    /// calls back into the getters on the same thread) deadlock-free.
    /// </summary>
    private readonly object _gate = new();

    /// <summary>
    /// The system root, set by <see cref="InitializeRoot"/>: the folder of the
    /// root <c>trulic.json</c>, or the open folder when there is none.
    /// </summary>
    public string? RootPath { get; private set; }

    /// <summary>
    /// The folder the editor opened. A <c>trulic.json</c> reload walks up from
    /// here again, so the root can move when one is created or deleted.
    /// </summary>
    public string? WorkspaceFolder { get; set; }

    private Trulic.Compiler.Config.TrulicProjectConfig? _projectConfig;

    /// <summary>
    /// The workspace's <c>trulic.json</c> settings (#306). Discovered once at
    /// LSP initialization and fed into semantic analysis so config-dependent
    /// diagnostics — chiefly TRULIC2045 collisions caused by
    /// <c>namespace_prefix</c> — surface in the editor exactly as they would
    /// in analysis/CI. Setting it re-analyzes loaded documents.
    /// </summary>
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

    /// <summary>
    /// The root's <c>exclude</c> globs, set by <see cref="InitializeRoot"/>.
    /// With <see cref="RootPath"/> they decide which files on disk are sources.
    /// </summary>
    public IReadOnlyList<Trulic.Compiler.Config.SourceGlob> Exclude { get; private set; } = [];

    /// <summary>
    /// Loads the system's sources under <paramref name="rootPath"/> as disk
    /// documents, by the CLI's own rule (<see cref="Trulic.Compiler.Config.TrulicSources"/>),
    /// so workspace-wide refactoring sees unopened files. A disk document that
    /// is no longer a source is dropped. Files that fail to read are skipped;
    /// files that fail to parse are loaded with their parse diagnostics.
    /// </summary>
    /// <param name="rootPath">The folder of the root <c>trulic.json</c>, or the open folder when there is none.</param>
    /// <param name="exclude">The root's exclude globs.</param>
    /// <param name="configPath">The root <c>trulic.json</c>, or null when there is none.</param>
    /// <returns>The scan's errors in the root's exclude list or layout.</returns>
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

    /// <summary>
    /// True when <paramref name="path"/> is a source of the system under
    /// <see cref="RootPath"/>. With no root loaded, every file is.
    /// </summary>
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

    /// <summary>Loads a document that is not open in the editor (disk-backed).</summary>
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

    /// <summary>True when the document is open in the editor (vs. loaded from disk).</summary>
    public bool IsOpenDocument(string uri)
    {
        lock (_gate)
        {
            return _documents.TryGetValue(uri, out var state) && state.IsOpen;
        }
    }

    /// <summary>True when the URI's filesystem path lies under the workspace root.</summary>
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

    /// <summary>The last known editor version of an open document, if any.</summary>
    public int? GetDocumentVersion(string uri)
    {
        lock (_gate)
        {
            return _documents.TryGetValue(uri, out var state) ? state.Version : null;
        }
    }

    /// <summary>All tracked document URIs (open and disk-loaded).</summary>
    public IReadOnlyList<string> GetAllDocumentUris()
    {
        lock (_gate)
        {
            return _documents.Keys.ToList();
        }
    }

    /// <summary>Converts a file URI to a local filesystem path, or null for non-file URIs.</summary>
    public static string? UriToPath(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || !parsed.IsFile)
            return null;

        return Path.GetFullPath(parsed.LocalPath);
    }

    /// <summary>Converts a local filesystem path to the protocol's canonical file URI.</summary>
    public static string PathToUri(string path) =>
        OmniSharp.Extensions.LanguageServer.Protocol.DocumentUri.From(Path.GetFullPath(path)).ToString();

    public void OpenDocument(string uri, string content, int? version = null)
    {
        lock (_gate)
        {
            _symbolGraph = null;
            // Preserve the disk snapshot if this URI was previously disk-loaded so
            // closing the editor reverts to it instead of dropping the document.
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

    /// <summary>
    /// Records that an open document was saved: the on-disk content now matches
    /// the editor content, so closing the document later keeps the saved text.
    /// </summary>
    public void MarkDocumentSaved(string uri)
    {
        lock (_gate)
        {
            if (_documents.TryGetValue(uri, out var state) && state.IsOpen)
                _documents[uri] = state with { DiskContent = state.Content };
        }
    }

    /// <summary>
    /// Removes a document whose file was deleted on disk. Open documents keep
    /// their editor state but lose the disk snapshot; disk-only documents are
    /// removed from the workspace entirely.
    /// </summary>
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
                // The document exists on disk: revert to the disk content so
                // workspace-wide refactoring still sees the file.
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

    /// <summary>The current text of a tracked document, or null if unknown.</summary>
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

    /// <summary>
    /// The workspace-wide symbol graph. Cached until any document changes;
    /// callers must not hold the instance across document edits. Built under
    /// the gate so concurrent requests share one build instead of racing.
    /// </summary>
    public SymbolGraph GetSymbolGraph()
    {
        lock (_gate)
        {
            return _symbolGraph ??= SymbolGraph.Build(this);
        }
    }

    private SymbolGraph? _symbolGraph;

    /// <summary>
    /// The modules as the last semantic analysis left them — the form the
    /// build hashes, so a Logic Hash computed here matches the one the build
    /// stored. A new list after every reanalysis, so a reader may cache what
    /// it derives from one by reference.
    /// </summary>
    public IReadOnlyList<ModuleDecl> GetAnalyzedModules()
    {
        lock (_gate)
        {
            return _analyzedModules;
        }
    }

    private IReadOnlyList<ModuleDecl> _analyzedModules = [];
    private IReadOnlyList<string> _analyzedUris = [];

    /// <summary>
    /// Atomic snapshot of the workspace's analyzed modules, aligned URIs,
    /// configuration, and per-document diagnostics for background consumers
    /// such as live mutation feedback.
    /// </summary>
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

    /// <summary>
    /// Reads the typed table of a document's module, as the last analysis
    /// left it, under the workspace gate (#1241, D5, D10). Null when the
    /// document has no analyzed module.
    /// </summary>
    internal T? ReadTyped<T>(string uri, Func<ModuleDecl, ModuleAnalysis, T?> read) where T : class
    {
        lock (_gate)
        {
            return _documents.TryGetValue(uri, out var state) && state.Typed is { } typed
                ? read(typed.Module, typed.Analysis)
                : null;
        }
    }

    /// <summary>Returns the URI for a given module name, if open.</summary>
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

        // TryParse internally tokenizes again but we need its parse result.
        // It already includes lex diagnostics, so use its diagnostics directly
        // to avoid duplicates.
        var (module, parseDiags) = TrulicParser.TryParse(content);

        return new DocumentState(content, module, lexResult.Tokens, parseDiags, null, isOpen, version, diskContent);
    }

    /// <summary>
    /// Re-runs semantic analysis across all open documents so cross-module
    /// imports resolve correctly and diagnostics stay up-to-date.
    /// </summary>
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

        // Run full analysis to get diagnostics across all modules. The
        // project config carries namespace_prefix (#306) so prefix-induced
        // emit-namespace collisions (TRULIC2045) squiggle in the editor, not
        // just in CI.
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

        // Attribute diagnostics to the module identity carried by semantic
        // analysis. File-local line numbers overlap across open documents, so
        // locations alone cannot determine the owning file.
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

        // Update each document state with analysis results.
        // Snapshot keys to avoid modifying the dictionary during enumeration.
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

    /// <param name="Content">Current text (editor text for open documents, disk text otherwise).</param>
    /// <param name="IsOpen">True when the editor has this document open.</param>
    /// <param name="Version">Last known editor version (open documents only).</param>
    /// <param name="DiskContent">Snapshot of the on-disk content, if the document is disk-backed.</param>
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
        /// <summary>The module as the analysis rewrote it, with its analysis
        /// and typed table.</summary>
        public (ModuleDecl Module, ModuleAnalysis Analysis)? Typed { get; init; }
        public IReadOnlyList<PreconditionRewrite> PreconditionRewrites { get; init; } = [];
    }
}
