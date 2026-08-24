using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Enforces the examples-tier boundary (#277): the <c>examples/</c> corpus is
/// teaching material with no stability guarantee, so only other examples may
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

    public static IReadOnlyList<ModuleDiagnostic> Analyze(IReadOnlyList<ModuleDecl> modules)
    {
        var diagnostics = new List<ModuleDiagnostic>();

        // A module is resolvable iff it is among the modules under analysis —
        // the same condition import resolution uses in SemanticAnalyzer
        // (Phase 2). An import of a non-existent Examples.* module is left to
        // TRULIC2009 (unresolved import) alone; flagging it here too would just
        // double-report the same broken line.
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in modules)
            known.Add(module.Name);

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
                    // import.Location points at the `import` keyword, so the
                    // highlighted span covers the whole `import <path>` prefix.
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
