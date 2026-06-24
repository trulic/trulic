using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Rejects an error union that is used as an input-binding facade rejection
/// type and declares its own <c>InvalidInput</c> variant (TRULIC2058). The
/// compiler injects an <c>InvalidInput(Parameter: String)</c> variant into such
/// a union for the facade's validation-failure path; a user declaration would
/// either be silently shadowed or — with a different signature — make the
/// generated <c>&lt;Union&gt;.InvalidInput("param")</c> construction fail to
/// compile. Mirrors the transition <c>InvalidState</c> reservation (TRULIC2057).
/// </summary>
public static class FacadeRejectionAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (allModules is null) throw new System.ArgumentNullException(nameof(allModules));

        // Unions this module's facades reject (facade validation is intra-module).
        var unions = FacadeRejections.CollectUnions([module]);
        if (unions.Count == 0)
            return [];

        // The rejected union may be declared in another module, so resolve
        // declarations across the whole set.
        var errorByName = allModules
            .SelectMany(m => m.Declarations.OfType<ErrorDecl>())
            .GroupBy(e => e.Name, System.StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), System.StringComparer.Ordinal);

        var diagnostics = new List<Diagnostic>();
        foreach (var unionName in unions)
        {
            if (!errorByName.TryGetValue(unionName, out var error))
                continue;
            var clash = error.Variants
                .FirstOrDefault(v => string.Equals(v.Name, FacadeRejections.InjectedVariantName, System.StringComparison.Ordinal));
            if (clash is not null)
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ReservedInvalidInputVariant,
                    $"Error union '{unionName}' is used as an input-binding facade rejection type and declares " +
                    "its own 'InvalidInput' variant; 'InvalidInput' is reserved for the compiler-injected " +
                    "input-validation failure — rename the declared variant",
                    DiagnosticSeverity.Error,
                    clash.Location));
        }
        return diagnostics;
    }
}
