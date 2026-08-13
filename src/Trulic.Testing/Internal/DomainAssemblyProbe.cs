using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Trulic.Testing.Internal;

/// <summary>
/// Finds the adopter's domain assemblies beside the test assembly. The
/// manifests live in a referenced project, not in the test application, so the
/// framework has to look at the whole output directory.
/// <para>
/// The filter reads metadata only: an assembly that does not reference
/// <c>Trulic.Runtime</c> carries no manifest, and reading its assembly-reference
/// table costs no type load. Only the assemblies that pass are loaded.
/// </para>
/// </summary>
internal static class DomainAssemblyProbe
{
    /// <summary>
    /// The assembly a manifest-bearing assembly has to reference, read from the
    /// type the manifest holds.
    /// </summary>
    internal static readonly string RuntimeAssemblyName =
        AssemblyNameOf(typeof(Runtime.Verification.VerifyEntry));

    /// <summary>
    /// The assemblies this framework brings with it. Every one of them lands in
    /// an adopter's output directory, and the execution core carries a manifest
    /// of its own — the toolchain dogfoods Trulic. Reporting those rows would
    /// put the toolchain's policy in the adopter's test tree, and would also
    /// leave a project with no domain reference looking populated, which is the
    /// silent-zero run ADR-0025 exists to prevent. The names are read from the
    /// types, so a rename follows them.
    /// </summary>
    private static readonly string[] OwnAssemblies =
    {
        AssemblyNameOf(typeof(TrulicTestFramework)),
        AssemblyNameOf(typeof(Verification.ManifestLoader)),
        RuntimeAssemblyName,
    };

    /// <summary>Whether the framework brings this assembly itself.</summary>
    public static bool IsOwnAssembly(string simpleName) =>
        Array.Exists(OwnAssemblies, own =>
            string.Equals(own, simpleName, StringComparison.OrdinalIgnoreCase));

    private static string AssemblyNameOf(Type type) =>
        type.Assembly.GetName().Name ?? type.Assembly.FullName ?? string.Empty;

    /// <summary>
    /// Whether the file at <paramref name="assemblyPath"/> names
    /// <c>Trulic.Runtime</c> in its assembly-reference table.
    /// </summary>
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

    /// <summary>
    /// Loads every assembly in <paramref name="directory"/> that references
    /// <c>Trulic.Runtime</c>. A file the probe cannot read becomes a problem
    /// rather than a silent omission.
    /// </summary>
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
                // A native library beside the managed output. It can carry no
                // manifest, so it is not a problem worth reporting.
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
                loaded.Add(Assembly.LoadFrom(path));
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

    private static string Unreadable(Exception ex) => string.Format(
        CultureInfo.InvariantCulture,
        "This file could not be read, so the probe cannot tell whether it carries "
        + "verification rows: {0}",
        ex.Message);
}
