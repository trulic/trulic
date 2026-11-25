using System.Text.Json;
using Trulic.Compiler.Diagnostics;
namespace Trulic.Compiler.Tests.Analysis;
internal static class DifferentBaseAliasDiagnostics
{
    private static readonly Lazy<Dictionary<string, Diagnostic[]>> Expected = new(() =>
        JsonSerializer.Deserialize<Dictionary<string, Diagnostic[]>>(File.ReadAllText(Path.Combine(
            Trulic.Testing.GoldenFile.RepoRoot(), "src/Trulic.Compiler.Tests/Analysis/different-base-alias-diagnostics.json")))!);

    internal static void AssertBaseline(string key, IReadOnlyList<Diagnostic> actual) =>
        Assert.Equal(JsonSerializer.Serialize(Expected.Value[key]), JsonSerializer.Serialize(actual));
}
