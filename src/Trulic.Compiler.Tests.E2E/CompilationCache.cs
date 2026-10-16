using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A disk cache for the Roslyn stage of a test: <c>Emit</c> and <c>GetDiagnostics</c> of a
/// compilation, keyed by every input Roslyn reads. Off unless <see cref="EnvironmentVariable"/>
/// names a directory; <see cref="CompilationCacheRoutingTests"/> refuses a test that calls Roslyn
/// directly.
/// </summary>
/// <remarks>
/// The key leaves out the assembly name, because tests name each compilation with a fresh GUID.
/// A hit returns an image whose assembly name is the one the miss used.
/// </remarks>
internal sealed class CompilationCache
{
    public const string EnvironmentVariable = "TRULIC_CELL_CACHE";

    internal sealed record CachedDiagnostic(string Id, DiagnosticSeverity Severity, string Location, string Message)
    {
        public string GetMessage(IFormatProvider? formatProvider = null) => Message;

        public override string ToString() =>
            $"{Location}: {Severity.ToString().ToLowerInvariant()} {Id}: {Message}";
    }

    internal sealed record Outcome(bool Success, IReadOnlyList<CachedDiagnostic> Diagnostics, byte[]? Image)
    {
        public IEnumerable<CachedDiagnostic> Errors => Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error);
    }

    private static readonly CompilationCache? Shared =
        Environment.GetEnvironmentVariable(EnvironmentVariable) is { } root && !string.IsNullOrWhiteSpace(root)
            ? new CompilationCache(root)
            : null;

    /// <summary>Reference keys by path, length and write time, so a file is hashed once per run.</summary>
    private static readonly ConcurrentDictionary<(string Path, long Length, DateTime Written), string> ReferenceKeys = new();

    private static readonly string RoslynKey =
        typeof(Compilation).Assembly.ManifestModule.ModuleVersionId.ToString("N")
        + typeof(CSharpCompilation).Assembly.ManifestModule.ModuleVersionId.ToString("N");

    private static readonly Lazy<string?> RuntimeInputs = new(HashRuntimeInputs);

    private readonly string _root;
    private int _hits;
    private int _misses;

    public CompilationCache(string root)
    {
        Directory.CreateDirectory(root);
        _root = root;
    }

    public int Hits => _hits;

    public int Misses => _misses;

    /// <summary>Emits the compilation, or returns the stored outcome of an identical one.</summary>
    public static Outcome Emit(CSharpCompilation compilation) =>
        Shared is null ? EmitCore(compilation) : Shared.EmitOrReuse(compilation);

    /// <summary>
    /// <see cref="Emit(CSharpCompilation)"/> for a call site that reads the image from a stream:
    /// a successful outcome writes its image into <paramref name="pe"/>.
    /// </summary>
    public static Outcome Emit(Compilation compilation, Stream pe)
    {
        var outcome = Emit((CSharpCompilation)compilation);
        if (outcome.Image is { } image) pe.Write(image);
        return outcome;
    }

    /// <summary><see cref="Diagnostics(CSharpCompilation)"/> for a site typed as <see cref="Compilation"/>.</summary>
    public static IReadOnlyList<CachedDiagnostic> Diagnostics(Compilation compilation) =>
        Diagnostics((CSharpCompilation)compilation);

    /// <summary>The compilation's diagnostics without an image.</summary>
    public static IReadOnlyList<CachedDiagnostic> Diagnostics(CSharpCompilation compilation) =>
        Shared is null ? DiagnoseCore(compilation).Diagnostics : Shared.DiagnoseOrReuse(compilation);

    public Outcome EmitOrReuse(CSharpCompilation compilation) =>
        Through(Key(compilation, "emit"), () => EmitCore(compilation));

    public IReadOnlyList<CachedDiagnostic> DiagnoseOrReuse(CSharpCompilation compilation) =>
        Through(Key(compilation, "diagnostics"), () => DiagnoseCore(compilation)).Diagnostics;

    /// <summary>The cache key of one Roslyn stage over <paramref name="compilation"/>.</summary>
    internal static string Key(CSharpCompilation compilation, string stage)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string s) => hash.AppendData(Encoding.UTF8.GetBytes(s + "\0"));

        Add("v2");
        Add(stage);
        Add(RoslynKey);
        Add(Describe(compilation.Options));
        foreach (var reference in compilation.References)
            Add(ReferenceKey(reference));
        foreach (var tree in compilation.SyntaxTrees)
        {
            Add(tree.FilePath);
            Add(Describe(tree.Options));
            Add(tree.Encoding?.WebName ?? "");
            Add(tree.GetText().ToString());
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private Outcome Through(string key, Func<Outcome> compute)
    {
        if (TryRead(key) is { } cached)
        {
            Interlocked.Increment(ref _hits);
            return cached;
        }
        Interlocked.Increment(ref _misses);
        var outcome = compute();
        Write(key, outcome);
        return outcome;
    }

    private static Outcome EmitCore(CSharpCompilation compilation)
    {
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        return new Outcome(result.Success, Lite(result.Diagnostics), result.Success ? pe.ToArray() : null);
    }

    private static Outcome DiagnoseCore(CSharpCompilation compilation) =>
        new(true, Lite(compilation.GetDiagnostics()), null);

    private static List<CachedDiagnostic> Lite(IEnumerable<Diagnostic> diagnostics) =>
        diagnostics
            .Select(d => new CachedDiagnostic(d.Id, d.Severity, Where(d.Location), d.GetMessage(CultureInfo.InvariantCulture)))
            .ToList();

    private static string Where(Location location)
    {
        if (!location.IsInSource) return location.ToString();
        var span = location.GetMappedLineSpan();
        return $"{span.Path}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1},"
            + $"{span.EndLinePosition.Line + 1},{span.EndLinePosition.Character + 1})";
    }

    /// <summary>Every public property of an options object, so an option Roslyn adds joins the key.</summary>
    private static string Describe(object options)
    {
        var text = new StringBuilder(options.GetType().FullName);
        foreach (var property in options.GetType()
                     .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                     .Where(p => p.GetIndexParameters().Length == 0)
                     .OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            text.Append('|').Append(property.Name).Append('=').Append(Format(property.GetValue(options)));
        }
        return text.ToString();
    }

    private static string Format(object? value) => value switch
    {
        null => "null",
        string s => s,
        IDictionary dictionary => "{" + string.Join(",", dictionary.Keys.Cast<object>()
            .Select(key => Format(key) + ":" + Format(dictionary[key]))
            .Order(StringComparer.Ordinal)) + "}",
        IEnumerable items => "[" + string.Join(",", items.Cast<object?>().Select(Format)) + "]",
        _ => value.ToString() ?? "",
    };

    private static string ReferenceKey(MetadataReference reference)
    {
        if (reference is not PortableExecutableReference { FilePath: { } path })
            throw new InvalidOperationException($"No stable key for the reference {reference.Display}");
        var file = new FileInfo(path);
        return ReferenceKeys.GetOrAdd((file.FullName, file.Length, file.LastWriteTimeUtc), _ => FileKey(path));
    }

    private static string FileKey(string path)
    {
        // Each build stamps its version into Trulic.Runtime.dll, so its bytes change on commits
        // that never touched it. The image records only the identity, so key it by that and its inputs.
        if (Path.GetFileName(path) == "Trulic.Runtime.dll" && RuntimeInputs.Value is { } inputs)
            return "runtime:" + AssemblyName.GetAssemblyName(path).FullName + ":" + inputs;
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    }

    /// <summary>
    /// A hash of every file under <c>src/Trulic.Runtime</c> and of the build files MSBuild and the
    /// SDK read on the way up to the repository root, or null when the sources are not on disk.
    /// </summary>
    internal static string? HashRuntimeInputs()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var runtime = Path.Combine(dir.FullName, "src", "Trulic.Runtime");
            if (Directory.Exists(runtime)) return HashRuntimeInputs(dir.FullName);
        }
        return null;
    }

    internal static string HashRuntimeInputs(string repoRoot)
    {
        var runtime = Path.Combine(repoRoot, "src", "Trulic.Runtime");
        var separator = Path.DirectorySeparatorChar;
        var files = Directory.EnumerateFiles(runtime, "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{separator}obj{separator}", StringComparison.Ordinal)
                        && !f.Contains($"{separator}bin{separator}", StringComparison.Ordinal))
            .ToList();
        for (var dir = runtime; ; dir = Path.GetDirectoryName(dir)!)
        {
            files.AddRange(BuildFiles.Select(name => Path.Combine(dir, name)).Where(File.Exists));
            if (string.Equals(dir, repoRoot, StringComparison.Ordinal)) break;
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in files
                     .Select(f => (Relative: Path.GetRelativePath(repoRoot, f).Replace('\\', '/'), Full: f))
                     .OrderBy(f => f.Relative, StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(file.Relative + "\0"));
            hash.AppendData(File.ReadAllBytes(file.Full));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static readonly string[] BuildFiles =
    [
        "Directory.Build.props", "Directory.Build.targets", "Directory.Build.rsp",
        "Directory.Packages.props", "global.json", "nuget.config", "NuGet.Config",
    ];

    /// <summary>The stored outcome, or null for an entry that is absent, partial or corrupt.</summary>
    /// <remarks>A hit sets the write time of the entry's files, so CI can delete every file a run did not use.</remarks>
    private Outcome? TryRead(string key)
    {
        try
        {
            var metadata = Path.Combine(_root, key + ".json");
            var stored = JsonSerializer.Deserialize<Stored>(File.ReadAllBytes(metadata));
            if (stored?.Diagnostics is not { } diagnostics) return null;
            var imagePath = Path.Combine(_root, key + ".dll");
            var image = stored.ImageSha256 is null ? null : File.ReadAllBytes(imagePath);
            if (image is not null && Convert.ToHexString(SHA256.HashData(image)) != stored.ImageSha256) return null;
            File.SetLastWriteTimeUtc(metadata, DateTime.UtcNow);
            if (image is not null) File.SetLastWriteTimeUtc(imagePath, DateTime.UtcNow);
            return new Outcome(stored.Success, diagnostics, image);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void Write(string key, Outcome outcome)
    {
        if (outcome.Image is { } image) WriteAtomically(Path.Combine(_root, key + ".dll"), image);
        WriteAtomically(Path.Combine(_root, key + ".json"), JsonSerializer.SerializeToUtf8Bytes(new Stored(
            outcome.Success,
            outcome.Image is { } stored ? Convert.ToHexString(SHA256.HashData(stored)) : null,
            [.. outcome.Diagnostics])));
    }

    /// <summary>Writes beside the target and renames, so a reader sees the old file or the whole new one.</summary>
    private static void WriteAtomically(string path, byte[] bytes)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
    }

    private sealed record Stored(bool Success, string? ImageSha256, List<CachedDiagnostic>? Diagnostics);
}
