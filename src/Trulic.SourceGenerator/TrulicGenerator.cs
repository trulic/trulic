using Microsoft.CodeAnalysis;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.TestGen;

namespace Trulic.SourceGenerator;

/// <summary>
/// Incremental source generator that compiles .trulic files into C# source and xUnit tests.
/// </summary>
[Generator]
public sealed class TrulicGenerator : IIncrementalGenerator
{
    private static readonly DiagnosticDescriptor ParseError = new(
        id: "TRULIC0001",
        title: "Trulic parse error",
        messageFormat: "{0}",
        category: "Trulic",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor SemanticError = new(
        id: "TRULIC0002",
        title: "Trulic semantic error",
        messageFormat: "{0}",
        category: "Trulic",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor SemanticWarning = new(
        id: "TRULIC0003",
        title: "Trulic semantic warning",
        messageFormat: "{0}",
        category: "Trulic",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var trulicFiles = context.AdditionalTextsProvider
            .Where(static file => file.Path.EndsWith(".trulic", StringComparison.OrdinalIgnoreCase));

        var parsed = trulicFiles.Select(static (file, ct) =>
        {
            var sourceText = file.GetText(ct);
            if (sourceText is null)
                return (Module: (ModuleDecl?)null, Diagnostics: new List<Diagnostic>(), Path: file.Path);

            var source = sourceText.ToString();
            var tokens = Lexer.Tokenize(source);

            try
            {
                var module = TokenStream.Parse(Syntax.Parsers.ModuleParser.Module, tokens);
                return (Module: (ModuleDecl?)module, Diagnostics: new List<Diagnostic>(), Path: file.Path);
            }
            catch (ParseException ex)
            {
                var diag = new Diagnostic(
                    DiagnosticCodes.UnexpectedToken,
                    ex.Message,
                    Compiler.Diagnostics.DiagnosticSeverity.Error,
                    new SourceLocation(0, 0));
                return (Module: (ModuleDecl?)null, Diagnostics: new List<Diagnostic> { diag }, Path: file.Path);
            }
        });

        var collected = parsed.Collect();

        context.RegisterSourceOutput(collected, static (spc, modules) =>
        {
            var allDiagnostics = new List<Diagnostic>();
            var parsedModules = new List<ModuleDecl>();

            foreach (var entry in modules)
            {
                allDiagnostics.AddRange(entry.Diagnostics);
                if (entry.Module is not null)
                    parsedModules.Add(entry.Module);
            }

            // Build symbol tables and run type checking
            var symbolTables = new Dictionary<string, SymbolTable>();
            foreach (var module in parsedModules)
            {
                var symbols = new SymbolTable(module.Name);
                symbols.Register(module);
                allDiagnostics.AddRange(symbols.Diagnostics);
                symbolTables[module.Name] = symbols;
            }

            // Resolve imports
            foreach (var module in parsedModules)
            {
                var symbols = symbolTables[module.Name];
                foreach (var import in module.Imports)
                {
                    if (symbolTables.TryGetValue(import.ModulePath, out var sourceSymbols))
                    {
                        symbols.AddImportedTypes(
                            import.Alias ?? import.ModulePath,
                            import.TypeList,
                            sourceSymbols);
                    }
                }
            }

            // Type check
            foreach (var module in parsedModules)
            {
                var checker = new TypeChecker(symbolTables[module.Name]);
                allDiagnostics.AddRange(checker.Check(module));
            }

            // Report diagnostics
            var hasErrors = false;
            foreach (var diag in allDiagnostics)
            {
                var severity = diag.Severity switch
                {
                    Compiler.Diagnostics.DiagnosticSeverity.Error => Microsoft.CodeAnalysis.DiagnosticSeverity.Error,
                    Compiler.Diagnostics.DiagnosticSeverity.Warning => Microsoft.CodeAnalysis.DiagnosticSeverity.Warning,
                    _ => Microsoft.CodeAnalysis.DiagnosticSeverity.Info
                };

                var descriptor = diag.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error
                    ? SemanticError
                    : SemanticWarning;

                spc.ReportDiagnostic(Microsoft.CodeAnalysis.Diagnostic.Create(
                    descriptor, Location.None, diag.Message));

                if (diag.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
                    hasErrors = true;
            }

            if (hasErrors)
                return;

            // Emit C# code and tests
            foreach (var module in parsedModules)
            {
                // Emit test files from verify blocks
                foreach (var (hintName, sourceText) in XUnitTestEmitter.Emit(module))
                {
                    spc.AddSource(hintName, sourceText);
                }
            }
        });
    }
}
