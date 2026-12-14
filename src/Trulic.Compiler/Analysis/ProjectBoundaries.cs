using System.IO;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

/// <summary>The project of each module file in an analysis that spans projects (ADR-0050).</summary>
public sealed class ProjectBoundaries
{
    private readonly Dictionary<string, Project> _byFile;

    /// <param name="projects">Every project of the analysis, the project under compile first.</param>
    public ProjectBoundaries(IReadOnlyList<Project> projects)
    {
        Projects = projects;
        _byFile = new Dictionary<string, Project>(ProjectFolders.Comparer);
        foreach (var project in projects)
            foreach (var file in project.Files)
                _byFile[Path.GetFullPath(file)] = project;
    }

    public IReadOnlyList<Project> Projects { get; }

    /// <summary>The project under compile and every project it reaches, or null when it references none.</summary>
    public static ProjectBoundaries? For(TrulicRoot root)
    {
        if (root.References.Count == 0)
            return null;
        static Project Of(TrulicRoot project) => new(
            project.Directory,
            project.Config,
            project.Sources,
            [.. project.References.Where(r => r.Direct).Select(r => r.Project.Directory)]);
        return new ProjectBoundaries([Of(root), .. root.References.Select(r => Of(r.Project))]);
    }

    /// <summary>The boundaries a compile of <paramref name="project"/> draws: it, then every project it reaches.</summary>
    public ProjectBoundaries SeenFrom(Project project)
    {
        var reached = new List<Project> { project };
        for (var i = 0; i < reached.Count; i++)
            foreach (var folder in reached[i].DirectReferences)
                if (Projects.FirstOrDefault(p => ProjectFolders.SamePath(p.Directory, folder)) is { } next && !reached.Contains(next))
                    reached.Add(next);
        return new ProjectBoundaries(reached);
    }

    /// <summary><paramref name="config"/> with the namespace prefix of each referenced project's modules, as
    /// <see cref="TrulicProjectConfig.ReferencePrefixes"/>. A name the compiled project declares keeps its prefix.</summary>
    public TrulicProjectConfig WithReferencePrefixes(
        TrulicProjectConfig? config,
        IReadOnlyList<ModuleSyntax> modules,
        IReadOnlyList<string>? paths,
        IReadOnlyList<string>? resolvedNames = null) =>
        WithReferencePrefixesCore(config, resolvedNames ?? ModuleNamesOf(modules), paths);

    /// <summary><paramref name="config"/> with the namespace prefix of each referenced project's modules, as
    /// <see cref="TrulicProjectConfig.ReferencePrefixes"/>. A name the compiled project declares keeps its prefix.</summary>
    public TrulicProjectConfig WithReferencePrefixes(
        TrulicProjectConfig? config, IReadOnlyList<ModuleDecl> modules, IReadOnlyList<string>? paths) =>
        WithReferencePrefixesCore(config, ModuleNamesOf(modules), paths);

    private TrulicProjectConfig WithReferencePrefixesCore(
        TrulicProjectConfig? config, IReadOnlyList<string> moduleNames, IReadOnlyList<string>? paths)
    {
        var own = new HashSet<string>(StringComparer.Ordinal);
        var prefixes = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (var i = 0; i < moduleNames.Count && paths is not null && i < paths.Count; i++)
        {
            if (ProjectOf(paths[i]) is not { } project)
                continue;
            if (ReferenceEquals(project, Projects[0]))
                own.Add(moduleNames[i]);
            else
                prefixes[moduleNames[i]] = project.Config.NamespacePrefix;
        }
        foreach (var name in own)
            prefixes.Remove(name);
        return (config ?? TrulicProjectConfig.Empty) with { ReferencePrefixes = prefixes };
    }

    /// <summary>The module files of every referenced project.</summary>
    public IEnumerable<string> ReferenceFiles => Projects.Skip(1).SelectMany(p => p.Files);

    /// <summary>The project whose folder holds <paramref name="path"/> most closely, such as an extern's host
    /// implementation file, or null when no project folder holds it.</summary>
    public Project? ProjectAt(string? path)
    {
        if (path is null || !Path.IsPathRooted(path))
            return null;
        return Projects.Where(p => ProjectFolders.IsAtOrBelow(p.Directory, path))
            .OrderByDescending(p => p.Directory.Length).FirstOrDefault();
    }

    public Project? ProjectOf(string? file) =>
        file is not null && _byFile.TryGetValue(Path.GetFullPath(file), out var project) ? project : null;


