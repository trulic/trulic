using System;
using System.Collections.Generic;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

public static class ExamplesImportAnalyzer
{
    private const string ExamplesPrefix = "Examples.";
    private const string ImportKeyword = "import";

    public static IReadOnlyList<ModuleDiagnostic> Analyze(IReadOnlyList<ModuleDecl> modules)
    {
        var syntaxes = new List<ModuleSyntax>(modules.Count);
        foreach (var module in modules)
            if (module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax)
                syntaxes.Add(syntax);
        return Analyze(syntaxes);
    }

    internal static IReadOnlyList<ModuleDiagnostic> Analyze(IReadOnlyList<ModuleSyntax> modules)
    {
        var diagnostics = new List<ModuleDiagnostic>();

        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in modules)
            if (module.Name is { } name)
                known.Add(name);

        foreach (var module in modules)
        {
            if (module.Name is not { } moduleName
                || moduleName.StartsWith(ExamplesPrefix, StringComparison.Ordinal))
                continue;

            foreach (var import in module.Imports)
            {
                if (import.ModulePath is not { } importPath
                    || !importPath.StartsWith(ExamplesPrefix, StringComparison.Ordinal))
                    continue;

                // Unresolved import → TRULIC2009 owns it; don't double-report.
                if (!known.Contains(importPath))
                    continue;

                diagnostics.Add(new ModuleDiagnostic(moduleName, new Diagnostic(
                    DiagnosticCodes.ExamplesImportRestriction,
                    $"module '{moduleName}' imports from '{importPath}', but the " +
                    "'Examples.*' namespace is a teaching corpus with no stability guarantee " +
                    "and may only be imported by other examples.",
                    DiagnosticSeverity.Error,
                    import.Location)
                {
                    Length = ImportKeyword.Length + 1 + importPath.Length,
                    Label = "examples are not a dependency surface",
                    Help = $"copy the pattern from '{importPath}' into your own module; " +
                           "if you need to depend on it, file an issue requesting it be promoted to stdlib.",
                }));
            }
        }

        return diagnostics;
    }
}
