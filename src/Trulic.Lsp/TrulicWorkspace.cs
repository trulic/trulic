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

    /// <summary>The workspace root directory, set by <see cref="InitializeRoot"/>.</summary>
    public string? RootPath { get; private set; }

    private Trulic.Compiler.Config.TrulicProjectConfig? _projectConfig;

    /// <summary>
    /// The workspace's <c>trulic.json</c> settings (#306). Discovered once at
    /// LSP initialization and fed into semantic analysis so config-dependent
    /// diagnostics — chiefly TRULIC2045 collisions caused by
    /// <c>namespace_prefix</c> — surface in the editor exactly as they would
    /// in <c>compile check</c>/CI. Setting it re-analyzes loaded documents.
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
    /// Scans <paramref name="rootPath"/> recursively for .trulic files and loads
    /// them as disk documents so workspace-wide refactoring sees unopened files.
    /// Files that fail to read are skipped; files that fail to parse are loaded
    /// with their parse diagnostics.
    /// </summary>
    public void InitializeRoot(string rootPath)
    {
        lock (_gate)
        {
            _symbolGraph = null;
            RootPath = Path.GetFullPath(rootPath);

            if (!Directory.Exists(RootPath))
                return;

            // IgnoreInaccessible: an unreadable subdirectory (permissions, broken
            // symlink) must not abort loading the rest of the workspace
            var enumeration = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = true,
            };

            foreach (var file in Directory.EnumerateFiles(RootPath, "*.trulic", enumeration))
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

                // Don't clobber a document the editor already has open
                if (_documents.TryGetValue(uri, out var existing) && existing.IsOpen)
                    continue;

                _documents[uri] = ParseAndAnalyze(content, isOpen: false, version: null, diskContent: content);
            }

            ReanalyzeAll();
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

    /// <summary>Converts a local filesystem path to a file URI.</summary>
    public static string PathToUri(string path) => new Uri(Path.GetFullPath(path)).AbsoluteUri;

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
            return;

        // Build per-module symbol tables with import resolution
        var tables = new Dictionary<string, SymbolTable>();
        foreach (var module in modules)
        {
            var table = new SymbolTable(module.Name);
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

        // Attribute diagnostics to the module they originate from by matching
        // the diagnostic's SourceLocation against each module's declaration range
        var diagsByModule = new Dictionary<string, List<Diagnostic>>();
        foreach (var module in modules)
            diagsByModule[module.Name] = new List<Diagnostic>();

        // Precompute per-module line counts to avoid repeated O(n) lookups
        // and O(content) CountLines calls inside the diagnostic loop.
        var moduleLineCount = new Dictionary<string, int>();
        foreach (var module in modules)
        {
            var docState = _documents.Values
                .FirstOrDefault(s => s.Module?.Name == module.Name);
            moduleLineCount[module.Name] = docState is not null
                ? CountLines(docState.Content)
                : (module.Declarations.Count > 0 ? module.Declarations[^1].Location.Line : 0);
        }

        foreach (var diag in analysisResult.Diagnostics)
        {
            // Find the module whose declarations contain this diagnostic's location.
            // If only one module, all diagnostics belong to it.
            if (modules.Count == 1)
            {
                diagsByModule[modules[0].Name].Add(diag);
                continue;
            }

            // Each open document is a separate file/module, so attribute by
            // checking if the diagnostic's line falls within the module's
            // declaration range. Since each document is parsed independently,
            // line numbers restart per file.
            var attributed = false;
            foreach (var module in modules)
            {
                if (module.Declarations.Count == 0)
                    continue;

                var firstLine = module.Location.Line;
                var maxLine = moduleLineCount[module.Name];

                if (diag.Location.Line >= firstLine && diag.Location.Line <= maxLine)
                {
                    diagsByModule[module.Name].Add(diag);
                    attributed = true;
                    break;
                }
            }

            // Fallback: attribute to the first module rather than broadcasting
            // to all modules, which would produce misleading duplicate diagnostics
            if (!attributed)
            {
                diagsByModule[modules[0].Name].Add(diag);
            }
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
            };
        }
    }

    private static int CountLines(string text)
    {
        var count = 1;
        foreach (var ch in text)
        {
            if (ch == '\n') count++;
        }
        return count;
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
        string? DiskContent);
}
