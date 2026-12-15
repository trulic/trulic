using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static class RetiredFactBindings
{
    // The heads `Decide` found retired, each with the binder view it binds the whole value to.
    private static readonly ConditionalWeakTable<SyntaxNode, SyntaxView> Retired = new();

    /// <summary>
    /// Decides once which of <paramref name="module"/>'s fact heads are retired spellings of a whole binding, and
    /// reports each. The typing and the readers then read such a head <c>Case(x)</c> as <c>Case x</c>
    /// (<see cref="WholeBinderOf(SyntaxNode?, ModuleAnalysis?)"/>), so the module is analysed as written and its other
    /// errors are those of the binding its author meant.
    /// </summary>
    internal static List<Diagnostic> Decide(ModuleDecl module, IReadOnlyList<ModuleDecl> modules)
    {
        if (VariantDomains.TryModuleSyntax(module) is not { } moduleSyntax)
            return [];

        var candidates = new List<(FactGroupSyntax Group, FactSyntax Fact, SyntaxView Call, SyntaxView Arg, string Case, string BinderName)>();
        foreach (var (group, fact) in TransitionPatterns.Facts(moduleSyntax))
        {
            if (TryExtractRetiredHead(fact.HeadPattern, out var call, out var arg, out var binderName)
                && TransitionPatterns.StateName(call) is { } caseName)
            {
                candidates.Add((group, fact, call, arg, caseName, binderName));
            }
        }
        if (candidates.Count == 0)
            return [];

        var lookup = new Dictionary<string, ModuleSyntax>(StringComparer.Ordinal) { [module.Name] = moduleSyntax };
        for (var i = 0; i < modules.Count; i++)
        {
            var m = modules[i];
            if (VariantDomains.TryModuleSyntax(m) is { } syntax && !lookup.ContainsKey(m.Name))
                lookup[m.Name] = syntax;
        }

        var resolved = new List<(FactSyntax Fact, SyntaxView Head, SyntaxView Binder, string Case, string BinderName, UnionDeclarationSyntax Union)>(candidates.Count);
        foreach (var (group, fact, call, arg, caseName, binderName) in candidates)
        {
            if (group.Union?.Name is not { } unionName
                || TransitionOwnership.UnionNamed(moduleSyntax, unionName, lookup) is not { } foundUnion)
                continue;
            resolved.Add((fact, call, arg, caseName, binderName, foundUnion.Union));
        }
        if (resolved.Count == 0)
            return [];

        var analysis = new Lazy<ModuleAnalysis>(() => ModuleAnalysis.Build(module, modules));
        var diagnostics = new List<Diagnostic>();
        foreach (var (fact, head, binder, caseName, binderName, union) in resolved)
        {
            var isRetired = IsRetired(
                fact, caseName, binderName, union, moduleSyntax, lookup,
                () => analysis.Value,
                () => ModuleAnalysis.Build(module, modules).ReadingHeadWhole(head.Node, binder));
            if (!isRetired)
                continue;
            _ = Retired.GetValue(head.Node, _ => binder);
            diagnostics.Add(Diagnostic(head.Location, caseName, binderName, union));
        }
        return diagnostics;
    }

    private static bool TryExtractRetiredHead(
        SyntaxView? headPattern, out SyntaxView call, out SyntaxView arg, out string binderName)
    {
        IReadOnlyList<SyntaxView>? args = headPattern switch
        {
            CasePayloadPatternSyntax payload => payload.Arguments,
            CallExpressionSyntax callExpr => callExpr.Arguments,
            _ => null,
        };
        if (headPattern is not null && args is { Count: 1 } && SyntaxPatternHelpers.IsBinder(args[0])
            && BinderName(args[0]) is { } name)
        {
            call = headPattern;
            arg = args[0];
            binderName = name;
            return true;
        }
        call = null!;
        arg = null!;
        binderName = "";
        return false;
    }

    private static bool IsRetired(
        FactSyntax fact,
        string caseName,
        string binderName,
        UnionDeclarationSyntax union,
        ModuleSyntax moduleSyntax,
        Dictionary<string, ModuleSyntax> lookup,
        Func<ModuleAnalysis> analysisOf,
        Func<ModuleAnalysis> wholeAnalysisOf)
    {
        if (union.TypeCases.Any(t => string.Equals(UnionCases.NameOf(t), caseName, StringComparison.Ordinal)))
            return true;
        if (union.Variants.FirstOrDefault(v => string.Equals(v.Name, caseName, StringComparison.Ordinal)) is not { } variant)
            return false;
        if (variant.Fields.Count != 1)
            return true;
        var held = RecordFieldNames(moduleSyntax, variant.Fields[0].Type?.Name, lookup);
        var fields = new HashSet<string>(variant.Fields.Select(f => f.Name).OfType<string>(), StringComparer.Ordinal);
        fields.ExceptWith(held);
        if (fields.Count > 0 && fact.Arrows.SelectMany(SyntaxRoots).Any(root => ReadsPayloadField(root, binderName, fields, analysisOf)))
            return true;
        return PositionalReadingIllTyped(fact, binderName, analysisOf, wholeAnalysisOf);
    }

    private static IEnumerable<string> RecordFieldNames(
        ModuleSyntax owner, string? typeName, Dictionary<string, ModuleSyntax> lookup)
    {
        if (typeName is null)
            return [];
        var dot = typeName.LastIndexOf('.');
        var simple = dot >= 0 ? typeName.Substring(dot + 1) : typeName;
        var decl = TransitionOwnership.TypeDeclaringModule(owner, simple, lookup)?.Declarations
            .FirstOrDefault(d => string.Equals(TransitionOwnership.DeclaredTypeName(d), simple, StringComparison.Ordinal));
        return decl is RecordDeclarationSyntax record
            ? record.Fields.Select(f => f.Name).OfType<string>()
            : [];
    }

    private static IEnumerable<SyntaxView> SyntaxRoots(TransitionArrowSyntax arrow)
    {
        if (arrow.Guard is { } guard) yield return guard;
        if (arrow.TargetVariant is { } target) yield return target;
        foreach (var check in arrow.Checks)
        {
            if (check.Condition is { } condition) yield return condition;
            if (check.RejectsExpr is { } rejects) yield return rejects;
        }
        foreach (var update in arrow.WithUpdates)
            if (update.Value is { } value) yield return value;
    }

    private static bool ReadsPayloadField(
        SyntaxView root, string name, HashSet<string> fields, Func<ModuleAnalysis> analysisOf)
    {
        bool ReadsSyntax(SyntaxView view) => view switch
        {
            MemberAccessExpressionSyntax { Object: NameExpressionSyntax { Name: var id }, MemberName: { } member } =>
                id == name && fields.Contains(member),
            MemberAccessPatternSyntax { Object: NamePatternSyntax { Name: var id }, MemberName: { } member } =>
                id == name && fields.Contains(member),
            MemberAccessPatternSyntax { Object: NameExpressionSyntax { Name: var id }, MemberName: { } member } =>
                id == name && fields.Contains(member),
            QualifiedNameExpressionSyntax { Parts: { Count: >= 2 } parts } =>
                parts[0] == name && fields.Contains(parts[1]),
            CasePatternSyntax { Parts: { Count: >= 2 } parts } =>
                parts[0] == name && fields.Contains(parts[1]),
            _ => false,
        };
        var reads = new List<SyntaxView>();
        void Find(SyntaxView view)
        {
            if (ReadsSyntax(view))
                reads.Add(view);
            foreach (var child in SyntaxWalk.Children(view))
                Find(child);
        }
        Find(root);
        if (reads.Count == 0)
            return false;
        var noScope = new Dictionary<string, string>(StringComparer.Ordinal);
        var sites = HirReader.After.Collect(root, noScope, analysisOf(), Array.Empty<PathGuard>(), ReadsSyntax);
        return reads.Any(read => !sites.Any(site => ReferenceEquals(site.Node.Node, read.Node) && site.Binders.Contains(name)));
    }

    private static bool PositionalReadingIllTyped(
        FactSyntax fact, string name, Func<ModuleAnalysis> positional, Func<ModuleAnalysis> whole)
    {
        var reads = fact.Arrows.SelectMany(SyntaxRoots).SelectMany(root => ReadChains(root, name, positional)).ToList();
        if (reads.Count == 0)
            return false;
        var asWritten = positional();
        if (!reads.Any(read => asWritten.Facts.MisfitSlotAt(read) is not null))
            return false;
        var asWhole = whole();
        return reads.All(read => asWhole.Facts.MisfitSlotAt(read) is null);
    }

    private static List<SyntaxView> ReadChains(
        SyntaxView root, string name, Func<ModuleAnalysis> analysisOf)
    {
        bool NamesSyntax(SyntaxView view) => view switch
        {
            NameExpressionSyntax { Name: var id } => id == name,
            QualifiedNameExpressionSyntax { Parts: { Count: >= 2 } parts } => parts[0] == name,
            _ => false,
        };
        var found = new List<(SyntaxView Read, List<SyntaxView> Chain)>();
        void Walk(SyntaxView view, List<SyntaxView> ancestors)
        {
            if (NamesSyntax(view))
            {
                var chain = new List<SyntaxView> { view };
                var inner = view;
                for (var i = ancestors.Count - 1; i >= 0 && ancestors[i] is MemberAccessExpressionSyntax access && access.Object is not null && ReferenceEquals(access.Object.Node, inner.Node); i--)
                {
                    chain.Add(access);
                    inner = access;
                }
                found.Add((view, chain));
                return;
            }
            ancestors.Add(view);
            foreach (var child in SyntaxWalk.EvaluatedChildren(view))
                Walk(child, ancestors);
            ancestors.RemoveAt(ancestors.Count - 1);
        }
        Walk(root, []);
        if (found.Count == 0)
            return [];
        var noScope = new Dictionary<string, string>(StringComparer.Ordinal);
        var sites = HirReader.After.Collect(root, noScope, analysisOf(), Array.Empty<PathGuard>(), NamesSyntax);
        var result = new List<SyntaxView>();
        foreach (var (readView, chain) in found)
        {
            if (sites.Any(site => ReferenceEquals(site.Node.Node, readView.Node) && site.Binders.Contains(name)))
                continue;
            result.AddRange(chain);
        }
        return result;
    }

    internal static string? BinderName(SyntaxView? view) => view switch
    {
        NamePatternSyntax p => p.Name,
        NameExpressionSyntax e => e.Name,
        _ => null,
    };

    /// <summary>
    /// The binder view a retired fact head <c>Case(x)</c> binds the whole value to, <c>x</c>, when <paramref name="head"/> is
    /// one: one <see cref="Decide"/> reported, or the one <paramref name="analysis"/> assumes while it is deciding.
    /// </summary>
    internal static SyntaxView? WholeBinderOf(SyntaxNode? head, ModuleAnalysis? analysis = null) =>
        head is null || head.Kind is not (SyntaxKind.CasePayloadPattern or SyntaxKind.CallExpression) ? null
        : analysis?.HeadReadWhole is { } assumed && ReferenceEquals(assumed.Head, head) ? assumed.Name
        : Retired.TryGetValue(head, out var name) ? name
        : null;

    /// <summary>The binder view a retired fact head <c>Case(x)</c> binds the whole value to, <c>x</c>, when
    /// <paramref name="head"/> is one.</summary>
    internal static SyntaxView? WholeBinderOf(SyntaxView? head, ModuleAnalysis? analysis = null) =>
        WholeBinderOf(head?.Node, analysis);

    /// <summary>The name a retired fact head <c>Case(x)</c> binds the whole value to, <c>x</c>, when
    /// <paramref name="head"/> is one.</summary>
    internal static string? WholeBinderOf(BoundPattern? head, ModuleAnalysis? analysis = null) =>
        head is null ? null : BinderName(WholeBinderOf(head.Syntax, analysis));

    /// <summary>The name <paramref name="fact"/> binds its whole value to: its <c>Case x</c>, or a retired
    /// <c>Case(x)</c>'s <c>x</c>.</summary>
    internal static string? BindingOf(FactSyntax fact, ModuleAnalysis? analysis = null) =>
        fact.Binding ?? BinderName(WholeBinderOf(fact.HeadPattern, analysis));

    /// <summary>The name <paramref name="fact"/> binds its whole value to: its <c>Case x</c>, or a retired
    /// <c>Case(x)</c>'s <c>x</c>.</summary>
    internal static string? BindingOf(BoundTransitionEntry fact, ModuleAnalysis? analysis = null) =>
        fact.Binding ?? WholeBinderOf(fact.HeadPattern, analysis);

    private static Diagnostic Diagnostic(SourceLocation location, string caseName, string binderName, UnionDeclarationSyntax union)
    {
        var written = $"{caseName}({binderName})";
        var why = union.TypeCases.Any(t => UnionCases.NameOf(t) == caseName)
            ? $"`{caseName}` is a type case, which has no positional pattern (bind it whole or by its fields)"
            : union.Variants.First(v => v.Name == caseName).Fields.Count switch
            {
                0 => $"`{caseName}` carries no payload for a positional pattern to bind",
                1 => $"a positional pattern binds `{caseName}`'s payload field, and the arrows read `{binderName}` as the whole value",
                var n => $"`{caseName}` carries {n} payload fields, which a pattern binds by name",
            };
        return new Diagnostic(
            DiagnosticCodes.RetiredTransitionSpelling,
            $"A fact's head is a pattern now, so `{written}` no longer binds the whole value: {why}. "
                + $"Write `{caseName} {binderName}` to bind it",
            DiagnosticSeverity.Error,
            location);
    }
}
