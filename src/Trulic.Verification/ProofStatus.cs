using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Compiler.Ast;

namespace Trulic.Verification;

/// <summary>
/// Reports the cached state of <c>verify … forall</c> claims without
/// discharging anything (#207). Backs <c>compile proof status</c> and the committable
/// <c>proof-status.json</c> sidecar.
/// </summary>
public static class ProofStatus
{
    /// <summary>One row of <c>compile proof status</c>.</summary>
    /// <param name="EntryName">Claim entry name (e.g. <c>forall_Double_…</c>).</param>
    /// <param name="TargetFunction">Module-qualified function the claim is attached to.</param>
    /// <param name="SourceFile">Originating <c>.trulic</c> file.</param>
    /// <param name="State">
    /// Cached four-state outcome, or null when the claim exists in source but
    /// has never been discharged (not yet cached).
    /// </param>
    /// <param name="IsStale">
    /// True when a cached entry's logic has since drifted — its key no longer
    /// matches any claim in the current source. A stale entry's
    /// <see cref="State"/> reflects the <em>old</em> logic and cannot be
    /// trusted until re-discharged.
    /// </param>
    /// <param name="Reason">Why a cached non-<c>Verified</c> outcome occurred, or Z3's refusal on a sampled claim.</param>
    /// <param name="ProofEvidence">The cached evidence solve, when one was requested.</param>
    /// <param name="SampledCases">
    /// How many cases the sampler ran, or null when it did not run. A
    /// <c>Verified</c> row with a count is sampled, not proven (#922).
    /// </param>
    public sealed record StatusRow(
        string EntryName,
        string TargetFunction,
        string SourceFile,
        VerificationState? State,
        bool IsStale,
        VerificationFailureReason? Reason = null,
        ProofEvidenceReport? ProofEvidence = null,
        int? SampledCases = null);

    /// <summary>
    /// Reconcile the cache under <paramref name="rootDir"/> against the claims
    /// in <paramref name="modules"/>: cached entries whose key still matches a
    /// current claim are fresh, cached entries whose key has drifted are
    /// stale, and current claims with no cache entry are reported with a null
    /// state (never discharged).
    /// </summary>
    public static IReadOnlyList<StatusRow> Compute(
        string rootDir,
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths)
    {
        ArgumentNullException.ThrowIfNull(rootDir);
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(modulePaths);

        var current = ProofClaimKeys.ForSource(modules, modulePaths);
        var cached = ProofCache.LoadAllEntries(rootDir);
        var cachedKeys = new HashSet<ulong>(cached.Select(e => e.ClaimKey));

        var rows = new List<StatusRow>();

        foreach (var entry in cached)
        {
            var isStale = !current.ContainsKey(entry.ClaimKey);
            rows.Add(new StatusRow(
                entry.Claim.EntryName,
                entry.Claim.TargetFunction,
                entry.Claim.SourceFile,
                entry.Claim.State,
                isStale,
                entry.Claim.Reason,
                entry.Claim.ProofEvidence,
                entry.Claim.SampledCases));
        }

        // Claims present in source but absent from the cache: never discharged.
        foreach (var kv in current)
        {
            if (cachedKeys.Contains(kv.Key)) continue;
            rows.Add(new StatusRow(
                kv.Value.EntryName,
                kv.Value.TargetFunction,
                kv.Value.SourceFile,
                State: null,
                IsStale: false));
        }

        return rows
            .OrderBy(r => r.SourceFile, StringComparer.Ordinal)
            .ThenBy(r => r.EntryName, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Write the committable <c>proof-status.json</c> sidecar from the cache
    /// under <paramref name="rootDir"/>. It carries claim identity, hash,
    /// four-state status, the sampler's case count, and requested proof
    /// evidence, so it diffs cleanly: a PR that breaks a claim flips an entry,
    /// a PR that turns a proven claim into a sampled one flips its count, a PR that changes logic flips
    /// the hash, and either way <c>git diff --exit-code</c> catches it.
    /// Returns the number of claims written.
    /// </summary>
    public static int ExportSidecar(string rootDir, string outputPath) =>
        ExportSidecar(rootDir, outputPath, TrulicVersion.ProofCacheKey, TrulicVersion.Current);

    /// <summary>
    /// Overload with one explicit version used as both the cache-key axis and
    /// the reported <c>trulicVersion</c>, for tests.
    /// </summary>
    public static int ExportSidecar(string rootDir, string outputPath, string version) =>
        ExportSidecar(rootDir, outputPath, version, version);

    // The sidecar reports the release version, not the cache-key axis: the
    // toolchain fingerprint identifies a local build, and the committed file
    // names the release its readers can install.
    private static int ExportSidecar(string rootDir, string outputPath, string cacheVersion, string trulicVersion)
    {
        ArgumentNullException.ThrowIfNull(rootDir);
        ArgumentNullException.ThrowIfNull(outputPath);

        var entries = ProofCache.LoadAllEntries(rootDir, cacheVersion);

        var claims = new SortedDictionary<string, SidecarClaim>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            // Key by the module-qualified claim identity, not EntryName alone:
            // EntryName (forall_<fn>_<label>) omits the module, so two modules
            // that each define a same-named function with the same claim
            // label would collide and silently drop a claim from
            // the sidecar (and the returned count), defeating the CI diff gate.
            var key = $"{entry.Claim.TargetFunction}/{entry.Claim.EntryName}";
            claims[key] = new SidecarClaim
            {
                Target = entry.Claim.TargetFunction,
                ClaimHash = entry.ClaimKey.ToString("x16", CultureInfo.InvariantCulture),
                State = entry.Claim.State,
                SampledCases = entry.Claim.SampledCases,
                ProofEvidence = entry.Claim.ProofEvidence,
            };
        }

        var sidecar = new Sidecar
        {
            TrulicVersion = trulicVersion,
            // A claim over a zone reads the bundled release, and two releases
            // can put one payment on different days. Purity closes the
            // ambient-zone hole and not the data-version hole, so a discharged
            // claim names the data behind it (#795, ADR-0029).
            ZoneDataVersion = Runtime.Tzdb.ZoneDatabase.Version,
            Claims = claims,
        };

        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(outputPath, JsonSerializer.Serialize(sidecar, SidecarOptions));
        return claims.Count;
    }

    private static readonly JsonSerializerOptions SidecarOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private sealed class Sidecar
    {
        public string TrulicVersion { get; set; } = "";
        public string ZoneDataVersion { get; set; } = "";
        public SortedDictionary<string, SidecarClaim> Claims { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class SidecarClaim
    {
        public string Target { get; set; } = "";
        public string ClaimHash { get; set; } = "";
        public VerificationState State { get; set; }
        public int? SampledCases { get; set; }
        public ProofEvidenceReport? ProofEvidence { get; set; }
    }
}
