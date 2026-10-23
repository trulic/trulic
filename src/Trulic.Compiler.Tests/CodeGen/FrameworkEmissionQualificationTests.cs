using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Tests.CodeGen;

public class FrameworkEmissionQualificationTests
{
    private static readonly ExactCensusEntry[] ExactNonOutputOccurrences =
    [
        new("CommonEmitter.cs", "MapType", "System.Guid", "System.Guid", 1),
        new("CommonEmitter.cs", "MapType", "System.DateTimeOffset", "System.DateTimeOffset", 1),
        new("CommonEmitter.cs", "MapType", "System.DateTime", "System.DateTime", 1),
        new("CommonEmitter.cs", "MapType", "System.DateOnly", "System.DateOnly", 1),
        new("CommonEmitter.cs", "MapType", "System.TimeOnly", "System.TimeOnly", 1),
        new("CommonEmitter.cs", "MapType", "System.TimeSpan", "System.TimeSpan", 1),
        new("ManifestEmitter.cs", "EmitFileHeader", "using System.Linq;", "System.Linq", 1),
    ];

    private static readonly CensusEntry[] NonOutputCensus =
    [
        new("CheckFailureDescriptor.cs", "InferCode", "List", 1),
        new("CommonEmitter.cs", "MapType", "Byte", 1),
        new("CommonEmitter.cs", "MapType", "DateOnly", 1),
        new("CommonEmitter.cs", "MapType", "DateTime", 1),
        new("CommonEmitter.cs", "MapType", "DateTimeOffset", 1),
        new("CommonEmitter.cs", "MapType", "DayOfWeek", 1),
        new("CommonEmitter.cs", "MapType", "Guid", 1),
        new("CommonEmitter.cs", "MapType", "TimeOnly", 1),
        new("CommonEmitter.cs", "MapType", "TimeSpan", 1),
        new("CommonEmitter.cs", "NamesThisTierMapped", "DayOfWeek", 1),
        new("CommonEmitter.cs", "NormalizeInstantExpr", "List", 2),
        new("CommonEmitter.cs", "RenderBoundType", "List", 1),
        new("CommonEmitter.cs", "ResolveType", "List", 1),
        new("CommonEmitter.cs", "StringLiteralScalars", "DateTime", 1),
        new("DocumentationHtmlEmitter.cs", "WriteAcceptedDebt", "Module", 1),
        new("DocumentationHtmlEmitter.cs", "WriteExternJustifications", "Module", 1),
        new("DocumentationHtmlEmitter.cs", "WriteObligationMap", "Module", 1),
        new("DocumentationHtmlEmitter.cs", "WriteTrustReport", "Module", 1),
        new("DocumentationMarkdownEmitter.cs", "EmitCore", "Module", 1),
        new("DocumentationMarkdownEmitter.cs", "WriteFieldsTable", "Type", 1),
        new("EmittedTypeNames.cs", "DayOfWeek", "DayOfWeek", 1),
        new("EmittedTypeNames.cs", "ForTag", "Attribute", 1),
        new("ExpressionEmitter.cs", "ComparisonJoin", "List", 1),
        new("ExpressionEmitter.cs", "ConvertContainerValue", "List", 1),
        new("ExpressionEmitter.cs", "ConstantArithmeticAt", "Byte", 1),
        new("ExpressionEmitter.cs", "ConstantArithmeticAt", "Decimal", 1),
        new("ExpressionEmitter.cs", "ConstantArithmeticAt", "Int32", 1),
        new("ExpressionEmitter.cs", "ConstantArithmeticAt", "Int64", 1),
        new("ExpressionEmitter.cs", "EmitBranchValue", "Byte", 1),
        new("ExpressionEmitter.cs", "EmitCoercedCore", "Decimal", 1),
        new("ExpressionEmitter.cs", "EmitCoercedCore", "Int32", 3),
        new("ExpressionEmitter.cs", "EmitCoercedCore", "Int64", 1),
        new("ExpressionEmitter.cs", "EmitCoercedCore", "List", 1),
        new("ExpressionEmitter.cs", "WideDecimalConstant", "Decimal", 1),
        new("ExpressionEmitter.cs", "EmitIndexedSegments", "List", 1),
        new("ExpressionEmitter.cs", "EmitIntrinsicCallAtListSlot", "List", 1),
        new("ExpressionEmitter.cs", "ElementArgumentSlot", "List", 1),
        new("ExpressionEmitter.cs", "EmitListAtSlot", "List", 1),
        new("ExpressionEmitter.cs", "EmitSeedAtListSlot", "List", 1),
        new("ExpressionEmitter.cs", "EmitNumericLiteralForTarget", "Decimal", 1),
        new("ExpressionEmitter.cs", "EmitOperand", "Decimal", 1),
        new("ExpressionEmitter.cs", "EmitOperandBeside", "Decimal", 1),
        new("ExpressionEmitter.cs", "FoldWidth", "Decimal", 1),
        new("ExpressionEmitter.cs", "FoldWidth", "Int32", 1),
        new("ExpressionEmitter.cs", "FoldWidth", "Int64", 1),
        new("ExpressionEmitter.cs", "FoldedConstantAt", "Byte", 1),
        new("ExpressionEmitter.cs", "IntrinsicConstructors", "List", 1),
        new("ExpressionEmitter.cs", "IntrinsicTypesOf", "List", 1),
        new("ExpressionEmitter.cs", "ListElementOf", "List", 1),
        new("ExpressionEmitter.cs", "NarrowConstantResult", "Byte", 1),
        new("ExpressionEmitter.cs", "NarrowConstantResult", "Int32", 1),
        new("ExpressionEmitter.cs", "NarrowedKnownConstant", "Int32", 1),
        new("ExpressionEmitter.cs", "Of", "List", 1),
        new("ExpressionEmitter.cs", "Of", "String", 1),
        new("ExpressionEmitter.cs", "SignedMinimumOf", "Int32", 1),
        new("ExpressionEmitter.cs", "StageConstructExpectation", "List", 1),
        new("ParserEmitter.cs", "EmitListParse", "Index", 1),
        new("ParserEmitter.cs", "EmitParseValue", "List", 1),
        new("ParserEmitter.cs", "EmitScalarCoercion", "List", 1),
        new("ParserEmitter.cs", "SupportClassBody", "Array", 1),
        new("ParserEmitter.cs", "SupportClassBody", "DateOnly", 1),
        new("ParserEmitter.cs", "SupportClassBody", "Index", 1),
        new("ParserEmitter.cs", "SupportClassBody", "Object", 1),
        new("ParserEmitter.cs", "SupportClassBody", "Path", 1),
        new("ParserEmitter.cs", "SupportClassBody", "String", 1),
        new("ParserEmitter.cs", "TryScalarSupport", "Boolean", 1),
        new("ParserEmitter.cs", "TryScalarSupport", "DateTime", 1),
        new("ParserEmitter.cs", "TryScalarSupport", "Decimal", 1),
        new("ParserEmitter.cs", "TryScalarSupport", "Int32", 1),
        new("ParserEmitter.cs", "TryScalarSupport", "Int64", 1),
        new("ParserEmitter.cs", "TryScalarSupport", "String", 1),
        new("TemporalMembers.cs", "Table", "DateTime", 14),
        new("TemporalMembers.cs", "Table", "DayOfWeek", 3),
    ];

