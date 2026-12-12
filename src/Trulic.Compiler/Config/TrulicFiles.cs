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

    /// <summary>Why a folder that <c>references</c> names has no <c>trulic.json</c> here.</summary>
    public virtual string MissingReferenceConfig => "holds no trulic.json";

    /// <summary>False when a project lists its own files, so a scan sees only those and cannot tell that an
    /// <c>exclude</c> glob matches nothing.</summary>
    public virtual bool HoldsEveryFile => true;

    /// <summary>The files a build gives the generator: each <c>.trulic</c> and <c>trulic.json</c> path with its text.</summary>
    public static TrulicFiles InBuild(
        IEnumerable<(string Path, string Text)> files, string missingReferenceConfig, bool holdsEveryFile = true) =>
        new BuildFiles(files, missingReferenceConfig, holdsEveryFile);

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
        private readonly string _missingReferenceConfig;
        private readonly bool _holdsEveryFile;

        public BuildFiles(IEnumerable<(string Path, string Text)> files, string missingReferenceConfig, bool holdsEveryFile)
        {
            _missingReferenceConfig = missingReferenceConfig;
            _holdsEveryFile = holdsEveryFile;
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

        public override string MissingReferenceConfig => _missingReferenceConfig;

        public override bool HoldsEveryFile => _holdsEveryFile;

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
