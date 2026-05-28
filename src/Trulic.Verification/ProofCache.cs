using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Trulic.Verification;

/// <summary>
/// A slim, JSON-serializable projection of one cached verification outcome —
/// enough to reconstruct the <see cref="VerificationResult"/> row and its
/// diagnostic on a cache hit, and to render <c>compile proof status</c>.
/// </summary>
public sealed record CachedClaim(
    string EntryName,
    string SourceFile,
    int Line,
    int Column,
    VerificationState State,
    string? Message,
    string TargetFunction);

/// <summary>
/// The proof / conjecture / module-VC discharge cache (#207). Verification is
/// slow; re-discharging a claim whose logic has not changed is waste. The
/// cache lives under <c>&lt;root&gt;/.trulic/proof-cache/</c> (gitignored) and
/// is keyed by <c>{logicHash, trulicVersion}</c> (ADR-0002).
/// <para>
/// Two on-disk shapes, per the #207 grilling:
/// <list type="bullet">
///   <item><b>Function-attached</b> (<c>proof</c> / <c>conjecture</c>): one
///   file per module, <c>&lt;Module&gt;.json</c>, keyed by the claim's
///   <c>Combine(transitive LogicHash, block content hash)</c>. Upserted across
///   runs so editing one function never invalidates another's cached
///   proofs — the precise, incremental path.</item>
///   <item><b>Module VCs</b>: a single <c>module-vcs.json</c> headed by the
///   whole source-tree hash. Reused only when the entire tree (for this
///   version) is unchanged, then replaced wholesale. Per-VC consumed-symbol
///   keying (ADR-0003) — which would make this incremental — awaits the
///   encoder populating <c>ConsumedSymbols</c>; until then a tree-wide key is
///   the only key that never serves a stale "verified".</item>
/// </list>
/// </para>
/// <para>Not thread-safe; the discharge dispatchers call it sequentially.</para>
/// </summary>
public sealed class ProofCache
{
    private const string ModuleVcFileName = "module-vcs.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _cacheDir;
    private readonly string _version;
    private readonly Dictionary<string, ModuleCacheFile> _modules = new(StringComparer.Ordinal);
    private readonly HashSet<string> _dirtyModules = new(StringComparer.Ordinal);

    private ModuleVcCacheFile? _moduleVcs;
    private bool _moduleVcsDirty;

    /// <summary>The directory cache files live in.</summary>
    public string CacheDirectory => _cacheDir;

    private ProofCache(string cacheDir, string version)
    {
        _cacheDir = cacheDir;
        _version = version;
    }

    /// <summary>
    /// Open (without yet reading) the cache rooted at <paramref name="rootDir"/>
    /// for the current toolchain version.
    /// </summary>
    public static ProofCache ForRoot(string rootDir) =>
        ForRoot(rootDir, TrulicVersion.Current);

    /// <summary>Overload with an explicit version, for tests.</summary>
    public static ProofCache ForRoot(string rootDir, string version)
    {
        ArgumentNullException.ThrowIfNull(rootDir);
        ArgumentNullException.ThrowIfNull(version);
        var dir = Path.Combine(rootDir, ".trulic", "proof-cache");
        return new ProofCache(dir, version);
    }

    // ----- Function-attached (proof / conjecture) -----

    /// <summary>
    /// Look up a function-attached claim by its cache key. A hit requires the
    /// stored file to match the current version; entries from other versions
    /// are ignored (the version axis clears the cache).
    /// </summary>
    public bool TryGetClaim(string moduleName, ulong claimKey, out CachedClaim claim)
    {
        var file = LoadModule(moduleName);
        if (file.Version == _version && file.Entries.TryGetValue(Key(claimKey), out var found))
        {
            claim = found;
            return true;
        }
        claim = null!;
        return false;
    }

    /// <summary>Store (upsert) a function-attached claim under its cache key.</summary>
    public void PutClaim(string moduleName, ulong claimKey, CachedClaim claim)
    {
        ArgumentNullException.ThrowIfNull(claim);
        var file = LoadModule(moduleName);
        if (file.Version != _version)
        {
            // A stale-version file is replaced rather than merged so old
            // entries never linger under a new version.
            file.Version = _version;
            file.Entries.Clear();
        }
        file.Entries[Key(claimKey)] = claim;
        _dirtyModules.Add(moduleName);
    }

    // ----- Module VCs (whole-tree keyed) -----

    /// <summary>
    /// Return all cached module-VC results when the stored tree hash and
    /// version both match the current run; otherwise false.
    /// </summary>
    public bool TryGetModuleVcs(ulong treeHash, out IReadOnlyList<CachedClaim> claims)
    {
        var file = LoadModuleVcs();
        if (file.Version == _version && file.TreeHash == Key(treeHash))
        {
            claims = file.Entries;
            return true;
        }
        claims = Array.Empty<CachedClaim>();
        return false;
    }

