using System.IO;
using Trulic.Compiler.Config;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Lsp.Refactoring;
using Trulic.Compiler.Syntax;
// The workspace gives Ast modules to SymbolGraph, completion and the verification coordinators (phase 3 of #1651).

namespace Trulic.Lsp;

public sealed class TrulicWorkspace
{
    private readonly Dictionary<string, DocumentState> _documents = new();

    private readonly object _gate = new();

    /// <summary>The text the client sent last for each open document. The sync handler delays analysis, so a request
    /// that needs only the text reads it here, also while an analysis holds the gate.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, LatestText> _latest =
        new(StringComparer.Ordinal);

    public string? RootPath { get; private set; }

    public string? WorkspaceFolder { get; set; }

    private Trulic.Compiler.Config.TrulicProjectConfig? _projectConfig;

    public Trulic.Compiler.Config.TrulicProjectConfig? ProjectConfig
    {
        get
        {
            lock (_gate)
            {
                return _projectConfig;
            }
        }
        set
        {
            lock (_gate)
            {
                _projectConfig = value;
                if (_documents.Count > 0)
                    ReanalyzeAll();
            }
        }
    }

    public IReadOnlyList<Trulic.Compiler.Config.SourceGlob> Exclude { get; private set; } = [];

    public IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> InitializeRoot(
        string rootPath,
        IReadOnlyList<Trulic.Compiler.Config.SourceGlob>? exclude = null,
        string? configPath = null)
    {
        lock (_gate)
        {
            _symbolGraph = null;
            _projects = null;
            _incrementalBaseline = null;
            _projectRunCache.Clear();
            _ownedHostChecks.Clear();
            _referenceFailures.Clear();
            _admitted.Clear();
            RootPath = Path.GetFullPath(rootPath);
            Exclude = exclude ?? [];

            var scan = Directory.Exists(RootPath)
                ? Trulic.Compiler.Config.TrulicSources.Scan(RootPath, Exclude, configPath)
                : new Trulic.Compiler.Config.SourceScan([], []);

            LoadSources(scan.Sources);
            ReanalyzeAll();
            return scan.Diagnostics;
        }
    }

    /// <summary>Holds the projects <paramref name="root"/> opens (ADR-0050): a workspace's members, or one project,
    /// each with the projects it references. Returns the diagnostics of each <c>trulic.json</c> it reports on.</summary>
    public IReadOnlyList<(string ConfigPath, IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> Diagnostics)> InitializeProjects(
        TrulicRoot root)
    {
        lock (_gate)
        {
            _symbolGraph = null;
            _incrementalBaseline = null;
            _projectRunCache.Clear();
            _ownedHostChecks.Clear();
            RootPath = root.Directory;
            Exclude = root.Config.Exclude;
            _projectConfig = root.Config;
            IReadOnlyList<TrulicRoot> owned = root.IsWorkspace ? root.Members : [root];
            var all = new List<TrulicRoot>();
            foreach (var project in owned.Concat(owned.SelectMany(o => o.References.Select(r => r.Project))))
                if (!all.Any(known => ProjectFolders.SamePath(known.Directory, project.Directory)))
                    all.Add(project);
            // The folders of the members of each workspace the projects belong to: a file in one belongs to it.
            var claimed = new List<string>();
            foreach (var workspacePath in all.Select(p => p.WorkspaceConfigPath).OfType<string>().Distinct(ProjectFolders.Comparer))
            {
                var (workspace, _) = TrulicProjectConfigLoader.Load(workspacePath);
                claimed.AddRange((workspace.Projects ?? [])
                    .Select(folder => ProjectFolders.Resolve(Path.GetDirectoryName(workspacePath)!, folder)).OfType<string>());
            }
            _projects = new ProjectSet(owned, all, claimed);
            _referenceFailures.Clear();
            _admitted.Clear();
            LoadSources(all.SelectMany(p => p.Sources));
            ReanalyzeAll();
            return [(root.ConfigPath, root.Diagnostics), .. root.Members.Select(m => (m.ConfigPath, m.Diagnostics))];
        }
    }

