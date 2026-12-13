using System.Text.Json.Nodes;
using Json.Schema;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Testing;

namespace Trulic.Compiler.Tests.Config;

public class ComplexityConfigTests
{
    [Theory]
    [InlineData("1.00000000000000000000000000001", null)]
    [InlineData("0.99999999999999999999999999999", null)]
    [InlineData("2147483647.0000000000000000000000001", null)]
    [InlineData("100000000000000000000000000001e-29", null)]
    [InlineData("1e999999999999999999999999999999", null)]
    [InlineData("1e-999999999999999999999999999999", null)]
    [InlineData("1.0", 1)]
    [InlineData("1e0", 1)]
    [InlineData("100000000000000000000000000000e-29", 1)]
    [InlineData("214748364700000000000000000000e-20", 2147483647)]
    public void MaximumUsesExactDecimalToken(string token, int? expected)
    {
        var (config, diagnostics) = TrulicProjectConfigLoader.Parse("{\"complexity\":{\"max\":" + token + "}}", "trulic.json");
        Assert.Equal(expected, config.Complexity!.Max);
        Assert.Equal(expected.HasValue ? 0 : 1, diagnostics.Count);
        if (!expected.HasValue)
            Assert.Equal((DiagnosticCodes.ConfigJsonParseError, DiagnosticSeverity.Error,
                "'complexity.max' in 'trulic.json' must be a positive integer."),
                (diagnostics[0].Code, diagnostics[0].Severity, diagnostics[0].Message));
    }

    [Fact]
    public void PrimarySourceErrorsRetainTheirDiagnosticAndDeclineTheCeiling()
    {
        var (config, errors) = TrulicProjectConfigLoader.Parse("{\"complexity\":{\"max\":1}}", "trulic.json");
        Assert.Empty(errors);
        var module = TrulicParser.Parse("module Test.Metrics\npure Pick(b: Boolean): Integer { return if (b) { unknown } else { 0 }; }");
        var result = SemanticAnalyzer.Analyze([module], config);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "TRULIC2002");
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == "TRULIC3023");
    }

    [Fact]
    public void UnknownNestedFieldUsesExistingWarning()
    {
        var (config, diagnostics) = TrulicProjectConfigLoader.Parse("{\"complexity\":{\"unknown\":1}}", "trulic.json");
        Assert.Null(config.Complexity!.Max);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((DiagnosticCodes.ConfigUnknownField, DiagnosticSeverity.Warning,
            "Unknown field 'complexity.unknown' in 'trulic.json'. This field is ignored."),
            (diagnostic.Code, diagnostic.Severity, diagnostic.Message));
    }

    [Theory]
    [InlineData("{}", 0)]
    [InlineData("{\"complexity\":{}}", 0)]
    [InlineData("{\"complexity\":{\"max\":5}}", 1)]
    [InlineData("{\"complexity\":{\"max\":6}}", 0)]
    [InlineData("{\"complexity\":{\"max\":7}}", 0)]
    public void ThresholdIsStrictAndOptional(string json, int count)
    {
        var (config, diagnostics) = TrulicProjectConfigLoader.Parse(json, "trulic.json");
        Assert.Empty(diagnostics);
        var module = TrulicParser.Parse("module Test.Metrics\npure Choose(x: Integer): Integer verify \"all\" { (0) == 0 } { return match x { 0 => 0\n1 => 1\n2 => 2\n3 => 3\n4 => 4\n_ => 5 }; }");
        Assert.Equal(count, SemanticAnalyzer.Analyze([module], config).Diagnostics.Count(d => d.Code == "TRULIC3023"));
    }

    [Theory]
    [InlineData("{}", true)]
    [InlineData("{\"max\":1}", true)]
    [InlineData("{\"max\":1.0}", true)]
    [InlineData("{\"max\":1e0}", true)]
    [InlineData("{\"max\":2147483647}", true)]
    [InlineData("null", false)]
    [InlineData("[]", false)]
    [InlineData("1", false)]
    [InlineData("{\"max\":0}", false)]
    [InlineData("{\"max\":-1}", false)]
    [InlineData("{\"max\":1.5}", false)]
    [InlineData("{\"max\":2147483648}", false)]
    [InlineData("{\"max\":null}", false)]
    [InlineData("{\"max\":true}", false)]
    [InlineData("{\"max\":\"6\"}", false)]
    public void RuntimeAndEditorAgree(string section, bool valid)
    {
        var json = "{\"complexity\":" + section + "}";
        var (config, diagnostics) = TrulicProjectConfigLoader.Parse(json, "trulic.json");
        Assert.Equal(valid ? 0 : 1, diagnostics.Count);
        if (!valid)
        {
            var field = section.StartsWith('{') ? "complexity.max" : "complexity";
            var requirement = field == "complexity.max" ? "a positive integer" : "an object";
            Assert.Equal((DiagnosticCodes.ConfigJsonParseError, DiagnosticSeverity.Error,
                $"'{field}' in 'trulic.json' must be {requirement}.", new Trulic.Compiler.Syntax.SourceLocation(0, 0)),
                (diagnostics[0].Code, diagnostics[0].Severity, diagnostics[0].Message, diagnostics[0].Location));
        }
        var schema = JsonSchema.FromText(File.ReadAllText(Path.Combine(TestRepo.RepoRoot(), "vscode-extension/schemas/trulic.schema.json")));
        Assert.Equal(valid, schema.Evaluate(JsonNode.Parse(json)).IsValid);
    }

    [Theory]
    [InlineData(null, "Warning", 1)]
    [InlineData("warning", "Warning", 1)]
    [InlineData("error", "Error", 1)]
    [InlineData("info", "Info", 1)]
    [InlineData("none", "", 0)]
    public void CeilingUsesOrdinarySeverityMapping(string? severity, string expected, int count)
    {
        var json = "{\"complexity\":{\"max\":6}" + (severity is null ? "" : ",\"diagnostics\":{\"TRULIC3023\":\"" + severity + "\"}") + "}";
        var (config, errors) = TrulicProjectConfigLoader.Parse(json, "trulic.json");
        Assert.Empty(errors);
        var source = "module Test.Metrics\npure Choose(x: Integer): Integer verify \"all\" { (0) == 0 } { return match x { 0 => 0\n1 => 1\n2 => 2\n3 => 3\n4 => 4\n5 => 5\n_ => 6 }; }";
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)], config);
        var findings = TrulicProjectConfigLoader.ApplyOverrides(result.Diagnostics, config).Where(d => d.Code == "TRULIC3023").ToArray();
        Assert.Equal(count, findings.Length);
        if (count == 1)
        {
            Assert.Equal(expected, findings[0].Severity.ToString());
            Assert.Equal("Function 'Test.Metrics.Choose' has cyclomatic complexity 7, above the configured maximum of 6.", findings[0].Message);
            Assert.Equal(2, findings[0].Location.Line);
        }
    }
}
