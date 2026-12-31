using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Testing;

namespace Trulic.Compiler.Tests.Config;

public class TrulicProjectConfigLoaderTests
{
    // -------------------------------------------------------------------------
    // Load — valid JSON
    // -------------------------------------------------------------------------

    [Fact]
    public void Load_EmptyObject_ReturnsEmptyConfig()
    {
        using var tmp = TempJson("{}");
        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(config.Trackers);
        Assert.Empty(config.Diagnostics);
        Assert.Empty(diags);
    }

    [Fact]
    public void Load_ValidTrackers_ParsesCorrectly()
    {
        using var tmp = TempJson("""
            {
              "trackers": {
                "GH": "https://github.com/trulic/trulic/issues/{id}",
                "JIRA": "https://jira.example.com/browse/PROJ-{id}"
              }
            }
            """);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(diags);
        Assert.Equal(2, config.Trackers.Count);
        Assert.Equal("https://github.com/trulic/trulic/issues/{id}", config.Trackers["GH"]);
        Assert.Equal("https://jira.example.com/browse/PROJ-{id}", config.Trackers["JIRA"]);
    }

    [Fact]
    public void Load_ValidDiagnostics_ParsesCorrectly()
    {
        using var tmp = TempJson("""
            {
              "diagnostics": {
                "TRULIC6006": "error",
                "TRULIC3023": "none"
              }
            }
            """);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(diags);
        Assert.Equal(ConfigSeverityOverride.Error, config.Diagnostics["TRULIC6006"]);
        Assert.Equal(ConfigSeverityOverride.None, config.Diagnostics["TRULIC3023"]);
    }

    [Fact]
    public void Load_SchemaField_IsIgnored()
    {
        using var tmp = TempJson("""{ "$schema": "https://trulic.dev/schemas/trulic.schema.json" }""");
        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(diags);
        Assert.Empty(config.Trackers);
    }

    [Fact]
    public void Load_WithComments_ParsesCorrectly()
    {
        using var tmp = TempJson("""
            {
              // This is a comment
              "trackers": {
                "GH": "https://github.com/org/repo/issues/{id}"
              }
            }
            """);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(diags);
        Assert.Single(config.Trackers);
    }

    // -------------------------------------------------------------------------
    // namespace_prefix (#306)
    // -------------------------------------------------------------------------

    [Fact]
    public void Load_NoNamespacePrefix_IsNull()
    {
        using var tmp = TempJson("{}");
        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(diags);
        Assert.Null(config.NamespacePrefix);
    }

    /// <summary>
    /// Shared vectors for namespace_prefix validity. Used by both the loader
    /// theories and the editor-schema cross-check below so the compiler-side
    /// rule (TRULIC4008) and the editor-side rule (the JSON-schema regex in
    /// vscode-extension) can never silently disagree.
    /// </summary>
    private static readonly string[] ValidPrefixVectors =
    [
        "Acme",
        "Acme.Billing.Domain",
        "Acme_Corp.Billing",
        "_internal.Billing",
        "Acme.V2",
    ];

    private static readonly string[] MalformedPrefixVectors =
    [
        "",
        " ",
        "Acme.",
        ".Acme",
        "Acme..Billing",
        "1Acme",
        "Acme.2Billing",
        "Acme-Corp",
        "Acme Billing",
    ];

    public static TheoryData<string> ValidNamespacePrefixes =>
        new(ValidPrefixVectors);

    public static TheoryData<string> MalformedNamespacePrefixes =>
        new(MalformedPrefixVectors);

    [Theory]
    [MemberData(nameof(ValidNamespacePrefixes))]
    public void Load_ValidNamespacePrefix_ParsesCorrectly(string prefix)
    {
        using var tmp = TempJson($$"""{ "namespace_prefix": "{{prefix}}" }""");
        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(diags);
        Assert.Equal(prefix, config.NamespacePrefix);
    }

    [Theory]
    [MemberData(nameof(MalformedNamespacePrefixes))]
    public void Load_MalformedNamespacePrefix_EmitsInvalidNamespacePrefix(string prefix)
    {
        using var tmp = TempJson($$"""{ "namespace_prefix": "{{prefix}}" }""");
        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigInvalidNamespacePrefix, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        // The message must name the offending value so users can locate it.
        Assert.Contains($"'{prefix}'", diag.Message, StringComparison.Ordinal);
        Assert.Contains(tmp.Path, diag.Message, StringComparison.Ordinal);
        // A malformed prefix is dropped, not half-applied.
        Assert.Null(config.NamespacePrefix);
    }

    [Fact]
    public void NamespacePrefix_EditorSchemaPattern_AgreesWithLoaderValidation()
    {
        // The same rule exists twice: TrulicProjectConfigLoader.IsValidNamespacePrefix
        // (compiler, TRULIC4008) and the namespace_prefix `pattern` regex in the
        // VS Code trulic.json schema (editor squigglies). This cross-check runs
        // the loader's own vectors through the editor regex so the two
        // implementations cannot drift apart unnoticed.
        var schemaPath = Path.Combine(
            TestRepo.RepoRoot(), "vscode-extension", "schemas", "trulic.schema.json");
        Assert.True(File.Exists(schemaPath), $"editor schema not found at {schemaPath}");

        using var schema = System.Text.Json.JsonDocument.Parse(File.ReadAllText(schemaPath));
        var pattern = schema.RootElement
            .GetProperty("properties")
            .GetProperty("namespace_prefix")
            .GetProperty("pattern")
            .GetString();
        Assert.False(string.IsNullOrEmpty(pattern), "namespace_prefix.pattern missing from editor schema");

        var regex = new System.Text.RegularExpressions.Regex(pattern!);

        foreach (var valid in ValidPrefixVectors)
        {
            Assert.True(regex.IsMatch(valid),
                $"editor schema rejects '{valid}' but the loader accepts it");
        }

        foreach (var malformed in MalformedPrefixVectors)
        {
            Assert.False(regex.IsMatch(malformed),
                $"editor schema accepts '{malformed}' but the loader rejects it (TRULIC4008)");
        }
    }

