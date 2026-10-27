using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The state an arrow's target enters, where its syntax does not name it
/// (#744 with #1241, D8): a target that enters a type case is a value of
/// that case's type at the union slot (<c>=&gt; c</c>,
/// <c>=&gt; Card { Number: 1 }</c>), and the typed table reads which case
/// it fills.
/// </summary>
internal static class TransitionTargets
{
    /// <summary>The reader of entered states over one module's typed table.</summary>
    public static Func<AstNode, string?> EnteredBy(ModuleAnalysis analysis) =>
        target => CaseOf(analysis.Typed.ConversionAt(target));

    /// <summary>
    /// <paramref name="modules"/> with <see cref="TransitionArrow.EnteredCase"/>
    /// written on each arrow whose target enters a type case, read from the
    /// typed table of its module's analysis (<paramref name="analyzed"/>,
    /// positionally aligned). A module with no such arrow is returned as it
    /// is, so a program whose unions list no types is untouched.
    /// </summary>
    public static IReadOnlyList<ModuleDecl> Annotate(
        IReadOnlyList<ModuleDecl> modules, IReadOnlyList<ModuleDecl> analyzed, ModuleAnalysisSet analyses)
    {
        if (!modules.SelectMany(m => m.Declarations).OfType<UnionDecl>().Any(u => u.TypeCases.Count > 0))
            return modules;
        var readers = analyzed.Select(m => EnteredBy(analyses.For(m))).ToList();
        string? Read(int index, TransitionArrow arrow, AstNode target) =>
            readers[index](target)
            // An inherited arrow's target is its union's, typed in the
            // union's module.
            ?? (arrow.Inherited ? readers.Select(reader => reader(target)).FirstOrDefault(found => found is not null) : null);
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
                return changed ? block with { Entries = entries, Handles = handles } : block;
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

    private static string? CaseOf(Conversion conversion) => conversion switch
    {
        Conversion.ToCase toCase => toCase.Case,
        Conversion.Path path => CaseOf(path.Then) ?? CaseOf(path.First),
        _ => null,
    };
}
