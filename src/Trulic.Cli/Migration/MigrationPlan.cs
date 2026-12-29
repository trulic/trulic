using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis.Text;
using Trulic.Compiler.Config;

namespace Trulic.Cli.Migration;

internal sealed class MigrationPlan(TrulicRoot project, string host)
{
    internal TrulicRoot Project => project;
    internal SortedDictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);
    internal List<(string Path, TextChange Change)> Edits { get; } = [];
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static MigrationPlan Read(string? host)
    {
        var root = TrulicRoot.Find(CommandInput.StartDirectory) ?? throw new InvalidDataException("No trulic.json found.");
        if (root.IsWorkspace) throw new InvalidDataException("Run migrate in one workspace member at a time.");
        if (root.HasErrors) throw new InvalidDataException("Check the project configuration.");
        var folder = host is null ? root.Directory : Path.GetFullPath(host, CommandInput.StartDirectory);
        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Choose the host folder directly instead of a link.");
        var plan = new MigrationPlan(root, folder);
        foreach (var member in root.References.Select(r => r.Project).Append(root))
        {
            plan.Add(member.ConfigPath);
            if (member.WorkspaceConfigPath is { } workspace) plan.Add(workspace);
            foreach (var file in member.Sources) plan.Add(file);
        }
        plan.ScanFolder(root.Directory);
        if (folder != root.Directory) plan.ScanFolder(folder);
        return plan;
    }

    private void Add(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"Cannot migrate a linked file. Check {path}.");
        Files[path] = File.ReadAllBytes(path);
    }

    private void ScanFolder(string directory)
    {
        foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
        {
            if (entry is DirectoryInfo)
            {
                if (entry.Name is "bin" or "obj" or "node_modules" || entry.Name.StartsWith('.') ||
                    (entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                ScanFolder(entry.FullName);
            }
            else if (entry.Extension.ToLowerInvariant() is ".cs" or ".csproj" or ".props" or ".targets" ||
                     entry.Name == "mutation-baseline.json" || entry.Name.EndsWith(".decisions.json", StringComparison.Ordinal))
                Add(entry.FullName);
        }
    }

    internal string Text(string path)
    {
        var bytes = Files[path].AsSpan();
        try
        {
            return Utf8.GetString(bytes.StartsWith(Encoding.UTF8.Preamble) ? bytes[Encoding.UTF8.Preamble.Length..] : bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException($"{Relative(path)} is not valid UTF-8.", ex);
        }
    }

    internal string Relative(string path) => Path.GetRelativePath(project.Directory, path).Replace('\\', '/');

    internal string Token(IReadOnlyList<string> report) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            From = "0.4", To = "0.5", Host = host, project.Directory, Tool = typeof(MigrationPlan).Module.ModuleVersionId, report,
            Inputs = Files.Select(f => new { f.Key, Hash = SHA256.HashData(f.Value) }),
            Changes = Edits.Select(e => new { e.Path, e.Change.Span, e.Change.NewText }),
        })));

    internal static InvalidDataException Stale() => new("Preview expired. Preview the upgrade again.");

    internal void Apply(string? hostDirectory)
    {
        var staged = new List<(string Path, string Temp, byte[] Updated)>();
        var replaced = new Stack<(string Path, string Backup, byte[] Updated)>();
        try
        {
            foreach (var group in Edits.GroupBy(e => e.Path))
            {
                var path = group.Key;
                if ((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0) throw new UnauthorizedAccessException(path);
                var updated = SourceText.From(Text(path)).WithChanges(group.Select(e => e.Change)).ToString();
                var bytes = Utf8.GetBytes(updated);
                if (Files[path].AsSpan().StartsWith(Encoding.UTF8.Preamble)) bytes = [.. Encoding.UTF8.Preamble, .. bytes];
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                staged.Add((path, temp, bytes));
                File.WriteAllBytes(temp, bytes);
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, File.GetUnixFileMode(path));
            }
            var current = Read(hostDirectory);
            if (!Files.Keys.SequenceEqual(current.Files.Keys) ||
                Files.Any(p => !current.Files[p.Key].AsSpan().SequenceEqual(p.Value))) throw Stale();
            foreach (var (path, temp, updated) in staged)
            {
                if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(Files[path])) throw Stale();
                var backup = temp + ".bak";
                File.Replace(temp, path, backup);
                replaced.Push((path, backup, updated));
                if (!File.ReadAllBytes(backup).AsSpan().SequenceEqual(Files[path])) throw Stale();
            }
        }
        catch
        {
            foreach (var (path, backup, updated) in replaced)
            {
                if (File.ReadAllBytes(path).AsSpan().SequenceEqual(updated)) File.Move(backup, path, true);
                else throw new InvalidDataException($"File changed during migration. Check {path} and {backup}.");
            }
            throw;
        }
        finally
        {
            foreach (var item in staged) File.Delete(item.Temp);
        }
        foreach (var item in replaced) File.Delete(item.Backup);
    }
}
