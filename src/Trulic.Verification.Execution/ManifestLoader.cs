using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Verification;

public sealed record ManifestLoadProblem(string ManifestType, string Message);

public sealed record ManifestDiscovery(
    IReadOnlyList<VerifyEntry> Entries,
    IReadOnlyList<ClaimDescriptor> Descriptors,
    IReadOnlyList<ManifestLoadProblem> Problems);

public static class ManifestLoader
{
    private const string ManifestTypeName = "__TrulicVerificationManifest";
    private const string EntriesFieldName = "VerifyEntries";
    private const string DescriptorsFieldName = "ClaimDescriptors";

    public static IReadOnlyList<VerifyEntry> DiscoverEntries(Assembly assembly) =>
        Discover(assembly).Entries;

    public static ManifestDiscovery Discover(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        var entries = new List<VerifyEntry>();
        var descriptors = new List<ClaimDescriptor>();
        var problems = new List<ManifestLoadProblem>();

        foreach (var type in SafeGetTypes(assembly))
        {
            if (type.Name != ManifestTypeName) continue;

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
