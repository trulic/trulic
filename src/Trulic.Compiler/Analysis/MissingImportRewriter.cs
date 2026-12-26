using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static class MissingImportRewriter
{
    public sealed record RewriteResult(string Output, int Applied);

    public static IReadOnlyList<RewriteResult> Rewrite(
        IReadOnlyList<string> sources,
        Config.TrulicProjectConfig? config = null,
        IReadOnlyList<string>? paths = null,
        string? configDirectory = null,
        ProjectBoundaries? projects = null,
        AnalysisResult? precomputedAnalysis = null)
    {
        if (sources is null) throw new ArgumentNullException(nameof(sources));
        var initial = precomputedAnalysis;
        var (current, applied) = SourceRewriteSupport.IterateToFixpoint(sources, s =>
        {
            var reused = initial;
            initial = null;
            return Pass(s, config, paths, configDirectory, projects, reused);
        });
        return [.. current.Select((output, i) => new RewriteResult(output, applied[i]))];
    }

    /// <summary>The insertions that import <paramref name="missing"/>: each name joins the first import of
    /// its module that lists names, else a new import line goes after the last import or the module
    /// header.</summary>
    public static IReadOnlyList<TextChange> Plan(string source, IEnumerable<MissingImport> missing)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        if (missing is null) throw new ArgumentNullException(nameof(missing));
        var tree = SyntaxTree.Parse(source);
        if (tree.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            return [];
        return Plan(tree, missing);
    }

    /// <summary>The insertions that import <paramref name="missing"/>, planned on <paramref name="tree"/>, the
    /// parsed source of <paramref name="module"/>. A caller that plans more than one import for the same
    /// source parses it once and gives each plan the same tree.</summary>
    public static IReadOnlyList<TextChange> Plan(SyntaxTree tree, ParsedModule module, IEnumerable<MissingImport> missing)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        return Plan(tree, missing);
    }

    /// <summary>The insertions that import <paramref name="missing"/>, planned directly on <paramref name="tree"/>.</summary>
    public static IReadOnlyList<TextChange> Plan(SyntaxTree tree, IEnumerable<MissingImport> missing)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));
        if (missing is null) throw new ArgumentNullException(nameof(missing));
        if (ModuleSyntax.Of(tree) is not { } syntaxModule)
            return [];

        var moduleImports = syntaxModule.Imports;
        var insertions = new List<TextChange>();
        var lines = new List<string>();
        var requested = missing.ToList();
        // A name a qualifier is written with joins the list of the import that the qualifier spells.
        foreach (var spelled in requested.Where(m => m.Qualifier is not null)
                     .GroupBy(m => (m.Module, m.Qualifier!)).OrderBy(g => g.Key.Module, StringComparer.Ordinal))
        {
            var import = moduleImports.FirstOrDefault(candidate => candidate.ModulePath == spelled.Key.Module
                && candidate.TypeList.Count > 0 && ImportBindings.QualifiersOf(candidate).Contains(spelled.Key.Item2));
            var names = spelled.Select(m => m.Name)
                .Where(name => import is not null && !import.TypeList.Contains(name))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList();
            if (names.Count > 0
                && import!.Node.ChildNode(SyntaxKind.ImportList)?.DescendantTokens()
                    .LastOrDefault(t => t.Kind is TokenKind.TypeIdentifier or TokenKind.Identifier) is { } end)
                insertions.Add(TextChange.Insert(end.Span.End, ", " + string.Join(", ", names)));
        }
        foreach (var target in requested.Where(m => m.Qualifier is null)
                     .GroupBy(m => m.Module, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var imports = moduleImports.Where(import => import.ModulePath == target.Key).ToList();
            var names = target.Select(m => m.Name)
                .Where(name => !imports.Any(import => import.TypeList.Contains(name)))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList();
            if (names.Count == 0)
                continue;
            if (imports.FirstOrDefault(import => import.TypeList.Count > 0) is { } listed
                && listed.Node.ChildNode(SyntaxKind.ImportList)?.DescendantTokens()
                    .LastOrDefault(t => t.Kind is TokenKind.TypeIdentifier or TokenKind.Identifier) is { } last)
                insertions.Add(TextChange.Insert(last.Span.End, ", " + string.Join(", ", names)));
            else
                lines.Add($"import {target.Key} {{ {string.Join(", ", names)} }}");
        }
        var after = moduleImports.Count > 0
            ? moduleImports[moduleImports.Count - 1].Node
            : syntaxModule.Node.ChildNode(SyntaxKind.ModuleHeader);
        if (lines.Count > 0 && after is not null)
        {
            // The new lines go after the comments on the line of the header or the last import. When code
            // follows on this line, the last new line ends before it.
            var newline = tree.Lines.LineBreak;
            var text = newline + (moduleImports.Count > 0 ? "" : newline) + string.Join(newline, lines);
            var end = SyntaxEdits.LineEnd(after);
            insertions.Add(after.LastToken()?.NextToken() is { Kind: not (TokenKind.Newline or TokenKind.Eof) } code
                    && string.IsNullOrWhiteSpace(tree.Text.Substring(end, code.Span.Start - end))
                ? new TextChange(new SourceSpan(end, code.Span.Start - end), text + newline)
                : TextChange.Insert(end, text));
        }
        return insertions;
    }

    private static List<(string Output, int Applied)> Pass(
        IReadOnlyList<string> sources,
        Config.TrulicProjectConfig? config,
        IReadOnlyList<string>? paths,
        string? configDirectory,
        ProjectBoundaries? projects,
        AnalysisResult? precomputedAnalysis)
    {
        AnalysisResult analysis;
        if (precomputedAnalysis is not null)
        {
            analysis = precomputedAnalysis;
        }
        else
        {
            if (SourceRewriteSupport.TryParseAll(sources) is not { } modules)
                return sources.Select(s => (s, 0)).ToList();

            analysis = SemanticAnalyzer.Analyze(modules, config, paths, configDirectory, projects);
        }
        var boundModules = analysis.Hir;
        var (indexOf, shared) = SourceRewriteSupport.BuildUniqueModuleIndex(analysis.Modules);
        // Across projects, an import reaches only the importer's own project and the projects it references.
        var projectOf = projects?.ByModule(analysis.Modules, paths);

        var missing = sources.Select(_ => new List<MissingImport>()).ToList();
        foreach (var (moduleName, diagnostic) in analysis.ModuleDiagnostics)
        {
            if (diagnostic.MissingImport is not { } import
                || moduleName is null || shared.Contains(moduleName)
                || !indexOf.TryGetValue(moduleName, out var index))
                continue;
            missing[index].Add(import);
        }

        var added = Added(boundModules, projectOf, missing);
        return [.. sources.Select((source, i) => Apply(source, Plan(source, added[i])))];
    }

    /// <summary>The imports of <paramref name="missing"/> that each module gets, in the order of
    /// <paramref name="modules"/>. An import stays out when no reference reaches the declaration, or when it closes a
    /// cycle with the imports that the modules have and those added before it.</summary>
    internal static IReadOnlyList<IReadOnlyList<MissingImport>> Added(
        IReadOnlyList<BoundModule> modules, IReadOnlyDictionary<string, ProjectBoundaries.Project>? projectOf,
        IReadOnlyList<IReadOnlyList<MissingImport>> missing)
    {
        var edges = Edges(modules);
        var added = new List<IReadOnlyList<MissingImport>>();
        for (var i = 0; i < modules.Count; i++)
        {
            var from = modules[i].Name;
            added.Add([.. missing[i]
                .Where(import => Importable(modules, projectOf, from, import))
                .OrderBy(import => import.Module, StringComparer.Ordinal)
                .Where(import =>
                {
                    if (Reaches(edges, import.Module, from))
                        return false;
                    edges[from].Add(import.Module);
                    return true;
                })]);
        }
        return added;
    }

    /// <summary>Whether the module <paramref name="from"/> can take <paramref name="import"/>: a reference reaches the
    /// declaration, and the import closes no cycle.</summary>
    internal static bool Allows(
        IReadOnlyList<BoundModule> modules, IReadOnlyDictionary<string, ProjectBoundaries.Project>? projectOf, string from, MissingImport import) =>
        Importable(modules, projectOf, from, import) && !Reaches(Edges(modules), import.Module, from);

    private static bool Importable(
        IReadOnlyList<BoundModule> modules, IReadOnlyDictionary<string, ProjectBoundaries.Project>? projectOf, string from, MissingImport import) =>
        projectOf is null
        || !projectOf.TryGetValue(from, out var own)
        || !projectOf.TryGetValue(import.Module, out var other)
        || ReferenceEquals(own, other)
        || (own.References(other)
            && modules.FirstOrDefault(m => m.Name == import.Module) is { } declaring
            && VisibilityAnalyzer.Exports(declaring.Syntax, import.Name));

    private static Dictionary<string, HashSet<string>> Edges(IReadOnlyList<BoundModule> modules) =>
        modules
            .GroupBy(module => module.Name, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => new HashSet<string>(group.SelectMany(module => module.Imports).Select(import => import.Module), StringComparer.Ordinal),
                StringComparer.Ordinal);

    private static bool Reaches(Dictionary<string, HashSet<string>> edges, string from, string target)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { from };
        var pending = new Stack<string>([from]);
        while (pending.Count > 0)
        {
            var next = pending.Pop();
            if (string.Equals(next, target, StringComparison.Ordinal))
                return true;
            if (edges.TryGetValue(next, out var imports))
                foreach (var import in imports)
                    if (seen.Add(import))
                        pending.Push(import);
        }
        return false;
    }

    private static (string Output, int Applied) Apply(string source, IReadOnlyList<TextChange> insertions) =>
        insertions.Count == 0 ? (source, 0) : (TextChange.Apply(source, insertions), insertions.Count);
}
