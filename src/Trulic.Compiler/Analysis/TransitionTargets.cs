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
    /// Whether a target's call builds a state of the block's union rather
    /// than calling a function (#744; Codex 4408041126), the one reading the
    /// rewriter, the Typer and so every rule after them share: a bare head
    /// that names a state builds it, whatever function of that name is in
    /// scope, local or imported (<c>Idle =&gt; Held(1)</c> is
    /// <c>State.Held(1)</c>); a qualified head builds one unless its
    /// qualifier is a module's (<c>Lib.Held(1)</c> calls the function of the
    /// module <c>Lib</c> names, a value). <paramref name="namesAState"/> asks
    /// the block's union; <paramref name="moduleQualifiers"/> are the module
    /// prefixes the module may spell (<c>UfcsRewriter.ModuleQualifiers</c>).
    /// A rule that reads a typed target asks <see cref="CallsBy"/>, the
    /// Typer's answer to this question.
    /// </summary>
    public static bool ConstructsState(CallExpr call, Func<string, bool> namesAState, HashSet<string> moduleQualifiers) =>
        call.Target switch
        {
            IdentifierExpr head => namesAState(head.Name),
            QualifiedIdentifierExpr head => namesAState(head.Parts[^1])
                && !moduleQualifiers.Contains(string.Join(".", head.Parts.Take(head.Parts.Count - 1))),
            _ => false,
        };

    /// <summary>
    /// The reader, over one module's typed table, of whether an arrow's
    /// target calls a function (#744; Codex 4408041126): a call whose head
    /// the Typer resolved to a declaration, a function or a type's
    /// constructor, rather than to the state <see cref="ConstructsState"/>
    /// builds. Such a call is code whole, its head included; a call that
    /// builds a state is code in its payload only.
    /// </summary>
    public static Func<AstNode, bool> CallsBy(ModuleAnalysis analysis) =>
        target => target is CallExpr { Target: IdentifierExpr or QualifiedIdentifierExpr } call
            && analysis.Typed.SymbolOf(call.Target) is Symbol.Declaration;

    /// <summary>The reader of entered states for one module: its own typed
    /// table first, then the others', for a target its module does not type
    /// (an arrow a decorating block inherits from a union of another module
    /// is typed where the union is declared). A node is typed in one table
    /// only, so the order decides nothing else.</summary>
    public static Func<AstNode, string?> EnteredByAny(
        Func<AstNode, string?> own, IReadOnlyList<Func<AstNode, string?>> all) =>
        target => own(target) ?? all.Select(reader => reader(target)).FirstOrDefault(found => found is not null);

    /// <summary>
    /// <paramref name="modules"/> with <see cref="TransitionArrow.EnteredCase"/>
    /// written on each arrow whose target enters a type case, and
    /// <see cref="TransitionsBlock.SeededCase"/> on each field machine whose
    /// seed is a type case's value, read from the
    /// typed table of its module's analysis (<paramref name="analyzed"/>,
    /// positionally aligned). A module with no such arrow is returned as it
    /// is, so a program whose unions list no types is untouched.
    /// </summary>
    public static IReadOnlyList<ModuleDecl> Annotate(
        IReadOnlyList<ModuleDecl> modules, IReadOnlyList<ModuleDecl> analyzed, ModuleAnalysisSet analyses)
    {
        var typeCases = modules.SelectMany(m => m.Declarations).OfType<UnionDecl>().Any(u => u.TypeCases.Count > 0);
        if (!typeCases && !modules.Any(m => m.Declarations.Any(d => TransitionPatterns.AllPatterns(d).Any())))
            return modules;
        var readers = typeCases ? analyzed.Select(m => EnteredBy(analyses.For(m))).ToList() : null;
        // An inherited arrow's target is its union's, typed in the union's
        // module. A target that names the whole state its source binds
        // enters the source's case.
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
                // A field machine's seed that is a type case's value starts
                // the block in the case it enters (Codex 4404134725).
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

    /// <summary>
    /// The case a target enters when it names the whole state the arrow's
    /// source binds (<c>Same: Hold h =&gt; h</c>, #744): the case every
    /// source pattern that binds the name whole names, or null where none
    /// does or two name different cases.
    /// </summary>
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
