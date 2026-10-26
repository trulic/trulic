using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The declaration rules of a union that lists types as its cases (#1241,
/// D8b). A value fills the case whose type is its own, else the one case it
/// converts to, so two cases a value could fill alike leave nothing to pick:
/// a type listed twice, a type case beside an inline case of its name, and
/// two cases an instantiation of the union's parameters could make one type
/// are refused where the second is listed (TRULIC2166). An alias beside its
/// base is no overlap: each value has its own type, and that case wins
/// (<c>union Mail(Email, String)</c>). A bare type parameter is refused as a
/// case (TRULIC2167): an instantiation could make it any other case. An
/// inline case may not take the name of a member of the struct the union
/// emits as (TRULIC2169).
/// </summary>
internal static class TypeUnionAnalyzer
{
    public static IEnumerable<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        foreach (var union in module.Declarations.OfType<UnionDecl>())
        {
            if (union.TypeCases.Count == 0)
                continue;
            var parameters = new HashSet<string>(union.TypeParams, StringComparer.Ordinal);
            var seen = new List<(string Name, TypeRef Type, BoundType? Bound)>();
            foreach (var typeCase in union.TypeCases)
            {
                var name = UnionCases.NameOf(typeCase);
                if (typeCase.TypeArgs.Count == 0 && parameters.Contains(typeCase.Name))
                {
                    yield return new Diagnostic(
                        DiagnosticCodes.TypeParameterUnionCase,
                        $"`{typeCase.Name}` is a type parameter of `{union.Name}`, and an instantiation could make it any "
                        + $"other case, so the cases would no longer be told apart. List a type, or a container over "
                        + $"`{typeCase.Name}` such as `List<{typeCase.Name}>`.",
                        DiagnosticSeverity.Error,
                        typeCase.Location);
                    continue;
                }
                var bound = analysis.BindType(typeCase);
                if (Overlap(name, typeCase, bound, seen, parameters) is { } earlier)
                {
                    yield return new Diagnostic(
                        DiagnosticCodes.UnionCaseOverlap,
                        earlier,
                        DiagnosticSeverity.Error,
                        typeCase.Location);
                    continue;
                }
                seen.Add((name, typeCase, bound));
            }
            foreach (var variant in union.Variants)
            {
                if (CodeGen.UnionEmitter.WrapperMemberNames.Contains(variant.Name))
                    yield return new Diagnostic(
                        DiagnosticCodes.TypeUnionMemberName,
                        $"union `{union.Name}` lists types as its cases, so it emits as a struct with a member "
                        + $"`{variant.Name}`, and the inline case `{variant.Name}` would sit beside it. Rename the inline case.",
                        DiagnosticSeverity.Error,
                        variant.Location);
                if (seen.FirstOrDefault(c => string.Equals(c.Name, variant.Name, StringComparison.Ordinal)) is { Type: not null } clash)
                    yield return new Diagnostic(
                        DiagnosticCodes.UnionCaseOverlap,
                        $"union `{union.Name}` lists the type `{clash.Name}` as a case and declares an inline case "
                        + $"`{variant.Name}` beside it: a pattern `{variant.Name}` could name either. Rename the inline case.",
                        DiagnosticSeverity.Error,
                        variant.Location);
            }
        }
    }

    /// <summary>Why the case <paramref name="name"/> overlaps an earlier
    /// one, or null where it overlaps none.</summary>
    private static string? Overlap(
        string name, TypeRef type, BoundType? bound,
        List<(string Name, TypeRef Type, BoundType? Bound)> earlier,
        HashSet<string> parameters)
    {
        foreach (var other in earlier)
        {
            if (string.Equals(other.Name, name, StringComparison.Ordinal)
                || bound is not null && other.Bound is not null && ModuleAnalysis.SameType(bound, other.Bound))
                return $"the case `{name}` is listed twice: a value of it would fit both. List each type once.";
            if (Unify(type, other.Type, parameters))
                return $"an instantiation could make `{other.Name}` and `{name}` one type, so a value of it would "
                    + "fill two cases. List cases no instantiation can make equal.";
        }
        return null;
    }

    /// <summary>Whether two written types could be one type at some
    /// instantiation of the union's parameters: a parameter stands for any
    /// type, and otherwise the names and arguments agree.</summary>
    private static bool Unify(TypeRef left, TypeRef right, HashSet<string> parameters)
    {
        var leftParameter = left.TypeArgs.Count == 0 && parameters.Contains(left.Name);
        var rightParameter = right.TypeArgs.Count == 0 && parameters.Contains(right.Name);
        if (leftParameter || rightParameter)
            return true;
        if (!string.Equals(left.Name, right.Name, StringComparison.Ordinal) || left.TypeArgs.Count != right.TypeArgs.Count)
            return false;
        for (var i = 0; i < left.TypeArgs.Count; i++)
            if (!Unify(left.TypeArgs[i], right.TypeArgs[i], parameters))
                return false;
        return left.TypeArgs.Count > 0;
    }
}
