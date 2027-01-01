using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Trulic.HostTesting;

/// <summary>The cases that ran, their steps, and what the host exposed. Write its text to the output of the test, because a
/// check that passes can still have parts that the host did not expose.</summary>
public sealed class HostReport
{
    private readonly string _text;
    private readonly Assembly _domain;
    private readonly RecordedCase[] _cases;

    internal HostReport(string text, Assembly domain, RecordedCase[] cases) =>
        (_text, _domain, _cases) = (text, domain, cases);

    /// <summary>The report for the test log, with the values of the steps.</summary>
    public override string ToString() => _text;

    /// <summary>Export the comparisons without values or case names for <c>trulic map</c> and <c>trulic show</c>.</summary>
    /// <param name="test">The test method that ran the check.</param>
    /// <param name="application">The loaded application and helper assemblies under test. The report includes the domain library automatically.</param>
    public string ToJson(MethodInfo test, params Assembly[] application)
    {
        ArgumentNullException.ThrowIfNull(test);
        ArgumentNullException.ThrowIfNull(application);
        if (application.Length == 0 || application.Contains(null))
            throw new ArgumentException("Select the application assemblies under test.", nameof(application));
        var fixture = test.DeclaringType;
        if (fixture?.IsGenericType == true) fixture = fixture.GetGenericTypeDefinition();
        var name = $"{fixture?.FullName}.{test.Name}";
        if (!HostTestRecord.IsTestName(name))
            throw new ArgumentException("Select a named test method on a test class.", nameof(test));
        var files = application.Append(_domain).Distinct().OrderBy(a => a.FullName, StringComparer.Ordinal).ToArray();
        if (files.Select(a => a.FullName).Distinct().Count() != files.Length)
            throw new ArgumentException("Select each assembly identity only once.", nameof(application));
        var hashes = files.Select(Digest).ToArray();
        var report = new HostTestRecord(1, name, hashes,
            hashes[Array.IndexOf(files, _domain)], _cases);
        return JsonSerializer.Serialize(report, HostTestRecord.Json);
    }

    private static string Digest(Assembly assembly)
    {
        using var file = File.OpenRead(assembly.Location);
        using var image = new PEReader(file);
        var metadata = image.GetMetadataReader();
        if (metadata.GetGuid(metadata.GetModuleDefinition().Mvid) != assembly.ManifestModule.ModuleVersionId)
            throw new InvalidDataException("A selected assembly has changed since the test loaded it.");
        file.Position = 0;
        return Convert.ToHexStringLower(SHA256.HashData(file));
    }
}
