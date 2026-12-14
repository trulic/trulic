using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

public static class RetiredFactBindings
{
    internal static (CallExpr Head, string Case, IdentifierExpr Name)? Of(
        TransitionEntry fact, HandlesGroup group, Func<string, UnionDecl?> unionNamed,
        Func<string, IReadOnlyList<FieldDecl>?> fieldsOf, Func<ModuleAnalysis> analysisOf,
        Func<CallExpr, IdentifierExpr, ModuleAnalysis> wholeAnalysisOf)
    {
        if (fact.HeadPattern is not CallExpr { Arguments.Count: 1 } call
            || call.Arguments[0] is not IdentifierExpr binder
            || !HirReader.IsBinder(binder)
            || TransitionPatterns.StateName(call) is not { } caseName
            || unionNamed(group.Union.Name) is not { } union)
            return null;
        if (union.TypeCases.Any(t => string.Equals(UnionCases.NameOf(t), caseName, StringComparison.Ordinal)))
            return (call, caseName, binder);
        if (union.Variants.FirstOrDefault(v => string.Equals(v.Name, caseName, StringComparison.Ordinal)) is not { } variant)
            return null;
        if (variant.Fields.Count != 1)
            return (call, caseName, binder);
        var held = fieldsOf(variant.Fields[0].Type.Name)?.Select(f => f.Name) ?? [];
        var fields = new HashSet<string>(variant.Fields.Select(f => f.Name), StringComparer.Ordinal);
        fields.ExceptWith(held);
        if (fields.Count > 0 && fact.Arrows.SelectMany(Roots).Any(root => ReadsPayloadField(root, binder.Name, fields, analysisOf)))
            return (call, caseName, binder);
        return PositionalReadingIllTyped(fact, binder.Name, analysisOf, () => wholeAnalysisOf(call, binder))
            ? (call, caseName, binder)
            : null;
    }

    private static bool PositionalReadingIllTyped(
        TransitionEntry fact, string name, Func<ModuleAnalysis> positional, Func<ModuleAnalysis> whole)
    {
        var reads = fact.Arrows.SelectMany(Roots).SelectMany(root => ReadChains(root, name, positional)).ToList();
        if (reads.Count == 0)
            return false;
        var asWritten = positional();
        if (!reads.Any(read => asWritten.Facts.MisfitSlotAt(read) is not null))
            return false;
        var asWhole = whole();
        return reads.All(read => asWhole.Facts.MisfitSlotAt(read) is null);
    }

    private static List<AstNode> ReadChains(AstNode root, string name, Func<ModuleAnalysis> analysisOf)
    {
        bool Names(AstNode node) => node switch
        {
            IdentifierExpr id => id.Name == name,
            QualifiedIdentifierExpr path => path.Parts.Count >= 2 && path.Parts[0] == name,
            _ => false,
        };
        var found = new List<(AstNode Read, List<AstNode> Chain)>();
        void Walk(AstNode node, List<AstNode> ancestors)
        {
            if (Names(node))
            {
                var chain = new List<AstNode> { node };
                var inner = node;
                for (var i = ancestors.Count - 1; i >= 0 && ancestors[i] is MemberAccessExpr access && ReferenceEquals(access.Object, inner); i--)
                {
                    chain.Add(access);
                    inner = access;
                }
                found.Add((node, chain));
                return;
            }
            ancestors.Add(node);
            foreach (var child in AstWalk.EvaluatedChildren(node))
                Walk(child, ancestors);
            ancestors.RemoveAt(ancestors.Count - 1);
        }
        Walk(root, []);
        if (found.Count == 0)
            return [];
        var noScope = new Dictionary<string, string>(StringComparer.Ordinal);
        var sites = HirReader.After.Collect(root, noScope, analysisOf(), Array.Empty<PathGuard>(), Names);
        return found
            .Where(read => !sites.Any(site => ReferenceEquals(site.Node, read.Read) && site.Binders.Contains(name)))
            .SelectMany(read => read.Chain)
            .ToList();
    }

    private static IEnumerable<AstNode> Roots(TransitionArrow arrow)
    {
        if (arrow.Guard is { } guard) yield return guard;
        if (arrow.TargetVariant is { } target) yield return target;
        foreach (var check in arrow.Checks)
        {
            yield return check.Condition;
            yield return check.RejectsExpr;
        }
        foreach (var update in arrow.WithUpdates)
            yield return update.Value;
    }

