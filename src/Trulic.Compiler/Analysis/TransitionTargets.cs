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

    /// <summary>The state each transition arrow of <paramref name="analysis"/>'s module enters, read from its typing.</summary>
    public static EnteredCases EnteredCasesOf(ModuleAnalysis analysis) => new(analysis);

    /// <summary>What a transition arrow enters: the type case its target value converts into, or the state a source
    /// binder it names binds.</summary>
    internal sealed class EnteredCases
    {
        private readonly Func<AstNode, string?>? _own;
        private readonly Lazy<IReadOnlyList<Func<AstNode, string?>>>? _all;

        internal EnteredCases(ModuleAnalysis analysis)
        {
            if (!analysis.BuiltOver.Append(analysis.Module).SelectMany(m => m.Declarations).OfType<UnionDecl>()
                    .Any(u => u.TypeCases.Count > 0))
                return;
            _own = EnteredBy(analysis);
            _all = new(() => [.. analysis.BuiltOver.Select(m => EnteredBy(analysis.InModule(m)))]);
        }

        public string? Of(TransitionArrow arrow) =>
            arrow.TargetVariant is not { } target ? null
                : (_own is null ? null : (arrow.Inherited ? EnteredByAny(_own, _all!.Value) : _own)(target))
                    ?? SourceCaseOf(arrow, target);

        public string? Of(Hir.BoundTransitionArrow arrow) => Of((TransitionArrow)arrow.Syntax);

        /// <summary>The state <paramref name="block"/> starts in, naming the type case its seed value enters.</summary>
        public string? StartStateOf(TransitionsBlock block) => block.StartStateOf(_own);

        public string? StartStateOf(Hir.BoundTransitions block) => StartStateOf(block.Written);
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
