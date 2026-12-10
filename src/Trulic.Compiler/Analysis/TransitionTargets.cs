using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

internal static class TransitionTargets
{
    public static Func<AstNode, string?> EnteredBy(ModuleAnalysis analysis) =>
        target => CaseOf(analysis.Facts.ConversionAt(target));

    public static bool ConstructsState(CallExpr call, Func<string, bool> namesAState, HashSet<string> moduleQualifiers) =>
        call.Target switch
        {
            IdentifierExpr head => namesAState(head.Name),
            QualifiedIdentifierExpr head => namesAState(head.Parts[^1])
                && !moduleQualifiers.Contains(string.Join(".", head.Parts.Take(head.Parts.Count - 1))),
            _ => false,
        };

    public static Func<AstNode, bool> CallsBy(ModuleAnalysis analysis) =>
        target => target is CallExpr { Target: IdentifierExpr or QualifiedIdentifierExpr } call
            && analysis.Facts.SymbolOf(call.Target) is Symbol.Declaration;

    public static Func<AstNode, string?> EnteredByAny(
        Func<AstNode, string?> own, IReadOnlyList<Func<AstNode, string?>> all) =>
        target => own(target) ?? all.Select(reader => reader(target)).FirstOrDefault(found => found is not null);

    public static IReadOnlyList<ModuleDecl> Annotate(
        IReadOnlyList<ModuleDecl> modules, IReadOnlyList<ModuleDecl> analyzed, ModuleAnalysisSet analyses)
    {
        var typeCases = modules.SelectMany(m => m.Declarations).OfType<UnionDecl>().Any(u => u.TypeCases.Count > 0);
        if (!typeCases && !modules.Any(m => m.Declarations.Any(d => TransitionPatterns.AllPatterns(d).Any())))
            return modules;
        var readers = typeCases ? analyzed.Select(m => EnteredBy(analyses.For(m))).ToList() : null;
        string? Read(int index, TransitionArrow arrow, AstNode target) =>
            (readers is null ? null : (arrow.Inherited ? EnteredByAny(readers[index], readers) : readers[index])(target))
            ?? SourceCaseOf(arrow, target);
        var result = new List<ModuleDecl>(modules.Count);
        for (var i = 0; i < modules.Count; i++)
        {
            var index = i;
            TransitionsBlock? Block(TransitionsBlock? block)
            {
                if (block is null) return null;
                var changed = false;
                TransitionEntry Entry(TransitionEntry entry)
                {
                    var own = false;
                    var arrows = entry.Arrows.Select(arrow =>
                    {
                        if (arrow.TargetVariant is not { } target || Read(index, arrow, target) is not { } entered)
                            return arrow;
                        own = true;
                        return arrow with { EnteredCase = entered };
                    }).ToList();
                    changed |= own;
                    return own ? entry with { Arrows = arrows } : entry;
                }
                var entries = block.Entries.Select(Entry).ToList();
                var handles = block.Handles.Select(group => group with { Facts = group.Facts.Select(Entry).ToList() }).ToList();
                var seeded = readers is null || block.InitState is not null || block.SeedValue() is not { } seed
                    ? null
                    : readers[index](seed);
                if (seeded is not null)
                    changed = true;
                return changed ? block with { Entries = entries, Handles = handles, SeededCase = seeded ?? block.SeededCase } : block;
            }
            var declarations = modules[i].Declarations.Select(declaration => declaration switch
            {
                UnionDecl { Transitions: { } t } union when Block(t) is var b && !ReferenceEquals(b, t) => union with { Transitions = b },
                ShapeDecl { Transitions: { } t } shape when Block(t) is var b && !ReferenceEquals(b, t) => shape with { Transitions = b },
                EntityDecl { Transitions: { } t } entity when Block(t) is var b && !ReferenceEquals(b, t) => entity with { Transitions = b },
                _ => declaration,
            }).ToList();
            result.Add(declarations.SequenceEqual(modules[i].Declarations)
                ? modules[i]
                : modules[i] with { Declarations = declarations });
        }
        return result;
    }

    private static string? SourceCaseOf(TransitionArrow arrow, AstNode target)
    {
        if (target is not IdentifierExpr { Name: var name } || arrow.SourcePatterns is not { } written)
            return null;
        var cases = written
            .OfType<BindingPattern>()
            .Where(binding => string.Equals(binding.Name.Name, name, StringComparison.Ordinal))
            .Select(TransitionPatterns.StateName)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return cases.Count == 1 ? cases[0] : null;
    }

    private static string? CaseOf(Conversion conversion) => conversion switch
    {
        Conversion.ToCase toCase => toCase.Case,
        Conversion.Path path => CaseOf(path.Then) ?? CaseOf(path.First),
        _ => null,
    };
}
