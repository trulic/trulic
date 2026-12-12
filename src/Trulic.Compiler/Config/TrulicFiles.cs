using System.IO;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Config;

/// <summary>Where a compile reads its <c>trulic.json</c> files and finds its <c>.trulic</c> files (ADR-0050). The
/// CLI and the language server read the disk. The source generator reads only the files the build gives it, so it
/// opens projects through <see cref="InBuild"/>, and both open the same projects by the same rules.</summary>
public abstract class TrulicFiles
{
    public static TrulicFiles Disk { get; } = new DiskFiles();

    public abstract bool ConfigExists(string path);

    public abstract (TrulicProjectConfig Config, IReadOnlyList<Diagnostic> Diagnostics) LoadConfig(string path);

    /// <summary>The files and folders directly in <paramref name="directory"/>. A folder link is not a folder here.</summary>
    public abstract IEnumerable<Entry> EntriesOf(string directory);

    /// <summary>The path a link in <paramref name="path"/> leads to, so one project read by two paths is one project.</summary>
    public abstract string Canonical(string path);

    /// <summary>Why <paramref name="folder"/>, which <c>references</c> names, has no <c>trulic.json</c> here.</summary>
    public virtual string MissingReferenceConfig(string folder) => "holds no trulic.json";

    /// <summary>False for the folder of a project that lists its own files: a scan of it sees only those, so it
    /// cannot tell that an <c>exclude</c> glob matches nothing.</summary>
    public virtual bool HoldsEveryFileUnder(string root) => true;

    /// <summary>The files a build gives the generator: each <c>.trulic</c> and <c>trulic.json</c> path with its text.
    /// <paramref name="listedRoot"/> is the folder of a project that lists its own files, if any.
    /// <paramref name="builtFolders"/> are the folders the build reaches through its own links, so a reference to
    /// one that has no <c>trulic.json</c> holds none; a reference to any other folder gets
    /// <paramref name="notInBuild"/>.</summary>
    public static TrulicFiles InBuild(
        IEnumerable<(string Path, string Text)> files,
        string? listedRoot = null,
        IReadOnlyCollection<string>? builtFolders = null,
        string? notInBuild = null) =>
        new BuildFiles(files, listedRoot, builtFolders ?? [], notInBuild);

    public readonly struct Entry
    {
        public Entry(string name, string fullName, bool isDirectory)
        {
            Name = name;
            FullName = fullName;
            IsDirectory = isDirectory;
        }

        public string Name { get; }

        public string FullName { get; }

        public bool IsDirectory { get; }
    }

    private sealed class DiskFiles : TrulicFiles
    {
        public override bool ConfigExists(string path) => File.Exists(path);

        public override (TrulicProjectConfig Config, IReadOnlyList<Diagnostic> Diagnostics) LoadConfig(string path) =>
            TrulicProjectConfigLoader.Load(path);

        public override IEnumerable<Entry> EntriesOf(string directory)
        {
            FileSystemInfo[] entries;
            try
            {
                entries = new DirectoryInfo(directory).GetFileSystemInfos();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return [];
            }
            return entries
                .Where(e => e is not DirectoryInfo || (e.Attributes & FileAttributes.ReparsePoint) == 0)
                .Select(e => new Entry(e.Name, e.FullName, e is DirectoryInfo));
        }

        public override string Canonical(string path) => ProjectFolders.Canonical(path);
    }

    private sealed class BuildFiles : TrulicFiles
    {
        private readonly Dictionary<string, string> _texts = new(ProjectFolders.Comparer);
        private readonly Dictionary<string, Dictionary<string, Entry>> _entries = new(ProjectFolders.Comparer);
        private readonly string? _listedRoot;
        private readonly IReadOnlyCollection<string> _builtFolders;
        private readonly string? _notInBuild;

        public BuildFiles(
            IEnumerable<(string Path, string Text)> files, string? listedRoot, IReadOnlyCollection<string> builtFolders, string? notInBuild)
        {
            _listedRoot = listedRoot;
            _builtFolders = builtFolders;
            _notInBuild = notInBuild;
            foreach (var (path, text) in files)
            {
                var full = Path.GetFullPath(path);
                _texts[full] = text;
                var child = full;
                var isDirectory = false;
                for (var parent = Path.GetDirectoryName(child); parent is not null; child = parent, parent = Path.GetDirectoryName(parent), isDirectory = true)
                {
                    var key = Trim(parent);
                    if (!_entries.TryGetValue(key, out var children))
                        _entries[key] = children = new Dictionary<string, Entry>(ProjectFolders.Comparer);
                    var name = Path.GetFileName(Trim(child));
                    if (children.ContainsKey(name))
                        break;
                    children[name] = new Entry(name, child, isDirectory);
                }
            }
        }

        public override string MissingReferenceConfig(string folder) =>
            _notInBuild is null || _builtFolders.Any(built => ProjectFolders.SamePath(built, folder))
                ? base.MissingReferenceConfig(folder)
                : _notInBuild;

        public override bool HoldsEveryFileUnder(string root) =>
            _listedRoot is null || !ProjectFolders.SamePath(_listedRoot, root);

        public override bool ConfigExists(string path) => _texts.ContainsKey(Path.GetFullPath(path));

        public override (TrulicProjectConfig Config, IReadOnlyList<Diagnostic> Diagnostics) LoadConfig(string path) =>
            TrulicProjectConfigLoader.Parse(_texts[Path.GetFullPath(path)], path);

        public override IEnumerable<Entry> EntriesOf(string directory) =>
            _entries.TryGetValue(Trim(Path.GetFullPath(directory)), out var children) ? children.Values : [];

        public override string Canonical(string path) => Path.GetFullPath(path);

        private static string Trim(string path)
        {
            var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return trimmed.Length == 0 || trimmed.EndsWith(":", StringComparison.Ordinal) ? path : trimmed;
        }
    }
}
