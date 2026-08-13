using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Trulic.Runtime.Verification;

namespace Trulic.Verification;

/// <summary>
/// A manifest type discovery could not read. The most common cause is a
/// domain assembly bound to a different <c>Trulic.Runtime</c>: the
/// <c>VerifyEntries</c> field then holds a namesake
/// <see cref="VerifyEntry"/> of another assembly identity, the cast fails,
/// and the rows are invisible. Reporting the problem keeps a zero-row run
/// from looking like a passing run (ADR-0025).
/// </summary>
/// <param name="ManifestType">Assembly-qualified name of the manifest type.</param>
/// <param name="Message">Human-readable detail, naming both runtime identities.</param>
public sealed record ManifestLoadProblem(string ManifestType, string Message);

/// <summary>
/// Everything one assembly's manifest types yielded: the executable
/// <c>verify</c> rows, the <c>proof</c> / <c>conjecture</c> descriptors that
/// declare a tier the manifest cannot discharge (ADR-0024), and the
/// manifests discovery could not read.
/// </summary>
public sealed record ManifestDiscovery(
    IReadOnlyList<VerifyEntry> Entries,
    IReadOnlyList<ClaimDescriptor> Descriptors,
    IReadOnlyList<ManifestLoadProblem> Problems);

/// <summary>
/// Discovers <c>__TrulicVerificationManifest</c> arrays inside a loaded
/// assembly emitted by the Trulic source generator (ADR-0002 #264). One
/// assembly may contain multiple manifest types — one per <c>.trulic</c>
/// module — and this loader aggregates across all of them.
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
    private const string DescriptorsFieldName = "ClaimDescriptors";

    /// <summary>
    /// Walks every type in <paramref name="assembly"/>, picks the ones
    /// named <c>__TrulicVerificationManifest</c>, and returns the
    /// concatenated <c>VerifyEntries</c> from each.
    /// </summary>
    public static IReadOnlyList<VerifyEntry> DiscoverEntries(Assembly assembly) =>
        Discover(assembly).Entries;

    /// <summary>
    /// <see cref="DiscoverEntries"/> plus the claim descriptors and the load
    /// problems. A caller that reports discovery to a person reads this one:
    /// an unreadable manifest must become a visible error, never a missing
    /// row.
    /// </summary>
    public static ManifestDiscovery Discover(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        var entries = new List<VerifyEntry>();
        var descriptors = new List<ClaimDescriptor>();
        var problems = new List<ManifestLoadProblem>();

        foreach (var type in SafeGetTypes(assembly))
        {
            if (type.Name != ManifestTypeName) continue;

            // The fields are static readonly IReadOnlyList<T>; the source
            // generator emits them as public members so reflection can pick
            // them up without BindingFlags.NonPublic.
            var field = type.GetField(
                EntriesFieldName, BindingFlags.Public | BindingFlags.Static);
            if (field is null) continue;

            if (field.GetValue(null) is IEnumerable<VerifyEntry> typed)
            {
                entries.AddRange(typed);
            }
            else
            {
                problems.Add(UnreadableField(type, field));
                continue;
            }

            // ADR-0024's descriptors are newer than the manifest ABI, so an
            // assembly an older generator built has no such field. Its verify
            // rows still count.
            var descriptorField = type.GetField(
                DescriptorsFieldName, BindingFlags.Public | BindingFlags.Static);
            if (descriptorField is null) continue;

            if (descriptorField.GetValue(null) is IEnumerable<ClaimDescriptor> typedDescriptors)
            {
                descriptors.AddRange(typedDescriptors);
            }
            else
            {
                problems.Add(UnreadableField(type, descriptorField));
            }
        }

        return new ManifestDiscovery(entries, descriptors, problems);
    }

    private static ManifestLoadProblem UnreadableField(Type manifestType, FieldInfo field)
    {
        var expected = typeof(VerifyEntry).Assembly;
        return new ManifestLoadProblem(
            manifestType.AssemblyQualifiedName ?? manifestType.FullName ?? manifestType.Name,
            $"'{manifestType.FullName}.{field.Name}' is typed '{field.FieldType}', which the " +
            $"verification runtime cannot read. That type comes from '{Identify(field.FieldType)}'; " +
            $"the runtime reads '{Identify(expected)}'. The two builds bind different " +
            "Trulic.Runtime assemblies, so the manifest rows are invisible.");
    }

    /// <summary>
    /// The assembly identity behind a manifest field's element type. Generic
    /// arguments and the array element type are searched first, so the answer
    /// names the assembly the foreign <see cref="VerifyEntry"/> came from
    /// rather than the assembly that declares <c>IReadOnlyList</c>.
    /// </summary>
    private static string Identify(Type fieldType)
    {
        foreach (var candidate in ElementCandidates(fieldType))
        {
            if (!candidate.Assembly.Equals(typeof(object).Assembly))
                return Identify(candidate.Assembly);
        }
        return Identify(fieldType.Assembly);
    }

    private static string Identify(Assembly assembly) =>
        assembly.FullName ?? assembly.GetName().Name ?? "<unknown assembly>";

    private static IEnumerable<Type> ElementCandidates(Type fieldType)
    {
        if (fieldType.IsArray && fieldType.GetElementType() is { } element)
            yield return element;
        foreach (var argument in fieldType.GetGenericArguments())
            yield return argument;
        yield return fieldType;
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
