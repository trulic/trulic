namespace Trulic.Lsp;

/// <summary>
/// Manages open documents, caches parse/analysis results, and provides
/// diagnostics, symbol tables, and tokens for the LSP server.
/// </summary>
public sealed class TrulicWorkspace
{
    private readonly Dictionary<string, DocumentState> _documents = new();

    public void OpenDocument(string uri, string content)
    {
        var state = ParseAndAnalyze(uri, content);
        _documents[uri] = state;
        ReanalyzeAll();
    }

    public void UpdateDocument(string uri, string content)
    {
        var state = ParseAndAnalyze(uri, content);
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

    private DocumentState ParseAndAnalyze(string uri, string content)
    {
        var lexResult = Lexer.Tokenize(content);
        var diagnostics = new List<Diagnostic>(lexResult.Diagnostics);

        var (module, parseDiags) = TrulicParser.TryParse(content);
        diagnostics.AddRange(parseDiags);

        return new DocumentState(content, module, lexResult.Tokens, diagnostics, null);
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

        var analysisResult = SemanticAnalyzer.Analyze(modules);

        // Build per-module diagnostic + symbol table mapping
        var moduleTables = new Dictionary<string, SymbolTable>();

        // Re-run analysis to get per-module symbol tables
        var tables = new Dictionary<string, SymbolTable>();
        foreach (var module in modules)
        {
            var table = new SymbolTable(module.Name);
            table.Register(module);
            tables[module.Name] = table;
        }

        // Resolve imports
        foreach (var module in modules)
        {
            var table = tables[module.Name];
            foreach (var import in module.Imports)
            {
                if (tables.TryGetValue(import.ModulePath, out var sourceTable))
                {
                    table.AddImportedTypes(
                        import.Alias ?? import.ModulePath,
                        import.TypeList,
                        sourceTable);
                }
            }
        }

        // Group analysis diagnostics by module
        var diagsByModule = new Dictionary<string, List<Diagnostic>>();
        foreach (var module in modules)
            diagsByModule[module.Name] = new List<Diagnostic>();

        foreach (var diag in analysisResult.Diagnostics)
        {
            // Attribute each diagnostic to the module whose line range contains it.
            // For simplicity, add to all modules (the LSP will filter by URI).
            // A more precise approach would track source module per diagnostic.
            var attributed = false;
            foreach (var module in modules)
            {
                if (diagsByModule.ContainsKey(module.Name))
                {
                    diagsByModule[module.Name].Add(diag);
                    attributed = true;
                    break;
                }
            }
            if (!attributed && diagsByModule.Count > 0)
                diagsByModule.Values.First().Add(diag);
        }

        // Update each document state with analysis results
        foreach (var (uri, state) in _documents)
        {
            if (state.Module is null)
                continue;

            var moduleName = state.Module.Name;
            var combinedDiags = new List<Diagnostic>();

            // Keep parse diagnostics from the per-document parse
            combinedDiags.AddRange(state.Diagnostics.Where(d =>
                d.Code == DiagnosticCodes.UnexpectedToken ||
                d.Code == DiagnosticCodes.UnterminatedString ||
                d.Code == DiagnosticCodes.InvalidLiteral ||
                d.Code == DiagnosticCodes.ExpectedDeclaration));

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

    private record DocumentState(
        string Content,
        ModuleDecl? Module,
        IReadOnlyList<Token> Tokens,
        IReadOnlyList<Diagnostic> Diagnostics,
        SymbolTable? SymbolTable);
}
