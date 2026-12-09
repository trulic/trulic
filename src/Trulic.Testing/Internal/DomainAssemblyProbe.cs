using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;

namespace Trulic.Testing.Internal;

internal static class DomainAssemblyProbe
{
    internal static readonly string RuntimeAssemblyName =
        AssemblyNameOf(typeof(Runtime.Internal.Verification.VerifyEntry));

    private static readonly string[] OwnAssemblies =
    {
        AssemblyNameOf(typeof(TrulicTestFramework)),
        AssemblyNameOf(typeof(Verification.ManifestLoader)),
        RuntimeAssemblyName,
    };

    public static bool IsOwnAssembly(string simpleName) =>
        Array.Exists(OwnAssemblies, own =>
            string.Equals(own, simpleName, StringComparison.OrdinalIgnoreCase));

    private static string AssemblyNameOf(Type type) =>
        type.Assembly.GetName().Name ?? type.Assembly.FullName ?? string.Empty;

    public static bool ReferencesRuntime(string assemblyPath)
    {
        using var stream = File.OpenRead(assemblyPath);
        using var peReader = new PEReader(stream);
        if (!peReader.HasMetadata) return false;

        var metadata = peReader.GetMetadataReader();
        foreach (var handle in metadata.AssemblyReferences)
        {
            var name = metadata.GetString(metadata.GetAssemblyReference(handle).Name);
            if (string.Equals(name, RuntimeAssemblyName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static IReadOnlyList<Assembly> Load(
        string directory, ICollection<DiscoveryProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(problems);

        var loaded = new List<Assembly>();
        if (!Directory.Exists(directory))
        {
            problems.Add(new DiscoveryProblem(
                directory, "The probe directory does not exist."));
            return loaded;
        }

        var candidates = new List<string>(Directory.EnumerateFiles(directory, "*.dll"));
        candidates.Sort(StringComparer.Ordinal);

        foreach (var path in candidates)
        {
            if (IsOwnAssembly(Path.GetFileNameWithoutExtension(path))) continue;

            bool referencesRuntime;
            try
            {
                referencesRuntime = ReferencesRuntime(path);
            }
            catch (BadImageFormatException)
            {
                continue;
            }
            catch (IOException ex)
            {
                problems.Add(new DiscoveryProblem(path, Unreadable(ex)));
                continue;
            }
            catch (UnauthorizedAccessException ex)
            {
                problems.Add(new DiscoveryProblem(path, Unreadable(ex)));
                continue;
            }

            if (!referencesRuntime) continue;

            try
            {
                loaded.Add(LoadIntoDefaultContext(path));
            }
            catch (Exception ex) when (
                ex is BadImageFormatException or FileLoadException or FileNotFoundException)
            {
                problems.Add(new DiscoveryProblem(path, string.Format(
                    CultureInfo.InvariantCulture,
                    "This assembly names '{0}', so it may carry verification rows, but it "
                    + "could not be loaded: {1}",
                    RuntimeAssemblyName,
                    ex.Message)));
            }
        }

        return loaded;
    }

    private static Assembly LoadIntoDefaultContext(string path)
    {
        var assemblyName = AssemblyName.GetAssemblyName(path);
        try
        {
            return AssemblyLoadContext.Default.LoadFromAssemblyName(assemblyName);
        }
        catch (FileNotFoundException)
        {
            return AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(path));
        }
    }

    private static string Unreadable(Exception ex) => string.Format(
        CultureInfo.InvariantCulture,
        "This file could not be read, so the probe cannot tell whether it carries "
        + "verification rows: {0}",
        ex.Message);
}