    private static bool ReadsPayloadField(
        AstNode root, string name, HashSet<string> fields, Func<ModuleAnalysis> analysisOf)
    {
        bool Reads(AstNode node) => node switch
        {
            MemberAccessExpr { Object: IdentifierExpr id } access => id.Name == name && fields.Contains(access.MemberName),
            QualifiedIdentifierExpr path => path.Parts.Count >= 2 && path.Parts[0] == name && fields.Contains(path.Parts[1]),
            _ => false,
        };
        var reads = new List<AstNode>();
        void Find(AstNode node)
        {
            if (Reads(node))
                reads.Add(node);
            foreach (var child in AstWalk.Children(node))
                Find(child);
        }
        Find(root);
        if (reads.Count == 0)
            return false;
        var noScope = new Dictionary<string, string>(StringComparer.Ordinal);
        var sites = HirReader.After.Collect(root, noScope, analysisOf(), Array.Empty<PathGuard>(), Reads);
        return reads.Any(read => !sites.Any(site => ReferenceEquals(site.Node, read) && site.Binders.Contains(name)));
    }

    // The heads `Decide` found retired, each with the name it binds the whole value to.
    private static readonly ConditionalWeakTable<AstNode, IdentifierExpr> Retired = new();

    /// <summary>
    /// Decides once which of <paramref name="module"/>'s fact heads are retired spellings of a whole binding, and
    /// reports each. The typing and the readers then read such a head <c>Case(x)</c> as <c>Case x</c>
    /// (<see cref="WholeBinderOf"/>), so the module is analysed as written and its other errors are those of the
    /// binding its author meant.
    /// </summary>
    internal static List<Diagnostic> Decide(ModuleDecl module, IReadOnlyList<ModuleDecl> modules)
    {
        if (TryModuleSyntax(module) is { } moduleSyntax
            && TryDecideSyntax(module, moduleSyntax, modules) is { } syntaxDiagnostics)
        {
            return syntaxDiagnostics;
        }
        return DecideAst(module, modules);
    }

    private static List<Diagnostic> DecideAst(ModuleDecl module, IReadOnlyList<ModuleDecl> modules)
    {
        var unionNamed = TransitionFacts.UnionsIn(module, modules);
        var fieldsOf = TransitionFacts.RecordFieldsIn(module, modules);
        var analysis = new Lazy<ModuleAnalysis>(() => ModuleAnalysis.Build(module, modules));
        var diagnostics = new List<Diagnostic>();
        foreach (var (group, fact) in TransitionPatterns.Facts(module))
        {
            if (Of(fact, group, unionNamed, fieldsOf, () => analysis.Value,
                    (head, name) => ModuleAnalysis.Build(module, modules).ReadingHeadWhole(head, name)) is not { } retired)
                continue;
            _ = Retired.GetValue(retired.Head, _ => retired.Name);
            diagnostics.Add(Diagnostic(retired.Head, retired.Case, retired.Name, unionNamed(group.Union.Name)!));
        }
        return diagnostics;
    }

