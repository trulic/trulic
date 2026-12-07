using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

public static class ExamplesImportAnalyzer
{
    private const string ExamplesPrefix = "Examples.";
    private const string ImportKeyword = "import";

    public static IReadOnlyList<ModuleDiagnostic> Analyze(IReadOnlyList<ModuleDecl> modules)
    {
        var diagnostics = new List<ModuleDiagnostic>();

        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in modules)
            known.Add(module.Name);

        foreach (var module in modules)
        {
            if (module.Name.StartsWith(ExamplesPrefix, StringComparison.Ordinal))
                continue;

            foreach (var import in module.Imports)
            {
                if (!import.ModulePath.StartsWith(ExamplesPrefix, StringComparison.Ordinal))
                    continue;

                // Unresolved import → TRULIC2009 owns it; don't double-report.
                if (!known.Contains(import.ModulePath))
                    continue;

                diagnostics.Add(new ModuleDiagnostic(module.Name, new Diagnostic(
                    DiagnosticCodes.ExamplesImportRestriction,
                    $"module '{module.Name}' imports from '{import.ModulePath}', but the " +
                    "'Examples.*' namespace is a teaching corpus with no stability guarantee " +
                    "and may only be imported by other examples.",
                    DiagnosticSeverity.Error,
                    import.Location)
                {
                    Length = ImportKeyword.Length + 1 + import.ModulePath.Length,
                    Label = "examples are not a dependency surface",
                    Help = $"copy the pattern from '{import.ModulePath}' into your own module; " +
                           "if you need to depend on it, file an issue requesting it be promoted to stdlib.",
                }));
            }
        }

        return diagnostics;
    }
}
