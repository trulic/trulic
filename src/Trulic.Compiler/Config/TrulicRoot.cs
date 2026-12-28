using System.IO;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Config;

/// <summary>One <c>trulic.json</c> and what it holds (ADR-0050): a project with its sources and references, or a
/// workspace with its members.</summary>
public sealed class TrulicRoot
{
    private TrulicRoot(
        string directory,
        string configPath,
        TrulicProjectConfig config,
        IReadOnlyList<string> sources,
        IReadOnlyList<Diagnostic> diagnostics)
    {
        Directory = directory;
        ConfigPath = configPath;
        Config = config;
        Sources = sources;
        Diagnostics = diagnostics;
    }

    public string Directory { get; }

    public string ConfigPath { get; }

    /// <summary>The settings in effect: a member's own over its workspace's.</summary>
    public TrulicProjectConfig Config { get; }

    public IReadOnlyList<string> Sources { get; }
    internal IReadOnlyList<string> ReviewFiles { get; private init; } = [];

    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    public TrulicRoot WithDocs(IReadOnlyList<string> formats, string source) =>
        new(Directory, ConfigPath, Config with { Docs = Config.Docs with { Formats = formats, Source = source } }, Sources, Diagnostics)
        {
            WorkspaceConfigPath = WorkspaceConfigPath,
            Members = Members,
            ReviewFiles = ReviewFiles,
            References = References,
            ClaimedSubdirectories = ClaimedSubdirectories,
        };

    public bool IsWorkspace => Config.IsWorkspace;

    /// <summary>The workspace that lists this project as a member, if any.</summary>
    public string? WorkspaceConfigPath { get; private init; }

    /// <summary>A workspace's members, in the order its <c>projects</c> lists them.</summary>
    public IReadOnlyList<TrulicRoot> Members { get; private init; } = [];

    /// <summary>Every project this project reaches through <c>references</c>, each before the projects that
    /// reference it.</summary>
    public IReadOnlyList<TrulicReference> References { get; private init; } = [];

    /// <summary>Full paths of sibling workspace member folders nested below this project's folder.</summary>
    public IReadOnlyList<string> ClaimedSubdirectories { get; private init; } = [];

