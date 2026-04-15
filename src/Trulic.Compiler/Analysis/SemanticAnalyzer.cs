using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>Result of semantic analysis.</summary>
public record AnalysisResult(
    SymbolTable SymbolTable,
    IReadOnlyList<Diagnostic> Diagnostics);

/// <summary>
/// Orchestrator that builds symbol tables and runs all analysis passes.
/// </summary>
public sealed class SemanticAnalyzer
{
    /// <summary>
    /// Run semantic analysis over one or more modules.
    /// Returns the combined symbol table and diagnostics.
    /// </summary>
    public static AnalysisResult Analyze(IReadOnlyList<ModuleDecl> modules)
    {
        var diagnostics = new List<Diagnostic>();

        // Phase 1: build a symbol table per module
        var tables = new Dictionary<string, SymbolTable>();
        foreach (var module in modules)
        {
            var table = new SymbolTable(module.Name);
            table.Register(module);
            tables[module.Name] = table;
            diagnostics.AddRange(table.Diagnostics);
        }

        // Phase 2: resolve imports across modules
        foreach (var module in modules)
        {
            var table = tables[module.Name];
            var diagsBefore = table.Diagnostics.Count;

            foreach (var import in module.Imports)
            {
                if (tables.TryGetValue(import.ModulePath, out var sourceTable))
                {
                    var alias = import.Alias ?? import.ModulePath.Split('.').Last();

                    if (import.TypeList.Count == 0)
                    {
                        // Import all types and all functions from the source module
                        table.AddImportedTypes(alias, import.TypeList, sourceTable);
                        table.AddImportedFunctions(alias, import.TypeList, sourceTable);
                    }
                    else
                    {
                        // Partition: resolve each name as type or function
                        var typeNames = new List<string>();
                        var funcNames = new List<string>();
                        foreach (var name in import.TypeList)
                        {
                            if (sourceTable.ResolveType(name) != null)
                                typeNames.Add(name);
                            else if (sourceTable.ResolveFunction(name) != null)
                                funcNames.Add(name);
                            else
                                diagnostics.Add(new Diagnostic(
                                    DiagnosticCodes.UnresolvedImport,
                                    $"'{name}' not found in module '{sourceTable.ModuleName}'",
                                    DiagnosticSeverity.Error,
                                    import.Location));
                        }

                        if (typeNames.Count > 0)
                            table.AddImportedTypes(alias, typeNames, sourceTable);
                        if (funcNames.Count > 0)
                            table.AddImportedFunctions(alias, funcNames, sourceTable);
                    }
                }
                else
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.UnresolvedImport,
                        $"Module '{import.ModulePath}' not found",
                        DiagnosticSeverity.Error,
                        import.Location));
                }
            }

            // Only collect diagnostics added during import resolution
            for (var i = diagsBefore; i < table.Diagnostics.Count; i++)
                diagnostics.Add(table.Diagnostics[i]);
        }

        var rewrittenModules = modules
            .Select(m => UfcsRewriter.RewriteModule(m, tables[m.Name]))
            .ToList();

        // Phase 3: type checking
        foreach (var module in rewrittenModules)
        {
            var checker = new TypeChecker(tables[module.Name]);
            diagnostics.AddRange(checker.Check(module));
        }

        // Phase 4: contract validation
        foreach (var module in rewrittenModules)
        {
            var validator = new ContractValidator(tables[module.Name]);
            diagnostics.AddRange(validator.Validate(module));
        }

        // Phase 5: transition exhaustiveness
        foreach (var module in rewrittenModules)
        {
            var table = tables[module.Name];
            foreach (var shape in module.Declarations.OfType<ShapeDecl>())
            {
                if (shape.Transitions is not null)
                    diagnostics.AddRange(TransitionAnalyzer.CheckExhaustiveness(shape, table));
            }
        }

        // Phase 6: decision table exhaustiveness and reachability
        foreach (var module in rewrittenModules)
        {
            foreach (var func in module.Declarations.OfType<FunctionDecl>())
            {
                diagnostics.AddRange(TransitionAnalyzer.CheckTableExhaustiveness(func));
            }
        }

        // Phase 7: transition graph analysis (v0.4)
        foreach (var module in rewrittenModules)
        {
            var table = tables[module.Name];
            foreach (var shape in module.Declarations.OfType<ShapeDecl>())
            {
                if (shape.Transitions is not null)
                    diagnostics.AddRange(TransitionGraphAnalyzer.Analyze(shape, table));
            }
        }

        // Phase 8: taint analysis (v0.4)
        foreach (var module in rewrittenModules)
        {
            var table = tables[module.Name];
            diagnostics.AddRange(TaintAnalyzer.Analyze(module, table));
        }

        // Phase 9: projection when-handler exhaustiveness
        foreach (var module in rewrittenModules)
        {
            var table = tables[module.Name];
            foreach (var projection in module.Declarations.OfType<ProjectionDecl>())
                diagnostics.AddRange(TransitionAnalyzer.CheckProjectionExhaustiveness(projection, table));
        }

        // Phase 10: match expression exhaustiveness
        foreach (var module in rewrittenModules)
        {
            var table = tables[module.Name];
            foreach (var func in module.Declarations.OfType<FunctionDecl>())
                diagnostics.AddRange(TransitionAnalyzer.CheckMatchExhaustiveness(func, table));
        }

        // Return the symbol table for the first module in input order
        var primaryTable = tables[modules[0].Name];
        return new AnalysisResult(primaryTable, diagnostics);
    }
}
