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
    string TargetFunction,
    string BlockName = "");

/// <summary>A cached claim paired with its cache key (the claim hash).</summary>
public sealed record CachedEntry(ulong ClaimKey, CachedClaim Claim);

/// <summary>
/// The proof / conjecture / module-VC discharge cache (#207). Verification is
/// slow; re-discharging a claim whose logic has not changed is waste. The
/// cache lives under <c>&lt;root&gt;/.trulic/proof-cache/</c> (gitignored) and
/// is keyed by <c>{logicHash, trulicVersion}</c> (ADR-0002).
/// <para>
/// Function-attached claims (<c>proof</c> / <c>conjecture</c>) are stored one
/// file per module, <c>&lt;Module&gt;.json</c>, keyed by the claim's
/// <c>Combine(transitive LogicHash, block content hash)</c> and upserted
/// across runs — so editing one function never invalidates another's cached
/// proofs (the precise, incremental path the #207 grilling specified).
/// </para>
/// <para>
/// Module VCs are intentionally <em>not</em> cached here: precise per-VC
/// invalidation needs the encoder to publish <c>ConsumedSymbols</c>
/// (ADR-0003), which is not yet implemented, and the only safe alternative —
/// a whole-source-tree key — reuses results only on a wholly-unchanged tree
/// while dropping the VCs' diagnostics on a hit. Module VCs therefore
/// re-discharge every run until the consumed-symbol mechanism lands.
/// </para>
/// <para>Not thread-safe; the discharge dispatcher calls it sequentially.</para>
/// </summary>
public sealed class ProofCache
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _cacheDir;
    private readonly string _version;
    private readonly Dictionary<string, ModuleCacheFile> _modules = new(StringComparer.Ordinal);
    private readonly HashSet<string> _dirtyModules = new(StringComparer.Ordinal);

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

    // ----- Persistence -----

    /// <summary>Write every dirty cache file to disk, creating the directory.</summary>
    public void Flush()
    {
        if (_dirtyModules.Count == 0) return;

        Directory.CreateDirectory(_cacheDir);

        foreach (var moduleName in _dirtyModules)
        {
            var path = Path.Combine(_cacheDir, SanitizeFileName(moduleName) + ".json");
            File.WriteAllText(path, JsonSerializer.Serialize(_modules[moduleName], JsonOptions));
        }
        _dirtyModules.Clear();
    }

    /// <summary>
    /// Read every cached function-attached claim under <paramref name="rootDir"/>
    /// for the current version, without discharging anything. Backs
    /// <c>compile proof status</c> and the committable sidecar.
    /// </summary>
    public static IReadOnlyList<CachedClaim> LoadAllClaims(string rootDir) =>
        LoadAllClaims(rootDir, TrulicVersion.Current);

    /// <summary>Overload with an explicit version, for tests.</summary>
    public static IReadOnlyList<CachedClaim> LoadAllClaims(string rootDir, string version) =>
        LoadAllEntries(rootDir, version).Select(e => e.Claim).ToList();

    /// <summary>
    /// Like <see cref="LoadAllClaims(string, string)"/> but pairs each claim
    /// with its cache key, so <c>compile proof status</c> can detect drift by
    /// comparing keys against the current source.
    /// </summary>
    public static IReadOnlyList<CachedEntry> LoadAllEntries(string rootDir) =>
        LoadAllEntries(rootDir, TrulicVersion.Current);

    /// <summary>Overload with an explicit version, for tests.</summary>
    public static IReadOnlyList<CachedEntry> LoadAllEntries(string rootDir, string version)
    {
        ArgumentNullException.ThrowIfNull(rootDir);
        var dir = Path.Combine(rootDir, ".trulic", "proof-cache");
        if (!Directory.Exists(dir)) return Array.Empty<CachedEntry>();

        var entries = new List<CachedEntry>();
        foreach (var path in Directory.GetFiles(dir, "*.json").OrderBy(p => p, StringComparer.Ordinal))
        {
            var file = ReadJson<ModuleCacheFile>(path);
            if (file is null || file.Version != version) continue;
            foreach (var kv in file.Entries)
                if (ulong.TryParse(kv.Key, System.Globalization.NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var key))
                    entries.Add(new CachedEntry(key, kv.Value));
        }

        return entries
            .OrderBy(e => e.Claim.SourceFile, StringComparer.Ordinal)
            .ThenBy(e => e.Claim.Line)
            .ThenBy(e => e.Claim.EntryName, StringComparer.Ordinal)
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
}
