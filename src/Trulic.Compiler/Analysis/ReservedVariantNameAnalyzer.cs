using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Reserves the variant name <c>Variants</c> (#402), on a status-column
/// union the names of its generated <c>Name</c> and <c>Parse</c> (#744), and
/// on a union whose block generates it the nested <c>Command</c> (#744). Codegen nests each
/// variant's backing record inside a <c>static class Variants</c> holder and
/// emits a same-named public factory member per variant, so a variant literally
/// named <c>Variants</c> would collide with that holder (a duplicate
/// member/type name in the generated C#). Fail closed with a located diagnostic
/// rather than emitting an uncompilable type.
/// </summary>
public static class ReservedVariantNameAnalyzer
{
    private const string ReservedName = "Variants";

    /// <param name="module">The module whose declarations are checked.</param>
    /// <param name="governedUnions">The unions a shape's or an entity's
    /// transitions block governs, by <see cref="TransitionOwnership.Key"/>:
    /// such a union is a status column too.</param>
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, IReadOnlyCollection<string>? governedUnions = null)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));

        var diagnostics = new List<Diagnostic>();
        foreach (var decl in module.Declarations)
        {
            // A status column (#744) generates `Name` and `Parse(string)`
            // beside the variants' factory members.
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
                    // An enum (#353) emits a C# `enum`, which has no `Variants`
                    // holder, so only the self-name rule below applies to it.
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

                // #502: a variant named after its own union/error collides with
                // the enclosing generated type — the nested backing record and
                // the static factory member both re-use the name (CS0509/CS0542).
                if (string.Equals(variant.Name, owner, System.StringComparison.Ordinal))
                {
                    // For an enum the member itself is the colliding C# member
                    // (CS0542): `enum Channel { Channel }` does not compile.
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.SelfNamedVariant,
                        kind == "enum"
                        ? $"enum '{owner}' declares a member named '{variant.Name}', the same name as the " +
                          "enum itself; a C# enum member cannot carry the enclosing type's name — rename the member or the enum"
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
