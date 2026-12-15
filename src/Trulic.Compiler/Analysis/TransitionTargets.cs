using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

internal static class TransitionTargets
{
    public static Func<SyntaxNode, string?> EnteredBy(ModuleAnalysis analysis) =>
        target => CaseOf(analysis.Facts.ConversionAt(target));

    public static Func<BoundExpr, string?> EnteredBy(BoundModule hir) =>
        target => CaseOf(target) ?? CaseOf(hir.Facts.ConversionAt(target.Syntax));

    public static bool ConstructsState(BoundCall call, Func<string, bool> namesAState, HashSet<string> moduleQualifiers) =>
        HirBinder.Unwrap(call.Callee) switch
        {
            BoundReference { WrittenName: { } head } => namesAState(head),
            BoundPath { Parts.Length: > 0 } head => namesAState(head.Parts[head.Parts.Length - 1])
                && !moduleQualifiers.Contains(string.Join(".", head.Parts.Take(head.Parts.Length - 1))),
            _ => false,
        };

    public static bool ConstructsState(CallExpressionSyntax call, Func<string, bool> namesAState, HashSet<string> moduleQualifiers) =>
        call.Target switch
        {
            NameExpressionSyntax { Name: { } head } => namesAState(head),
            QualifiedNameExpressionSyntax { Parts.Count: > 0 } head => namesAState(head.Parts[head.Parts.Count - 1])
                && !moduleQualifiers.Contains(string.Join(".", head.Parts.Take(head.Parts.Count - 1))),
            _ => false,
        };

    public static Func<SyntaxView, bool> CallsBy(ModuleAnalysis analysis) =>
        target => target is CallExpressionSyntax { Target: (NameExpressionSyntax or QualifiedNameExpressionSyntax) and var callee }
            && analysis.Facts.SymbolOf(callee) is Symbol.Declaration;

    public static Func<BoundExpr, bool> CallsBy(BoundModule hir) =>
        target => HirBinder.Unwrap(target) is BoundCall { Callee: BoundReference or BoundPath, Target: BoundDeclarationSymbol };

    public static Func<SyntaxNode, string?> EnteredByAny(
        Func<SyntaxNode, string?> own, IReadOnlyList<Func<SyntaxNode, string?>> all) =>
        target => own(target) ?? all.Select(reader => reader(target)).FirstOrDefault(found => found is not null);

    public static Func<BoundExpr, string?> EnteredByAny(
        Func<BoundExpr, string?> own, IReadOnlyList<Func<BoundExpr, string?>> all) =>
        target => own(target) ?? all.Select(reader => reader(target)).FirstOrDefault(found => found is not null);

    /// <summary>The state each transition arrow of <paramref name="analysis"/>'s module enters, read from its typing.</summary>
    public static EnteredCases EnteredCasesOf(ModuleAnalysis analysis) => new(analysis);

    /// <summary>The state each transition arrow of <paramref name="hir"/>'s module enters, read from its typing.</summary>
    public static EnteredCases EnteredCasesOf(BoundModule hir) => new(hir.Analysis);

    /// <summary>The type case <paramref name="target"/> converts into, read from its HIR conversion wrappers.</summary>
    internal static string? CaseOf(BoundExpr target)
    {
        for (var at = target; ;)
        {
            switch (at)
            {
                case BoundConversion conversion:
                    if (CaseOf(conversion.Conversion) is { } entered)
                        return entered;
                    at = conversion.Operand;
                    break;
                case BoundLanding landing:
                    at = landing.Operand;
                    break;
                case BoundPresentRead read:
                    at = read.Operand;
                    break;
                default:
                    return null;
            }
        }
    }

    internal static string? StartStateOf(BoundTransitions block, Func<BoundExpr, string?>? entered)
    {
        if (block.InitState is { } init)
            return init;
        if (block.TargetField is not { } governed || block.InitRecord is not { IsDefaultOrEmpty: false } seed)
            return null;
        var value = seed.FirstOrDefault(a => a.Path.Length == 1 && a.Path[0] == governed)?.Value;
        return value is null ? null : entered?.Invoke(value) ?? CaseOf(value) ?? SpelledCase(value);
    }

    internal static string? StartStateOf(TransitionsBlockSyntax block)
    {
        if (block.InitState is { } init)
            return init;
        if (block.TargetField is not { } governed || block.InitRecord is not { Count: > 0 } seed)
            return null;
        var value = seed.FirstOrDefault(a => a.Path.Count == 1 && a.Path[0] == governed)?.Value;
        return value is null ? null : SpelledCase(value);
    }

