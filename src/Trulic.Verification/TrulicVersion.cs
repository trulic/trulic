using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO.Hashing;
using System.Linq;
using System.Numerics;
using System.Reflection;

namespace Trulic.Verification;

public static class TrulicVersion
{
    public static string Current { get; } = Resolve();

    /// <summary>The release this toolchain is, or null for a build between two releases: MinVer then adds the number of
    /// commits since the tag to the prerelease, as in <c>0.5.0-alpha.0.12</c>.</summary>
    public static string? Release { get; } = ReleaseOf(Current);

    internal static string? ReleaseOf(string version) =>
        version.IndexOf('-') is var dash && dash >= 0 && version.Substring(dash).Split('.').Length > 2 ? null : version;

    public static string ProofCacheKey => s_proofCacheKey.Value;

    private static readonly Lazy<string> s_proofCacheKey = new(() =>
        Current + "+" + ToolchainFingerprint(ToolchainAssemblies().Select(a => a.ManifestModule.ModuleVersionId)));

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

        var plus = info!.IndexOf('+');
        return plus >= 0 ? info.Substring(0, plus) : info;
    }
}
