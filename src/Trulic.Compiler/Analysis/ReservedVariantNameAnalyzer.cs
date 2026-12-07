using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

public static class ReservedVariantNameAnalyzer
{
    private const string ReservedName = "Variants";

    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, IReadOnlyCollection<string>? governedUnions = null)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));

        var diagnostics = new List<Diagnostic>();
        foreach (var decl in module.Declarations)
        {
            var statusColumn = decl is UnionDecl column
                && TransitionOwnership.IsStatusColumn(
                    column, governedUnions?.Contains(module.Name + "." + column.Name) == true);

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
                case EnumDecl en:
                    (kind, owner, variants) = ("enum", en.Name, en.Variants);
                    break;
                default:
                    continue;
            }

            // The command union (#744) nests in the union it governs.
            var commandUnion = decl is UnionDecl { Transitions: { } block } host
                && TransitionOwnership.GeneratesCommands(block, host.TypeParams);

            foreach (var variant in variants)
            {
                if (commandUnion
                    && string.Equals(variant.Name, TransitionOwnership.CommandUnion, System.StringComparison.Ordinal))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.ReservedVariantsHolderName,
                        $"union '{owner}' declares a variant named '{variant.Name}'; its transitions block generates " +
                        $"the nested `{TransitionOwnership.CommandUnion}` union (`{owner}.{TransitionOwnership.CommandUnion}`) — rename the variant",
                        DiagnosticSeverity.Error,
                        variant.Location));
                }

                if (statusColumn
                    && TransitionOwnership.StatusColumnMembers.Contains(variant.Name, System.StringComparer.Ordinal))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.ReservedVariantsHolderName,
                        $"union '{owner}' declares a variant named '{variant.Name}'; a union whose states " +
                        $"are a status column generates '{variant.Name}' (`Name` and `Parse(string)`) — rename the variant",
                        DiagnosticSeverity.Error,
                        variant.Location));
                }

                if (kind != "enum" && string.Equals(variant.Name, ReservedName, System.StringComparison.Ordinal))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.ReservedVariantsHolderName,
                        $"{kind} '{owner}' declares a variant named '{ReservedName}'; '{ReservedName}' is " +
                        "reserved for the compiler-generated backing-record holder — rename the variant",
                        DiagnosticSeverity.Error,
                        variant.Location));
                }

                if (string.Equals(variant.Name, owner, System.StringComparison.Ordinal))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.SelfNamedVariant,
                        kind == "enum"
                        ? $"enum '{owner}' declares a member named '{variant.Name}', the same name as the " +
                          "enum itself — rename the member or the enum"
                        : $"{kind} '{owner}' declares a variant named '{variant.Name}', the same name as the " +
                        $"{kind} itself; the generated backing record and factory member would collide with " +
                        "the enclosing type — rename the variant or the " + kind,
                        DiagnosticSeverity.Error,
                        variant.Location));
                }
            }
        }

        return diagnostics;
    }
}
