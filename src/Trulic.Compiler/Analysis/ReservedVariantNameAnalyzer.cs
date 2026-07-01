using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Reserves the variant name <c>Variants</c> (#402). Codegen nests each
/// variant's backing record inside a <c>static class Variants</c> holder and
/// emits a same-named public factory member per variant, so a variant literally
/// named <c>Variants</c> would collide with that holder (a duplicate
/// member/type name in the generated C#). Fail closed with a located diagnostic
/// rather than emitting an uncompilable type.
/// </summary>
public static class ReservedVariantNameAnalyzer
{
    private const string ReservedName = "Variants";

    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));

        var diagnostics = new List<Diagnostic>();
        foreach (var decl in module.Declarations)
        {
            string kind;
            string owner;
            IReadOnlyList<UnionVariant> variants;
            switch (decl)
            {
                case UnionDecl u:
                    (kind, owner, variants) = ("union", u.Name, u.Variants);
                    break;
                case ErrorDecl e:
                    (kind, owner, variants) = ("error", e.Name, e.Variants);
                    break;
                default:
                    continue;
            }

            foreach (var variant in variants)
            {
                if (!string.Equals(variant.Name, ReservedName, System.StringComparison.Ordinal))
                    continue;

                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ReservedVariantsHolderName,
                    $"{kind} '{owner}' declares a variant named '{ReservedName}'; '{ReservedName}' is " +
                    "reserved for the compiler-generated backing-record holder — rename the variant",
                    DiagnosticSeverity.Error,
                    variant.Location));
            }
        }

        return diagnostics;
    }
}
