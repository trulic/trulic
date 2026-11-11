using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO.Hashing;
using System.Linq;
using System.Numerics;
using System.Reflection;

namespace Trulic.Verification;

/// <summary>
/// The Trulic toolchain version and the proof-cache version axis.
/// <see cref="Current"/> is the release version MinVer stamps from the latest
/// reachable git tag (the single source of truth for every version number).
/// <see cref="ProofCacheKey"/> is the version axis of the proof-cache key
/// <c>{logicHash, toolchainVersion}</c> (ADR-0002, amended for #786): the
/// release version plus a fingerprint of the toolchain assemblies that decide
/// a claim. A release changes the version; a code change to the prover
/// changes the fingerprint; a rebuild of the same source in the same
/// configuration and directory changes neither, because a deterministic
/// compilation keeps its MVID.
/// </summary>
public static class TrulicVersion
{
    /// <summary>The current toolchain version string (e.g. <c>"0.2.0"</c>).</summary>
    public static string Current { get; } = Resolve();

    /// <summary>
    /// The proof-cache version axis: <c>&lt;Current&gt;+&lt;fingerprint&gt;</c>,
    /// where the fingerprint is <see cref="ToolchainFingerprint"/> over the
    /// MVIDs of <see cref="ToolchainAssemblies"/>. Two toolchain builds share
    /// it only when every assembly that decides a claim is byte-identical.
    /// </summary>
    public static string ProofCacheKey => s_proofCacheKey.Value;

    // Lazy so an assembly that fails to load surfaces where the cache is
    // opened, not as a type-initialization failure that also takes Current
    // (and every CLI command) down with it.
    private static readonly Lazy<string> s_proofCacheKey = new(() =>
        Current + "+" + ToolchainFingerprint(ToolchainAssemblies().Select(a => a.ManifestModule.ModuleVersionId)));

    /// <summary>
    /// The assemblies whose code decides a claim's outcome: this assembly and
    /// its reference closure restricted to <c>Trulic.*</c> and the Z3 binding,
    /// plus the loaded Decimal and BigInteger implementation assemblies.
    /// Derived from assembly metadata, not a hand-written list, so a new Trulic
    /// dependency of the verifier enters the fingerprint without an edit here.
    /// Ordered by simple name for a stable listing; the fingerprint does not
    /// depend on that order.
    /// </summary>
    internal static IReadOnlyList<Assembly> ToolchainAssemblies()
    {
        var byName = new SortedDictionary<string, Assembly>(StringComparer.Ordinal);
        var pending = new Stack<Assembly>();
        var root = typeof(TrulicVersion).Assembly;
        foreach (var producer in new[] { root, typeof(decimal).Assembly, typeof(BigInteger).Assembly })
        {
            if (byName.TryAdd(producer.GetName().Name!, producer)) pending.Push(producer);
        }
        while (pending.Count > 0)
        {
            foreach (var reference in pending.Pop().GetReferencedAssemblies())
            {
                if (!IsToolchainAssembly(reference.Name) || byName.ContainsKey(reference.Name!)) continue;
                var loaded = Assembly.Load(reference);
                byName.TryAdd(reference.Name!, loaded);
                pending.Push(loaded);
            }
        }
        return byName.Values.ToList();
    }

    private static bool IsToolchainAssembly(string? name) =>
        name is not null
        && (name.StartsWith("Trulic.", StringComparison.Ordinal) || name == "Microsoft.Z3");

    /// <summary>
    /// A 64-bit hex fingerprint over a set of module version ids, independent
    /// of their order. Non-cryptographic: a collision between two toolchain
    /// builds replays one build's verdicts under the other, at the same
    /// 2^-64 rate the claim key already accepts (ADR-0002).
    /// </summary>
    internal static string ToolchainFingerprint(IEnumerable<Guid> moduleVersionIds)
    {
        var hash = new XxHash64();
        foreach (var id in moduleVersionIds.OrderBy(id => id))
            hash.Append(id.ToByteArray());
        return hash.GetCurrentHashAsUInt64().ToString("x16", CultureInfo.InvariantCulture);
    }

    private static string Resolve()
    {
        var info = typeof(TrulicVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (string.IsNullOrEmpty(info))
            return "0.0.0";

        // Strip any source-revision build metadata ("0.2.0+abc123") so the
        // version reads as the release; ProofCacheKey carries build identity.
        var plus = info!.IndexOf('+');
        return plus >= 0 ? info.Substring(0, plus) : info;
    }
}