    [Fact]
    public void EveryOwnedFrameworkReference_IsGlobalAndUsedByCodegen()
    {
        var fields = typeof(EmittedFrameworkTypeNames)
            .GetFields(BindingFlags.NonPublic | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .OrderBy(field => field.Name, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(40, fields.Count);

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
    public void FrameworkNamePopulation_IsIndependentAndBounded()
    {
        Assert.Equal(
            [
                "System.Collections.Immutable",
                "System.Linq",
                "System.Private.CoreLib",
                "System.Private.Uri",
                "System.Text.Json",
            ],
            FrameworkAssemblies()
                .Select(assembly => assembly.GetName().Name)
                .OrderBy(name => name, StringComparer.Ordinal));
        Assert.InRange(FrameworkTypeNames().Count, 1335, 1335);
    }

    [Fact]
    public void CSharpOutputTemplates_DoNotBypassFrameworkNameOwner()
    {
        var codegen = Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler", "CodeGen");
        var analysis = Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler", "Analysis");
        Assert.Equal(
            ["HostInstantFormats.cs", "TemporalMembers.cs"],
            Directory.GetFiles(analysis, "*.cs")
                .Where(path =>
                {
                    var source = File.ReadAllText(path);
                    return source.Contains("EmittedFrameworkTypeNames.", StringComparison.Ordinal)
                        || CSharpSyntaxTree.ParseText(source).GetRoot()
                            .DescendantNodes().OfType<MethodDeclarationSyntax>()
                            .Any(method => method.Identifier.ValueText.StartsWith(
                                "RenderCSharp", StringComparison.Ordinal));
                })
                .Select(Path.GetFileName)
                .OrderBy(name => name, StringComparer.Ordinal));
        var population = Directory.GetFiles(codegen, "*.cs")
            .Concat(
            [
                Path.Combine(analysis, "HostInstantFormats.cs"),
                Path.Combine(analysis, "TemporalMembers.cs"),
            ]);
        var occurrences = population
            .SelectMany(path => FindCaptureProneFrameworkText(path, File.ReadAllText(path)))
            .ToList();
        var expectedExact = ExactNonOutputOccurrences
            .SelectMany(entry => Enumerable.Repeat(entry.Key, entry.Count))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();
        var actualExact = occurrences
            .Where(occurrence => ExactNonOutputOccurrences.Any(entry => entry.Key == occurrence.ExactKey))
            .Select(occurrence => occurrence.ExactKey)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(expectedExact, actualExact);

        var expectedCensus = NonOutputCensus
            .SelectMany(entry => Enumerable.Repeat(entry.Key, entry.Count))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();
        var actualCensus = occurrences
            .Where(occurrence => !ExactNonOutputOccurrences.Any(entry => entry.Key == occurrence.ExactKey))
            .Select(occurrence => occurrence.Key)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(expectedCensus, actualCensus);
    }

    [Fact]
    public void CSharpOutputTemplateGate_DetectsNewRawFrameworkReference()
    {
        var source = """
            static string Emit() => "public System.Uri Value { get; }";
            """;

        Assert.Equal(
            ["public System.Uri Value { get; }"],
            FindCaptureProneFrameworkText("Mutation.cs", source).Select(occurrence => occurrence.Text));
    }

    [Fact]
    public void CSharpOutputTemplateGate_DetectsBareFrameworkReference()
    {
        var source = """
            static string Emit() => "public DateOnly Value { get; }";
            """;

        Assert.Equal(
            ["public DateOnly Value { get; }"],
            FindCaptureProneFrameworkText("Mutation.cs", source).Select(occurrence => occurrence.Text));
    }

    [Fact]
    public void CSharpOutputTemplateGate_DetectsExtraSourceSpellingOccurrence()
    {
        var source = """
            static class Probe {
              static string MapType(bool extra) =>
                extra ? "System.DateOnly" : "System.DateOnly";
            }
            """;
        var expected = Assert.Single(
            ExactNonOutputOccurrences,
            entry => entry is { File: "CommonEmitter.cs", Owner: "MapType", Text: "System.DateOnly" });

        Assert.Equal(expected.Count + 1, FindCaptureProneFrameworkText("CommonEmitter.cs", source)
            .Count(occurrence => occurrence.ExactKey == expected.Key));
    }

    private static List<FrameworkOccurrence> FindCaptureProneFrameworkText(
        string path,
        string source)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        var frameworkNames = FrameworkTypeNames();
        return root.DescendantTokens()
            .Where(token => token.IsKind(SyntaxKind.StringLiteralToken)
                || token.IsKind(SyntaxKind.InterpolatedStringTextToken))
            .SelectMany(token => FrameworkReferences(token.ValueText, frameworkNames)
                .Select(reference => new FrameworkOccurrence(
                    Path.GetFileName(path), OwnerOf(token), token.ValueText, reference)))
            .OrderBy(occurrence => occurrence.Render(), StringComparer.Ordinal)
            .ToList();
    }

    private static HashSet<string> FrameworkTypeNames()
    {
        var names = FrameworkAssemblies()
            .SelectMany(assembly => assembly.GetExportedTypes())
            .Where(type => type.Namespace is not null
                && (type.Namespace == "System"
                    || type.Namespace.StartsWith("System.", StringComparison.Ordinal)))
            .Select(type => type.Name.Split('`')[0])
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("DateOnly", names);
        Assert.Contains("Uri", names);
        Assert.Contains("List", names);
        Assert.Contains("Exception", names);
        return names;
    }

    private static Assembly[] FrameworkAssemblies() =>
        new[]
        {
            typeof(object).Assembly,
            typeof(Enumerable).Assembly,
            typeof(Uri).Assembly,
            typeof(System.Collections.Immutable.ImmutableDictionary<,>).Assembly,
            typeof(System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverageAttribute).Assembly,
            typeof(System.Text.Json.JsonElement).Assembly,
        }.Distinct().ToArray();

    private static IEnumerable<string> FrameworkReferences(
        string text,
        HashSet<string> frameworkNames)
    {
        text = Regex.Replace(text, @"//[^\r\n]*|/\*.*?\*/", "", RegexOptions.Singleline);
        var qualified = Regex.Matches(
                text,
                @"(?:global::)?\bSystem(?:\.[A-Za-z_][A-Za-z0-9_]*)+")
            .Cast<Match>()
            .ToList();
        var raw = Regex.Matches(
                text,
                @"(?<!global::)\bSystem(?:\.[A-Za-z_][A-Za-z0-9_]*)+")
            .Cast<Match>()
            .ToList();
        foreach (var match in raw)
            yield return match.Value;

        foreach (Match match in Regex.Matches(text, @"\b[A-Za-z_][A-Za-z0-9_]*\b"))
        {
            if (!frameworkNames.Contains(match.Value)
                || qualified.Any(candidate => match.Index >= candidate.Index
                    && match.Index < candidate.Index + candidate.Length))
            {
                continue;
            }
            var prefix = text[..match.Index];
            if (prefix.EndsWith("global::", StringComparison.Ordinal)) continue;
            yield return match.Value;
        }
    }

    private static string OwnerOf(SyntaxToken token) =>
        token.Parent?.AncestorsAndSelf().OfType<MemberDeclarationSyntax>().FirstOrDefault() switch
        {
            MethodDeclarationSyntax method => method.Identifier.ValueText,
            ConstructorDeclarationSyntax constructor => constructor.Identifier.ValueText,
            PropertyDeclarationSyntax property => property.Identifier.ValueText,
            FieldDeclarationSyntax field => string.Join(",", field.Declaration.Variables
                .Select(variable => variable.Identifier.ValueText)),
            _ => "<unknown>",
        };

    private sealed record ExactCensusEntry(
        string File,
        string Owner,
        string Text,
        string Reference,
        int Count)
    {
        public string Key => $"{File}|{Owner}|{Text}|{Reference}";
    }

    private sealed record CensusEntry(string File, string Owner, string Reference, int Count)
    {
        public string Key => $"{File}|{Owner}|{Reference}";
    }

    private sealed record FrameworkOccurrence(
        string File,
        string Owner,
        string Text,
        string Reference)
    {
        public string ExactKey => $"{File}|{Owner}|{Text}|{Reference}";
        public string Key => $"{File}|{Owner}|{Reference}";
        public string Render() => $"{File}.{Owner}: {Reference} in `{Text}`";
    }
}
