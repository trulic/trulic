using System.Reflection;
using System.Text.RegularExpressions;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Tests.CodeGen;

public class FrameworkEmissionQualificationTests
{
    [Fact]
    public void EveryOwnedFrameworkReference_IsGlobalAndUsedByCodegen()
    {
        var fields = typeof(EmittedFrameworkTypeNames)
            .GetFields(BindingFlags.NonPublic | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .OrderBy(field => field.Name, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(34, fields.Count);

        var values = fields
            .Select(field => Assert.IsType<string>(field.GetRawConstantValue()))
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(values.Count, values.Distinct(StringComparer.Ordinal).Count());
        Assert.All(values, value => Assert.StartsWith("global::System.", value, StringComparison.Ordinal));
        Assert.Equal(
            values,
            EmittedFrameworkTypeNames.Owned.OrderBy(value => value, StringComparer.Ordinal));

        var codegen = Path.Combine(
            GoldenFile.RepoRoot(), "src", "Trulic.Compiler", "CodeGen");
        var sources = string.Join(
            "\n",
            Directory.GetFiles(codegen, "*.cs")
                .Select(File.ReadAllText));
        var referenced = Regex.Matches(
                sources, @"EmittedFrameworkTypeNames\.(?<name>[A-Za-z0-9_]+)")
            .Select(match => match.Groups["name"].Value)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(
            fields.Select(field => field.Name).OrderBy(name => name, StringComparer.Ordinal),
            referenced.OrderBy(name => name, StringComparer.Ordinal));
    }
}
