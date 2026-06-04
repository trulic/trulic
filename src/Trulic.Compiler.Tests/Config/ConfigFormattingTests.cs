using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Tests.Config;

/// <summary>
/// Tests for the <c>formatting</c> section of <c>trulic.json</c> (#217): the
/// two knobs <c>lineWidth</c> and <c>indentStyle</c> parse into a
/// <see cref="FormattingOptions"/>, and invalid values produce a diagnostic
/// while falling back to defaults.
/// </summary>
public class ConfigFormattingTests
{
    private static (TrulicProjectConfig Config, IReadOnlyList<Diagnostic> Diags) Parse(string json) =>
        TrulicProjectConfigLoader.Parse(json, "trulic.json");

    [Fact]
    public void NoFormattingSection_LeavesFormattingNull()
    {
        var (config, diags) = Parse("{}");
        Assert.Null(config.Formatting);
        Assert.Empty(diags);
    }

    [Fact]
    public void ValidFormatting_ParsesBothKnobs()
    {
        var (config, diags) = Parse("""
            { "formatting": { "lineWidth": 120, "indentStyle": "Tab" } }
            """);

        Assert.Empty(diags);
        Assert.NotNull(config.Formatting);
        Assert.Equal(120, config.Formatting!.LineWidth);
        Assert.Equal(IndentStyle.Tab, config.Formatting.IndentStyle);
    }

    [Fact]
    public void PartialFormatting_FillsMissingKnobFromDefaults()
    {
        var (config, diags) = Parse("""
            { "formatting": { "lineWidth": 80 } }
            """);

        Assert.Empty(diags);
        Assert.Equal(80, config.Formatting!.LineWidth);
        Assert.Equal(FormattingOptions.Default.IndentStyle, config.Formatting.IndentStyle);
    }

    [Fact]
    public void EmptyFormattingSection_YieldsDefaults()
    {
        var (config, diags) = Parse("""{ "formatting": { } }""");

        Assert.Empty(diags);
        Assert.Equal(FormattingOptions.Default.LineWidth, config.Formatting!.LineWidth);
        Assert.Equal(FormattingOptions.Default.IndentStyle, config.Formatting.IndentStyle);
    }

    [Fact]
    public void NonPositiveLineWidth_EmitsDiagnostic_FallsBackToDefault()
    {
        var (config, diags) = Parse("""
            { "formatting": { "lineWidth": 0 } }
            """);

        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigJsonParseError, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("lineWidth", diag.Message);
        Assert.Equal(FormattingOptions.Default.LineWidth, config.Formatting!.LineWidth);
    }

    [Fact]
    public void UnknownIndentStyle_EmitsDiagnostic_FallsBackToDefault()
    {
        var (config, diags) = Parse("""
            { "formatting": { "indentStyle": "Spaces8" } }
            """);

        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigJsonParseError, diag.Code);
        Assert.Contains("indentStyle", diag.Message);
        Assert.Equal(FormattingOptions.Default.IndentStyle, config.Formatting!.IndentStyle);
    }

    [Fact]
    public void UnknownFormattingField_EmitsWarning_IsIgnored()
    {
        var (config, diags) = Parse("""
            { "formatting": { "quoteStyle": "single" } }
            """);

        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigUnknownField, diag.Code);
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
        Assert.NotNull(config.Formatting);
    }

    [Fact]
    public void FormattingNotAnObject_EmitsDiagnostic()
    {
        var (_, diags) = Parse("""{ "formatting": 100 }""");
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigJsonParseError, diag.Code);
    }
}