    internal static string? SpelledCase(SyntaxView value) => value switch
    {
        NameExpressionSyntax { Name: { } name } => name,
        QualifiedNameExpressionSyntax { Parts.Count: > 0 } path => path.Parts[path.Parts.Count - 1],
        CallExpressionSyntax { Target: (NameExpressionSyntax or QualifiedNameExpressionSyntax) and var callee } =>
            SpelledCase(callee),
        ConstructExpressionSyntax { Type.Name: { } name } => name.Substring(name.LastIndexOf('.') + 1),
        _ => null,
    };

    internal static string? SpelledCase(BoundExpr value) => HirBinder.Unwrap(value) switch
    {
        BoundReference { WrittenName: { } name } => name,
        BoundPath { Parts.Length: > 0 } path => path.Parts[path.Parts.Length - 1],
        BoundCall { Callee: var callee } when HirBinder.Unwrap(callee) is BoundReference { WrittenName: not null } or BoundPath =>
            SpelledCase(callee),
        BoundRecord { Written.Head: var name } => name.Substring(name.LastIndexOf('.') + 1),
        _ => null,
    };

    /// <summary>What a transition arrow enters: the type case its target value converts into, or the state a source
    /// binder it names binds.</summary>
    internal sealed class EnteredCases
    {
        private readonly Func<SyntaxNode, string?>? _own;
        private readonly Lazy<IReadOnlyList<Func<SyntaxNode, string?>>>? _all;

        internal EnteredCases(ModuleAnalysis analysis)
        {
            if (!analysis.BuiltOver.Append(analysis.Module)
                    .Select(VariantDomains.TryModuleSyntax)
                    .OfType<ModuleSyntax>()
                    .SelectMany(m => m.Declarations)
                    .OfType<UnionDeclarationSyntax>()
                    .Any(u => u.TypeCases.Count > 0))
                return;
            _own = EnteredBy(analysis);
            _all = new(() => [.. analysis.BuiltOver.Select(m => EnteredBy(analysis.InModule(m)))]);
        }

        public string? Of(TransitionArrowSyntax arrow, bool inherited = false) =>
            arrow.TargetVariant is not { } target ? null
                : (_own is null ? null : (inherited ? EnteredByAny(_own, _all!.Value) : _own)(target.Node))
                    ?? SourceCaseOf(arrow, target);

        public string? Of(BoundTransitionArrow arrow)
        {
            if (arrow.Target is not { } target)
                return null;
            return CaseOf(target)
                ?? (_own is null ? null : (arrow.Inherited ? EnteredByAny(_own, _all!.Value) : _own)(target.Syntax))
                ?? SourceCaseOf(arrow, target);
        }

        /// <summary>The state <paramref name="block"/> starts in, naming the type case its seed value enters.</summary>
        public string? StartStateOf(TransitionsBlockSyntax block) =>
            block.StartStateOf(_own is null ? null : view => _own(view.Node));

        public string? StartStateOf(BoundTransitions block) =>
            TransitionTargets.StartStateOf(block, _own is null ? null : target => CaseOf(target) ?? _own(target.Syntax));
    }

    private static string? SourceCaseOf(TransitionArrowSyntax arrow, SyntaxView target)
    {
        if (target is not NameExpressionSyntax { Name: { } name } || arrow.Sources.Count == 0)
            return null;
        var cases = arrow.Sources
            .OfType<BoundCasePatternSyntax>()
            .Where(binding => string.Equals(binding.Name, name, StringComparison.Ordinal))
            .Select(TransitionPatterns.StateName)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return cases.Count == 1 ? cases[0] : null;
    }

    private static string? SourceCaseOf(BoundTransitionArrow arrow, BoundExpr target)
    {
        if (HirBinder.Unwrap(target) is not BoundReference { WrittenName: { } name } || arrow.SourcePatterns.IsEmpty)
            return null;
        var cases = arrow.SourcePatterns
            .OfType<BoundAsPattern>()
            .Where(binding => string.Equals(binding.Name, name, StringComparison.Ordinal))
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

    private static string? CaseOf(BoundConversionKind conversion) => conversion switch
    {
        BoundConversionKind.ToCase toCase => toCase.Case,
        BoundConversionKind.Path path => CaseOf(path.Then) ?? CaseOf(path.First),
        _ => null,
    };
}