    private static List<Diagnostic>? TryDecideSyntax(
        ModuleDecl module, ModuleSyntax moduleSyntax, IReadOnlyList<ModuleDecl> modules)
    {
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

        if (module.SyntaxTree?.AstMap is not { } astMap)
            return null;

        var lookup = new Dictionary<string, ModuleSyntax>(StringComparer.Ordinal) { [module.Name] = moduleSyntax };
        for (var i = 0; i < modules.Count; i++)
        {
            var m = modules[i];
            if (TryModuleSyntax(m) is not { } syntax)
                return null;
            if (!lookup.ContainsKey(m.Name))
                lookup[m.Name] = syntax;
        }

        var mapped = new List<(FactSyntax Fact, CallExpr Head, IdentifierExpr Binder, string Case, string BinderName, UnionDeclarationSyntax Union)>(candidates.Count);
        foreach (var (group, fact, call, arg, caseName, binderName) in candidates)
        {
            if (group.Union?.Name is not { } unionName
                || TransitionOwnership.UnionNamed(moduleSyntax, unionName, lookup) is not { } foundUnion)
                continue;
            if (astMap.AstOf(call.Node) is not CallExpr headAst
                || astMap.AstOf(arg.Node) is not IdentifierExpr binderAst)
                return null;
            mapped.Add((fact, headAst, binderAst, caseName, binderName, foundUnion.Union));
        }
        if (mapped.Count == 0)
            return [];

        var analysis = new Lazy<ModuleAnalysis>(() => ModuleAnalysis.Build(module, modules));
        var diagnostics = new List<Diagnostic>();
        foreach (var (fact, headAst, binderAst, caseName, binderName, union) in mapped)
        {
            var isRetired = IsRetiredSyntax(
                fact, caseName, binderName, union, moduleSyntax, lookup, astMap,
                () => analysis.Value,
                () => ModuleAnalysis.Build(module, modules).ReadingHeadWhole(headAst, binderAst));
            if (!isRetired)
                continue;
            _ = Retired.GetValue(headAst, _ => binderAst);
            diagnostics.Add(Diagnostic(headAst.Location, caseName, binderName, union));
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
        if (headPattern is not null && args is { Count: 1 } && SyntaxPatternHelpers.IsBinder(args[0]))
        {
            var name = args[0] switch
            {
                NamePatternSyntax p => p.Name,
                NameExpressionSyntax e => e.Name,
                _ => null,
            };
            if (name is not null)
            {
                call = headPattern;
                arg = args[0];
                binderName = name;
                return true;
            }
        }
        call = null!;
        arg = null!;
        binderName = "";
        return false;
    }

    private static bool IsRetiredSyntax(
        FactSyntax fact,
        string caseName,
        string binderName,
        UnionDeclarationSyntax union,
        ModuleSyntax moduleSyntax,
        Dictionary<string, ModuleSyntax> lookup,
        AstSyntaxMap astMap,
        Func<ModuleAnalysis> analysisOf,
        Func<ModuleAnalysis> wholeAnalysisOf)
    {
        if (union.TypeCases.Any(t => string.Equals(UnionCases.NameOf(TypeName.Of(t)), caseName, StringComparison.Ordinal)))
            return true;
        if (union.Variants.FirstOrDefault(v => string.Equals(v.Name, caseName, StringComparison.Ordinal)) is not { } variant)
            return false;
        if (variant.Fields.Count != 1)
            return true;
        var held = RecordFieldNames(moduleSyntax, variant.Fields[0].Type?.Name, lookup);
        var fields = new HashSet<string>(variant.Fields.Select(f => f.Name).OfType<string>(), StringComparer.Ordinal);
        fields.ExceptWith(held);
        if (fields.Count > 0 && fact.Arrows.SelectMany(SyntaxRoots).Any(root => ReadsPayloadField(root, binderName, fields, astMap, analysisOf)))
            return true;
        return PositionalReadingIllTyped(fact, binderName, astMap, analysisOf, wholeAnalysisOf);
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
        SyntaxView root, string name, HashSet<string> fields, AstSyntaxMap astMap, Func<ModuleAnalysis> analysisOf)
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
        var syntaxReads = new List<SyntaxView>();
        void Find(SyntaxView view)
        {
            if (ReadsSyntax(view))
                syntaxReads.Add(view);
            foreach (var child in SyntaxWalk.Children(view))
                Find(child);
        }
        Find(root);
        if (syntaxReads.Count == 0 || astMap.AstOf(root.Node) is not { } rootAst)
            return false;
        var reads = new List<AstNode>(syntaxReads.Count);
        for (var i = 0; i < syntaxReads.Count; i++)
            if (astMap.AstOf(syntaxReads[i].Node) is { } readAst)
                reads.Add(readAst);
        if (reads.Count == 0)
            return false;
        bool ReadsAst(AstNode node) => node switch
        {
            MemberAccessExpr { Object: IdentifierExpr id } access => id.Name == name && fields.Contains(access.MemberName),
            QualifiedIdentifierExpr path => path.Parts.Count >= 2 && path.Parts[0] == name && fields.Contains(path.Parts[1]),
            _ => false,
        };
        var noScope = new Dictionary<string, string>(StringComparer.Ordinal);
        var sites = HirReader.After.Collect(rootAst, noScope, analysisOf(), Array.Empty<PathGuard>(), ReadsAst);
        return reads.Any(read => !sites.Any(site => ReferenceEquals(site.Node, read) && site.Binders.Contains(name)));
    }

    private static bool PositionalReadingIllTyped(
        FactSyntax fact, string name, AstSyntaxMap astMap, Func<ModuleAnalysis> positional, Func<ModuleAnalysis> whole)
    {
        var reads = fact.Arrows.SelectMany(SyntaxRoots).SelectMany(root => ReadChains(root, name, astMap, positional)).ToList();
        if (reads.Count == 0)
            return false;
        var asWritten = positional();
        if (!reads.Any(read => asWritten.Facts.MisfitSlotAt(read) is not null))
            return false;
        var asWhole = whole();
        return reads.All(read => asWhole.Facts.MisfitSlotAt(read) is null);
    }

