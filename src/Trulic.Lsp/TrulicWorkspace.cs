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

    private static DocumentState ParseAndAnalyze(string uri, string content)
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
                    table.AddImportedTypes(
                        import.Alias ?? import.ModulePath,
                        import.TypeList,
                        sourceTable);
                }
            }
        }

        // Run full analysis to get diagnostics across all modules
        var analysisResult = SemanticAnalyzer.Analyze(modules);

        // Build a set of module names for lookup
        var moduleByName = new Dictionary<string, ModuleDecl>();
        foreach (var m in modules)
            moduleByName[m.Name] = m;

        // Attribute diagnostics to the module they originate from by matching
        // the diagnostic's SourceLocation against each module's declaration range
        var diagsByModule = new Dictionary<string, List<Diagnostic>>();
        foreach (var module in modules)
            diagsByModule[module.Name] = new List<Diagnostic>();

        foreach (var diag in analysisResult.Diagnostics)
        {
            // Find the module whose declarations contain this diagnostic's location.
            // If only one module, all diagnostics belong to it.
            if (modules.Count == 1)
            {
                diagsByModule[modules[0].Name].Add(diag);
                continue;
            }

            // Attribute by checking each module's declaration location range
            var attributed = false;
            foreach (var module in modules)
            {
                if (module.Declarations.Count == 0)
                    continue;

                var firstLine = module.Location.Line;
                var lastLine = module.Declarations[^1].Location.Line;

                if (diag.Location.Line >= firstLine && diag.Location.Line <= lastLine + 100)
                {
                    diagsByModule[module.Name].Add(diag);
                    attributed = true;
                    break;
                }
            }

            // Fallback: attribute to all modules if unresolved
            if (!attributed)
            {
                foreach (var module in modules)
                    diagsByModule[module.Name].Add(diag);
            }
        }

        // Update each document state with analysis results
        foreach (var (uri, state) in _documents)
        {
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
