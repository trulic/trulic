using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static class ValueNameCaseRewriter
{
    public sealed record RewriteResult(string Output, int Applied);

    public static RewriteResult Rewrite(string source) => Rewrite([source])[0];

    public static IReadOnlyList<RewriteResult> Rewrite(
        IReadOnlyList<string> sources,
        Config.TrulicProjectConfig? config = null,
        IReadOnlyList<string>? paths = null,
        string? configDirectory = null,
        ProjectBoundaries? projects = null,
        AnalysisResult? precomputedAnalysis = null)
    {
        if (sources is null) throw new ArgumentNullException(nameof(sources));
        var unchanged = sources.Select(s => new RewriteResult(s, 0)).ToList();
        IReadOnlyList<ParsedModule> modules;
        SyntaxTree[]? trees = null;
        if (precomputedAnalysis is not null && precomputedAnalysis.Modules.Count == sources.Count)
        {
            modules = precomputedAnalysis.Modules;
        }
        else
        {
            var parsed = new SourceModule[sources.Count];
            trees = new SyntaxTree[sources.Count];
            for (var i = 0; i < sources.Count; i++)
            {
                var (sourceModule, _, tree) = SourceModule.TryParseWithTree(sources[i]);
                if (sourceModule is null)
                    return unchanged;
                parsed[i] = sourceModule;
                trees[i] = tree;
            }
            modules = parsed.Select(m => m.Module).ToList();
        }

        // Nothing to rename: skip the analysis, which is the expensive part.
        var flagged = modules
            .Select(m => ValueNameCase.Sites(m).Where(s => !ValueNameCase.IsValueName(s.Name)).ToList())
            .ToList();
        if (flagged.All(f => f.Count == 0))
            return unchanged;

        var boundModules = (precomputedAnalysis ?? SemanticAnalyzer.Analyze(modules, config, paths, configDirectory, projects)).Hir;
        var renamings = Enumerable.Range(0, sources.Count)
            .Where(i => flagged[i].Count > 0)
            .SelectMany(i => Renamings(boundModules, i))
            .ToList();
        return sources
            .Select((source, i) =>
            {
                var places = renamings.Where(r => r.Places.Any(p => p.Module == i)).ToList();
                if (places.Count == 0)
                    return unchanged[i];
                var tree = trees is not null ? trees[i] : SyntaxTree.Parse(source);
                var changes = new SortedDictionary<int, TextChange>();
                foreach (var change in places.SelectMany(renaming => Changes(renaming, i, tree)))
                    changes[change.Span.Start] = change;
                return changes.Count == 0
                    ? unchanged[i]
                    : new RewriteResult(TextChange.Apply(source, changes.Values), changes.Count);
            })
            .ToList();
    }

    /// <summary>One value name of a declaration written lowercase.</summary>
    /// <param name="Declared">Where the declaration binds the name.</param>
    /// <param name="Places">Each place that writes the name, with the index of its module: the bindings, their reads,
    /// and the label of a parameter in a call or a row.</param>
    internal sealed record Renaming(
        string From, string To, IReadOnlyList<SourceLocation> Declared, IReadOnlyList<(int Module, SourceLocation At)> Places);

    /// <summary>The renamings of the module at <paramref name="index"/>. A name that has no lowercase spelling, or whose
    /// lowercase spelling its declaration already binds, stays.</summary>
    internal static IReadOnlyList<Renaming> Renamings(IReadOnlyList<BoundModule> modules, int index)
    {
        var hir = modules[index];
        var analysis = hir.Analysis;
        var found = new List<Renaming>();
        var valueHeads = new HashSet<SourceLocation>(
            ValueHeadedQualifiedNames.Collect(analysis.Module, analysis).Select(site => site.Location));

        foreach (var declaration in hir.Declarations)
        {
            var sites = DeclarationSites(declaration);
            var taken = new HashSet<string>(sites.Select(s => s.Name), StringComparer.Ordinal);
            var renames = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var site in sites.Where(s => !ValueNameCase.IsValueName(s.Name)))
            {
                if (renames.ContainsKey(site.Name)
                    || ValueNameCase.Suggest(site.Name) is not { } to
                    || taken.Contains(to))
                    continue;
                renames[site.Name] = to;
                taken.Add(to);
            }
            if (renames.Count == 0)
                continue;
            var edits = new List<(SourceLocation At, string From, string To)>();
            foreach (var site in sites)
                if (renames.TryGetValue(site.Name, out var to))
                    edits.Add((site.Location, site.Name, to));

            ISet<string>? cachedSubjectFields = null;
            ISet<string> GetSubjectFields() =>
                cachedSubjectFields ??= PredicateSubjectFieldNames(declaration, analysis);

            CollectReads(declaration, hir, activeSubjectFields: null, GetSubjectFields, valueHeads, renames, edits);
            foreach (var rename in renames)
            {
                var places = edits.Where(edit => edit.From == rename.Key).Select(edit => (index, edit.At)).ToList();
                if (declaration is BoundFunctionDecl function && function.Parameters.Any(p => p.Name == rename.Key))
                    places.AddRange(Labels(modules, index, function, rename.Key));
                found.Add(new Renaming(rename.Key, rename.Value,
                    [.. sites.Where(site => site.Name == rename.Key).Select(site => site.Location)],
                    [.. places.Distinct()]));
            }
        }
        return found;
    }

    /// <summary>Each label that names <paramref name="parameter"/> of <paramref name="function"/>, in the function's own
    /// rows and in the calls of every module.</summary>
    private static IEnumerable<(int Module, SourceLocation At)> Labels(
        IReadOnlyList<BoundModule> modules, int index, BoundFunctionDecl function, string parameter)
    {
        foreach (var row in function.Verify.SelectMany(block => block.Rows).Concat(function.Forall.SelectMany(block => block.Rows)))
            foreach (var input in row.Inputs)
                if (input.Slot is { Kind: BoundRowSlotKind.Parameter } slot && slot.Name == parameter
                    && HirBinder.Unwrap(input.Value) is BoundFieldInit { Path: [var label] } named && label == parameter)
                    yield return (index, named.Location);
        for (var i = 0; i < modules.Count; i++)
            foreach (var call in modules[i].AllNodes().OfType<BoundCall>())
                if (call.Target is BoundDeclarationSymbol target
                    && target.Module == modules[index].Name && target.Name == function.Name)
                    foreach (var input in call.Inputs)
                        if (input.Label == parameter)
                            yield return (i, input.Location);
    }

    /// <summary>The changes of <paramref name="renaming"/> in the module at <paramref name="module"/>, whose source is
    /// <paramref name="tree"/>.</summary>
    internal static IEnumerable<TextChange> Changes(Renaming renaming, int module, SyntaxTree tree)
    {
        foreach (var place in renaming.Places)
            if (place.Module == module && tree.FindToken(place.At) is { } token
                && TrulicIdentifier.Canonicalize(token.Text) == renaming.From)
                yield return SyntaxEdits.Replace(token, renaming.To);
    }

    private static ISet<string> PredicateSubjectFieldNames(BoundDecl declaration, ModuleAnalysis analysis) => declaration switch
    {
        BoundFunctionDecl fn => new HashSet<string>(fn.SuccessType.PredicateFieldTypes(analysis).Keys, StringComparer.Ordinal),
        BoundTypeAliasDecl or BoundRecordDecl or BoundUnionDecl =>
            SubjectMemberBindings.FieldNames(WrittenType.Simple(declaration.Name, declaration.Location), analysis),
        _ => new HashSet<string>(StringComparer.Ordinal),
    };

    private static List<(string Name, SourceLocation Location)> DeclarationSites(BoundDecl declaration)
    {
        var sites = new List<(string Name, SourceLocation Location)>();
        var seen = new HashSet<(string, int, int)>();

        void Add(string name, SourceLocation location)
        {
            if (name.Length > 0 && name != "_" && seen.Add((name, location.Line, location.Column)))
                sites.Add((name, location));
        }

        switch (declaration)
        {
            case BoundFunctionDecl function:
                foreach (var parameter in function.Parameters)
                    Add(parameter.Name, parameter.Location);
                foreach (var block in function.Forall)
                    foreach (var binding in block.Bindings)
                        Add(binding.Name, binding.Location);
                break;
            case BoundRecordDecl { Transitions: { } transitions }:
                AddTransitionSites(transitions, Add);
                break;
            case BoundUnionDecl { Transitions: { } transitions }:
                AddTransitionSites(transitions, Add);
                break;
            case BoundProjectionDecl projection:
                foreach (var handler in projection.Handlers)
                    Add(handler.Binding, handler.Location);
                break;
        }

        WalkSites(declaration, Add);
        sites.Sort(static (a, b) =>
        {
            var line = a.Location.Line.CompareTo(b.Location.Line);
            return line != 0 ? line : a.Location.Column.CompareTo(b.Location.Column);
        });
        return sites;
    }

    private static void AddTransitionSites(BoundTransitions transitions, Action<string, SourceLocation> add)
    {
        foreach (var entry in transitions.Entries)
            foreach (var parameter in entry.Parameters)
                add(parameter.Name, parameter.Location);
        foreach (var group in transitions.Handles)
        {
            foreach (var fact in group.Facts)
            {
                if (fact.HeadPattern is { } head)
                    foreach (var binder in head.Binders)
                        add(binder.Name, binder.Location);
                else if (fact.Binding is { } binding)
                    add(binding, fact.Location);
            }
        }
        foreach (var entry in transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts)))
            foreach (var arrow in entry.Arrows)
                if (!arrow.Inherited)
                    foreach (var source in arrow.SourcePatterns)
                        foreach (var binder in source.Binders)
                            add(binder.Name, binder.Location);
        foreach (var block in transitions.Forall)
            foreach (var binding in block.Bindings)
                add(binding.Name, binding.Location);
    }

    private static void WalkSites(BoundNode node, Action<string, SourceLocation> add)
    {
        if (node is BoundTransitionArrow { Inherited: true })
            return;

        switch (node)
        {
            case BoundLet let:
                add(let.Name, let.Location);
                break;
            case BoundLambda { View: LambdaExpressionSyntax lambda }:
                foreach (var parameter in lambda.ParameterTokens)
                    add(parameter.Value, parameter.Location);
                break;
            case BoundMatch match:
                foreach (var arm in match.Arms)
                    foreach (var binder in arm.Pattern.Binders)
                        add(binder.Name, binder.Location);
                break;
            case BoundTable table:
                foreach (var row in table.Rows)
                    foreach (var pattern in row.Patterns)
                        foreach (var binder in pattern.Binders)
                            add(binder.Name, binder.Location);
                break;
            case BoundAsPattern @as:
                add(@as.Binder.Name, @as.Binder.Location);
                break;
        }

        foreach (var child in HirWalk.Children(node))
            WalkSites(child, add);
    }

    private static void CollectReads(
        BoundNode node,
        BoundModule hir,
        ISet<string>? activeSubjectFields,
        Func<ISet<string>> getDeclarationSubjectFields,
        HashSet<SourceLocation> valueHeads,
        Dictionary<string, string> renames,
        List<(SourceLocation, string, string)> edits)
    {
        if (node is BoundTransitionArrow { Inherited: true })
            return;

        switch (node)
        {
            case BoundReference reference
                when !reference.Synthesized && reference.WrittenName is { } name
                     && renames.TryGetValue(name, out var to)
                     && IsValue(reference.Symbol, name, hir.ScopeAt(reference)):
                edits.Add((reference.Location, name, to));
                break;
            case BoundPath path
                when path.Parts.Length > 0
                     && renames.TryGetValue(path.Parts[0], out var to)
                     && path.Symbol is BoundMemberSymbol
                     && valueHeads.Contains(path.Location)
                     && !(activeSubjectFields?.Contains(path.Parts[0]) == true):
                edits.Add((path.Location, path.Parts[0], to));
                break;
            case BoundMemberAccess member when member.WrittenPath is { Count: > 0 } parts:
                if (renames.TryGetValue(parts[0], out var memberTo)
                    && member.Symbol is BoundMemberSymbol
                    && valueHeads.Contains(member.Location)
                    && !(activeSubjectFields?.Contains(parts[0]) == true))
                {
                    edits.Add((member.Location, parts[0], memberTo));
                }
                return;
            case BoundExpectationItem item:
                if (item.Field is not null)
                    CollectReads(item.Field, hir, activeSubjectFields, getDeclarationSubjectFields, valueHeads, renames, edits);
                if (item.Predicate is not null)
                    CollectReads(item.Predicate, hir, getDeclarationSubjectFields(), getDeclarationSubjectFields, valueHeads, renames, edits);
                return;
        }

        foreach (var child in HirWalk.Children(node))
            CollectReads(child, hir, activeSubjectFields, getDeclarationSubjectFields, valueHeads, renames, edits);
    }

    private static bool IsValue(BoundSymbol? symbol, string name, BoundScope? scope) =>
        symbol is BoundLambdaParameterSymbol or BoundForallBinderSymbol or BoundLocalSymbol or BoundPatternBinderSymbol
        || (symbol is BoundParameterSymbol && scope is not null
            && (scope.Types.ContainsKey(name) || scope.BoundTypes.ContainsKey(name) || scope.Binders.Contains(name)));
}
