using System.IO;
using System.Linq;
using System.Reflection;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// The values the test project records with
/// <see cref="AssemblyMetadataAttribute"/>, which is how a test reaches a path
/// that the build knows and the output directory does not.
/// </summary>
internal static class RecordedProjectMetadata
{
    /// <summary>The repository the test assembly was built from.</summary>
    public static string RepositoryRoot => Path.GetFullPath(Value("TrulicRepositoryRoot"));

    public static string Value(string key)
    {
        var value = typeof(RecordedProjectMetadata).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == key)
            ?.Value;
        Assert.False(string.IsNullOrEmpty(value), $"the test project must record {key}");
        return value!;
    }
}