    [Fact]
    public void Load_NonStringNamespacePrefix_EmitsInvalidNamespacePrefix()
    {
        using var tmp = TempJson("""{ "namespace_prefix": 42 }""");
        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigInvalidNamespacePrefix, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Null(config.NamespacePrefix);
    }

    [Fact]
    public void Load_MalformedNamespacePrefix_DoesNotSuppressOtherFields()
    {
        using var tmp = TempJson("""
            {
              "namespace_prefix": "Bad.",
              "trackers": {
                "GH": "https://github.com/org/repo/issues/{id}"
              }
            }
            """);
        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigInvalidNamespacePrefix, diags[0].Code);
        Assert.Single(config.Trackers);
    }

    // -------------------------------------------------------------------------
    // Load — failure modes
    // -------------------------------------------------------------------------

    [Fact]
    public void Load_InvalidJson_EmitsParseError()
    {
        using var tmp = TempJson("{ not valid json");
        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigJsonParseError, diags[0].Code);
        Assert.Equal(DiagnosticSeverity.Error, diags[0].Severity);
    }

    [Fact]
    public void Load_UnknownTopLevelField_EmitsWarning()
    {
        using var tmp = TempJson("""{ "unknownField": 42 }""");
        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigUnknownField, diags[0].Code);
        Assert.Equal(DiagnosticSeverity.Warning, diags[0].Severity);
    }

    [Fact]
    public void Load_TrulicLang_ParsedAsInformational()
    {
        using var tmp = TempJson("""{ "trulic_lang": "0.1" }""");
        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(diags);
        Assert.Equal("0.1", config.TrulicLang);
    }

    [Fact]
    public void Load_TrulicLangNonString_EmitsError()
    {
        using var tmp = TempJson("""{ "trulic_lang": 1 }""");
        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigJsonParseError, diags[0].Code);
        Assert.Null(config.TrulicLang);
    }

    [Fact]
    public void Load_TrackerMissingIdPlaceholder_EmitsError()
    {
        using var tmp = TempJson("""
            {
              "trackers": {
                "GH": "https://github.com/trulic/trulic/issues/MISSING"
              }
            }
            """);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigTrackerMissingIdPlaceholder, diags[0].Code);
        Assert.Equal(DiagnosticSeverity.Error, diags[0].Severity);
        // Invalid tracker is not added to config
        Assert.Empty(config.Trackers);
    }

    [Fact]
    public void Load_InvalidSeverityValue_EmitsError()
    {
        using var tmp = TempJson("""
            {
              "diagnostics": {
                "TRULIC3001": "critical"
              }
            }
            """);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigInvalidSeverityValue, diags[0].Code);
        Assert.Equal(DiagnosticSeverity.Error, diags[0].Severity);
    }

    [Fact]
    public void Load_UnknownDiagnosticCode_EmitsWarning()
    {
        using var tmp = TempJson("""
            {
              "diagnostics": {
                "TRULIC9999": "warning"
              }
            }
            """);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigUnknownDiagnosticCode, diags[0].Code);
        Assert.Equal(DiagnosticSeverity.Warning, diags[0].Severity);
        Assert.Empty(config.Diagnostics);
    }

    [Fact]
    public void Load_NonOverridableCode_TRULIC1xxx_EmitsWarning()
    {
        using var tmp = TempJson("""
            {
              "diagnostics": {
                "TRULIC1001": "warning"
              }
            }
            """);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigNonOverridableDiagnosticCode, diags[0].Code);
        Assert.Equal(DiagnosticSeverity.Warning, diags[0].Severity);
        Assert.Empty(config.Diagnostics);
    }

    [Fact]
    public void Load_NonOverridableCode_TRULIC2xxx_EmitsWarning()
    {
        using var tmp = TempJson("""
            {
              "diagnostics": {
                "TRULIC2001": "none"
              }
            }
            """);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigNonOverridableDiagnosticCode, diags[0].Code);
        Assert.Empty(config.Diagnostics);
    }

    [Fact]
    public void Load_NonOverridableCode_TRULIC3011_Purity_EmitsWarning()
    {
        // ADR-0005: the purity gate is a soundness floor — a deliberate
        // non-overridable exception within the otherwise-overridable
        // TRULIC3xxx (verification) range.
        using var tmp = TempJson("""
            {
              "diagnostics": {
                "TRULIC3011": "warning"
              }
            }
            """);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigNonOverridableDiagnosticCode, diags[0].Code);
        Assert.Empty(config.Diagnostics);
    }

    [Theory]
    [InlineData("warning")]
    [InlineData("info")]
    [InlineData("none")]
    public void RequiredEvidence_RejectsEachDowngrade(string severity)
    {
        string[] codes = ["TRULIC3001", "TRULIC3002", "TRULIC3005", "TRULIC3017", "TRULIC3025", "TRULIC3026", "TRULIC3027"];
        var overrides = codes.ToDictionary(code => code, _ => severity);
        using var tmp = TempJson(System.Text.Json.JsonSerializer.Serialize(new { diagnostics = overrides }));
        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(config.Diagnostics);
        Assert.Equal(codes.Select(code => ("TRULIC4006", DiagnosticSeverity.Warning,
            $"Diagnostic '{code}' cannot be overridden (syntax, semantic, and soundness-floor diagnostics are locked). This override is ignored.")),
            diags.Select(d => (d.Code, d.Severity, d.Message)));
    }

    [Fact]
    public void Load_NonOverridableCode_TRULIC2092_GovernedFieldWrite_EmitsWarning()
    {
        // #365: the governed-field write error is a hard soundness gate — a
        // severity knob would let a config re-open the transition-graph bypass.
        using var tmp = TempJson("""
            {
              "diagnostics": {
                "TRULIC2092": "warning"
              }
            }
            """);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigNonOverridableDiagnosticCode, diags[0].Code);
        Assert.Empty(config.Diagnostics);
    }

    [Fact]
    public void Load_NonOverridableCode_TRULIC2098_ForeignVariantPattern_EmitsWarning()
    {
        // #597: band-2 membership is by numeric RANGE — the dogfooded
        // ConfigSeverityPolicy names only the four deliberately-overridable
        // band-2 codes and falls through `(2, _) => false` for everything else.
        // Pinned here so a future policy edit cannot quietly hand this code a
        // severity knob, which would let a vacuous `Verified` be reinstated.
        using var tmp = TempJson("""
            {
              "diagnostics": {
                "TRULIC2098": "warning"
              }
            }
            """);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigNonOverridableDiagnosticCode, diags[0].Code);
        Assert.Empty(config.Diagnostics);
    }

    [Fact]
    public void Load_NonOverridableCode_TRULIC2100_UnknownVariantPattern_EmitsWarning()
    {
        // #592: the pattern rule's sibling. TRULIC2100 is the FIRST code past
        // 2099, so it is exactly the allocation that could have landed outside
        // the band-2 range unnoticed — pinned through the dogfooded policy, per
        // the renumber rule in AGENTS.md. A severity knob here would ship
        // uncompilable host code.
        using var tmp = TempJson("""
            {
              "diagnostics": {
                "TRULIC2100": "warning"
              }
            }
            """);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigNonOverridableDiagnosticCode, diags[0].Code);
        Assert.Empty(config.Diagnostics);
    }

    [Theory]
    [InlineData("TRULIC2093")]
    [InlineData("TRULIC2094")]
    public void Load_NonOverridableCode_AliasNominalIsolation_EmitsWarning(string code)
    {
        // #374: nominal isolation of constrained aliases is a band-2 type
        // rule — a severity knob would re-open the sibling-`==` hole the
        // aliases exist to close.
        using var tmp = TempJson($$"""
            {
              "diagnostics": {
                "{{code}}": "warning"
              }
            }
            """);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigNonOverridableDiagnosticCode, diags[0].Code);
        Assert.Empty(config.Diagnostics);
    }

    [Fact]
    public void Load_OverridableCode_TRULIC3006_ProofRefusal_IsAccepted()
    {
        // Sibling check: a normal TRULIC3xxx verification code *is* overridable,
        // so the 3011 carve-out is genuinely an exception, not a range change.
        using var tmp = TempJson("""
            {
              "diagnostics": {
                "TRULIC3006": "warning"
              }
            }
            """);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(diags);
        Assert.Equal(ConfigSeverityOverride.Warning, config.Diagnostics["TRULIC3006"]);
    }

    [Fact]
    public void Load_OverridableCode_TRULIC2051_ExamplesImport_IsAccepted()
    {
        // #277: the examples-tier boundary is structural, not a soundness floor,
        // so it is one of the band-2 codes that is deliberately overridable —
        // the inverse of the 3011 purity carve-out. An adopter who vendors an
        // example as their own code may downgrade or silence it.
        using var tmp = TempJson("""
            {
              "diagnostics": {
                "TRULIC2051": "none"
              }
            }
            """);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(diags);
        Assert.Equal(ConfigSeverityOverride.None, config.Diagnostics["TRULIC2051"]);
    }

    [Fact]
    public void Load_OverridableCode_TRULIC2030_MatchExhaustiveness_IsAccepted()
    {
        // #396: TRULIC2030 is a deliberately overridable band-2 code. Strict
        // teams can promote a derived numeric-interval gap to an error.
        using var tmp = TempJson("""
            {
              "diagnostics": {
                "TRULIC2030": "error"
              }
            }
            """);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(diags);
        Assert.Equal(ConfigSeverityOverride.Error, config.Diagnostics["TRULIC2030"]);
    }

    [Fact]
    public void Load_OverridableCode_TRULIC3018_ProofAssumptionEvidence_IsAccepted()
    {
        using var tmp = TempJson("""
            {
              "diagnostics": {
                "TRULIC3018": "none"
              }
            }
            """);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(diags);
        Assert.Equal(ConfigSeverityOverride.None, config.Diagnostics["TRULIC3018"]);
    }

    [Fact]
    public void Load_OverridableCode_TRULIC3019_ExternMissingJustification_IsAccepted()
    {
        using var tmp = TempJson("""
            {
              "diagnostics": {
                "TRULIC3019": "error"
              }
            }
            """);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(diags);
        Assert.Equal(ConfigSeverityOverride.Error, config.Diagnostics["TRULIC3019"]);
    }

    [Theory]
    [InlineData("error")]
    [InlineData("warning")]
    [InlineData("info")]
    [InlineData("none")]
    public void ApplyOverrides_VariantCoverage_RemainsAnError(string severity)
    {
        var (config, diagnostics) = TrulicProjectConfigLoader.Parse(
            $$"""{ "diagnostics": { "TRULIC2077": "{{severity}}" } }""", "trulic.json");
        Assert.Single(diagnostics);
        Assert.Empty(config.Diagnostics);
        var error = new Diagnostic(DiagnosticCodes.NonExhaustiveVariantMatch,
            "missing", DiagnosticSeverity.Error, new Trulic.Compiler.Syntax.SourceLocation(1, 1));
        Assert.Same(error, Assert.Single(TrulicProjectConfigLoader.ApplyOverrides([error], config)));
    }

    [Theory]
    [InlineData("warning")]
    [InlineData("error")]
    [InlineData("none")]
    [InlineData("info")]
    public void Load_NonOverridableCode_TRULIC2077_VariantMatch_EmitsWarning(string severity)
    {
        // #396 split lock: variant-match non-exhaustiveness (TRULIC2077) is
        // decidable, so it stays a locked band-2 code — unlike the escalatable
        // predicate case TRULIC2030. Attempting to silence or downgrade it via
        // trulic.json is rejected as non-overridable, so escalating TRULIC2030
        // can never be used to hide a missing union case.
        using var tmp = TempJson($$"""
            {
              "diagnostics": {
                "TRULIC2077": "{{severity}}"
              }
            }
            """);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigNonOverridableDiagnosticCode, diag.Code);
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
        Assert.Empty(config.Diagnostics);
    }

    [Fact]
    public void ApplyOverrides_TRULIC2030_RaisedToError_EscalatesPredicateMatchWarning()
    {
        // #396 end-to-end lock: a predicate `match` that omits the `_` catch-all
        // produces exactly one TRULIC2030 *warning* by default; a trulic.json
        // raising TRULIC2030 to `error` escalates that one diagnostic to an error
        // at the same location, without minting or dropping any diagnostic. This
        // pins the whole severity split described in issue #396: warning by
        // default, error-on-demand via config.
        var module = TrulicParser.Parse("""
            module Test.Match
            pure Classify(amount: Decimal): String {
              return match amount {
                >= 1000.00 => "expensive"
                >= 100.00  => "moderate"
              }
            }
            """);

        var baseline = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.NonExhaustiveMatch)
            .ToList();

        // Default behavior: exactly one TRULIC2030, and it is a warning.
        var warning = Assert.Single(baseline);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.True(warning.Location.Line > 0 && warning.Location.Column > 0,
            "TRULIC2030 must carry a populated source location.");

        using var tmp = TempJson("""
            {
              "diagnostics": {
                "TRULIC2030": "error"
              }
            }
            """);
        var (config, loadDiags) = TrulicProjectConfigLoader.Load(tmp.Path);
        Assert.Empty(loadDiags);

        var overridden = TrulicProjectConfigLoader
            .ApplyOverrides(baseline, config)
            .Where(d => d.Code == DiagnosticCodes.NonExhaustiveMatch)
            .ToList();

        // Escalated behavior: still exactly one TRULIC2030, now an error, same
        // location and message — the override adjusts severity only.
        var error = Assert.Single(overridden);
        Assert.Equal(DiagnosticCodes.NonExhaustiveMatch, error.Code);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Equal(warning.Location, error.Location);
        Assert.Equal(warning.Message, error.Message);
    }

    [Fact]
    public void Load_NonExistentFile_EmitsParseError()
    {
        var (config, diags) = TrulicProjectConfigLoader.Load("/nonexistent/path/trulic.json");

        Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigJsonParseError, diags[0].Code);
        Assert.Equal(DiagnosticSeverity.Error, diags[0].Severity);
    }

    // -------------------------------------------------------------------------
    // ApplyOverrides
    // -------------------------------------------------------------------------

    [Fact]
    public void ApplyOverrides_EmptyConfig_ReturnsSameDiagnostics()
    {
        var diag = new Diagnostic("TRULIC6006", "msg", DiagnosticSeverity.Warning, new SourceLocation(1, 1));
        var result = TrulicProjectConfigLoader.ApplyOverrides([diag], TrulicProjectConfig.Empty);
        Assert.Same(diag, result[0]);
    }

    [Fact]
    public void ApplyOverrides_OverrideToError_ChangesSeverity()
    {
        var diag = new Diagnostic("TRULIC6006", "msg", DiagnosticSeverity.Warning, new SourceLocation(1, 1));
        var config = new TrulicProjectConfig(
            new Dictionary<string, string>(),
            new Dictionary<string, ConfigSeverityOverride> { ["TRULIC6006"] = ConfigSeverityOverride.Error });

        var result = TrulicProjectConfigLoader.ApplyOverrides([diag], config);

        Assert.Single(result);
        Assert.Equal(DiagnosticSeverity.Error, result[0].Severity);
    }

    [Fact]
    public void ApplyOverrides_OverrideToNone_SuppressesDiagnostic()
    {
        var diag = new Diagnostic("TRULIC6006", "msg", DiagnosticSeverity.Warning, new SourceLocation(1, 1));
        var config = new TrulicProjectConfig(
            new Dictionary<string, string>(),
            new Dictionary<string, ConfigSeverityOverride> { ["TRULIC6006"] = ConfigSeverityOverride.None });

        var result = TrulicProjectConfigLoader.ApplyOverrides([diag], config);

        Assert.Empty(result);
    }

    [Fact]
    public void ApplyOverrides_UnmatchedCode_PassesThrough()
    {
        var diag = new Diagnostic("TRULIC3023", "msg", DiagnosticSeverity.Warning, new SourceLocation(1, 1));
        var config = new TrulicProjectConfig(
            new Dictionary<string, string>(),
            new Dictionary<string, ConfigSeverityOverride> { ["TRULIC6006"] = ConfigSeverityOverride.None });

        var result = TrulicProjectConfigLoader.ApplyOverrides([diag], config);

        Assert.Single(result);
        Assert.Equal("TRULIC3023", result[0].Code);
    }

    // -------------------------------------------------------------------------
    // Discover
    // -------------------------------------------------------------------------

    [Fact]
    public void Discover_NoConfigFile_ReturnsEmpty()
    {
        using var dir = TempDir();
        var (config, diags) = TrulicProjectConfigLoader.Discover(dir.Path);

        Assert.Same(TrulicProjectConfig.Empty, config);
        Assert.Empty(diags);
    }

    [Fact]
    public void Discover_ConfigInSameDir_ReturnsConfig()
    {
        using var dir = TempDir();
        var configPath = System.IO.Path.Combine(dir.Path, "trulic.json");
        File.WriteAllText(configPath, """
            {
              "trackers": {
                "GH": "https://github.com/org/repo/issues/{id}"
              }
            }
            """);

        var (config, diags) = TrulicProjectConfigLoader.Discover(dir.Path);

        Assert.Empty(diags);
        Assert.Single(config.Trackers);
    }

    [Fact]
    public void Discover_ConfigInParentDir_ReturnsConfig()
    {
        using var parent = TempDir();
        var child = System.IO.Path.Combine(parent.Path, "src");
        Directory.CreateDirectory(child);

        var configPath = System.IO.Path.Combine(parent.Path, "trulic.json");
        File.WriteAllText(configPath, """{ "trackers": { "GH": "https://github.com/org/repo/issues/{id}" } }""");

        var (config, diags) = TrulicProjectConfigLoader.Discover(child);

        Assert.Empty(diags);
        Assert.Single(config.Trackers);
    }

    [Fact]
    public void Discover_RelativeInputPath_FindsParentConfig()
    {
        // #479: a relative start path must discover a trulic.json in a parent
        // directory exactly like an absolute path does. Before the GetFullPath
        // normalization the walk-up died immediately for a relative start
        // (Path.GetDirectoryName of a bare relative segment is "" then null) and
        // the parent config was silently missed. Build the fixture under the
        // current directory so a genuinely relative path can address it without
        // mutating global process cwd (which would race parallel tests).
        var parentRel = System.IO.Path.GetRandomFileName();
        var parentAbs = System.IO.Path.Combine(Directory.GetCurrentDirectory(), parentRel);
        var childRel = System.IO.Path.Combine(parentRel, "domain");
        var childAbs = System.IO.Path.Combine(parentAbs, "domain");
        try
        {
            Directory.CreateDirectory(childAbs);
            File.WriteAllText(
                System.IO.Path.Combine(parentAbs, "trulic.json"),
                """{ "trackers": { "GH": "https://github.com/org/repo/issues/{id}" } }""");

            // childRel is relative to cwd; discovery must normalize it and walk
            // up to the parent's trulic.json.
            var (relative, relDiags) = TrulicProjectConfigLoader.Discover(childRel);
            var (absolute, absDiags) = TrulicProjectConfigLoader.Discover(childAbs);

            Assert.Empty(relDiags);
            Assert.Empty(absDiags);
            // Relative and absolute inputs must agree: the parent config's single
            // tracker is found either way.
            Assert.Single(relative.Trackers);
            Assert.Single(absolute.Trackers);
        }
        finally
        {
            if (Directory.Exists(parentAbs))
                Directory.Delete(parentAbs, recursive: true);
        }
    }

    [Fact]
    public void Discover_StopsAtGitRoot()
    {
        using var parent = TempDir();
        var repository = System.IO.Path.Combine(parent.Path, "repository");
        var child = System.IO.Path.Combine(repository, "subdir");
        Directory.CreateDirectory(child);
        Directory.CreateDirectory(System.IO.Path.Combine(repository, ".git"));
        File.WriteAllText(
            System.IO.Path.Combine(parent.Path, "trulic.json"),
            """{ "trackers": { "GH": "https://github.com/org/repo/issues/{id}" } }""");

        var (config, diags) = TrulicProjectConfigLoader.Discover(child);

        Assert.Same(TrulicProjectConfig.Empty, config);
        Assert.Empty(diags);
    }

    [Fact]
    public void Discover_StopsAtAGitFile()
    {
        // A worktree or a submodule has a .git FILE that points at the git
        // directory; its folder is the top of the checkout all the same.
        using var parent = TempDir();
        var checkout = System.IO.Path.Combine(parent.Path, "checkout");
        var child = System.IO.Path.Combine(checkout, "subdir");
        Directory.CreateDirectory(child);
        File.WriteAllText(System.IO.Path.Combine(checkout, ".git"), "gitdir: /elsewhere/.git/worktrees/checkout\n");
        File.WriteAllText(
            System.IO.Path.Combine(parent.Path, "trulic.json"),
            """{ "trackers": { "GH": "https://github.com/org/repo/issues/{id}" } }""");

        var (config, diags) = TrulicProjectConfigLoader.Discover(child);

        Assert.Same(TrulicProjectConfig.Empty, config);
        Assert.Empty(diags);
    }

    // -------------------------------------------------------------------------
    // verify section (ADR-0004 / #276)
    // -------------------------------------------------------------------------

    [Fact]
    public void Load_VerifyMaxParallelSmt_ParsesPositiveInteger()
    {
        using var tmp = TempJson("""
            {
              "verify": {
                "maxParallelSmt": 4
              }
            }
            """);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(diags);
        Assert.NotNull(config.Verify);
        Assert.Equal(4, config.Verify!.MaxParallelSmt);
        Assert.False(config.Verify.CollectProofEvidence);
    }

    [Fact]
    public void Load_VerifyCollectProofEvidence_ParsesBoolean()
    {
        using var tmp = TempJson("""{ "verify": { "collectProofEvidence": true } }""");

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(diags);
        Assert.True(config.Verify!.CollectProofEvidence);
    }

    [Fact]
    public void Load_VerifyCollectProofEvidenceNonBoolean_EmitsErrorAndDefaultsFalse()
    {
        using var tmp = TempJson("""{ "verify": { "collectProofEvidence": "yes" } }""");

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        var diagnostic = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigJsonParseError, diagnostic.Code);
        Assert.False(config.Verify!.CollectProofEvidence);
    }

    [Theory]
    [InlineData("{ }", true)]
    [InlineData("""{ "discover": true }""", true)]
    [InlineData("""{ "discover": false }""", false)]
    public void DiscoveryIsOnUntilTheProjectTurnsItOff(string verify, bool expected)
    {
        using var tmp = TempJson($$"""{ "verify": {{verify}} }""");
        var (config, diagnostics) = TrulicProjectConfigLoader.Load(tmp.Path);
        Assert.Empty(diagnostics);
        Assert.Equal(expected, config.Verify!.Discover);
        Assert.Equal(expected ? [] : new[] { new EffectiveSetting("verify.discover", "false") }, EffectiveSetting.Of(config));
    }

    [Fact]
    public void DiscoveryRejectsAValueThatIsNoBoolean()
    {
        using var tmp = TempJson("""{ "verify": { "discover": "no" } }""");
        var (config, diagnostics) = TrulicProjectConfigLoader.Load(tmp.Path);
        var error = Assert.Single(diagnostics);
        Assert.Equal((DiagnosticCodes.ConfigJsonParseError, DiagnosticSeverity.Error), (error.Code, error.Severity));
        Assert.Equal($"'verify.discover' in '{tmp.Path}' must be a Boolean.", error.Message);
        Assert.True(config.Verify!.Discover);
    }

    [Theory]
    [InlineData("budget", "0")]
    [InlineData("budget", "100001")]
    [InlineData("seed", "-1")]
    [InlineData("claims", "1")]
    [InlineData("engines", "\"compiled\"")]
    [InlineData("rule", "\" \"")]
    [InlineData("rules", "[]")]
    public void ExplorationRejectsAnInvalidField(string name, string value)
    {
        using var tmp = TempJson($$"""{ "verify": { "explore": { "{{name}}": {{value}} } } }""");
        var (_, diagnostics) = TrulicProjectConfigLoader.Load(tmp.Path);
        var error = Assert.Single(diagnostics);
        Assert.Equal((DiagnosticCodes.ConfigJsonParseError, DiagnosticSeverity.Error), (error.Code, error.Severity));
        Assert.Equal($"'verify.explore' in '{tmp.Path}' has an unknown field or invalid value for '{name}'.", error.Message);
    }

    [Fact]
    public void Load_VerifyFailOn_IsNullWhenAbsent()
    {
        using var tmp = TempJson("""{ "verify": { } }""");

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(diags);
        Assert.Null(config.Verify!.FailOn);
        Assert.Equal(new[] { "failed", "unverified" }, VerifyConfig.DefaultFailOn);
    }

    [Theory]
    [InlineData("""[]""", new string[0])]
    [InlineData("""["refused"]""", new[] { "refused" })]
    [InlineData("""["failed", "unverified", "refused"]""", new[] { "failed", "unverified", "refused" })]
    [InlineData("""["failed", "failed"]""", new[] { "failed" })]
    [InlineData("""["sampled"]""", new[] { "sampled" })]
    public void Load_VerifyFailOn_ParsesTheSet(string json, string[] expected)
    {
        using var tmp = TempJson($$"""{ "verify": { "failOn": {{json}} } }""");

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(diags);
        Assert.Equal(expected, config.Verify!.FailOn);
    }

    [Theory]
    [InlineData("\"failed\"", "must be an array of states: \"failed\", \"unverified\", \"refused\", \"sampled\".")]
    [InlineData("""["verified"]""", "holds \"verified\", which is not a state. Valid: \"failed\", \"unverified\", \"refused\", \"sampled\".")]
    [InlineData("""["Failed"]""", "holds \"Failed\", which is not a state. Valid: \"failed\", \"unverified\", \"refused\", \"sampled\".")]
    [InlineData("""[1]""", "holds 1, which is not a state. Valid: \"failed\", \"unverified\", \"refused\", \"sampled\".")]
    public void Load_VerifyFailOn_RejectsAnythingButAnArrayOfStates(string json, string expected)
    {
        using var tmp = TempJson($$"""{ "verify": { "failOn": {{json}} } }""");

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        var diagnostic = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigJsonParseError, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal($"'verify.failOn' in '{tmp.Path}' {expected}", diagnostic.Message);
        Assert.Null(config.Verify!.FailOn);
    }

    [Fact]
    public void Load_VerifyMaxParallelSmtZero_EmitsError()
    {
        using var tmp = TempJson("""
            {
              "verify": {
                "maxParallelSmt": 0
              }
            }
            """);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigJsonParseError, diags[0].Code);
        Assert.NotNull(config.Verify);
        Assert.Null(config.Verify!.MaxParallelSmt);
    }

    [Fact]
    public void Load_VerifyNonObject_EmitsError()
    {
        using var tmp = TempJson("""{ "verify": 42 }""");
        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigJsonParseError, diags[0].Code);
        Assert.Null(config.Verify);
    }

    [Fact]
    public void Load_VerifyUnknownField_EmitsWarning()
    {
        using var tmp = TempJson("""
            {
              "verify": {
                "wat": 7
              }
            }
            """);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigUnknownField, diags[0].Code);
        Assert.Equal(DiagnosticSeverity.Warning, diags[0].Severity);
    }

    // -------------------------------------------------------------------------
    // exclude (#922)
    // -------------------------------------------------------------------------

    [Fact]
    public void Load_Exclude_ParsesEveryGlobInOrder()
    {
        using var tmp = TempJson("""{ "exclude": ["samples/bad/**", "src/*.Tests/**"] }""");

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(diags);
        Assert.Equal(["samples/bad/**", "src/*.Tests/**"], config.Exclude.Select(g => g.Pattern));
    }

    [Fact]
    public void Load_NoExclude_IsEmpty()
    {
        using var tmp = TempJson("{}");

        var (config, _) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(config.Exclude);
    }

    [Theory]
    [InlineData("""{ "exclude": "samples/**" }""", "'exclude' must be an array of glob strings in '{0}'.")]
    [InlineData("""{ "exclude": [42] }""", "Each 'exclude' entry must be a glob string in '{0}'.")]
    [InlineData("""{ "exclude": ["!samples/**"] }""", "Exclude glob '!samples/**' starts with '!', and exclude globs have no negation in '{0}'.")]
    public void Load_MalformedExclude_IsAnError(string json, string message)
    {
        using var tmp = TempJson(json);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        var diagnostic = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigInvalidExclude, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(string.Format(System.Globalization.CultureInfo.InvariantCulture, message, tmp.Path), diagnostic.Message);
        Assert.Empty(config.Exclude);
    }

    [Theory]
    [InlineData("{ }")]
    [InlineData("""{ "docs": { } }""")]
    [InlineData("""{ "docs": { "formats": [] } }""")]
    public void Load_DocsFormats_AbsentOrEmpty_IsMarkdown(string json)
    {
        using var tmp = TempJson(json);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(diags);
        Assert.Equal(new[] { "markdown" }, config.Docs.Formats);
    }

    [Theory]
    [InlineData("""{ "docs": { "formats": ["json", "markdown", "json"] } }""", new[] { "json", "markdown" })]
    [InlineData("""{ "docs": { "formats": ["html"] } }""", new[] { "html" })]
    [InlineData("""{ "docs": { "formats": ["markdown", "html", "json"] } }""", new[] { "markdown", "html", "json" })]
    [InlineData("""{ "docs": { "formats": ["markdown", "openapi"] } }""", new[] { "markdown", "openapi" })]
    public void Load_DocsFormats_ParsesTheList(string json, string[] expected)
    {
        using var tmp = TempJson(json);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(diags);
        Assert.Equal(expected, config.Docs.Formats);
    }

    [Theory]
    [InlineData("""{ "docs": { "formats": ["xml"] } }""",
        "'docs.formats' in '{0}' holds \"xml\", which is not a format. Valid: \"markdown\", \"html\", \"json\", \"openapi\".")]
    [InlineData("""{ "docs": { "formats": "markdown" } }""",
        "'docs.formats' in '{0}' must be an array of formats: \"markdown\", \"html\", \"json\", \"openapi\".")]
    [InlineData("""{ "docs": [] }""", "'docs' in '{0}' must be an object.")]
    public void Load_DocsFormats_RejectsAnythingButAnArrayOfFormats(string json, string message)
    {
        using var tmp = TempJson(json);

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        var diagnostic = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigJsonParseError, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(string.Format(System.Globalization.CultureInfo.InvariantCulture, message, tmp.Path), diagnostic.Message);
        Assert.Equal(new[] { "markdown" }, config.Docs.Formats);
    }

    [Fact]
    public void Load_TheRemovedDocsKeys_AreUnknownFields()
    {
        // docs.runs and docs.root were removed (#922): the output is always
        // docs/generated under the root.
        using var tmp = TempJson("""{ "docs": { "root": "docs/generated", "runs": [] } }""");

        var (_, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Equal(
            new[]
            {
                $"Unknown field 'docs.root' in '{tmp.Path}'. This field is ignored.",
                $"Unknown field 'docs.runs' in '{tmp.Path}'. This field is ignored.",
            },
            diags.Select(d => d.Message));
        Assert.All(diags, d => Assert.Equal(DiagnosticCodes.ConfigUnknownField, d.Code));
        Assert.All(diags, d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
    }

    [Fact]
    public void Load_DocsFormats_WithoutAnIndexFormat_WarnsTrulic4012()
    {
        using var tmp = TempJson("""{ "docs": { "formats": ["json"] } }""");

        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        var diagnostic = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigDocsWithoutIndex, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal(
            $"'docs.formats' in '{tmp.Path}' names neither \"markdown\" nor \"html\", so the build writes no page a reader opens.",
            diagnostic.Message);
        Assert.Equal(new[] { "json" }, config.Docs.Formats);
    }

    [Theory]
    [InlineData("""{ "docs": { "formats": ["json", "markdown"] } }""")]
    [InlineData("""{ "docs": { "formats": ["json", "html"] } }""")]
    public void Load_DocsFormats_WithAnIndexFormat_IsSilent(string json)
    {
        using var tmp = TempJson(json);

        var (_, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(diags);
    }

    [Theory]
    // The diagnostics map applies on either side of the docs section.
    [InlineData("""{ "diagnostics": { "TRULIC4012": "error" }, "docs": { "formats": ["json"] } }""", DiagnosticSeverity.Error)]
    [InlineData("""{ "docs": { "formats": ["json"] }, "diagnostics": { "TRULIC4012": "info" } }""", DiagnosticSeverity.Info)]
    public void Load_Trulic4012_TakesTheDiagnosticsOverride(string json, DiagnosticSeverity expected)
    {
        using var tmp = TempJson(json);

        var (_, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        var diagnostic = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigDocsWithoutIndex, diagnostic.Code);
        Assert.Equal(expected, diagnostic.Severity);
    }

    [Fact]
    public void Load_Trulic4012_SetToNone_IsDropped()
    {
        using var tmp = TempJson("""{ "docs": { "formats": ["json"] }, "diagnostics": { "TRULIC4012": "none" } }""");

        var (_, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        Assert.Empty(diags);
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static TempFile TempJson(string content)
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), System.IO.Path.GetRandomFileName() + ".json");
        File.WriteAllText(path, content);
        return new TempFile(path);
    }

    private static TempDirectory TempDir()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), System.IO.Path.GetRandomFileName());
        Directory.CreateDirectory(path);
        return new TempDirectory(path);
    }

    // -------------------------------------------------------------------------
    // Config error paths: malformed sections (TRULIC4xxx diagnostics, #263)
    // -------------------------------------------------------------------------

    [Fact]
    public void Load_RootIsArray_EmitsParseError()
    {
        using var tmp = TempJson("[1, 2, 3]");
        var (config, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigJsonParseError, diag.Code);
        Assert.Contains("must be a JSON object", diag.Message);
        Assert.Empty(config.Trackers);
    }

    [Fact]
    public void Load_TrackersIsArray_EmitsParseError()
    {
        using var tmp = TempJson("""{ "trackers": [] }""");
        var (_, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigJsonParseError, diag.Code);
        Assert.Contains("trackers", diag.Message);
        Assert.Contains("must be an object", diag.Message);
    }

    [Fact]
    public void Load_TrackerValueNotString_EmitsParseError()
    {
        using var tmp = TempJson("""{ "trackers": { "GH": 42 } }""");
        var (_, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigJsonParseError, diag.Code);
        Assert.Contains("GH", diag.Message);
        Assert.Contains("must be a string", diag.Message);
    }

    [Fact]
    public void Load_DiagnosticsIsNumber_EmitsParseError()
    {
        using var tmp = TempJson("""{ "diagnostics": 5 }""");
        var (_, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigJsonParseError, diag.Code);
        Assert.Contains("diagnostics", diag.Message);
        Assert.Contains("must be an object", diag.Message);
    }

    [Fact]
    public void Load_SeverityValueNotString_EmitsInvalidSeverity()
    {
        using var tmp = TempJson("""{ "diagnostics": { "TRULIC2022": 5 } }""");
        var (_, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigInvalidSeverityValue, diag.Code);
        Assert.Contains("TRULIC2022", diag.Message);
        Assert.Contains("must be a string", diag.Message);
    }

    [Theory]
    [InlineData("info", DiagnosticSeverity.Info)]
    [InlineData("warning", DiagnosticSeverity.Warning)]
    [InlineData("error", DiagnosticSeverity.Error)]
    public void ApplyOverrides_EverySeverityValue_MapsToCorrespondingSeverity(
        string configured, DiagnosticSeverity expected)
    {
        // TRULIC3006 (proof refusal) is overridable per #194; locked codes are
        // covered by the NonOverridableCode tests above.
        using var tmp = TempJson($$"""{ "diagnostics": { "TRULIC3006": "{{configured}}" } }""");
        var (config, loadDiags) = TrulicProjectConfigLoader.Load(tmp.Path);
        Assert.Empty(loadDiags);

        var original = new Diagnostic(
            "TRULIC3006", "Proof refused: non-exact operation",
            DiagnosticSeverity.Warning, new Trulic.Compiler.Syntax.SourceLocation(1, 1));
        var overridden = TrulicProjectConfigLoader.ApplyOverrides(new[] { original }, config);

        var result = Assert.Single(overridden);
        Assert.Equal(expected, result.Severity);
    }

    [Fact]
    public void Load_JsonErrorWithPosition_LocationPointsAtOffendingLine()
    {
        // The trailing comma syntax error is on line 3 of the file.
        using var tmp = TempJson("{\n  \"trackers\": {},\n  ,\n}");
        var (_, diags) = TrulicProjectConfigLoader.Load(tmp.Path);

        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigJsonParseError, diag.Code);
        Assert.True(diag.Location.Line > 1, "location should point at the offending line, not the file start");
    }

    [Fact]
    public void Discover_StartPathIsAFile_DiscoversConfigInItsDirectory()
    {
        using var dir = TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "trulic.json"), """{ "trackers": {} }""");
        var filePath = Path.Combine(dir.Path, "Some.trulic");
        File.WriteAllText(filePath, "module Test.M");

        var (config, diags) = TrulicProjectConfigLoader.Discover(filePath);

        Assert.Empty(diags);
        Assert.NotNull(config);
    }

    [Fact]
    public void Load_Layout_DefaultsToLibrary_AndParsesValidValues()
    {
        var (defaultCfg, defaultDiags) = TrulicProjectConfigLoader.Parse("{}", "trulic.json");
        Assert.Empty(defaultDiags);
        Assert.Equal(ProjectLayout.Library, defaultCfg.Layout);

        var (libCfg, libDiags) = TrulicProjectConfigLoader.Parse("""{ "layout": "library" }""", "trulic.json");
        Assert.Empty(libDiags);
        Assert.Equal(ProjectLayout.Library, libCfg.Layout);

        var (hostCfg, hostDiags) = TrulicProjectConfigLoader.Parse("""{ "layout": "in-host" }""", "trulic.json");
        Assert.Empty(hostDiags);
        Assert.Equal(ProjectLayout.InHost, hostCfg.Layout);
    }

    [Theory]
    [InlineData("""{ "layout": "app" }""")]
    [InlineData("""{ "layout": 123 }""")]
    public void Load_InvalidLayout_EmitsTrulic4023(string json)
    {
        var (config, diags) = TrulicProjectConfigLoader.Parse(json, "trulic.json");

        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigInvalidLayout, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(ProjectLayout.Library, config.Layout);
    }

    [Fact]
    public void WorkspaceWithLayout_EmitsTrulic4023_AndInheritKeepsMemberLayout()
    {
        var (_, wsBadDiags) = TrulicProjectConfigLoader.Parse("""{ "projects": ["A"], "layout": "in-host" }""", "ws/trulic.json");
        var diag = Assert.Single(wsBadDiags);
        Assert.Equal(DiagnosticCodes.ConfigInvalidLayout, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);

        var (ws, wsDiags) = TrulicProjectConfigLoader.Parse("""{ "projects": ["A", "B"] }""", "ws/trulic.json");
        Assert.Empty(wsDiags);
        var syntheticInHostWs = ws with { Layout = ProjectLayout.InHost };

        var (memberDefault, m1Diags) = TrulicProjectConfigLoader.Parse("{}", "ws/A/trulic.json");
        Assert.Empty(m1Diags);
        Assert.Equal(ProjectLayout.Library, TrulicProjectConfigLoader.Inherit(syntheticInHostWs, memberDefault).Layout);

        var (memberInHost, m2Diags) = TrulicProjectConfigLoader.Parse("""{ "layout": "in-host" }""", "ws/B/trulic.json");
        Assert.Empty(m2Diags);
        Assert.Equal(ProjectLayout.InHost, TrulicProjectConfigLoader.Inherit(ws, memberInHost).Layout);
    }

    [Theory]
    [InlineData("TRULIC4024")]
    [InlineData("TRULIC4025")]
    public void Load_StandaloneLibraryBoundaryCodes_AreLocked(string code)
    {
        Assert.False(TrulicProjectConfigLoader.IsOverridable(code));
        var (config, diags) = TrulicProjectConfigLoader.Parse(
            $$"""{ "diagnostics": { "{{code}}": "warning" } }""", "trulic.json");

        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ConfigNonOverridableDiagnosticCode, diag.Code);
        Assert.Empty(config.Diagnostics);
    }

    private sealed class TempFile(string path) : IDisposable
    {
        public string Path { get; } = path;
        public void Dispose() { if (File.Exists(Path)) File.Delete(Path); }
    }

    private sealed class TempDirectory(string path) : IDisposable
    {
        public string Path { get; } = path;
        public void Dispose() { if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true); }
    }

    /// <summary>JSON keeps the last of two values, so the stricter setting would be lost without a word.</summary>
    [Theory]
    [InlineData("""{ "docs": {}, "verify": {}, "docs": {} }""", "docs")]
    [InlineData("""{ "verify": { "failOn": ["sampled"], "failOn": [] } }""", "verify.failOn")]
    public void ARepeatedKey_IsAnError(string json, string key)
    {
        var (_, diagnostics) = TrulicProjectConfigLoader.Parse(json, "trulic.json");
        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ConfigJsonParseError);
        Assert.Equal($"'{key}' occurs more than once in 'trulic.json'. Keep one of them.", error.Message);
    }
}
