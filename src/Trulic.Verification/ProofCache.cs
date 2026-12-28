using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Compiler.Lowering;

namespace Trulic.Verification;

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
    CrossCheck? CrossCheck = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ConfirmedDefect? Defect = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SampleMeasurement? Sample = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<int>? SolverInputs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Help = null);

public sealed record CachedOutcome(int Decision, BranchSiteKind Kind, int OutcomeId);

public sealed record CachedEntry(ulong ClaimKey, CachedClaim Claim);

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

    public string CacheDirectory => _cacheDir;

    private ProofCache(string cacheDir, string version)
    {
        _cacheDir = cacheDir;
        _version = version;
    }

    public static ProofCache ForRoot(string rootDir) =>
        ForRoot(rootDir, TrulicVersion.ProofCacheKey);

    public static ProofCache ForRoot(string rootDir, string version)
    {
        ArgumentNullException.ThrowIfNull(rootDir);
        ArgumentNullException.ThrowIfNull(version);
        var dir = Path.Combine(rootDir, ".trulic", "proof-cache");
        return new ProofCache(dir, version);
    }

    // ----- Function-attached (forall) -----

    public bool TryGetClaim(string moduleName, ulong claimKey, out CachedClaim claim)
    {
        var file = LoadModule(moduleName);
        if (file.Version == _version && file.Entries.TryGetValue(Key(claimKey), out var found) && found is not null)
        {
            claim = found;
            return true;
        }
        claim = null!;
        return false;
    }

    public void PutClaim(string moduleName, ulong claimKey, CachedClaim claim)
    {
        ArgumentNullException.ThrowIfNull(claim);
        var file = LoadModule(moduleName);
        if (file.Version != _version)
        {
            file.Version = _version;
            file.Entries.Clear();
        }

        var key = Key(claimKey);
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

    public void ReconcileModule(string moduleName, IReadOnlySet<ulong> currentKeys)
    {
        ArgumentNullException.ThrowIfNull(moduleName);
        ArgumentNullException.ThrowIfNull(currentKeys);

        var file = LoadModule(moduleName);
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
        }
    }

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

    public static IReadOnlyList<CachedEntry> LoadAllEntries(string rootDir) =>
        LoadAllEntries(rootDir, TrulicVersion.ProofCacheKey);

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
            return null;
        }
    }

    private static string Key(ulong value) => value.ToString("x16", CultureInfo.InvariantCulture);

    private static string CacheFileName(string moduleName) =>
        SanitizePrefix(moduleName) + "-" + StableHash(moduleName).ToString("x16", CultureInfo.InvariantCulture) + ".json";

    private static string SanitizePrefix(string moduleName)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = moduleName.Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray();
        var s = new string(chars);
        return s.Length <= 64 ? s : s.Substring(0, 64);
    }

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

        public Dictionary<string, CachedClaim> Entries
        {
            get => _entries;
            set => _entries = value ?? new(StringComparer.Ordinal);
        }
    }
}
