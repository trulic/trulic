using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Spike (#1201): a content-addressed cache for the Roslyn stage of a test.
/// Roslyn is a pure function of the syntax trees, the references, the options
/// and its own build, so an entry keyed on those inputs returns the same
/// diagnostics and the same image. The Trulic front end still runs in every
/// test; only the stage below the emitted C# is reused. The assembly name is
/// left out of the key, because tests name compilations with a fresh GUID.
/// Off unless <c>TRULIC_CELL_CACHE</c> names a directory.
/// </summary>
[ExcludeFromCodeCoverage(Justification = "Spike measurement harness.")]
internal static class CompilationCache
{
    internal sealed record CachedDiagnostic(string Id, DiagnosticSeverity Severity, string Location, string Message)
    {
        public string GetMessage(System.IFormatProvider? formatProvider = null) => Message;
    }

    internal sealed record Outcome(bool Success, IReadOnlyList<CachedDiagnostic> Diagnostics, byte[]? Image)
    {
        public IEnumerable<CachedDiagnostic> Errors => Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error);
    }

    private static readonly string? Root = Init();
    private static readonly ConcurrentDictionary<MetadataReference, string> ReferenceKeys = new();
    private static readonly string RoslynKey =
        typeof(CSharpCompilation).Assembly.ManifestModule.ModuleVersionId.ToString("N");
    private static int s_hits;
    private static int s_misses;

    private static string? Init()
    {
        var root = Environment.GetEnvironmentVariable("TRULIC_CELL_CACHE");
        if (string.IsNullOrWhiteSpace(root)) return null;
        Directory.CreateDirectory(root);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => File.WriteAllText(
            Path.Combine(root, $"stats-{Environment.ProcessId}.txt"),
            $"hits={s_hits} misses={s_misses}{Environment.NewLine}");
        return root;
    }

    public static bool Enabled => Root is not null;

    /// <summary>Emits the compilation, or returns the stored outcome of an identical one.</summary>
    public static Outcome Emit(CSharpCompilation compilation)
    {
        if (Root is null) return EmitCore(compilation);
        var key = Key(compilation, "emit");
        if (TryRead(key, out var cached))
        {
            Interlocked.Increment(ref s_hits);
            return cached;
        }
        Interlocked.Increment(ref s_misses);
        var outcome = EmitCore(compilation);
        Write(key, outcome);
        return outcome;
    }

    /// <summary>
    /// <see cref="Emit(CSharpCompilation)"/> for a call site that reads the image
    /// from a stream: a successful outcome writes its image into <paramref name="pe"/>.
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
    public static IReadOnlyList<CachedDiagnostic> Diagnostics(CSharpCompilation compilation)
    {
        if (Root is null) return Lite(compilation.GetDiagnostics());
        var key = Key(compilation, "diagnostics");
        if (TryRead(key, out var cached))
        {
            Interlocked.Increment(ref s_hits);
            return cached.Diagnostics;
        }
        Interlocked.Increment(ref s_misses);
        var outcome = new Outcome(true, Lite(compilation.GetDiagnostics()), null);
        Write(key, outcome);
        return outcome.Diagnostics;
    }

    private static Outcome EmitCore(CSharpCompilation compilation)
    {
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        return new Outcome(result.Success, Lite(result.Diagnostics), result.Success ? pe.ToArray() : null);
    }

    private static List<CachedDiagnostic> Lite(IEnumerable<Diagnostic> diagnostics) =>
        diagnostics.Select(d => new CachedDiagnostic(d.Id, d.Severity, d.Location.ToString(), d.GetMessage())).ToList();

    private static string Key(CSharpCompilation compilation, string kind)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string s) => hash.AppendData(Encoding.UTF8.GetBytes(s + "\0"));
        Add("v1"); Add(kind); Add(RoslynKey);
        var o = compilation.Options;
        Add(o.OutputKind.ToString()); Add(o.NullableContextOptions.ToString());
        Add(o.OptimizationLevel.ToString()); Add(o.GeneralDiagnosticOption.ToString());
        Add(o.WarningLevel.ToString()); Add(o.CheckOverflow.ToString()); Add(o.AllowUnsafe.ToString());
        foreach (var kv in o.SpecificDiagnosticOptions.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            Add(kv.Key + "=" + kv.Value);
        foreach (var reference in compilation.References)
            Add(ReferenceKeys.GetOrAdd(reference, ReferenceKey));
        foreach (var tree in compilation.SyntaxTrees)
        {
            Add(tree.FilePath);
            Add(((CSharpParseOptions)tree.Options).LanguageVersion.ToString());
            Add(tree.GetText().ToString());
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string ReferenceKey(MetadataReference reference)
    {
        if (reference is not PortableExecutableReference { FilePath: { } path })
            throw new InvalidOperationException($"Uncacheable reference {reference.Display}");
        // Each build stamps its own version into Trulic.Runtime.dll, so its bytes
        // differ between commits that never touched it. Key it by its sources.
        if (Path.GetFileName(path) == "Trulic.Runtime.dll" && RuntimeSources() is { } sources)
            return "runtime-src:" + sources;
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    }

    private static string? RuntimeSources()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var runtime = Path.Combine(dir.FullName, "src", "Trulic.Runtime");
            if (!Directory.Exists(runtime)) continue;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var files = Directory.EnumerateFiles(runtime, "*", SearchOption.AllDirectories)
                .Where(f => (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".csproj", StringComparison.Ordinal))
                            && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                            && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                .Select(f => (Relative: Path.GetRelativePath(runtime, f).Replace('\\', '/'), Full: f))
                .OrderBy(f => f.Relative, StringComparer.Ordinal);
            foreach (var (relative, full) in files)
            {
                hash.AppendData(Encoding.UTF8.GetBytes(relative + "\0"));
                hash.AppendData(File.ReadAllBytes(full));
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        return null;
    }

    private static bool TryRead(string key, out Outcome outcome)
    {
        outcome = null!;
        var meta = Path.Combine(Root!, key + ".json");
        if (!File.Exists(meta)) return false;
        var stored = JsonSerializer.Deserialize<Stored>(File.ReadAllText(meta))!;
        var image = stored.HasImage ? File.ReadAllBytes(Path.Combine(Root!, key + ".dll")) : null;
        outcome = new Outcome(stored.Success, stored.Diagnostics, image);
        return true;
    }

    private static void Write(string key, Outcome outcome)
    {
        if (outcome.Image is { } image) WriteAtomically(Path.Combine(Root!, key + ".dll"), image);
        WriteAtomically(Path.Combine(Root!, key + ".json"), JsonSerializer.SerializeToUtf8Bytes(
            new Stored(outcome.Success, outcome.Image is not null, [.. outcome.Diagnostics])));
    }

    private static void WriteAtomically(string path, byte[] bytes)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
    }

    private sealed record Stored(bool Success, bool HasImage, List<CachedDiagnostic> Diagnostics);
}