    private void LoadSources(IEnumerable<string> files)
    {
        {
            var sources = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in files)
            {
                string content;
                try
                {
                    content = File.ReadAllText(file);
                }
                catch (IOException)
                {
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }

                var uri = PathToUri(file);
                sources.Add(uri);

                // Don't clobber a document the editor already has open
                if (_documents.TryGetValue(uri, out var existing) && existing.IsOpen)
                    continue;

                _documents[uri] = ParseAndAnalyze(uri, content, isOpen: false, version: null, diskContent: content);
            }

            foreach (var uri in _documents.Where(d => !d.Value.IsOpen && !sources.Contains(d.Key)).Select(d => d.Key).ToList())
                _documents.Remove(uri);
        }
    }

    /// <summary>Projects that need membership, reference boundaries or paths for folder-derived module names.</summary>
    private ProjectSet? _projects;

    /// <param name="Owned">The projects whose modules the server reports on: a workspace's members, or the one
    /// project.</param>
    /// <param name="All">The owned projects and every project they reference.</param>
    /// <param name="Claimed">The folders of every member of the workspaces these projects belong to.</param>
    private sealed record ProjectSet(IReadOnlyList<TrulicRoot> Owned, IReadOnlyList<TrulicRoot> All, IReadOnlyList<string> Claimed)
    {
        /// <summary>The project whose folder holds <paramref name="path"/> most closely, or null when that folder is
        /// a project the server does not hold.</summary>
        public TrulicRoot? ProjectAt(string path)
        {
            var nearest = All.Select(p => p.Directory).Concat(Claimed)
                .Where(folder => ProjectFolders.IsAtOrBelow(folder, path))
                .OrderByDescending(folder => folder.Length).FirstOrDefault();
            return nearest is null ? null : All.FirstOrDefault(p => ProjectFolders.SamePath(p.Directory, nearest));
        }

        public TrulicRoot Same(TrulicRoot project) =>
            All.FirstOrDefault(p => ProjectFolders.SamePath(p.Directory, project.Directory)) ?? project;

        public bool Owns(TrulicRoot project) => Owned.Any(p => ProjectFolders.SamePath(p.Directory, project.Directory));
    }

    /// <summary>Test seam: runs after a read of the document <c>uri</c> returns, outside the lock, so a test can change
    /// the document between two reads of one request.</summary>
    internal Action<string>? AfterRead { get; set; }

    /// <summary>Runs <paramref name="read"/> under the lock, then <see cref="AfterRead"/> for <paramref name="uri"/>.
    /// </summary>
    private T Read<T>(string uri, Func<T> read)
    {
        T value;
        lock (_gate)
        {
            value = read();
        }
        AfterRead?.Invoke(uri);
        return value;
    }

    /// <summary>True when <paramref name="uri"/> is a module of a referenced project: the server reads it to resolve
    /// names and reports, verifies and measures none of it.</summary>
    public bool IsReadOnly(string uri)
    {
        // It reads the projects, not the document, so it is no read of the test seam.
        lock (_gate)
        {
            return IsReadOnlyLocked(uri);
        }
    }

    /// <summary>True when the server analyzes each project with its module paths.</summary>
    public bool HoldsProjects
    {
        get
        {
            lock (_gate)
            {
                return _projects is not null;
            }
        }
    }

    /// <summary>The first error of a project that owns one of <paramref name="uris"/>: in its <c>trulic.json</c>
    /// or in any of its modules. It stops a live run of the project's rows as it stops <c>trulic compile</c>; null
    /// when the server holds no projects.</summary>
    public Diagnostic? ProjectBlocker(IReadOnlyList<string> uris)
    {
        lock (_gate)
        {
            if (_projects is not { } set)
                return null;
            var projects = uris.Select(UriToPath).OfType<string>()
                .Select(path => set.ProjectAt(path)).OfType<TrulicRoot>()
                .Where(set.Owns).Distinct().ToList();
            foreach (var project in projects)
            {
                if (TrulicProjectConfigLoader.ApplyOverrides(project.Diagnostics, project.Config)
                        .FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } configError)
                    return configError;
                foreach (var (uri, state) in _documents)
                {
                    if (UriToPath(uri) is not { } path || !ReferenceEquals(set.ProjectAt(path), project) || !Admits(project, path))
                        continue;
                    if (TrulicProjectConfigLoader.ApplyOverrides(state.Diagnostics, project.Config)
                            .FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } error)
                        return error;
                }
            }
            return null;
        }
    }

    /// <summary>True when the server measures <paramref name="uri"/>: a source of a project it owns, or any file
    /// when it holds no projects.</summary>
    public bool IsMeasured(string uri)
    {
        lock (_gate)
        {
            if (_projects is not { } set)
                return true;
            return UriToPath(uri) is { } path && set.ProjectAt(path) is { } project && set.Owns(project) && Admits(project, path);
        }
    }

    /// <summary>The <c>trulic.json</c> files the server last published findings for.</summary>
    public IReadOnlyList<string> PublishedConfigUris { get; set; } = [];

    /// <summary>Whether <paramref name="path"/> is a source of <paramref name="project"/> by the CLI's rules.</summary>
    private bool Admits(TrulicRoot project, string path)
    {
        if (_admitted.TryGetValue(path, out var known))
            return known;
        var relative = TrulicSources.RelativeToRoot(project.Directory, path);
        var admitted = relative is not null && TrulicSources.IsSource(
            relative, project.Config.Exclude, config => File.Exists(Path.Combine(project.Directory, config)));
        _admitted[path] = admitted;
        return admitted;
    }

    /// <summary>Each path's answer from <see cref="Admits"/>; the projects opening again clears it.</summary>
    private readonly Dictionary<string, bool> _admitted = new(ProjectFolders.Comparer);

    /// <summary>Checks the references again, after a host implementation file changed.</summary>
    public void InvalidateReferenceChecks()
    {
        lock (_gate)
        {
            if (_projects is null || (_referenceFailures.Count == 0 && _ownedHostChecks.Count == 0))
                return;
            _referenceFailures.Clear();
            _ownedHostChecks.Clear();
            ReanalyzeAll();
        }
    }

    /// <summary>The documents whose analysis findings changed since the last call.</summary>
    public IReadOnlyList<string> TakeChangedDiagnostics()
    {
        lock (_gate)
        {
            var changed = _changedDiagnostics.ToList();
            _changedDiagnostics.Clear();
            return changed;
        }
    }

    private readonly HashSet<string> _changedDiagnostics = new(StringComparer.Ordinal);

    /// <summary>The settings in effect for <paramref name="uri"/>: those of the project that holds it.</summary>
    public TrulicProjectConfig? ConfigFor(string uri)
    {
        lock (_gate)
        {
            return ConfigForLocked(uri);
        }
    }

    private TrulicProjectConfig? ConfigForLocked(string uri) =>
        _projects is { } set && UriToPath(uri) is { } path && set.ProjectAt(path) is { } project
            ? project.Config
            : _projectConfig;

    public bool IsSourcePath(string path)
    {
        lock (_gate)
        {
            if (_projects is { } set)
                return set.ProjectAt(Path.GetFullPath(path)) is { } project && Admits(project, Path.GetFullPath(path));
            if (RootPath is null)
                return true;
            var relative = Trulic.Compiler.Config.TrulicSources.RelativeToRoot(RootPath, path);
            return relative is not null && Trulic.Compiler.Config.TrulicSources.IsSource(relative, Exclude);
        }
    }

    public void LoadDiskDocument(string uri, string content)
    {
        lock (_gate)
        {
            _symbolGraph = null;
            // Don't clobber a document the editor already has open
            if (_documents.TryGetValue(uri, out var existing) && existing.IsOpen)
                return;

            _documents[uri] = ParseAndAnalyze(uri, content, isOpen: false, version: null, diskContent: content);
            ReanalyzeAll();
        }
    }

    public bool IsOpenDocument(string uri)
    {
        lock (_gate)
        {
            return _documents.TryGetValue(uri, out var state) && state.IsOpen;
        }
    }

    public bool IsInWorkspaceRoot(string uri)
    {
        lock (_gate)
        {
            if (RootPath is null)
                return false;

            var path = UriToPath(uri);
            if (path is null)
                return false;

            if (_projects is { } set && set.ProjectAt(path) is { } project && !set.Owns(project))
                return false;
            var root = Path.TrimEndingDirectorySeparator(RootPath) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(path).StartsWith(root, PathComparison.ForPaths);
        }
    }

    public int? GetDocumentVersion(string uri) =>
        Read(uri, () => _documents.TryGetValue(uri, out var state) ? state.Version : null);

    public IReadOnlyList<string> GetAllDocumentUris()
    {
        lock (_gate)
        {
            return _documents.Keys.ToList();
        }
    }

    public static string? UriToPath(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || !parsed.IsFile)
            return null;

        return Path.GetFullPath(parsed.LocalPath);
    }

    public static string PathToUri(string path) =>
        OmniSharp.Extensions.LanguageServer.Protocol.DocumentUri.From(Path.GetFullPath(path)).ToString();

    /// <summary>Records <paramref name="content"/> as the client's text of <paramref name="uri"/>, unless the workspace
    /// already holds a later version.</summary>
    public void ReceiveText(string uri, string content, int? version) =>
        _latest.AddOrUpdate(
            uri,
            new LatestText(content, version),
            (_, held) => version is null || held.Version is null || version >= held.Version ? new LatestText(content, version) : held);

    /// <summary>The version of the text the client sent last for <paramref name="uri"/>, read without the hook of a
    /// document read, so a request can compare it with the snapshot it reads next.</summary>
    internal int? LatestVersion(string uri) => _latest.TryGetValue(uri, out var held) ? held.Version : null;

    /// <summary>The text the client sent last for the open document <paramref name="uri"/>, or null when it is not
    /// open. It runs <see cref="AfterRead"/> as a read of the document does.</summary>
    public LatestText? Latest(string uri)
    {
        var latest = _latest.TryGetValue(uri, out var held) ? held : null;
        AfterRead?.Invoke(uri);
        return latest;
    }

    /// <summary>A copy of this workspace, with its documents and their analysis at one moment.</summary>
    internal TrulicWorkspace Copy()
    {
        lock (_gate)
        {
            var copy = new TrulicWorkspace
            {
                RootPath = RootPath, WorkspaceFolder = WorkspaceFolder, Exclude = Exclude,
                _projectConfig = _projectConfig, _projects = _projects, _incrementalBaseline = _incrementalBaseline,
            };
            foreach (var (folder, run) in _projectRunCache)
                copy._projectRunCache[folder] = run;
            foreach (var (uri, state) in _documents)
                copy._documents[uri] = state;
            return copy;
        }
    }

    /// <summary>Gives each document of <paramref name="texts"/> its text, and each document of <paramref name="moved"/>
    /// its new URI, then analyzes once.</summary>
    internal void Replace(IReadOnlyDictionary<string, string> texts, IReadOnlyDictionary<string, string> moved)
    {
        lock (_gate)
        {
            _symbolGraph = null;
            var documents = _documents.ToList();
            _documents.Clear();
            foreach (var (uri, state) in documents)
            {
                var place = moved.GetValueOrDefault(uri, uri);
                _documents[place] = texts.TryGetValue(uri, out var text) || place != uri
                    ? ParseAndAnalyze(place, text ?? state.Content, state.IsOpen, state.Version, state.DiskContent)
                    : state;
            }
            foreach (var (uri, text) in texts)
                if (!documents.Any(document => document.Key == uri))
                    _documents[uri] = ParseAndAnalyze(uri, text, isOpen: true, version: null, diskContent: null);
            ReanalyzeAll();
        }
    }

    public void OpenDocument(string uri, string content, int? version = null)
    {
        ReceiveText(uri, content, version);
        lock (_gate)
        {
            _symbolGraph = null;
            var diskContent = _documents.TryGetValue(uri, out var existing) ? existing.DiskContent : null;

            _documents[uri] = ParseAndAnalyze(uri, content, isOpen: true, version, diskContent);
            ReanalyzeAll();
        }
    }

    public void UpdateDocument(string uri, string content, int? version = null)
    {
        ReceiveText(uri, content, version);
        lock (_gate)
        {
            _symbolGraph = null;
            var diskContent = _documents.TryGetValue(uri, out var existing) ? existing.DiskContent : null;

            _documents[uri] = ParseAndAnalyze(uri, content, isOpen: true, version, diskContent);
            ReanalyzeAll();
        }
    }

    public void MarkDocumentSaved(string uri)
    {
        lock (_gate)
        {
            if (_documents.TryGetValue(uri, out var state) && state.IsOpen)
                _documents[uri] = state with { DiskContent = state.Content };
        }
    }

    public void DeleteDocument(string uri)
    {
        lock (_gate)
        {
            _symbolGraph = null;
            if (_documents.TryGetValue(uri, out var state) && state.IsOpen)
            {
                _documents[uri] = state with { DiskContent = null };
            }
            else
            {
                _documents.Remove(uri);
            }

            if (_documents.Count > 0)
                ReanalyzeAll();
        }
    }

    public void CloseDocument(string uri)
    {
        _latest.TryRemove(uri, out _);
        lock (_gate)
        {
            _symbolGraph = null;
            if (_documents.TryGetValue(uri, out var state) && state.DiskContent is not null)
            {
                _documents[uri] = ParseAndAnalyze(
                    uri, state.DiskContent, isOpen: false, version: null, diskContent: state.DiskContent);
            }
            else
            {
                _documents.Remove(uri);
            }

            if (_documents.Count > 0)
                ReanalyzeAll();
        }
    }

    public IReadOnlyList<Diagnostic> GetDiagnostics(string uri)
    {
        lock (_gate)
        {
            return _documents.TryGetValue(uri, out var state) ? state.Diagnostics : [];
        }
    }

    public ParsedModule? GetDocumentModule(string uri) =>
        Read(uri, () => _documents.TryGetValue(uri, out var state) ? state.Module : null);

    /// <summary>The parsed module of the document, or null when it does not parse.</summary>
    public SourceModule? GetDocumentSource(string uri) =>
        Read(uri, () => _documents.TryGetValue(uri, out var state) ? state.Source : null);

    internal (string Source, ParsedModule Module, IReadOnlyList<PreconditionRewrite> Rewrites)? PreconditionsOf(string uri) =>
        Read<(string, ParsedModule, IReadOnlyList<PreconditionRewrite>)?>(uri, () => _documents.TryGetValue(uri, out var state) && state.Module is { } module
            ? (state.Content, module, state.PreconditionRewrites)
            : null);

    public SymbolTable? GetSymbolTable(string uri) =>
        Read(uri, () => _documents.TryGetValue(uri, out var state) ? state.SymbolTable : null);

    public IReadOnlyList<Token> GetTokens(string uri) =>
        Read(uri, () => _documents.TryGetValue(uri, out var state) ? state.Tokens : []);

    /// <summary>True when the tree of the document's current version is built.</summary>
    internal bool HasSyntaxTree(string uri)
    {
        lock (_gate)
        {
            return _documents.TryGetValue(uri, out var state) && state.HasSyntaxTree;
        }
    }

    /// <summary>The lossless tree of the document's current version, built on the first call for that version
    /// and the same instance after it. The tree keeps no module: a planner finds a node from an <c>Ast/</c>
    /// location (<see cref="SyntaxTree.FindNode"/>, <see cref="SyntaxTree.FindToken(SourceLocation)"/>), not
    /// through the module's identity.</summary>
    internal SyntaxTree? GetSyntaxTree(string uri) => Read(uri, () => _documents.GetValueOrDefault(uri))?.SyntaxTree;

    /// <summary>The tree of the document's current version when that version's text is
    /// <paramref name="content"/>, else null. The text is compared before the tree is built, so a request
    /// that read an older version builds no tree for the newer one.</summary>
    internal SyntaxTree? GetSyntaxTree(string uri, string content) =>
        Read(uri, () => _documents.GetValueOrDefault(uri)) is { } state && string.Equals(state.Content, content, StringComparison.Ordinal)
            ? state.SyntaxTree
            : null;

    public string? GetDocumentContent(string uri) =>
        Read(uri, () => _documents.TryGetValue(uri, out var state) ? state.Content : null);

    public IReadOnlyList<ParsedModule> GetAllModules() =>
        Read("", () => _documents.Values
            .Where(s => s.Module is not null)
            .Select(s => s.Module!)
            .ToList());

    /// <summary>The parsed module of each document that parses.</summary>
    public IReadOnlyList<SourceModule> GetAllSources() =>
        Read("", () => _documents.Values
            .Where(s => s.Source is not null)
            .Select(s => s.Source!)
            .ToList());

    public SymbolGraph GetSymbolGraph()
    {
        lock (_gate)
        {
            return _symbolGraph ??= SymbolGraph.Build(this);
        }
    }

    internal (DecisionIndex Index, string? Project) DecisionsFor(string uri)
    {
        lock (_gate)
            return (_documents[uri].Decisions, _projects is null ? null : _scopeByUri.GetValueOrDefault(uri)?.Key);
    }

    internal bool ProjectParses(string uri)
    {
        lock (_gate)
            return _projects is null ? _documents.Values.All(s => s.Module is not null)
                : _scopeByUri.TryGetValue(uri, out var scope) && _projectRunCache.TryGetValue(scope.Key, out var run)
                    && run.Complete;
    }

    internal SymbolKey ModuleSymbol(string uri, string? import = null)
    {
        lock (_gate)
        {
            var state = _documents[uri];
            if (_projects is not null && state.Hir is { } hir)
            {
                for (var i = 0; i < state.Run.Count && i < hir.Modules.Count; i++)
                {
                    if (import is null ? i != hir.Index : hir.Modules[i].Name != import)
                        continue;
                    var item = state.Run[i];
                    return SymbolKey.ForModule(hir.Modules[i].Name, item.Source.Name, _scopeByUri.GetValueOrDefault(item.Uri)?.Key);
                }
            }
            return new SymbolKey(SymbolKind.Module, "", "", import ?? state.Module!.Name);
        }
    }

    private SymbolGraph? _symbolGraph;

    public IReadOnlyList<ParsedModule> GetAnalyzedModules()
    {
        lock (_gate)
        {
            return _analyzedModules;
        }
    }

    /// <summary>The analyzed modules of the project that owns <paramref name="moduleName"/> and of the projects it
    /// references, as <c>trulic compile</c> in that project's folder analyzes them (ADR-0050), so a hash the build
    /// recorded for the project compares with the editor's. All analyzed modules when the server holds one system.
    /// </summary>
    public IReadOnlyList<ParsedModule> GetAnalyzedScope(string moduleName)
    {
        lock (_gate)
        {
            return _projectScopes.TryGetValue(moduleName, out var scope) ? scope.Modules : _analyzedModules;
        }
    }

    /// <summary>The modules one project's analysis read, with their URIs: the project's own modules and those of the
    /// projects it references (ADR-0050). <paramref name="Key"/> names the project's folder, <paramref name="Config"/>
    /// holds its settings in effect, and <paramref name="Owned"/> names its own modules.</summary>
    internal sealed record AnalysisScope(
        string Key,
        Trulic.Compiler.Config.TrulicProjectConfig? Config,
        IReadOnlyList<ParsedModule> Modules,
        IReadOnlyList<string> Uris,
        IReadOnlySet<string> Owned);

    /// <summary>The scope of each owned project, in the order of its folder; empty when the server holds one system.
    /// </summary>
    internal IReadOnlyList<AnalysisScope> GetProjectScopes()
    {
        lock (_gate)
        {
            return DistinctScopes(_projectScopes);
        }
    }

    internal static IReadOnlyList<AnalysisScope> DistinctScopes(IReadOnlyDictionary<string, AnalysisScope> byModule) =>
        [.. byModule.Values.DistinctBy(scope => scope.Key, StringComparer.Ordinal).OrderBy(scope => scope.Key, StringComparer.Ordinal)];

    private IReadOnlyList<ParsedModule> _analyzedModules = [];
    private IncrementalBaseline? _incrementalBaseline;

    private sealed record IncrementalBaseline(
        bool Complete,
        ParsedModule[] Modules,
        string[] Uris,
        TrulicProjectConfig? Config,
        IncrementalAnalysis Scope,
        IReadOnlyList<BoundModule> Hir,
        Dictionary<string, SymbolTable> Tables,
        IReadOnlyList<ModuleDiagnostic> ModuleDiagnostics);

    private sealed class SingleReplacedBoundList(
        IReadOnlyList<BoundModule> baseline,
        int replacedIndex,
        Func<BoundModule> buildReplaced) : IReadOnlyList<BoundModule>
    {
        private BoundModule? _replaced;

        public int Count => baseline.Count;

        public BoundModule this[int index] => index == replacedIndex ? GetReplaced() : baseline[index];

        private BoundModule GetReplaced()
        {
            if (System.Threading.Volatile.Read(ref _replaced) is { } existing)
                return existing;
            var built = buildReplaced();
            return System.Threading.Interlocked.CompareExchange(ref _replaced, built, null) ?? built;
        }

        public IEnumerator<BoundModule> GetEnumerator()
        {
            for (var i = 0; i < Count; i++)
                yield return this[i];
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
    private Dictionary<string, AnalysisScope> _projectScopes = new(StringComparer.Ordinal);
    private IReadOnlyList<string> _analyzedUris = [];
    private IReadOnlyDictionary<string, SourceModule> _analyzedSources = new Dictionary<string, SourceModule>(StringComparer.Ordinal);
    private IReadOnlySet<string> _readOnlyUris = new HashSet<string>(StringComparer.Ordinal);

    internal sealed record WorkspaceAnalysisSnapshot(
        string? RootPath,
        Trulic.Compiler.Config.TrulicProjectConfig? ProjectConfig,
        IReadOnlyList<ParsedModule> AnalyzedModules,
        IReadOnlyList<string> ModuleUris,
        IReadOnlyDictionary<string, IReadOnlyList<Diagnostic>> DiagnosticsByUri)
    {
        /// <summary>The module files of referenced projects, which the server reads and does not measure.</summary>
        public IReadOnlySet<string> ReadOnlyUris { get; init; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>The parse each analyzed module came from, by URI: the text a mutation variant edits.</summary>
        public IReadOnlyDictionary<string, SourceModule> Sources { get; init; } =
            new Dictionary<string, SourceModule>(StringComparer.Ordinal);

        /// <summary>The scope of each module an owned project analyzed, by module name.</summary>
        public IReadOnlyDictionary<string, AnalysisScope> ProjectScopes { get; init; } =
            new Dictionary<string, AnalysisScope>(StringComparer.Ordinal);

        private AnalysisScope? _whole;
        private IReadOnlyList<AnalysisScope>? _distinct;

        /// <summary>The modules <c>trulic compile</c> measures <paramref name="moduleName"/> with: those of its
        /// project's analysis, or every analyzed module when the server holds one system or no project owns it.
        /// </summary>
        public AnalysisScope ScopeOf(string? moduleName) =>
            moduleName is not null && ProjectScopes.TryGetValue(moduleName, out var scope)
                ? scope
                : _whole ??= new AnalysisScope(
                    "", ProjectConfig, AnalyzedModules, ModuleUris,
                    AnalyzedModules.Select(m => m.Name).Where(name => !ProjectScopes.ContainsKey(name)).ToHashSet(StringComparer.Ordinal));

        /// <summary>Each scope once: every owned project's, then the whole analysis for the modules no project owns
        /// (all of them when the server holds one system).</summary>
        public IReadOnlyList<AnalysisScope> Scopes => _distinct ??= Distinct();

        private List<AnalysisScope> Distinct()
        {
            var scopes = DistinctScopes(ProjectScopes).ToList();
            var whole = ScopeOf(null);
            if (whole.Owned.Count > 0 || scopes.Count == 0)
                scopes.Add(whole);
            return scopes;
        }
    }

    // Two members can declare the same module. Identify the owner by the declaring document.
    private readonly Dictionary<string, AnalysisScope> _scopeByUri = new(StringComparer.Ordinal);

    internal AnalysisScope? ScopeForDocument(string uri)
    {
        lock (_gate)
        {
            if (_scopeByUri.TryGetValue(uri, out var current)) return current;
            if (_projects is not null || RootPath is null || !_analyzedUris.Contains(uri)) return null;
            var modules = _analyzedModules;
            if (_projectConfig?.ModuleNames?.Mode == ModuleNamesMode.Folders)
            {
                var paths = _analyzedUris.Select(u => UriToPath(u) ?? "").ToArray();
                modules = ModuleIdentityResolver.Resolve(modules, paths, _projectConfig, RootPath).Modules;
            }
            var scope = new AnalysisScope(RootPath, _projectConfig, modules, _analyzedUris,
                modules.Select(m => m.Name).ToHashSet(StringComparer.Ordinal));
            foreach (var path in _analyzedUris) _scopeByUri[path] = scope;
            return scope;
        }
    }

    internal bool IsCurrent(string uri, AnalysisScope scope)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_scopeByUri.GetValueOrDefault(uri), scope)) return false;
            return scope.Uris.All(path => _documents.TryGetValue(path, out var document)
                && (!_latest.TryGetValue(path, out var latest) || latest.Content == document.Source?.Text));
        }
    }

    internal WorkspaceAnalysisSnapshot CaptureAnalysisSnapshot()
    {
        lock (_gate)
        {
            var diags = new Dictionary<string, IReadOnlyList<Diagnostic>>(_documents.Count, StringComparer.Ordinal);
            foreach (var (uri, state) in _documents)
                diags[uri] = state.Diagnostics;
            return new WorkspaceAnalysisSnapshot(
                RootPath,
                _projectConfig,
                _analyzedModules,
                _analyzedUris,
                diags) { ReadOnlyUris = _readOnlyUris, ProjectScopes = _projectScopes, Sources = _analyzedSources };
        }
    }

    /// <summary>The current version of the document with the analysis of that version, read under one lock, or null
    /// when the workspace does not hold the document. A request reads every fact from the one snapshot it captures.
    /// </summary>
    internal DocumentSnapshot? Snapshot(string uri) => Read(uri, () => SnapshotLocked(uri));

    private DocumentSnapshot? SnapshotLocked(string uri)
    {
        if (!_documents.TryGetValue(uri, out var state))
            return null;
        var scope = new List<ScopeModule>(state.Run.Count);
        for (var i = 0; i < state.Run.Count; i++)
        {
            var bound = state.Hir is { } hir && i < hir.Modules.Count ? hir.Modules[i] : null;
            scope.Add(new ScopeModule(state.Run[i].Uri, state.Run[i].Source, bound)
            {
                Version = _documents.GetValueOrDefault(state.Run[i].Uri)?.Version,
            });
        }
        var documents = _documents
            .Where(d => d.Value.Source is not null)
            .Select(d => new ScopeModule(d.Key, d.Value.Source!, d.Value.Hir is { } hir ? hir.Modules[hir.Index] : null)
            {
                Version = d.Value.Version,
            })
            .ToList();
        return new DocumentSnapshot(
            uri,
            state.Content,
            state.Version,
            state.Source,
            () => state.SyntaxTree,
            state.Tokens,
            state.SymbolTable,
            state.Hir is { } own ? own.Modules[own.Index] : null,
            state.PreconditionRewrites,
            state.Diagnostics,
            IsReadOnlyLocked(uri),
            scope,
            documents) { Decisions = state.Decisions };
    }

    /// <summary>The analysis of <paramref name="draft"/> as the text of <paramref name="uri"/>, read with the modules
    /// the stored analysis of the document would read. It stores nothing, so the published findings stay those of the
    /// client's text. Null when the server analyzes no module for the document, such as a module of a referenced
    /// project or a file outside every project.</summary>
    internal DocumentSnapshot? AnalyzeDraft(string uri, SourceModule draft, IReadOnlyList<Token> tokens, int? version, CancellationToken token)
    {
        var state = new DocumentState(draft.Text, draft, tokens, [], [], null, IsOpen: true, version, DiskContent: null);
        IReadOnlyList<(string Uri, SourceModule Source)> run;
        ProjectRun? planned = null;
        lock (_gate)
        {
            var documents = _documents.Select(d => d.Key == uri ? new KeyValuePair<string, DocumentState>(uri, state) : d).ToList();
            if (!_documents.ContainsKey(uri))
                documents.Add(new(uri, state));
            if (_projects is { } set)
            {
                if (UriToPath(uri) is not { } draftPath || set.ProjectAt(draftPath) is not { } project
                    || !set.Owns(project) || !Admits(project, draftPath))
                    return null;
                var byProject = new Dictionary<string, List<ProjectFile>>(ProjectFolders.Comparer);
                foreach (var (documentUri, documentState) in documents)
                {
                    if (UriToPath(documentUri) is { } path && set.ProjectAt(path) is { } holder && Admits(holder, path))
                    {
                        if (!byProject.TryGetValue(holder.Directory, out var files))
                            byProject[holder.Directory] = files = [];
                        files.Add(new ProjectFile(documentUri, documentState, path));
                    }
                }
                planned = PlanRun(set, project, p => byProject.TryGetValue(p.Directory, out var files) ? files : []);
                if (planned is null)
                    return null;
                run = [.. planned.Run.Select(f => (f.Uri, f.State.Source!))];
            }
            else
            {
                run = [.. documents.Where(d => d.Value.Source is not null).Select(d => (d.Key, d.Value.Source!))];
            }
        }
        token.ThrowIfCancellationRequested();
        var modules = planned is null
            ? [.. run.Select(m => m.Source.Module)]
            : SemanticAnalyzer.ResolveIdentities(planned.Modules, [.. planned.Run.Select(f => f.Path)],
                planned.Project.Config, planned.Project.Directory, planned.Boundaries).Modules;

        // A draft needs the same scope as a full analysis, but only the modules the answer reads need types.
        var fold = TransitionDecoration.Fold(modules);
        var scope = run.Select((item, i) =>
        {
            var module = modules[i];
            var source = item.Source.WithResolvedIdentity(module.Name, module.ImplPaths);
            return new ScopeModule(item.Uri, source, () =>
            {
                token.ThrowIfCancellationRequested();
                return HirBinder.Bind(module, modules, fold);
            });
        }).ToList();
        var index = scope.FindIndex(m => m.Uri == uri);
        if (index < 0)
            return null;
        var table = SymbolTable.ForModule(modules[index], ModuleVisibility.BuildModuleLookup(modules));
        table.ShareInjectedErrors(ExternContracts.InjectedErrors(modules));
        var hir = scope[index].Bound;
        token.ThrowIfCancellationRequested();
        return new DocumentSnapshot(
            uri,
            draft.Text,
            version,
            draft,
            () => draft.Tree,
            tokens,
            table,
            hir,
            [],
            [],
            isReadOnly: false,
            scope,
            scope);
    }

    /// <summary>Reads the typed IR of the document's module from the last analysis, or returns null when the
    /// document has no module.</summary>
    internal T? ReadHir<T>(string uri, Func<BoundModule, T?> read) where T : class =>
        Read(uri, () => _documents.TryGetValue(uri, out var state) && state.Hir is { } hir
            ? read(hir.Modules[hir.Index])
            : null);

    public string? GetUriForModule(string moduleName)
    {
        lock (_gate)
        {
            foreach (var (uri, state) in _documents)
            {
                if (state.Module?.Name == moduleName)
                    return uri;
            }
            return null;
        }
    }

    private static DocumentState ParseAndAnalyze(
        string uri, string content, bool isOpen, int? version, string? diskContent)
    {
        var (source, parseDiags, lexResult) = SourceModule.TryParseWithLex(content, LocalPathOrNull(uri));

        return new DocumentState(content, source, lexResult.Tokens, parseDiags, parseDiags, null, isOpen, version, diskContent)
        {
            UnparsedTree = source is null ? new LazySyntaxTree(content) : null,
        };
    }

    /// <summary>The local path of <paramref name="uri"/>, or null when it names none, such as a path with a null
    /// character.</summary>
    internal static string? LocalPathOrNull(string uri)
    {
        try
        {
            return UriToPath(uri);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private void ReanalyzeAll()
    {
        var before = _documents.ToDictionary(d => d.Key, d => d.Value.Diagnostics, StringComparer.Ordinal);
        ReanalyzeAllCore();
        foreach (var (uri, state) in _documents)
            if (!before.TryGetValue(uri, out var previous) || !previous.SequenceEqual(state.Diagnostics))
                _changedDiagnostics.Add(uri);
    }

    private void ReanalyzeAllCore()
    {
        _symbolGraph = null;
        _scopeByUri.Clear();
        if (_projects is { } set)
        {
            ReanalyzeProjects(set);
            return;
        }
        _readOnlyUris = new HashSet<string>(StringComparer.Ordinal);
        _projectScopes = new Dictionary<string, AnalysisScope>(StringComparer.Ordinal);
        var modules = _documents.Values
            .Where(s => s.Module is not null)
            .Select(s => s.Module!)
            .ToList();

        if (modules.Count == 0)
        {
            _analyzedModules = [];
            _analyzedUris = [];
            _analyzedSources = new Dictionary<string, SourceModule>(StringComparer.Ordinal);
            _incrementalBaseline = null;
            return;
        }
        var moduleUris = _documents.Where(d => d.Value.Module is not null).Select(d => d.Key).ToList();

        Dictionary<string, SymbolTable> tables;
        IReadOnlyList<ParsedModule> resultModules;
        IReadOnlyList<ModuleDiagnostic> moduleDiagnostics;
        IReadOnlyList<BoundModule> hir;
        IReadOnlyList<IReadOnlyList<PreconditionRewrite>>? rewrites;

        DecisionIndex decisions;
        if (TryAnalyzeIncrementally(modules, moduleUris, out var incTables, out var incModules,
            out var incDiagnostics, out var incHir, out var incRewrites))
        {
            tables = incTables;
            resultModules = incModules;
            moduleDiagnostics = incDiagnostics;
            hir = incHir;
            rewrites = incRewrites;
            decisions = _incrementalBaseline!.Scope.Baseline.Decisions;
        }
        else
        {
            var analysisResult = SemanticAnalyzer.AnalyzeProject(modules, modules.Count == _documents.Count,
                _projectConfig, null, RootPath, null);
            tables = TablesFromAnalysis(modules, analysisResult);
            resultModules = analysisResult.Modules;
            moduleDiagnostics = analysisResult.ModuleDiagnostics;
            hir = analysisResult.Hir;
            rewrites = analysisResult.PreconditionRewrites;
            decisions = analysisResult.Decisions;
            UpdateIncrementalBaseline(modules, moduleUris, tables, analysisResult, hir);
        }

        _analyzedModules = resultModules;
        _analyzedUris = moduleUris;
        _analyzedSources = _documents.Where(d => d.Value.Source is not null)
            .ToDictionary(d => d.Key, d => d.Value.Source!, StringComparer.Ordinal);
        var hirByUri = new Dictionary<string, (IReadOnlyList<BoundModule>, int)>(StringComparer.Ordinal);
        for (var i = 0; i < moduleUris.Count && i < hir.Count; i++)
            hirByUri[moduleUris[i]] = (hir, i);
        IReadOnlyList<(string Uri, SourceModule Source)> wholeRun = [.. moduleUris.Select(u => (u, _documents[u].Source!))];

        var rewritesByUri = new Dictionary<string, IReadOnlyList<PreconditionRewrite>>(StringComparer.Ordinal);
        if (rewrites is not null)
            for (var i = 0; i < moduleUris.Count && i < rewrites.Count; i++)
                rewritesByUri[moduleUris[i]] = rewrites[i];

        var diagsByModule = new Dictionary<string, List<Diagnostic>>();
        foreach (var module in modules)
            diagsByModule[module.Name] = new List<Diagnostic>();

        foreach (var moduleDiagnostic in moduleDiagnostics)
        {
            if (moduleDiagnostic.ModuleName is not null
                && diagsByModule.TryGetValue(moduleDiagnostic.ModuleName, out var moduleDiags))
            {
                moduleDiags.Add(moduleDiagnostic.Diagnostic);
                continue;
            }

            if (modules.Count == 1)
            {
                diagsByModule[modules[0].Name].Add(moduleDiagnostic.Diagnostic);
                continue;
            }

            foreach (var diagnostics in diagsByModule.Values)
                diagnostics.Add(moduleDiagnostic.Diagnostic);
        }

        var uris = _documents.Keys.ToList();
        foreach (var uri in uris)
        {
            var state = _documents[uri];
            if (state.Module is null)
                continue;

            var moduleName = state.Module.Name;
            var combinedDiags = new List<Diagnostic>();

            // Keep parse/lex diagnostics from the per-document parse
            combinedDiags.AddRange(state.ParseDiagnostics);

            // Add semantic diagnostics
            if (diagsByModule.TryGetValue(moduleName, out var semanticDiags))
                combinedDiags.AddRange(semanticDiags);

            var symbolTable = tables.TryGetValue(moduleName, out var t) ? t : null;

            _documents[uri] = state with
            {
                Diagnostics = combinedDiags,
                SymbolTable = symbolTable,
                Hir = hirByUri.TryGetValue(uri, out var bound) ? bound : null,
                Run = wholeRun,
                Decisions = decisions,
                PreconditionRewrites = rewritesByUri.GetValueOrDefault(uri) ?? [],
            };
        }
    }

    private bool TryAnalyzeIncrementally(
        List<ParsedModule> modules,
        List<string> moduleUris,
        out Dictionary<string, SymbolTable> tables,
        out IReadOnlyList<ParsedModule> resultModules,
        out IReadOnlyList<ModuleDiagnostic> moduleDiagnostics,
        out IReadOnlyList<BoundModule> hir,
        out IReadOnlyList<IReadOnlyList<PreconditionRewrite>>? rewrites) =>
        TryAnalyzeWithBaseline(
            _incrementalBaseline, modules.Count == _documents.Count, modules, moduleUris, _projectConfig,
            out tables, out resultModules, out moduleDiagnostics, out hir, out rewrites);

    private static bool TryAnalyzeWithBaseline(
        IncrementalBaseline? baseline,
        bool complete,
        List<ParsedModule> modules,
        List<string> moduleUris,
        TrulicProjectConfig? config,
        out Dictionary<string, SymbolTable> tables,
        out IReadOnlyList<ParsedModule> resultModules,
        out IReadOnlyList<ModuleDiagnostic> moduleDiagnostics,
        out IReadOnlyList<BoundModule> hir,
        out IReadOnlyList<IReadOnlyList<PreconditionRewrite>>? rewrites)
    {
        tables = null!;
        resultModules = null!;
        moduleDiagnostics = null!;
        hir = null!;
        rewrites = null;

        if (baseline is null
            || baseline.Complete != complete
            || modules.Count == 0
            || baseline.Modules.Length != modules.Count
            || !ReferenceEquals(baseline.Config, config))
            return false;

        var changedIdx = -1;
        for (var i = 0; i < modules.Count; i++)
        {
            if (!string.Equals(baseline.Uris[i], moduleUris[i], StringComparison.Ordinal)
                || !string.Equals(baseline.Modules[i].Name, modules[i].Name, StringComparison.Ordinal))
                return false;
            if (!ReferenceEquals(baseline.Modules[i], modules[i]))
            {
                if (changedIdx >= 0) return false;
                changedIdx = i;
            }
        }

        if (changedIdx < 0)
        {
            tables = baseline.Tables;
            resultModules = baseline.Modules;
            moduleDiagnostics = baseline.ModuleDiagnostics;
            hir = baseline.Hir;
            rewrites = baseline.Scope.Baseline.PreconditionRewrites;
            return true;
        }

        var changedMod = modules[changedIdx];
        var incResult = baseline.Scope.Analyze(changedIdx, changedMod, out _, preconditionAdvice: true);
        if (incResult is null)
            return false;

        var updatedTables = new Dictionary<string, SymbolTable>(baseline.Tables.Count, StringComparer.Ordinal);
        foreach (var kv in baseline.Tables)
            updatedTables[kv.Key] = kv.Value;

        // Rebuild the edited module's table (and direct importers) so every SymbolEntry.Syntax points to changedMod's tree.
        var injectedErrors = ExternContracts.InjectedErrors(incResult.Modules);
        var rebuilt = new SymbolTable(changedMod.Name);
        rebuilt.ShareInjectedErrors(injectedErrors);
        rebuilt.Register(changedMod);
        foreach (var import in changedMod.Imports)
            if (import.ModulePath is { } mp && updatedTables.TryGetValue(mp, out var sourceTable))
                rebuilt.ImportFrom(sourceTable, import);
        updatedTables[changedMod.Name] = rebuilt;

        foreach (var other in incResult.Modules)
        {
            if (string.Equals(other.Name, changedMod.Name, StringComparison.Ordinal))
                continue;
            if (!other.Imports.Any(imp => string.Equals(imp.ModulePath, changedMod.Name, StringComparison.Ordinal)))
                continue;
            var importerTable = new SymbolTable(other.Name);
            importerTable.ShareInjectedErrors(injectedErrors);
            importerTable.Register(other);
            foreach (var import in other.Imports)
                if (import.ModulePath is { } mp && updatedTables.TryGetValue(mp, out var sourceTable))
                    importerTable.ImportFrom(sourceTable, import);
            updatedTables[other.Name] = importerTable;
        }

        tables = updatedTables;
        resultModules = incResult.Modules;
        moduleDiagnostics = incResult.ModuleDiagnostics;
        hir = new SingleReplacedBoundList(
            baseline.Hir,
            changedIdx,
            () => HirBinder.BindOver(changedMod, ModuleAnalysis.Build(changedMod, incResult.Modules)));
        rewrites = incResult.PreconditionRewrites;
        return true;
    }

    private void UpdateIncrementalBaseline(
        List<ParsedModule> modules,
        List<string> moduleUris,
        Dictionary<string, SymbolTable> tables,
        AnalysisResult analysisResult,
        IReadOnlyList<BoundModule> hir)
    {
        _incrementalBaseline = BuildIncrementalBaseline(modules, moduleUris, _projectConfig, tables, analysisResult, hir,
            modules.Count == _documents.Count);
    }

    private static IncrementalBaseline? BuildIncrementalBaseline(
        List<ParsedModule> modules,
        List<string> moduleUris,
        TrulicProjectConfig? config,
        Dictionary<string, SymbolTable> tables,
        AnalysisResult analysisResult,
        IReadOnlyList<BoundModule> hir,
        bool complete,
        IReadOnlyList<string>? modulePaths = null,
        ProjectBoundaries? boundaries = null)
    {
        if (modules.Count == 0)
            return null;
        var scope = IncrementalAnalysis.FromBaseline(modules, config, analysisResult, modulePaths, boundaries);
        if (scope.Unavailable is not null)
            return null;
        return new IncrementalBaseline(
            complete,
            [.. modules],
            [.. moduleUris],
            config,
            scope,
            hir,
            tables,
            analysisResult.ModuleDiagnostics);
    }

    /// <summary>Per-module symbol tables with import resolution.</summary>
    private static Dictionary<string, SymbolTable> BuildSymbolTables(IReadOnlyList<ParsedModule> modules)
    {
        var tables = new Dictionary<string, SymbolTable>();
        var injectedErrors = ExternContracts.InjectedErrors(modules);
        foreach (var module in modules)
        {
            var table = new SymbolTable(module.Name);
            table.ShareInjectedErrors(injectedErrors);
            table.Register(module);
            tables[module.Name] = table;
        }

        foreach (var module in modules)
        {
            var table = tables[module.Name];
            foreach (var import in module.Imports)
            {
                if (import.ModulePath is { } modulePath && tables.TryGetValue(modulePath, out var sourceTable))
                {
                    table.ImportFrom(sourceTable, import);
                }
            }
        }
        return tables;
    }

    private readonly Dictionary<string, CachedProjectRun> _projectRunCache = new(ProjectFolders.Comparer);

    private sealed record CachedProjectRun(
        ProjectFile[] RunInputs,
        bool Complete,
        int OwnCount,
        TrulicProjectConfig Config,
        string[] BoundaryKey,
        IReadOnlyList<ParsedModule> ResultModules,
        IReadOnlyList<ModuleDiagnostic> ModuleDiagnostics,
        IReadOnlyList<BoundModule> Hir,
        DecisionIndex Decisions,
        IReadOnlyList<IReadOnlyList<PreconditionRewrite>>? PreconditionRewrites,
        Dictionary<string, SymbolTable> Tables,
        IncrementalBaseline? Incremental);

    private sealed record AnalyzedProjectEntry(
        ProjectRun Planned,
        List<string> Paths,
        IReadOnlyList<ParsedModule> ResultModules,
        IReadOnlyList<ModuleDiagnostic> ModuleDiagnostics,
        IReadOnlyList<BoundModule> Hir,
        DecisionIndex Decisions,
        IReadOnlyList<IReadOnlyList<PreconditionRewrite>>? PreconditionRewrites,
        Dictionary<string, SymbolTable> Tables);

    private static string[] BoundaryKeyOf(ProjectBoundaries? boundaries) =>
        boundaries is null
            ? []
            : [.. boundaries.Projects.Select(p => p.Directory + "|" + string.Join(",", p.Files))];

    private static bool MatchesCachedInputs(CachedProjectRun cached, ProjectRun planned, string[] boundaryKey)
    {
        if (cached.OwnCount != planned.OwnCount
            || !ReferenceEquals(cached.Config, planned.Project.Config)
            || cached.RunInputs.Length != planned.Run.Count
            || !cached.BoundaryKey.SequenceEqual(boundaryKey, StringComparer.Ordinal))
            return false;
        for (var i = 0; i < planned.Run.Count; i++)
        {
            var a = cached.RunInputs[i];
            var b = planned.Run[i];
            if (!string.Equals(a.Uri, b.Uri, StringComparison.Ordinal)
                || !ReferenceEquals(a.State.Module, b.State.Module))
                return false;
        }
        return true;
    }

    private AnalyzedProjectEntry? TryAnalyzeProjectFromCache(
        ProjectRun planned, List<string> paths, List<string> uris, string[] boundaryKey)
    {
        var project = planned.Project;
        var run = planned.Run;
        var modules = planned.Modules;

        if (_projectRunCache.TryGetValue(project.Directory, out var cached) && cached.Complete == planned.Complete)
        {
            if (MatchesCachedInputs(cached, planned, boundaryKey))
            {
                return new AnalyzedProjectEntry(
                    planned, paths, cached.ResultModules, cached.ModuleDiagnostics,
                    cached.Hir, cached.Decisions, cached.PreconditionRewrites, cached.Tables);
            }

            if (cached.OwnCount == planned.OwnCount
                && cached.BoundaryKey.SequenceEqual(boundaryKey, StringComparer.Ordinal)
                && TryAnalyzeWithBaseline(
                    cached.Incremental, planned.Complete, modules, uris, project.Config,
                    out var incTables, out var incModules, out var incDiagnostics, out var incHir, out var incRewrites))
            {
                _projectRunCache[project.Directory] = cached with
                {
                    RunInputs = [.. run],
                    ResultModules = incModules,
                    ModuleDiagnostics = incDiagnostics,
                    Hir = incHir,
                    PreconditionRewrites = incRewrites,
                    Tables = incTables,
                };
                return new AnalyzedProjectEntry(
                    planned, paths, incModules, incDiagnostics, incHir, cached.Decisions, incRewrites, incTables);
            }
        }
        return null;
    }

    private AnalyzedProjectEntry CacheAnalyzedProject(
        ProjectRun planned, List<string> paths, List<string> uris, string[] boundaryKey,
        AnalysisResult analysis, Dictionary<string, SymbolTable> tables)
    {
        var project = planned.Project;
        var run = planned.Run;
        var modules = planned.Modules;
        var resultModules = analysis.Modules.Count == modules.Count ? analysis.Modules : modules;
        var incremental = BuildIncrementalBaseline(
            modules, uris, project.Config, tables, analysis, analysis.Hir, planned.Complete, paths, planned.Boundaries);
        _projectRunCache[project.Directory] = new CachedProjectRun(
            [.. run], planned.Complete, planned.OwnCount, project.Config, boundaryKey,
            resultModules, analysis.ModuleDiagnostics, analysis.Hir,
            analysis.Decisions, analysis.PreconditionRewrites, tables, incremental);
        return new AnalyzedProjectEntry(
            planned, paths, resultModules, analysis.ModuleDiagnostics,
            analysis.Hir, analysis.Decisions, analysis.PreconditionRewrites, tables);
    }

    /// <summary>Analyzes each owned project with the projects it references, as <c>trulic compile</c> in its folder
    /// does. A module takes its findings from its own project's analysis; a referenced project's module reports
    /// none. A project-wide finding, such as a reference that does not analyze clean (<c>TRULIC4018</c>), reaches
    /// every module of the project, as a finding with no module does in one project.</summary>
    private void ReanalyzeProjects(ProjectSet set)
    {
        var byProject = new Dictionary<string, List<ProjectFile>>(ProjectFolders.Comparer);
        var updated = new Dictionary<string, DocumentState>(StringComparer.Ordinal);
        foreach (var (uri, state) in _documents)
        {
            // An open file the project's source rules leave out, such as an excluded one, is read alone.
            if (UriToPath(uri) is { } path && set.ProjectAt(path) is { } project && Admits(project, path))
            {
                if (!byProject.TryGetValue(project.Directory, out var files))
                    byProject[project.Directory] = files = [];
                files.Add(new ProjectFile(uri, state, path));
            }
            else if (state.Module is not null)
            {
                // A module in no project: the server reads it alone.
                updated[uri] = state with
                {
                    Diagnostics = state.ParseDiagnostics, SymbolTable = null, Hir = null, Run = [], Decisions = DecisionIndex.Empty, PreconditionRewrites = [],
                };
            }
        }
        List<ProjectFile> FilesOf(TrulicRoot project) =>
            byProject.TryGetValue(project.Directory, out var files) ? files : [];

        // Pass 1: analyze each owned project once (reusing per-project cache and incremental baselines).
        // Uncached full-project analyses run in parallel across owned projects for fast workspace init.
        var analyzedOwned = new Dictionary<string, AnalyzedProjectEntry>(ProjectFolders.Comparer);
        var orderedOwned = new List<(TrulicRoot Project, AnalyzedProjectEntry Entry)>(set.Owned.Count);
        var plannedList = new List<(TrulicRoot Project, ProjectRun Planned, List<string> Paths, List<string> Uris, string[] BoundaryKey)>(set.Owned.Count);
        foreach (var project in set.Owned)
        {
            if (PlanRun(set, project, FilesOf) is not { } planned)
            {
                _projectRunCache.Remove(project.Directory);
                continue;
            }
            plannedList.Add((project, planned, [.. planned.Run.Select(f => f.Path)], [.. planned.Run.Select(f => f.Uri)], BoundaryKeyOf(planned.Boundaries)));
        }

        var entries = new AnalyzedProjectEntry?[plannedList.Count];
        var cacheMissIndices = new List<int>();
        for (var i = 0; i < plannedList.Count; i++)
        {
            var (project, planned, paths, uris, boundaryKey) = plannedList[i];
            if (TryAnalyzeProjectFromCache(planned, paths, uris, boundaryKey) is { } hit)
                entries[i] = hit;
            else
                cacheMissIndices.Add(i);
        }

        if (cacheMissIndices.Count >= 2)
        {
            var freshResults = new (AnalysisResult Analysis, Dictionary<string, SymbolTable> Tables)[cacheMissIndices.Count];
            System.Threading.Tasks.Parallel.For(0, cacheMissIndices.Count, m =>
            {
                freshResults[m] = AnalyzeRun(plannedList[cacheMissIndices[m]].Planned);
            });
            for (var m = 0; m < cacheMissIndices.Count; m++)
            {
                var idx = cacheMissIndices[m];
                var (_, planned, paths, uris, boundaryKey) = plannedList[idx];
                entries[idx] = CacheAnalyzedProject(planned, paths, uris, boundaryKey, freshResults[m].Analysis, freshResults[m].Tables);
            }
        }
        else if (cacheMissIndices.Count == 1)
        {
            var idx = cacheMissIndices[0];
            var (_, planned, paths, uris, boundaryKey) = plannedList[idx];
            var (analysis, tables) = AnalyzeRun(planned);
            entries[idx] = CacheAnalyzedProject(planned, paths, uris, boundaryKey, analysis, tables);
        }

        for (var i = 0; i < plannedList.Count; i++)
        {
            var project = plannedList[i].Project;
            var entry = entries[i]!;
            analyzedOwned[project.Directory] = entry;
            orderedOwned.Add((project, entry));
        }

        var analyzedSources = new Dictionary<string, SourceModule>(StringComparer.Ordinal);
        var ownModules = new List<(ParsedModule Module, string Uri)>();
        var readModules = new List<(ParsedModule Module, string Uri)>();
        var scopes = new Dictionary<string, AnalysisScope>(StringComparer.Ordinal);

        // Pass 2: assemble scopes, findings, and reference failures (reusing Pass 1 results for owned references).
        foreach (var (project, entry) in orderedOwned)
        {
            var (_, run, ownCount, referenceFiles, boundaries) = entry.Planned;
            var modules = entry.Planned.Modules;
            var paths = entry.Paths;
            var resultModules = entry.ResultModules;
            var hir = entry.Hir;
            var tables = entry.Tables;
            IReadOnlyList<(string Uri, SourceModule Source)> analyzedRun = [.. run.Select(f => (f.Uri, f.State.Source!))];
            var ownNames = Enumerable.Range(0, ownCount).Select(i => NameAt(resultModules, modules, i)).ToHashSet(StringComparer.Ordinal);
            var scope = new AnalysisScope(
                project.Directory,
                project.Config,
                resultModules,
                [.. run.Select(f => f.Uri)],
                ownNames);
            foreach (var name in ownNames)
                scopes[name] = scope;
            var buildScope = boundaries is null ? scope : scope with
            {
                Config = boundaries.WithReferencePrefixes(project.Config, scope.Modules, paths),
            };
            for (var i = 0; i < ownCount; i++)
                _scopeByUri[run[i].Uri] = buildScope;

            // A finding names its module as written or as resolved.
            var findings = new Dictionary<string, List<Diagnostic>>(StringComparer.Ordinal);
            var projectWide = new List<Diagnostic>();
            for (var i = 0; i < ownCount; i++)
            {
                var list = new List<Diagnostic>();
                findings[modules[i].Name] = list;
                findings[NameAt(resultModules, modules, i)] = list;
            }
            foreach (var found in entry.ModuleDiagnostics)
            {
                if (found.ModuleName is null)
                    projectWide.Add(found.Diagnostic);
                else if (findings.TryGetValue(found.ModuleName, out var list))
                    list.Add(found.Diagnostic);
            }
            if (boundaries is not null)
            {
                projectWide.AddRange(ReferenceAnalysis.Own(boundaries, modules, resultModules, paths).Clashes);
                projectWide.AddRange(ReferenceFailures(set, project, boundaries, referenceFiles, analyzedOwned, FilesOf));
            }

            for (var i = 0; i < run.Count; i++)
            {
                var (uri, state, path) = run[i];
                var isOwn = i < ownCount;
                analyzedSources[uri] = state.Source!;
                // A module of another owned project takes its findings from that project's own analysis.
                if (!isOwn && (updated.ContainsKey(uri) || set.ProjectAt(path) is not { } holder || set.Owns(holder)))
                    continue;
                updated[uri] = state with
                {
                    Diagnostics = isOwn
                        ? [.. state.ParseDiagnostics, .. findings[NameAt(resultModules, modules, i)].Distinct(), .. projectWide]
                        : [],
                    SymbolTable = tables.GetValueOrDefault(state.Module!.Name),
                    Hir = i < hir.Count ? (hir, i) : null,
                    Run = analyzedRun,
                    Decisions = isOwn ? entry.Decisions : DecisionIndex.Empty,
                    PreconditionRewrites = entry.PreconditionRewrites is { } rewrites && i < rewrites.Count ? rewrites[i] : [],
                };
                var analyzed = i < resultModules.Count ? resultModules[i] : state.Module!;
                (isOwn ? ownModules : readModules).Add((analyzed, uri));
            }
        }

        foreach (var (uri, state) in _documents.ToList())
        {
            if (updated.TryGetValue(uri, out var next))
                _documents[uri] = next;
            else if (state.Module is not null && IsReadOnlyLocked(uri))
                // A module of a referenced project that no owned project's analysis read.
                _documents[uri] = state with { Diagnostics = [], SymbolTable = null, Hir = null, Run = [], Decisions = DecisionIndex.Empty, PreconditionRewrites = [] };
        }
        _analyzedModules = [.. ownModules.Select(m => m.Module), .. readModules.Select(m => m.Module)];
        _analyzedUris = [.. ownModules.Select(m => m.Uri), .. readModules.Select(m => m.Uri)];
        _readOnlyUris = readModules.Select(m => m.Uri).ToHashSet(StringComparer.Ordinal);
        _projectScopes = scopes;
        _analyzedSources = analyzedSources;
    }

    private static string NameAt(IReadOnlyList<ParsedModule> resultModules, List<ParsedModule> modules, int i) =>
        i < resultModules.Count ? resultModules[i].Name : modules[i].Name;

    private readonly record struct ProjectFile(string Uri, DocumentState State, string Path);

    /// <summary>The modules one analysis of <see cref="Project"/> reads: its own files that parse, then those of the
    /// projects it references, with the boundaries between them when it references any.</summary>
    private sealed record ProjectRun(
        TrulicRoot Project, List<ProjectFile> Run, int OwnCount, List<ProjectFile> ReferenceFiles, ProjectBoundaries? Boundaries)
    {
        public required bool Complete { get; init; }
        public List<ParsedModule> Modules { get; } = [.. Run.Select(f => f.State.Module!)];
    }

    /// <summary>The analysis run of <paramref name="project"/> over the files <paramref name="filesOf"/> gives each
    /// project, or null when no file of its own parses.</summary>
    private static ProjectRun? PlanRun(ProjectSet set, TrulicRoot project, Func<TrulicRoot, List<ProjectFile>> filesOf)
    {
        var references = project.References.Select(r => set.Same(r.Project)).ToList();
        var files = filesOf(project);
        var own = files.Where(f => f.State.Module is not null).ToList();
        if (own.Count == 0)
            return null;
        var referenceFiles = references.SelectMany(filesOf).ToList();
        var run = own.Concat(referenceFiles.Where(f => f.State.Module is not null)).ToList();
        ProjectBoundaries.Project Boundary(TrulicRoot p) => new(
            p.Directory, p.Config, [.. filesOf(p).Select(f => f.Path)],
            [.. p.References.Where(r => r.Direct).Select(r => r.Project.Directory)]);
        var boundaries = references.Count == 0
            ? null
            : new ProjectBoundaries([Boundary(project), .. references.Select(Boundary)]);
        return new ProjectRun(project, run, own.Count, referenceFiles, boundaries) { Complete = own.Count == files.Count };
    }

    private static (AnalysisResult Analysis, Dictionary<string, SymbolTable> Tables) AnalyzeRun(ProjectRun run)
    {
        var analysis = SemanticAnalyzer.AnalyzeProject(run.Modules, run.Complete, run.Project.Config,
            [.. run.Run.Select(f => f.Path)], run.Project.Directory, run.Boundaries, ownModuleCount: run.OwnCount);
        return (analysis, TablesFromAnalysis(run.Modules, analysis));
    }

    private static Dictionary<string, SymbolTable> TablesFromAnalysis(List<ParsedModule> writtenModules, AnalysisResult analysis)
    {
        if (analysis.Program?.Tables is not { } programTables || analysis.Modules.Count != writtenModules.Count)
            return BuildSymbolTables(writtenModules);
        var tables = new Dictionary<string, SymbolTable>(writtenModules.Count, StringComparer.Ordinal);
        for (var i = 0; i < writtenModules.Count; i++)
        {
            if (programTables.TryGetValue(analysis.Modules[i].Name, out var table))
                tables[writtenModules[i].Name] = table;
            else
                return BuildSymbolTables(writtenModules);
        }
        return tables;
    }

    private bool IsReadOnlyLocked(string uri) =>
        _projects is { } set && UriToPath(uri) is { } path && set.ProjectAt(path) is { } project && !set.Owns(project);

    /// <summary>The last <c>TRULIC4018</c> findings of each project with external (non-owned) references.</summary>
    private readonly Dictionary<string, (List<ProjectFile> Inputs, List<Diagnostic> Failures)> _referenceFailures =
        new(ProjectFolders.Comparer);

    /// <summary>Cached host-implementation checks per owned project, invalidated when its own modules change or a host
    /// C# file changes.</summary>
    private readonly Dictionary<string, (ParsedModule[] OwnModules, string[] OwnPaths, List<(string? File, Diagnostic Diagnostic)> Findings)> _ownedHostChecks =
        new(ProjectFolders.Comparer);

    private List<(string? File, Diagnostic Diagnostic)> OwnedHostChecks(string projectDir, List<ParsedModule> ownModules, List<string> ownPaths)
    {
        if (_ownedHostChecks.TryGetValue(projectDir, out var cached)
            && cached.OwnModules.Length == ownModules.Count
            && cached.OwnPaths.Length == ownPaths.Count)
        {
            var same = true;
            for (var i = 0; i < ownModules.Count; i++)
            {
                if (!ReferenceEquals(cached.OwnModules[i], ownModules[i])
                    || !string.Equals(cached.OwnPaths[i], ownPaths[i], StringComparison.Ordinal))
                {
                    same = false;
                    break;
                }
            }
            if (same)
                return cached.Findings;
        }
        Trulic.Verification.Internal.VerificationPipeline.CollectExternImplSources(ownModules, ownPaths, out var implDiagnostics, out _);
        var findings = implDiagnostics.Select(d => (d.SourceFile, (Diagnostic)d)).ToList();
        _ownedHostChecks[projectDir] = ([.. ownModules], [.. ownPaths], findings);
        return findings;
    }

    private List<Diagnostic> ReferenceFailures(
        ProjectSet set,
        TrulicRoot project,
        ProjectBoundaries boundaries,
        List<ProjectFile> referenceFiles,
        Dictionary<string, AnalyzedProjectEntry> analyzedOwned,
        Func<TrulicRoot, List<ProjectFile>> filesOf)
    {
        var allReferencesOwned = true;
        foreach (var reference in boundaries.Projects.Skip(1))
        {
            if (!set.Owned.Any(o => ProjectFolders.SamePath(o.Directory, reference.Directory)))
            {
                allReferencesOwned = false;
                break;
            }
        }

        if (allReferencesOwned)
        {
            var findings = new List<(ProjectBoundaries.Project, string?, Diagnostic)>();
            foreach (var reference in boundaries.Projects.Skip(1))
            {
                var ownedRoot = set.Owned.First(o => ProjectFolders.SamePath(o.Directory, reference.Directory));
                foreach (var file in filesOf(ownedRoot))
                    foreach (var d in file.State.ParseDiagnostics)
                        findings.Add((reference, file.Path, d));

                if (!analyzedOwned.TryGetValue(ownedRoot.Directory, out var entry))
                    continue;

                var ownCount = entry.Planned.OwnCount;
                var fileOf = new Dictionary<string, string>(StringComparer.Ordinal);
                var ownResolved = new List<ParsedModule>(ownCount);
                var ownPaths = new List<string>(ownCount);
                for (var i = 0; i < ownCount; i++)
                {
                    var written = entry.Planned.Modules[i];
                    var resolved = i < entry.ResultModules.Count ? entry.ResultModules[i] : written;
                    var path = Path.GetFullPath(entry.Paths[i]);
                    fileOf[written.Name] = path;
                    fileOf[resolved.Name] = path;
                    ownResolved.Add(resolved);
                    ownPaths.Add(path);
                }
                foreach (var md in entry.ModuleDiagnostics)
                    if (md.ModuleName is not null && fileOf.TryGetValue(md.ModuleName, out var file))
                        findings.Add((reference, file, md.Diagnostic));
                foreach (var (file, diag) in OwnedHostChecks(ownedRoot.Directory, ownResolved, ownPaths))
                    findings.Add((reference, file, diag));
            }
            return ReferenceAnalysis.Failures(findings).Select(f => f.Diagnostic).ToList();
        }

        if (_referenceFailures.TryGetValue(project.Directory, out var known)
            && known.Inputs.Count == referenceFiles.Count
            && known.Inputs.Zip(referenceFiles).All(pair =>
                pair.First.Uri == pair.Second.Uri && ReferenceEquals(pair.First.State.Module, pair.Second.State.Module)
                && ReferenceEquals(pair.First.State.ParseDiagnostics, pair.Second.State.ParseDiagnostics)))
            return known.Failures;
        // The CLI's check, so a reference whose host implementation file is missing fails here as there.
        var failures = Trulic.Verification.VerifyRunner.ReferenceFailures(
                boundaries,
                [.. referenceFiles.Select(f => new Trulic.Verification.ParsedSource(f.Path, f.State.Source, f.State.ParseDiagnostics))],
                CancellationToken.None)
            .Select(f => f.Diagnostic).ToList();
        _referenceFailures[project.Directory] = (referenceFiles, failures);
        return failures;
    }

    private sealed record DocumentState(
        string Content,
        SourceModule? Source,
        IReadOnlyList<Token> Tokens,
        IReadOnlyList<Diagnostic> ParseDiagnostics,
        IReadOnlyList<Diagnostic> Diagnostics,
        SymbolTable? SymbolTable,
        bool IsOpen,
        int? Version,
        string? DiskContent)
    {
        public ParsedModule? Module => Source?.Module;
        public (IReadOnlyList<BoundModule> Modules, int Index)? Hir { get; init; }

        /// <summary>The URI and parse of each module of the analysis run that bound <see cref="Hir"/>, in the order of
        /// its typed modules.</summary>
        public IReadOnlyList<(string Uri, SourceModule Source)> Run { get; init; } = [];

        public DecisionIndex Decisions { get; init; } = DecisionIndex.Empty;
        public IReadOnlyList<PreconditionRewrite> PreconditionRewrites { get; init; } = [];

        /// <summary>The tree of a version that does not parse, which has no <see cref="Source"/> to hold it.
        /// Shared by the copies of one version.</summary>
        public LazySyntaxTree? UnparsedTree { get; init; }

        /// <summary>The one lossless tree of this version, built on first use.</summary>
        public SyntaxTree SyntaxTree => Source?.Tree ?? UnparsedTree!.Value;

        public bool HasSyntaxTree => Source?.HasTree ?? UnparsedTree!.IsBuilt;
    }

    /// <summary>The lossless tree of a document version that does not parse, parsed on first use and published
    /// once, since a keystroke parse does not need it.</summary>
    private sealed class LazySyntaxTree(string content)
    {
        private SyntaxTree? _tree;

        public bool IsBuilt => Volatile.Read(ref _tree) is not null;

        public SyntaxTree Value
        {
            get
            {
                if (Volatile.Read(ref _tree) is { } tree)
                    return tree;
                var built = TrulicParser.ParseSyntaxTree(content);
                return Interlocked.CompareExchange(ref _tree, built, null) ?? built;
            }
        }
    }
}

/// <summary>A version of an open document as the client sent it.</summary>
public sealed record LatestText(string Content, int? Version);
