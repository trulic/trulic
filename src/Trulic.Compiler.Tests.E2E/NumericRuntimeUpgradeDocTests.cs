namespace Trulic.Compiler.Tests.E2E;

public class NumericRuntimeUpgradeDocTests
{
    [Fact]
    public void UpgradeGate_CoversEveryNativeTestProject()
    {
        var root = GoldenFile.RepoRoot();
        var projects = Directory.GetFiles(Path.Combine(root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .Where(path => Path.GetFileNameWithoutExtension(path).EndsWith(".Tests", StringComparison.Ordinal)
                || System.Xml.Linq.XDocument.Load(path).Descendants("IsTestProject").Any(e => e.Value == "true"))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/')).Order().ToArray();
        Assert.Equal(7, projects.Length);
        var text = File.ReadAllText(Path.Combine(root, "docs/testing/numeric-runtime-upgrade.md"));
        var documented = System.Text.RegularExpressions.Regex.Matches(text, "'([^']+\\.csproj)'")
            .Select(match => match.Groups[1].Value).Order().ToArray();
        Assert.Equal(projects, documented);
    }
}