    /// <summary>Replace the module-VC cache wholesale for the given tree hash.</summary>
    public void PutModuleVcs(ulong treeHash, IReadOnlyList<CachedClaim> claims)
    {
        ArgumentNullException.ThrowIfNull(claims);
        _moduleVcs = new ModuleVcCacheFile
        {
            Version = _version,
            TreeHash = Key(treeHash),
            Entries = claims.ToList(),
        };
        _moduleVcsDirty = true;
    }

    // ----- Persistence -----

    /// <summary>Write every dirty cache file to disk, creating the directory.</summary>
    public void Flush()
    {
        if (_dirtyModules.Count == 0 && !_moduleVcsDirty) return;

        Directory.CreateDirectory(_cacheDir);

        foreach (var moduleName in _dirtyModules)
        {
            var path = Path.Combine(_cacheDir, SanitizeFileName(moduleName) + ".json");
            File.WriteAllText(path, JsonSerializer.Serialize(_modules[moduleName], JsonOptions));
        }
        _dirtyModules.Clear();

        if (_moduleVcsDirty && _moduleVcs is not null)
        {
            var path = Path.Combine(_cacheDir, ModuleVcFileName);
            File.WriteAllText(path, JsonSerializer.Serialize(_moduleVcs, JsonOptions));
            _moduleVcsDirty = false;
        }
    }

    /// <summary>
    /// Read every cached function-attached claim under <paramref name="rootDir"/>
    /// for the current version, without discharging anything. Backs
    /// <c>compile proof status</c> and the committable sidecar. Module-VC
    /// entries are included so status reflects the whole cache.
    /// </summary>
    public static IReadOnlyList<CachedClaim> LoadAllClaims(string rootDir) =>
        LoadAllClaims(rootDir, TrulicVersion.Current);

    /// <summary>Overload with an explicit version, for tests.</summary>
    public static IReadOnlyList<CachedClaim> LoadAllClaims(string rootDir, string version)
    {
        ArgumentNullException.ThrowIfNull(rootDir);
        var dir = Path.Combine(rootDir, ".trulic", "proof-cache");
        if (!Directory.Exists(dir)) return Array.Empty<CachedClaim>();

        var claims = new List<CachedClaim>();
        foreach (var path in Directory.GetFiles(dir, "*.json").OrderBy(p => p, StringComparer.Ordinal))
        {
            var name = Path.GetFileName(path);
            if (string.Equals(name, ModuleVcFileName, StringComparison.Ordinal))
            {
                var vc = ReadJson<ModuleVcCacheFile>(path);
                if (vc is not null && vc.Version == version)
                    claims.AddRange(vc.Entries);
                continue;
            }

            var file = ReadJson<ModuleCacheFile>(path);
            if (file is not null && file.Version == version)
                claims.AddRange(file.Entries.Values);
        }

        return claims
            .OrderBy(c => c.SourceFile, StringComparer.Ordinal)
            .ThenBy(c => c.Line)
            .ThenBy(c => c.EntryName, StringComparer.Ordinal)
            .ToList();
    }

    private ModuleCacheFile LoadModule(string moduleName)
    {
        if (_modules.TryGetValue(moduleName, out var cached)) return cached;

        var path = Path.Combine(_cacheDir, SanitizeFileName(moduleName) + ".json");
        var file = ReadJson<ModuleCacheFile>(path) ?? new ModuleCacheFile { Version = _version };
        _modules[moduleName] = file;
        return file;
    }

    private ModuleVcCacheFile LoadModuleVcs()
    {
        if (_moduleVcs is not null) return _moduleVcs;
        var path = Path.Combine(_cacheDir, ModuleVcFileName);
        _moduleVcs = ReadJson<ModuleVcCacheFile>(path) ?? new ModuleVcCacheFile { Version = _version };
        return _moduleVcs;
    }

    private static T? ReadJson<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOptions);
        }
        catch (JsonException)
        {
            // A corrupt cache file must never break a build — treat as empty.
            return null;
        }
    }

    private static string Key(ulong value) => value.ToString("x16", CultureInfo.InvariantCulture);

    private static string SanitizeFileName(string moduleName)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = moduleName.Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray();
        return new string(chars);
    }

    private sealed class ModuleCacheFile
    {
        public string Version { get; set; } = "";
        public Dictionary<string, CachedClaim> Entries { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class ModuleVcCacheFile
    {
        public string Version { get; set; } = "";
        public string TreeHash { get; set; } = "";
        public List<CachedClaim> Entries { get; set; } = new();
    }
}
