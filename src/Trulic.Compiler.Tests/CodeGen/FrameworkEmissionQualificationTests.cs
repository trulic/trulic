using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Tests.CodeGen;

public class FrameworkEmissionQualificationTests
{
    private static readonly HashSet<string> SourceTypeSpellings =
    [
        "System.Guid",
        "System.DateTimeOffset",
        "System.DateTime",
        "System.DateOnly",
        "System.TimeOnly",
        "System.TimeSpan",
    ];

    [Fact]
    public void EveryOwnedFrameworkReference_IsGlobalAndUsedByCodegen()
    {
        var fields = typeof(EmittedFrameworkTypeNames)
            .GetFields(BindingFlags.NonPublic | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .OrderBy(field => field.Name, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(39, fields.Count);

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

    [Fact]
    public void CSharpOutputTemplates_DoNotBypassFrameworkNameOwner()
    {
        var codegen = Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler", "CodeGen");
        var analysis = Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler", "Analysis");
        var population = Directory.GetFiles(codegen, "*.cs")
            .Concat(
            [
                Path.Combine(analysis, "HostInstantFormats.cs"),
                Path.Combine(analysis, "TemporalMembers.cs"),
            ]);
        var violations = population
            .SelectMany(path => FindCaptureProneFrameworkText(File.ReadAllText(path))
                .Select(text => $"{Path.GetFileName(path)}: {text}"))
            .OrderBy(text => text, StringComparer.Ordinal)
            .ToList();

        Assert.Empty(violations);
    }

    [Fact]
    public void CSharpOutputTemplateGate_DetectsNewRawFrameworkReference()
    {
        var source = """
            static string Emit() => "public System.Uri Value { get; }";
            """;

        Assert.Equal(
            ["public System.Uri Value { get; }"],
            FindCaptureProneFrameworkText(source));
    }

    private static List<string> FindCaptureProneFrameworkText(string source)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        return root.DescendantTokens()
            .Where(token => token.IsKind(SyntaxKind.StringLiteralToken)
                || token.IsKind(SyntaxKind.InterpolatedStringTextToken))
            .Select(token => token.ValueText)
            .Where(text => ContainsRawSystemReference(text)
                && !SourceTypeSpellings.Contains(text)
                && !string.Equals(text.Trim(), "using System.Linq;", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(text => text, StringComparer.Ordinal)
            .ToList();
    }

    private static bool ContainsRawSystemReference(string text)
    {
        for (var index = text.IndexOf("System.", StringComparison.Ordinal);
             index >= 0;
             index = text.IndexOf("System.", index + "System.".Length, StringComparison.Ordinal))
        {
            if (index < "global::".Length
                || !string.Equals(
                    text.Substring(index - "global::".Length, "global::".Length),
                    "global::",
                    StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }
}
