using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Compiler.CodeGen;

namespace Trulic.Verification;

/// <summary>
/// A slim, JSON-serializable projection of one cached verification outcome —
/// enough to reconstruct the <see cref="VerificationResult"/> row and its
/// diagnostic on a cache hit.
/// </summary>
public sealed record CachedClaim(
    string EntryName,
    string SourceFile,
    int Line,
    int Column,
    VerificationState State,
    string? Message,
    string TargetFunction,
    string BlockName = "",
    VerificationFailureReason? Reason = null,
    ProofEvidenceReport? ProofEvidence = null,
    ulong? ProofEvidenceLocationFingerprint = null,
    int? SampledCases = null,
    IReadOnlyList<CachedOutcome>? ReachedOutcomes = null,
    CrossCheck? CrossCheck = null);

/// <summary>
/// One body outcome a cached claim credits (#1276), named by its decision's
/// index in the body's fixed pre-order rather than by its line, so a hit on a
/// body whose lines moved still names the right outcome.
/// </summary>
public sealed record CachedOutcome(int Decision, BranchSiteKind Kind, int OutcomeId);

/// <summary>A cached claim paired with its cache key (the claim hash).</summary>
public sealed record CachedEntry(ulong ClaimKey, CachedClaim Claim);

/// <summary>
/// The forall-claim / module-VC discharge cache (#207). Verification is
/// slow; re-discharging a claim whose logic has not changed is waste. The
/// cache lives under <c>&lt;root&gt;/.trulic/proof-cache/</c> (gitignored) and
/// is keyed by <c>{logicHash, toolchainVersion}</c> (ADR-0002), where the
/// version axis is <see cref="TrulicVersion.ProofCacheKey"/>: the release
/// version plus the toolchain fingerprint, so a prover build never replays
/// another build's answers (#786).
/// <para>
/// Function-attached claims (<c>verify … forall</c>) are stored one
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
/// <para>Not thread-safe; the discharge dispatcher reads and writes it on the
/// coordinating thread even when misses discharge in parallel (#1014).</para>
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
    /// for the current toolchain build (<see cref="TrulicVersion.ProofCacheKey"/>).
    /// </summary>
    public static ProofCache ForRoot(string rootDir) =>
        ForRoot(rootDir, TrulicVersion.ProofCacheKey);

    /// <summary>Overload with an explicit version, for tests.</summary>
    public static ProofCache ForRoot(string rootDir, string version)
    {
        ArgumentNullException.ThrowIfNull(rootDir);
        ArgumentNullException.ThrowIfNull(version);
        var dir = Path.Combine(rootDir, ".trulic", "proof-cache");
        return new ProofCache(dir, version);
    }

    // ----- Function-attached (forall) -----

    /// <summary>
    /// Look up a function-attached claim by its cache key. A hit requires the
    /// stored file to match the current version; entries from other versions
    /// are ignored (the version axis clears the cache).
    /// </summary>
    public bool TryGetClaim(string moduleName, ulong claimKey, out CachedClaim claim)
    {
        var file = LoadModule(moduleName);
        // `found is not null` guards a hand-corrupted file with a null claim
        // value under an otherwise-valid key.
        if (file.Version == _version && file.Entries.TryGetValue(Key(claimKey), out var found) && found is not null)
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

        var key = Key(claimKey);
        // A claim's identity is its module-qualified target + entry name; its
        // cache key is the logic hash. When the logic drifts the key changes,
        // so drop any prior entry for the same identity under a different key
        // before storing the replacement — otherwise the old hash lingers in
        // the cache file forever.
        var superseded = file.Entries
            .Where(kv => kv.Key != key
                && kv.Value is not null
                && kv.Value.TargetFunction == claim.TargetFunction
                && kv.Value.EntryName == claim.EntryName)
            .Select(kv => kv.Key)
            .ToList();
        foreach (var k in superseded) file.Entries.Remove(k);

        file.Entries[key] = claim;
        _dirtyModules.Add(moduleName);
    }

    /// <summary>
    /// Drop cached entries for <paramref name="moduleName"/> whose key is not
    /// in <paramref name="currentKeys"/> — an entry superseded by a newer logic
    /// hash, or one belonging to a claim that has since been renamed or deleted.
    /// <para>
    /// Unlike <see cref="PutClaim"/>'s per-write supersede prune (which reaches
    /// only the single identity being stored, and only on the miss path), this
    /// reconciles the whole module against the caller's current claim set and is
    /// persisted on the next <see cref="Flush"/>. That makes stale-entry pruning
    /// cross-process: a phantom entry a prior run — or a concurrent process
    /// racing the same on-disk file — left behind clears for every later reader,
    /// including one running in a separate process (#427).
    /// </para>
    /// <para>
    /// No-op when the on-disk file is from a different toolchain version (its
    /// entries are already ignored by <see cref="TryGetClaim"/> /
    /// <see cref="LoadAllEntries(string)"/> and cleared on the next write) or
    /// when nothing was superseded.
    /// </para>
    /// </summary>
    public void ReconcileModule(string moduleName, IReadOnlySet<ulong> currentKeys)
    {
        ArgumentNullException.ThrowIfNull(moduleName);
        ArgumentNullException.ThrowIfNull(currentKeys);

        var file = LoadModule(moduleName);
        // A different-version file is already invisible to reads and will be
        // replaced wholesale on the next PutClaim; touching it here would only
        // churn it under the current version without the claims to back it.
        if (file.Version != _version) return;

        var stale = file.Entries
            .Where(kv => !ulong.TryParse(kv.Key, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var k)
                || !currentKeys.Contains(k))
            .Select(kv => kv.Key)
            .ToList();
        if (stale.Count == 0) return;

        foreach (var k in stale) file.Entries.Remove(k);
        _dirtyModules.Add(moduleName);
    }

    // ----- Persistence -----

    /// <summary>Write every dirty cache file to disk, creating the directory.</summary>
    public void Flush()
    {
        if (_dirtyModules.Count == 0) return;

        try
        {
            Directory.CreateDirectory(_cacheDir);

            foreach (var moduleName in _dirtyModules)
            {
                var path = Path.Combine(_cacheDir, CacheFileName(moduleName));
                File.WriteAllText(path, JsonSerializer.Serialize(_modules[moduleName], JsonOptions));
            }
            _dirtyModules.Clear();
            PurgeLegacyFiles();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or JsonException)
        {
            // A cache write failure (disk full, locked file, permission issue)
            // must never break the build — the cache is best-effort.
        }
    }

    // Remove cache files written under the pre-collision-free naming scheme
    // (`<sanitized>.json`, no `-<16hex>` suffix). A developer with a cache from
    // before that change would otherwise keep those orphans forever: they hold
    // a module's entries under a now-unused path, so LoadAllEntries would read
    // their (soon-stale) entries alongside the new-scheme file indefinitely —
    // the very phantom #427 fixes.
    // The purged modules simply re-discharge on the next run (best-effort cache).
    // One-time in practice: after the first flush no legacy-named file remains.
    private void PurgeLegacyFiles()
    {
        string[] files;
        try
        {
            files = Directory.GetFiles(_cacheDir, "*.json");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            return;
        }

        foreach (var path in files)
        {
            if (IsCurrentSchemeName(Path.GetFileName(path))) continue;
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    // A current-scheme file name ends with `-<16 lowercase-hex>.json` (the
    // StableHash suffix CacheFileName appends). Anything else is legacy or
    // foreign and is safe to purge — only this class writes the cache dir.
    private static bool IsCurrentSchemeName(string fileName)
    {
        const string ext = ".json";
        if (!fileName.EndsWith(ext, StringComparison.Ordinal)) return false;
        var baseName = fileName.Substring(0, fileName.Length - ext.Length);
        // "<prefix>-" + 16 hex digits → prefix can be empty, so length >= 17.
        if (baseName.Length < 17) return false;
        if (baseName[baseName.Length - 17] != '-') return false;
        for (int i = baseName.Length - 16; i < baseName.Length; i++)
        {
            var c = baseName[i];
            var isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
            if (!isHex) return false;
        }
        return true;
    }

    /// <summary>
    /// Read every cached function-attached claim under <paramref name="rootDir"/>
    /// for the current toolchain build, pairing each with its cache key, without
    /// discharging anything.
    /// </summary>
    public static IReadOnlyList<CachedEntry> LoadAllEntries(string rootDir) =>
        LoadAllEntries(rootDir, TrulicVersion.ProofCacheKey);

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
                if (kv.Value is not null && ulong.TryParse(kv.Key, System.Globalization.NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var key))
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

        var path = Path.Combine(_cacheDir, CacheFileName(moduleName));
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
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A corrupt, locked, or unreadable cache file must never break a
            // build — treat any read failure (malformed JSON, a sharing
            // violation from a concurrent process/LSP, a permission error) as
            // an empty cache.
            return null;
        }
    }

    private static string Key(ulong value) => value.ToString("x16", CultureInfo.InvariantCulture);

    /// <summary>
    /// The on-disk file name for a module's cache. Sanitizing the module name
    /// alone is not collision-free: distinct names collapse onto one path when
    /// they differ only by a filesystem-invalid character (both map to <c>_</c>),
    /// or only by case on a case-insensitive filesystem (<c>Orders</c> /
    /// <c>orders</c>) — and <c>_modules</c> is keyed by the exact name, so the
    /// last <see cref="Flush"/> silently discards the other module's entries
    /// (#482). Appending a hash of the exact, case-sensitive name makes the path
    /// collision-free on every filesystem while the sanitized (length-capped)
    /// prefix keeps the file browsable.
    /// </summary>
    private static string CacheFileName(string moduleName) =>
        SanitizePrefix(moduleName) + "-" + StableHash(moduleName).ToString("x16", CultureInfo.InvariantCulture) + ".json";

    private static string SanitizePrefix(string moduleName)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = moduleName.Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray();
        var s = new string(chars);
        // Cap the readable prefix so a long module name plus the hash suffix
        // stays comfortably under filesystem path limits; the hash carries
        // uniqueness, so truncation never introduces a collision.
        return s.Length <= 64 ? s : s.Substring(0, 64);
    }

    // FNV-1a over the exact UTF-16 code units (case-sensitive), matching the
    // hash style used elsewhere in the verifier. Collision probability across
    // distinct module names is ~2^-64 — negligible for a per-workspace cache.
    private static ulong StableHash(string value)
    {
        unchecked
        {
            ulong h = 0xcbf29ce484222325UL;
            foreach (var c in value) { h ^= c; h *= 0x100000001b3UL; }
            return h;
        }
    }

    private sealed class ModuleCacheFile
    {
        private Dictionary<string, CachedClaim> _entries = new(StringComparer.Ordinal);

        public string Version { get; set; } = "";

        // Coalesce null on set so a hand-corrupted file with `"entries": null`
        // deserializes to an empty map rather than a null that would later
        // throw on iteration, indexing, or Clear().
        public Dictionary<string, CachedClaim> Entries
        {
            get => _entries;
            set => _entries = value ?? new(StringComparer.Ordinal);
        }
    }
}
