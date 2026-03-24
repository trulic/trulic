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
    private static readonly DiagnosticDescriptor SemanticError = new(
        id: "TRULIC0002",
        title: "Trulic semantic error",
        messageFormat: "{0}",
        category: "Trulic",
        defaultSeverity: Microsoft.CodeAnalysis.DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor SemanticWarning = new(
        id: "TRULIC0003",
        title: "Trulic semantic warning",
        messageFormat: "{0}",
        category: "Trulic",
        defaultSeverity: Microsoft.CodeAnalysis.DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var trulicFiles = context.AdditionalTextsProvider
            .Where(static file => file.Path.EndsWith(".trulic", System.StringComparison.OrdinalIgnoreCase));

        var parsed = trulicFiles.Select(static (file, ct) =>
        {
            var sourceText = file.GetText(ct);
            if (sourceText == null)
                return (Module: (ModuleDecl?)null, Diagnostics: (System.Collections.Generic.IReadOnlyList<Diagnostic>)System.Array.Empty<Diagnostic>(), Path: file.Path);

            var source = sourceText.ToString();
            var (module, diagnostics) = TrulicParser.TryParse(source);
            return (Module: module, Diagnostics: (System.Collections.Generic.IReadOnlyList<Diagnostic>)diagnostics, Path: file.Path);
        });

        var collected = parsed.Collect();

        context.RegisterSourceOutput(collected, static (spc, modules) =>
        {
            var allDiagnostics = new System.Collections.Generic.List<Diagnostic>();
            var parsedModules = new System.Collections.Generic.List<ModuleDecl>();

            foreach (var entry in modules)
            {
                allDiagnostics.AddRange(entry.Diagnostics);
                if (entry.Module != null)
                    parsedModules.Add(entry.Module);
            }

            // Run semantic analysis
            if (parsedModules.Count > 0)
            {
                var analyzer = new SemanticAnalyzer();
                var result = analyzer.Analyze(parsedModules);
                allDiagnostics.AddRange(result.Diagnostics);
            }

            // Report diagnostics
            var hasErrors = false;
            foreach (var diag in allDiagnostics)
            {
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
                foreach (var (hintName, sourceText) in XUnitTestEmitter.Emit(module))
                {
                    spc.AddSource(hintName, sourceText);
                }
            }
        });
    }
}
