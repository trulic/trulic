using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Enforces the examples-tier boundary (#277): the <c>examples/</c> corpus is
/// teaching material with no stability promise, so only other examples may
/// depend on it. A module imports from <c>Examples.*</c> legally only when it is
/// itself declared under <c>Examples.*</c>; any other importer is rejected with
/// <see cref="DiagnosticCodes.ExamplesImportRestriction"/>.
/// <para>
/// The check keys on the importing module's declared namespace, never on the
/// source file's path on disk. Trulic compiles in-memory fixtures, LSP unsaved
/// buffers, and generated sources that have no stable path, so a path-based
/// rule would be both unenforceable and inconsistent; the namespace is always
/// present in the AST.
/// </para>
/// </summary>
public static class ExamplesImportAnalyzer
{
    private const string ExamplesPrefix = "Examples.";
    private const string ImportKeyword = "import";

    public static IReadOnlyList<Diagnostic> Analyze(IReadOnlyList<ModuleDecl> modules)
    {
        var diagnostics = new List<Diagnostic>();

        foreach (var module in modules)
        {
            // In-example imports are the supported case: Examples.Core importing
            // Examples.Shared is how the corpus shares helpers today.
            if (module.Name.StartsWith(ExamplesPrefix, StringComparison.Ordinal))
                continue;

            foreach (var import in module.Imports)
            {
                if (!import.ModulePath.StartsWith(ExamplesPrefix, StringComparison.Ordinal))
                    continue;

                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ExamplesImportRestriction,
                    $"module '{module.Name}' imports from '{import.ModulePath}', but the " +
                    "'Examples.*' namespace is a teaching corpus with no stability promise " +
                    "and may only be imported by other examples.",
                    DiagnosticSeverity.Error,
                    import.Location)
                {
                    // import.Location points at the `import` keyword, so the
                    // highlighted span covers the whole `import <path>` prefix.
                    Length = ImportKeyword.Length + 1 + import.ModulePath.Length,
                    Label = "examples are not a dependency surface",
                    Help = $"copy the pattern from '{import.ModulePath}' into your own module; " +
                           "if you need to depend on it, file an issue requesting it be promoted to stdlib.",
                });
            }
        }

        return diagnostics;
    }
}