    /// <summary>One project: its folder, the settings its modules resolve their identity with, its module files,
    /// and the folders of the projects its <c>references</c> name.</summary>
    public sealed record Project(
        string Directory,
        TrulicProjectConfig Config,
        IReadOnlyList<string> Files,
        IReadOnlyList<string> DirectReferences)
    {
        public string Name => Path.GetFileName(Directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        public bool References(Project other) =>
            DirectReferences.Any(folder => ProjectFolders.SamePath(folder, other.Directory));
    }

    /// <summary>The project of each module, by its resolved name.</summary>
    internal IReadOnlyDictionary<string, Project> ByModule(
        IReadOnlyList<ModuleSyntax> modules, IReadOnlyList<string>? paths, IReadOnlyList<string>? resolvedNames = null) =>
        ByModuleCore(resolvedNames ?? ModuleNamesOf(modules), paths);

    /// <summary>The project of each module, by its resolved name.</summary>
    internal IReadOnlyDictionary<string, Project> ByModule(IReadOnlyList<ModuleDecl> modules, IReadOnlyList<string>? paths) =>
        ByModuleCore(ModuleNamesOf(modules), paths);

    private Dictionary<string, Project> ByModuleCore(IReadOnlyList<string> moduleNames, IReadOnlyList<string>? paths)
    {
        var byModule = new Dictionary<string, Project>(StringComparer.Ordinal);
        for (var i = 0; i < moduleNames.Count && paths is not null && i < paths.Count; i++)
            if (ProjectOf(paths[i]) is { } project
                && (!byModule.TryGetValue(moduleNames[i], out var known) || (project == Projects[0] && known != Projects[0])))
                byModule[moduleNames[i]] = project;
        return byModule;
    }

    /// <summary>Each module's identity under its own project's <c>module_names</c>.</summary>
    internal (IReadOnlyList<string> Names, IReadOnlyList<ModuleDiagnostic> Diagnostics) ResolveIdentities(
        IReadOnlyList<ModuleSyntax> modules, IReadOnlyList<string> paths)
    {
        var resolved = new string[modules.Count];
        for (var i = 0; i < modules.Count; i++)
            resolved[i] = modules[i].Name ?? "";
        var diagnostics = new List<ModuleDiagnostic>();
        foreach (var group in Enumerable.Range(0, modules.Count).GroupBy(i => i < paths.Count ? ProjectOf(paths[i]) : null))
        {
            var indices = group.ToList();
            var (names, found) = ModuleIdentityResolver.Resolve(
                [.. indices.Select(i => modules[i])],
                [.. indices.Select(i => i < paths.Count ? paths[i] : "")],
                group.Key?.Config,
                group.Key?.Directory);
            for (var k = 0; k < indices.Count; k++)
                resolved[indices[k]] = names[k];
            diagnostics.AddRange(found);
        }
        return (resolved, diagnostics);
    }

    /// <summary>Each module's identity under its own project's <c>module_names</c>.</summary>
    internal (IReadOnlyList<ModuleDecl> Modules, IReadOnlyList<ModuleDiagnostic> Diagnostics) ResolveIdentities(
        IReadOnlyList<ModuleDecl> modules, IReadOnlyList<string> paths)
    {
        var resolved = modules.ToArray();
        var diagnostics = new List<ModuleDiagnostic>();
        foreach (var group in Enumerable.Range(0, modules.Count).GroupBy(i => i < paths.Count ? ProjectOf(paths[i]) : null))
        {
            var indices = group.ToList();
            var (names, found) = ModuleIdentityResolver.Resolve(
                [.. indices.Select(i => modules[i])],
                [.. indices.Select(i => i < paths.Count ? paths[i] : "")],
                group.Key?.Config,
                group.Key?.Directory);
            for (var k = 0; k < indices.Count; k++)
                resolved[indices[k]] = names[k];
            diagnostics.AddRange(found);
        }
        return (resolved, diagnostics);
    }

    /// <summary>An import of a module whose project is neither the importer's nor one it references directly.</summary>
    internal static IEnumerable<Diagnostic> UnreferencedImports(
        ModuleSyntax module, IReadOnlyDictionary<string, Project> byModule, string? moduleName = null)
    {
        var name = moduleName ?? module.Name ?? "";
        if (!byModule.TryGetValue(name, out var own))
            yield break;
        foreach (var import in module.Imports)
        {
            if (import.ModulePath is not { } path
                || !byModule.TryGetValue(path, out var other)
                || ReferenceEquals(other, own)
                || own.References(other))
                continue;
            yield return new Diagnostic(
                DiagnosticCodes.ImportFromUnreferencedProject,
                $"'{path}' is a module of the project '{other.Name}', which the project '{own.Name}' does not reference",
                DiagnosticSeverity.Error,
                import.Location)
            {
                Help = $"add the folder of '{other.Name}' to 'references' in the trulic.json of '{own.Name}'",
            };
        }
    }

    /// <summary>An import of a module whose project is neither the importer's nor one it references directly.</summary>
    internal static IEnumerable<Diagnostic> UnreferencedImports(
        ModuleDecl module, IReadOnlyDictionary<string, Project> byModule) =>
        module.SyntaxTree is { } tree
        && (tree.Module is null || ReferenceEquals(module.Imports, tree.Module.Imports))
        && ModuleSyntax.Of(tree) is { } syntax
            ? UnreferencedImports(syntax, byModule, module.Name)
            : UnreferencedImportsAst(module, byModule);

    private static IEnumerable<Diagnostic> UnreferencedImportsAst(
        ModuleDecl module, IReadOnlyDictionary<string, Project> byModule)
    {
        if (!byModule.TryGetValue(module.Name, out var own))
            yield break;
        foreach (var import in module.Imports)
        {
            if (!byModule.TryGetValue(import.ModulePath, out var other) || ReferenceEquals(other, own) || own.References(other))
                continue;
            yield return new Diagnostic(
                DiagnosticCodes.ImportFromUnreferencedProject,
                $"'{import.ModulePath}' is a module of the project '{other.Name}', which the project '{own.Name}' does not reference",
                DiagnosticSeverity.Error,
                import.Location)
            {
                Help = $"add the folder of '{other.Name}' to 'references' in the trulic.json of '{own.Name}'",
            };
        }
    }

    private static string[] ModuleNamesOf(IReadOnlyList<ModuleSyntax> modules)
    {
        var names = new string[modules.Count];
        for (var i = 0; i < modules.Count; i++)
            names[i] = modules[i].Name ?? "";
        return names;
    }

    private static string[] ModuleNamesOf(IReadOnlyList<ModuleDecl> modules)
    {
        var names = new string[modules.Count];
        for (var i = 0; i < modules.Count; i++)
            names[i] = modules[i].Name;
        return names;
    }
}
