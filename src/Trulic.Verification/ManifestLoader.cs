using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Trulic.Runtime.Verification;

namespace Trulic.Verification;

/// <summary>
/// Discovers <c>__TrulicVerificationManifest.VerifyEntries</c> arrays
/// inside a loaded assembly emitted by the Trulic source generator
/// (ADR-0002 #264). One assembly may contain multiple manifest types
/// — one per <c>.trulic</c> module — and this loader aggregates entries
/// across all of them.
/// <para>
/// Discovery is by known type name (<c>__TrulicVerificationManifest</c>)
/// rather than by attribute scanning, per the 2026-05-27 grilling
/// (Q2 → option b). The shape of the static class is a versioned ABI
/// the generator commits to.
/// </para>
/// </summary>
public static class ManifestLoader
{
    private const string ManifestTypeName = "__TrulicVerificationManifest";
    private const string EntriesFieldName = "VerifyEntries";

    /// <summary>
    /// Walks every type in <paramref name="assembly"/>, picks the ones
    /// named <c>__TrulicVerificationManifest</c>, and returns the
    /// concatenated <c>VerifyEntries</c> from each.
    /// </summary>
    public static IReadOnlyList<VerifyEntry> DiscoverEntries(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        var entries = new List<VerifyEntry>();
        foreach (var type in SafeGetTypes(assembly))
        {
            if (type.Name != ManifestTypeName) continue;

            // The field is a static readonly IReadOnlyList<VerifyEntry>;
            // the source generator emits it as a public member so reflection
            // can pick it up without BindingFlags.NonPublic.
            var field = type.GetField(
                EntriesFieldName, BindingFlags.Public | BindingFlags.Static);
            if (field is null) continue;

            if (field.GetValue(null) is IEnumerable<VerifyEntry> typed)
            {
                entries.AddRange(typed);
            }
        }

        return entries;
    }

    /// <summary>
    /// Wraps <see cref="Assembly.GetTypes"/> with a tolerant fallback so a
    /// single malformed type reference in the loaded assembly does not
    /// kill discovery of the manifest types entirely.
    /// </summary>
    private static IEnumerable<Type> SafeGetTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(t => t is not null).Cast<Type>();
        }
    }
}