    public bool HasErrors => Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);

    public static TrulicRoot? Find(string startDirectory)
    {
        var configPath = TrulicProjectConfigLoader.FindConfigFile(startDirectory);
        return configPath is null ? null : Open(configPath);
    }

    public static TrulicRoot Open(string configPath) => Open(configPath, TrulicFiles.Disk);

    /// <summary>Opens <paramref name="configPath"/> with the files <paramref name="files"/> holds, such as the files a
    /// build gives the source generator.</summary>
    public static TrulicRoot Open(string configPath, TrulicFiles files) =>
        new Opener(files).Open(Path.GetFullPath(configPath));

    /// <summary>The settings in effect for the project of <paramref name="configPath"/>: its own over those of the
    /// workspace that lists it, and that workspace's file. Reads no source folder.</summary>
    public static (TrulicProjectConfig Config, IReadOnlyList<Diagnostic> Diagnostics, string? WorkspaceConfigPath) SettingsOf(
        string configPath) =>
        new Opener(TrulicFiles.Disk).Settings(Path.GetFullPath(configPath));

    private sealed class Opener(TrulicFiles files)
    {
        public (TrulicProjectConfig Config, IReadOnlyList<Diagnostic> Diagnostics, string? WorkspaceConfigPath) Settings(
            string configPath)
        {
            var (own, diagnostics) = files.LoadConfig(configPath);
            if (own.IsWorkspace || diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)
                || FindWorkspace(System.IO.Path.GetDirectoryName(configPath)!) is not { } workspace)
                return (own, diagnostics, null);
            var config = TrulicProjectConfigLoader.Inherit(workspace.Config, own);
            return (config, TrulicProjectConfigLoader.ApplyOverrides(diagnostics, config), workspace.Path);
        }

        private readonly Dictionary<string, TrulicRoot> _opened = new(ProjectFolders.Comparer);
        private readonly List<string> _opening = [];

        /// <summary>The workspace a member belongs to: its file, its settings and its members' full paths.</summary>
        private sealed record Workspace(string Path, TrulicProjectConfig Config, IReadOnlyList<string> Members);

        public TrulicRoot Open(string configPath)
        {
            var directory = System.IO.Path.GetDirectoryName(configPath)!;
            var (config, loaderDiagnostics) = files.LoadConfig(configPath);
            if (loaderDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                return new TrulicRoot(directory, configPath, config, [], loaderDiagnostics);
            return config.IsWorkspace
                ? OpenWorkspace(directory, configPath, config, loaderDiagnostics)
                : OpenProject(directory, configPath, config, loaderDiagnostics, FindWorkspace(directory));
        }

        private static List<string> MemberDirectories(string directory, TrulicProjectConfig config) =>
            [.. config.Projects!.Select(folder => ProjectFolders.Resolve(directory, folder)).OfType<string>()];

        private TrulicRoot OpenWorkspace(
            string directory, string configPath, TrulicProjectConfig config, IReadOnlyList<Diagnostic> loaderDiagnostics)
        {
            var diagnostics = loaderDiagnostics.ToList();
            var workspace = new Workspace(configPath, config, MemberDirectories(directory, config));
            var members = new List<TrulicRoot>();
            var claimed = new List<string>();
            foreach (var folder in config.Projects!)
            {
                var memberDirectory = ProjectFolders.Resolve(directory, folder);
                var memberConfig = memberDirectory is null ? null : System.IO.Path.Combine(memberDirectory, TrulicProjectConfigLoader.FileName);
                string? problem = null;
                if (memberDirectory is null)
                    problem = "is not a valid path";
                else if (ProjectFolders.SamePath(directory, memberDirectory) || !ProjectFolders.IsAtOrBelow(directory, memberDirectory))
                    problem = "is not below the workspace folder";
                else if (!files.ConfigExists(memberConfig!))
                    problem = "holds no trulic.json";
                else if (claimed.Any(other => ProjectFolders.SamePath(other, memberDirectory)))
                    problem = "names the folder of another member";
                if (problem is not null)
                {
                    diagnostics.Add(Error(DiagnosticCodes.ConfigInvalidProjects,
                        $"The member '{folder}' in '{configPath}' {problem}. A member is a folder below the workspace with a trulic.json of its own."));
                    continue;
                }
                claimed.Add(memberDirectory!);
                var (memberOwn, memberDiagnostics) = files.LoadConfig(memberConfig!);
                if (memberOwn.IsWorkspace)
                {
                    diagnostics.Add(Error(DiagnosticCodes.ConfigInvalidProjects,
                        $"The member '{folder}' in '{configPath}' is a workspace itself. A workspace lists projects, not other workspaces."));
                    continue;
                }
                members.Add(OpenProject(memberDirectory!, memberConfig!, memberOwn, memberDiagnostics, workspace));
            }

            var scan = TrulicSources.Scan(directory, config.Exclude, configPath, claimed, workspace: true, files);
            diagnostics.AddRange(scan.Diagnostics);
            foreach (var stray in scan.Sources)
            {
                diagnostics.Add(Error(DiagnosticCodes.SourceOutsideWorkspaceMember,
                    $"'{TrulicSources.RelativeToRoot(directory, stray)}' is under the workspace '{configPath}' but in no member. A workspace owns no module: move the file into a member, list its folder in 'projects', or exclude it."));
            }
            return new TrulicRoot(directory, configPath, config, [], diagnostics) { Members = members };
        }

        private TrulicRoot OpenProject(
            string directory,
            string configPath,
            TrulicProjectConfig own,
            IReadOnlyList<Diagnostic> loaderDiagnostics,
            Workspace? workspace)
        {
            // A reference through a folder link opens a member outside its workspace; the workspace that lists it
            // opens it again, with the workspace's settings.
            if (_opened.TryGetValue(files.Canonical(configPath), out var known)
                && (workspace is null || known.WorkspaceConfigPath is not null))
                return known;
            var config = workspace is not null ? TrulicProjectConfigLoader.Inherit(workspace.Config, own) : own;
            // A member's own file decided its warnings' severities; the settings in effect decide them now.
            var diagnostics = workspace is null
                ? loaderDiagnostics.ToList()
                : TrulicProjectConfigLoader.ApplyOverrides(loaderDiagnostics, config).ToList();
            if (diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                return new TrulicRoot(directory, configPath, config, [], diagnostics) { WorkspaceConfigPath = workspace?.Path };

            _opening.Add(files.Canonical(configPath));
            var references = OpenReferences(directory, configPath, config, diagnostics);
            _opening.RemoveAt(_opening.Count - 1);

            // Members below this one belong to their own projects.
            var claimed = workspace?.Members
                .Where(member => !ProjectFolders.SamePath(member, directory) && ProjectFolders.IsAtOrBelow(directory, member))
                .ToList();
            var scan = TrulicSources.Scan(directory, config.Exclude, configPath, claimed, files: files);
            diagnostics.AddRange(scan.Diagnostics);
            var sources = scan.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) ? [] : scan.Sources;
            if (scan.Sources.Count == 0 && !scan.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            {
                diagnostics.Add(Error(DiagnosticCodes.ConfigNoSources,
                    $"The root '{directory}' holds no .trulic file. Add a module under it, or check the exclude globs in '{configPath}'."));
            }
            var root = new TrulicRoot(directory, configPath, config, sources, diagnostics)
            {
                WorkspaceConfigPath = workspace?.Path,
                References = references,
                ClaimedSubdirectories = claimed ?? [],
                ReviewFiles = scan.ReviewFiles,
            };
            _opened[files.Canonical(configPath)] = root;
            return root;
        }

        private List<TrulicReference> OpenReferences(
            string directory, string configPath, TrulicProjectConfig config, List<Diagnostic> diagnostics)
        {
            var reached = new List<TrulicReference>();
            void Reach(TrulicRoot project, bool direct)
            {
                var at = reached.FindIndex(r => ProjectFolders.SamePath(r.Project.ConfigPath, project.ConfigPath));
                if (at >= 0)
                {
                    if (direct && !reached[at].Direct)
                        reached[at] = reached[at] with { Direct = true };
                    return;
                }
                foreach (var further in project.References)
                    Reach(further.Project, direct: false);
                reached.Add(new TrulicReference(project, direct));
            }

            foreach (var folder in config.References)
            {
                var target = ProjectFolders.Resolve(directory, folder);
                var targetConfig = target is null ? null : System.IO.Path.Combine(target, TrulicProjectConfigLoader.FileName);
                string? problem = null;
                if (target is null)
                    problem = "is not a valid path";
                else if (ProjectFolders.SamePath(target, directory))
                    problem = "is this project's own folder";
                else if (!files.ConfigExists(targetConfig!))
                    problem = files.MissingReferenceConfig(target!);
                if (problem is not null)
                {
                    diagnostics.Add(Error(DiagnosticCodes.ConfigInvalidReference,
                        $"The reference '{folder}' in '{configPath}' {problem}. A reference is the folder of another project."));
                    continue;
                }
                // A folder link names one project by two paths, so the cycle check reads where each path leads.
                var cycleStart = _opening.FindIndex(p => ProjectFolders.SamePath(p, files.Canonical(targetConfig!)));
                if (cycleStart >= 0)
                {
                    var cycle = _opening.Skip(cycleStart).Append(files.Canonical(targetConfig!)).Select(p => System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(p)));
                    diagnostics.Add(Error(DiagnosticCodes.ConfigReferenceCycle,
                        $"The reference '{folder}' in '{configPath}' closes a cycle: {string.Join(" -> ", cycle)}. References must not form a cycle."));
                    continue;
                }

                var project = _opened.TryGetValue(files.Canonical(targetConfig!), out var opened) ? opened : Open(targetConfig!);
                if (project.IsWorkspace)
                {
                    diagnostics.Add(Error(DiagnosticCodes.ConfigInvalidReference,
                        $"The reference '{folder}' in '{configPath}' is a workspace. Reference one of its members instead."));
                    continue;
                }
                var errors = project.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
                if (errors.FirstOrDefault(e => e.Code == DiagnosticCodes.ConfigReferenceCycle) is { } cycleError)
                {
                    diagnostics.Add(cycleError);
                    continue;
                }
                if (errors.Count > 0)
                {
                    diagnostics.Add(Error(DiagnosticCodes.ConfigInvalidReference,
                        $"The reference '{folder}' in '{configPath}' cannot be read: {errors[0].Message}"));
                    continue;
                }
                Reach(project, direct: true);
            }
            return reached;
        }

        /// <summary>The nearest workspace above <paramref name="projectDirectory"/>, when it lists the project. A
        /// workspace names its members, so the walk passes a checkout boundary (a member that is a repository of
        /// its own) and other projects' folders (a member inside another member).</summary>
        private Workspace? FindWorkspace(string projectDirectory)
        {
            for (var dir = System.IO.Path.GetDirectoryName(projectDirectory); dir is not null; dir = System.IO.Path.GetDirectoryName(dir))
            {
                var candidate = System.IO.Path.Combine(dir, TrulicProjectConfigLoader.FileName);
                if (!files.ConfigExists(candidate))
                    continue;
                var (config, diagnostics) = files.LoadConfig(candidate);
                if (!config.IsWorkspace || diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                    continue;
                var members = MemberDirectories(dir, config);
                return members.Any(member => ProjectFolders.SamePath(member, projectDirectory))
                    ? new Workspace(candidate, config, members)
                    : null;
            }
            return null;
        }
    }

    private static Diagnostic Error(string code, string message) =>
        new(code, message, DiagnosticSeverity.Error, new SourceLocation(0, 0));
}

/// <summary>A project another project reaches through <c>references</c>; <see cref="Direct"/> when its own
/// <c>references</c> list names it, so its modules can import from it.</summary>
public sealed record TrulicReference(TrulicRoot Project, bool Direct);