    private static List<AstNode> ReadChains(
        SyntaxView root, string name, AstSyntaxMap astMap, Func<ModuleAnalysis> analysisOf)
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
                for (var i = ancestors.Count - 1; i >= 0 && ancestors[i] is MemberAccessExpressionSyntax access && ReferenceEquals(access.Object, inner); i--)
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
        if (found.Count == 0 || astMap.AstOf(root.Node) is not { } rootAst)
            return [];
        bool NamesAst(AstNode node) => node switch
        {
            IdentifierExpr id => id.Name == name,
            QualifiedIdentifierExpr path => path.Parts.Count >= 2 && path.Parts[0] == name,
            _ => false,
        };
        var noScope = new Dictionary<string, string>(StringComparer.Ordinal);
        var sites = HirReader.After.Collect(rootAst, noScope, analysisOf(), Array.Empty<PathGuard>(), NamesAst);
        var result = new List<AstNode>();
        foreach (var (readView, chain) in found)
        {
            if (astMap.AstOf(readView.Node) is not { } readAst
                || sites.Any(site => ReferenceEquals(site.Node, readAst) && site.Binders.Contains(name)))
                continue;
            foreach (var item in chain)
                if (astMap.AstOf(item.Node) is { } itemAst)
                    result.Add(itemAst);
        }
        return result;
    }

    private static ModuleSyntax? TryModuleSyntax(ModuleDecl module) =>
        module.SyntaxTree is { } tree
        && (tree.Module is null
            || (ReferenceEquals(module.Declarations, tree.Module.Declarations)
                && ReferenceEquals(module.Imports, tree.Module.Imports)))
            ? ModuleSyntax.Of(tree)
            : null;

    /// <summary>
    /// The name a retired fact head <c>Case(x)</c> binds the whole value to, <c>x</c>, when <paramref name="head"/> is
    /// one: one <see cref="Decide"/> reported, or the one <paramref name="analysis"/> assumes while it is deciding.
    /// </summary>
    internal static IdentifierExpr? WholeBinderOf(AstNode? head, ModuleAnalysis? analysis = null) =>
        head is not CallExpr ? null
        : analysis?.HeadReadWhole is { } assumed && ReferenceEquals(assumed.Head, head) ? assumed.Name
        : Retired.TryGetValue(head, out var name) ? name
        : null;

    /// <summary>The name a retired fact head <c>Case(x)</c> binds the whole value to, <c>x</c>, when
    /// <paramref name="head"/> is one.</summary>
    internal static string? WholeBinderOf(BoundPattern? head, ModuleAnalysis? analysis = null) =>
        head is null ? null : WholeBinderOf(head.Syntax, analysis)?.Name;

    /// <summary>The name <paramref name="fact"/> binds its whole value to: its <c>Case x</c>, or a retired
    /// <c>Case(x)</c>'s <c>x</c>.</summary>
    internal static string? BindingOf(TransitionEntry fact, ModuleAnalysis? analysis = null) =>
        fact.Binding ?? WholeBinderOf(fact.HeadPattern, analysis)?.Name;

    /// <summary>The name <paramref name="fact"/> binds its whole value to: its <c>Case x</c>, or a retired
    /// <c>Case(x)</c>'s <c>x</c>.</summary>
    internal static string? BindingOf(BoundTransitionEntry fact, ModuleAnalysis? analysis = null) =>
        fact.Binding ?? WholeBinderOf(fact.HeadPattern, analysis);

    private static Diagnostic Diagnostic(SourceLocation location, string caseName, string binderName, UnionDeclarationSyntax union)
    {
        var written = $"{caseName}({binderName})";
        var why = union.TypeCases.Any(t => UnionCases.NameOf(TypeName.Of(t)) == caseName)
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

    private static Diagnostic Diagnostic(CallExpr head, string caseName, IdentifierExpr name, UnionDecl union)
    {
        var written = $"{caseName}({name.Name})";
        var why = union.TypeCases.Any(t => UnionCases.NameOf(t) == caseName)
            ? $"`{caseName}` is a type case, which has no positional pattern (bind it whole or by its fields)"
            : union.Variants.First(v => v.Name == caseName).Fields.Count switch
            {
                0 => $"`{caseName}` carries no payload for a positional pattern to bind",
                1 => $"a positional pattern binds `{caseName}`'s payload field, and the arrows read `{name.Name}` as the whole value",
                var n => $"`{caseName}` carries {n} payload fields, which a pattern binds by name",
            };
        return new Diagnostic(
            DiagnosticCodes.RetiredTransitionSpelling,
            $"A fact's head is a pattern now, so `{written}` no longer binds the whole value: {why}. "
                + $"Write `{caseName} {name.Name}` to bind it",
            DiagnosticSeverity.Error,
            head.Location);
    }
}
