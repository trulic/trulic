namespace Trulic.Lsp;

/// <summary>
/// Manages open documents, caches parse/analysis results, and provides
/// diagnostics, symbol tables, and tokens for the LSP server.
/// </summary>
public sealed class TrulicWorkspace
{
    private readonly Dictionary<string, DocumentState> _documents = new();

    /// <summary>The workspace root directory, set by <see cref="InitializeRoot"/>.</summary>
    public string? RootPath => throw new NotImplementedException();

    /// <summary>
    /// Scans <paramref name="rootPath"/> recursively for .trulic files and loads
    /// them as disk documents so workspace-wide refactoring sees unopened files.
    /// </summary>
    public void InitializeRoot(string rootPath) => throw new NotImplementedException();

    /// <summary>Loads a document that is not open in the editor (disk-backed).</summary>
    public void LoadDiskDocument(string uri, string content) => throw new NotImplementedException();

    /// <summary>True when the document is open in the editor (vs. loaded from disk).</summary>
    public bool IsOpenDocument(string uri) => throw new NotImplementedException();

    /// <summary>True when the URI's filesystem path lies under the workspace root.</summary>
    public bool IsInWorkspaceRoot(string uri) => throw new NotImplementedException();

    /// <summary>The last known editor version of an open document, if any.</summary>
    public int? GetDocumentVersion(string uri) => throw new NotImplementedException();

    /// <summary>All tracked document URIs (open and disk-loaded).</summary>
    public IReadOnlyList<string> GetAllDocumentUris() => throw new NotImplementedException();

    /// <summary>Converts a file URI to a local filesystem path, or null for non-file URIs.</summary>
    public static string? UriToPath(string uri) => throw new NotImplementedException();

    /// <summary>Converts a local filesystem path to a file URI.</summary>
    public static string PathToUri(string path) => throw new NotImplementedException();

    public void OpenDocument(string uri, string content, int? version = null)
    {
        var state = ParseAndAnalyze(content);
        _documents[uri] = state;
        ReanalyzeAll();
    }

    public void UpdateDocument(string uri, string content, int? version = null)
    {
        var state = ParseAndAnalyze(content);
        _documents[uri] = state;
        ReanalyzeAll();
    }

    public void CloseDocument(string uri)
    {
        _documents.Remove(uri);
        if (_documents.Count > 0)
            ReanalyzeAll();
    }

    public IReadOnlyList<Diagnostic> GetDiagnostics(string uri)
    {
        if (!_documents.TryGetValue(uri, out var state))
            return [];

        return state.Diagnostics;
    }

    public ModuleDecl? GetDocumentModule(string uri)
    {
        return _documents.TryGetValue(uri, out var state) ? state.Module : null;
    }

    public SymbolTable? GetSymbolTable(string uri)
    {
        return _documents.TryGetValue(uri, out var state) ? state.SymbolTable : null;
    }

    public IReadOnlyList<Token> GetTokens(string uri)
    {
        return _documents.TryGetValue(uri, out var state) ? state.Tokens : [];
    }

    public IReadOnlyList<ModuleDecl> GetAllModules()
    {
        return _documents.Values
            .Where(s => s.Module is not null)
            .Select(s => s.Module!)
            .ToList();
    }

    /// <summary>Returns the URI for a given module name, if open.</summary>
    public string? GetUriForModule(string moduleName)
    {
        foreach (var (uri, state) in _documents)
        {
            if (state.Module?.Name == moduleName)
                return uri;
        }
        return null;
    }

    private static DocumentState ParseAndAnalyze(string content)
    {
        // Tokenize once for the token list (needed by semantic tokens, completions, etc.)
        var lexResult = Lexer.Tokenize(content);

        // TryParse internally tokenizes again but we need its parse result.
        // It already includes lex diagnostics, so use its diagnostics directly
        // to avoid duplicates.
        var (module, parseDiags) = TrulicParser.TryParse(content);

        return new DocumentState(content, module, lexResult.Tokens, parseDiags, null);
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

        // Run full analysis to get diagnostics across all modules
        var analysisResult = SemanticAnalyzer.Analyze(modules);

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

            _documents[uri] = new DocumentState(
                state.Content,
                state.Module,
                state.Tokens,
                combinedDiags,
                symbolTable);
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

    private sealed record DocumentState(
        string Content,
        ModuleDecl? Module,
        IReadOnlyList<Token> Tokens,
        IReadOnlyList<Diagnostic> Diagnostics,
        SymbolTable? SymbolTable);
}
