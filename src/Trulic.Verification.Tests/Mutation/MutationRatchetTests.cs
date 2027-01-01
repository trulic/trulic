using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>
/// The stored side of incremental mutation (#922): the baseline file is
/// deterministic and sorted, round-trips, declines on anything it cannot
/// positively read and names a schema-0.1 file apart, reads a schema-0.2
/// file as measured by catalog 1,
/// <see cref="MutationRatchet.IsChanged"/> classifies the full (current,
/// stored) grid on both hashes, and the rows hash moves exactly when a row
/// that can judge the declaration moves.
/// </summary>
public sealed class MutationRatchetTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VisibilityToggle_InvalidatesMeasurementsWithoutChangingExecutableHash(bool baseline)
    {
        var publicModule = TrulicParser.Parse("module Probe.Visibility pure Same(n: Integer): Integer {\n  return n\n\n  verify \"one\" { (1) == 1 }\n}");
        var privateModule = TrulicParser.Parse("module Probe.Visibility private pure Same(n: Integer): Integer {\n  return n\n\n  verify \"one\" { (1) == 1 }\n}");
        Assert.Empty(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([publicModule]).Diagnostics);
        Assert.Empty(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([privateModule]).Diagnostics);
        const string target = "Probe.Visibility.Same";
        Assert.Equal(LogicHasher.ComputeTargetHashes([publicModule])[target],
            LogicHasher.ComputeTargetHashes([privateModule])[target]);
        if (baseline)
        {
            Assert.Equal(MutationRatchet.FormatLogicHash(LogicHasher.ComputeRowHashes([publicModule])[target]),
                MutationRatchet.Current([publicModule])[target].Rows);
            Assert.NotEqual(MutationRatchet.Current([publicModule])[target],
                MutationRatchet.Current([privateModule])[target]);
        }
        else
            Assert.NotEqual(IncrementalDriver.DeadOutcomeEntryHash([publicModule], target),
                IncrementalDriver.DeadOutcomeEntryHash([privateModule], target));
    }

    private const string Source = """
        module Probe.RatchetFixture

        /// Identity.
        pure Same(n: Integer): Integer
        {
          return n

          verify "identity" {
            (1) == 1
          }
        }

        /// Successor.
        pure Next(n: Integer): Integer
        {
          return n + 1

          verify "successor" {
            (1) == 2
          }
        }
        """;

    private static Trulic.Compiler.Syntax.ParsedModule Parse(string source)
    {
        var (module, diagnostics) = TrulicParser.TryParse(source);
        Assert.NotNull(module);
        Assert.Empty(diagnostics);
        // Analysis-clean gate: the ratchet keys on the same reference graph
        // the analyzed pipeline uses, so the fixture must be a program the
        // pipeline would accept.
        var analysis = SemanticAnalyzer.Analyze(new[] { module! });
        Assert.DoesNotContain(analysis.Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        return module!;
    }

    [Fact]
    public void Write_IsSortedDeterministicAndRoundTrips()
    {
        var module = Parse(Source);
        var current = MutationRatchet.Current(new[] { module });
        var measured = current.ToDictionary(pair => pair.Key, pair => pair.Value with
        { Verdicts = DocMutationCounts.Of([]), Variants = [] }, StringComparer.Ordinal);
        var first = MutationRatchet.Write(measured);
        Assert.Equal(first, MutationRatchet.Write(measured.Reverse().ToDictionary(pair => pair.Key, pair => pair.Value)));
        Assert.DoesNotContain("\r", first, StringComparison.Ordinal);
        Assert.EndsWith("\n", first, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(first);
        Assert.Equal("0.5", json.RootElement.GetProperty("SchemaVersion").GetString());
        Assert.Equal(["Probe.RatchetFixture.Next", "Probe.RatchetFixture.Same"], json.RootElement.GetProperty("Declarations").EnumerateObject().Select(property => property.Name));
        var (read, problem) = MutationRatchet.Read(first);
        Assert.Null(problem);
        Assert.Equal(MutationRatchet.CatalogVersion, read!.Catalog);
        Assert.Equal(first, MutationRatchet.Write(read.Entries));
    }

    [Theory]
    [InlineData("0.1")]
    [InlineData("0.2")]
    [InlineData("0.3")]
    public void Read_RefusesRetiredSchemas(string version)
    {
        Assert.Equal((null, MutationRatchet.ReadProblem.OlderSchema),
            MutationRatchet.Read($"{{\"SchemaVersion\":\"{version}\",\"Declarations\":{{}}}}"));
    }

    [Theory]
    [InlineData("Accepted", "[]")]
    [InlineData("Accepted", "null")]
    [InlineData("Reason", "\"\"")]
    [InlineData("accepted", "[]")]
    public void Read_RefusesEveryRetiredKey(string key, string value)
    {
        var json = "{\"SchemaVersion\":\"0.4\",\"Catalog\":2,\"Declarations\":{\"M.F\":{\"" + key + "\":" + value + "}}}";
        Assert.Equal((null, MutationRatchet.ReadProblem.RetiredAcceptance), MutationRatchet.Read(json));
    }

    /// <summary>
    /// The catalog version and the operator set move together: a new operator
    /// that leaves the version alone would never meet the code an older
    /// baseline holds as measured. Widening an operator in place is not seen
    /// here, so it bumps the version by hand.
    /// </summary>
    [Fact]
    public void TheCatalogVersion_MovesWithTheOperatorSet()
    {
        Assert.Equal(
            (13, "ArgumentTransposition ArithmeticSwap ArmReorder ArrowGuardEdit ArrowReorder ArrowTargetSwap "
                + "BooleanConnectiveSwap CheckOperandDrop CheckReorder CollationCapabilityElision ConditionNegation EventDeletion EventReorder GuardDeletion IntrinsicCallReplacement "
                + "MatchArmResultStep NegationRemoval ParameterTransposition RejectionKindSwap RelationalSwap "
                + "RoundingDigitStep RoundingModeFlip TableCellFlip UpdateDeletion UpdateLiteralStep VariantValueStep"),
            (MutationRatchet.CatalogVersion,
                string.Join(" ", Enum.GetNames<MutationOp>().Order(StringComparer.Ordinal))));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{}")]
    [InlineData("""{ "SchemaVersion": "9.9", "Declarations": {} }""")]
    // Schema 0.3 names its catalog, from 1; schema 0.2 predates the field.
    [InlineData("""{ "SchemaVersion": "0.5", "Declarations": {} }""")]
    [InlineData("""{ "SchemaVersion": "0.5", "Catalog": 0, "Declarations": {} }""")]
    [InlineData("""{ "Declarations": { "A.B": { "Logic": "0000000000000000", "Rows": "0000000000000000" } } }""")]
    // A malformed stored HASH is a decline too — read as a hash it would
    // misreport the declaration as changed instead of rejecting the file.
    [InlineData("""{ "SchemaVersion": "0.5", "Declarations": { "A.B": { "Logic": "not-a-hash", "Rows": "0000000000000000" } } }""")]
    [InlineData("""{ "SchemaVersion": "0.5", "Declarations": { "A.B": { "Logic": "00000000DEADBEEF", "Rows": "0000000000000000" } } }""")]
    [InlineData("""{ "SchemaVersion": "0.5", "Declarations": { "A.B": { "Logic": "0000000000000000" } } }""")]
    [InlineData("""{ "SchemaVersion": "0.5", "Declarations": { "A.B": { "Logic": "0000000000000000", "Rows": "0000" } } }""")]
    public void Read_DeclinesOnAnythingItCannotPositivelyRead(string text)
    {
        Assert.Equal((null, MutationRatchet.ReadProblem.Malformed), MutationRatchet.Read(text));
    }

    [Fact]
    public void Read_NamesASchema01File_Apart()
    {
        Assert.Equal(
            (null, MutationRatchet.ReadProblem.OlderSchema),
            MutationRatchet.Read("""{ "SchemaVersion": "0.1", "Declarations": { "A.B": "0000000000000000" } }"""));
    }

    [Fact]
    public void IsChanged_ClassifiesTheFullGrid()
    {
        MutationRatchet.Entry E(string logic, string rows) => new(logic, rows,
            Trulic.Compiler.Docs.DocMutationCounts.Of([]), []);
        var current = new Dictionary<string, MutationRatchet.Entry>(StringComparer.Ordinal)
        {
            ["M.Unchanged"] = E("0000000000000001", "000000000000000a"),
            ["M.LogicChanged"] = E("0000000000000002", "000000000000000a"),
            ["M.RowsChanged"] = E("0000000000000003", "000000000000000b"),
            ["M.Unstored"] = E("0000000000000004", "000000000000000a"),
        };
        var stored = new Dictionary<string, MutationRatchet.Entry>(StringComparer.Ordinal)
        {
            ["M.Unchanged"] = E("0000000000000001", "000000000000000a"),
            ["M.LogicChanged"] = E("000000000000000f", "000000000000000a"),
            ["M.RowsChanged"] = E("0000000000000003", "000000000000000a"),
            ["M.Retired"] = E("0000000000000005", "000000000000000a"),
        };

        // Only both stored hashes equal is unchanged; a changed hash, a
        // never-stored declaration and one the hasher no longer covers all
        // mutate.
        Assert.Equal(
            [false, true, true, true, true],
            new[] { "M.Unchanged", "M.LogicChanged", "M.RowsChanged", "M.Unstored", "M.Retired" }
                .Select(t => MutationRatchet.IsChanged(t, current, stored)));
    }

    [Fact]
    public void IsChanged_RemeasuresComparisonEvidenceWithoutTypedOutcomes()
    {
        var current = new Dictionary<string, MutationRatchet.Entry>
        {
            ["M.F"] = new("0000000000000001", "0000000000000002"),
        };
        var old = new Trulic.Compiler.Docs.DocMutationVariant(
            "M.F", ["M.F"], "CheckOperandDrop", "a && b -> b", 1,
            Trulic.Compiler.Docs.DocMutationVerdict.Indistinguishable,
            Trulic.Compiler.Docs.DocEquivalenceVerdict.Disproved, null, null, "a = true", "(true) == true", null,
            Comparison: Trulic.Compiler.Docs.DocComparisonEvidence.DistinguishedAtInput);
        var stored = new Dictionary<string, MutationRatchet.Entry>
        {
            ["M.F"] = new("0000000000000001", "0000000000000002",
                Trulic.Compiler.Docs.DocMutationCounts.Of([old]), [old]),
        };

        Assert.True(MutationRatchet.IsChanged("M.F", current, stored));
    }

    [Fact]
    public void IsChanged_ReusesAnOperationalLossWithoutAComparedInput()
    {
        var loss = new DocMutationVariant(
            "M.F", ["M.F"], "CheckOperandDrop", "a && b -> b", 1,
            DocMutationVerdict.Indistinguishable, DocEquivalenceVerdict.Refused,
            "TRULIC3006", "resource limit", null, null, null, InDenominator: true);
        var current = new Dictionary<string, MutationRatchet.Entry>
        {
            ["M.F"] = new("0000000000000001", "0000000000000002"),
        };
        var stored = new Dictionary<string, MutationRatchet.Entry>
        {
            ["M.F"] = new("0000000000000001", "0000000000000002",
                DocMutationCounts.Of([loss]), [loss]),
        };

        Assert.False(MutationRatchet.IsChanged("M.F", current, stored));
    }

    private const string JudgedSource = """
        module Probe.Judged

        pure Inner(n: Integer): Integer
        {
          return n + 1

          verify "inner" {
            (1) == 2
          }
        }

        pure Outer(n: Integer): Integer
        {
          return Inner(n) * 2

          verify "outer" {
            (1) == 4
          }
        }

        pure Apart(n: Integer): Integer
        {
          return n

          verify "apart" {
            (1) == 1
          }
        }
        """;

    [Theory]
    // A row of the declaration itself, and a row of a caller that runs it.
    [InlineData("(1) == 2", "(1) == 2\n    (2) == 3", true, false, false)]
    [InlineData("(1) == 4", "(1) == 4\n    (2) == 6", true, true, false)]
    // A row of a declaration that neither calls nor is called moves only its own.
    [InlineData("(1) == 1", "(1) == 1\n    (2) == 2", false, false, true)]
    public void RowsHash_MovesForEveryDeclarationTheEditedRowCanJudge(
        string row, string edited, bool inner, bool outer, bool apart)
    {
        var before = LogicHasher.ComputeRowHashes([Parse(JudgedSource)]);
        var after = LogicHasher.ComputeRowHashes([Parse(JudgedSource.Replace(row, edited, StringComparison.Ordinal))]);

        Assert.Equal(
            (inner, outer, apart),
            (before["Probe.Judged.Inner"] != after["Probe.Judged.Inner"],
             before["Probe.Judged.Outer"] != after["Probe.Judged.Outer"],
             before["Probe.Judged.Apart"] != after["Probe.Judged.Apart"]));
    }

    [Fact]
    public void RowsHash_StaysPut_WhenOnlyTheLogicChanges()
    {
        var before = LogicHasher.ComputeRowHashes([Parse(JudgedSource.ReplaceLineEndings("\n"))]);
        var after = LogicHasher.ComputeRowHashes([Parse(JudgedSource.ReplaceLineEndings("\n").Replace("  return n\n", "  return n + 0\n", StringComparison.Ordinal))]);

        Assert.Equal(before["Probe.Judged.Apart"], after["Probe.Judged.Apart"]);
    }

    [Fact]
    public void Identities_CountEachEditPerDeclaration_InTheOrderGiven()
    {
        var module = Parse(Source);
        MutationVariant V(string target, string original, string replacement) =>
            new(module, target, MutationOp.RelationalSwap, new Trulic.Compiler.Syntax.SourceLocation(1, 1), null, original, replacement);
        var variants = new[]
        {
            V("M.F", ">", ">="),
            V("M.F", "<", "<="),
            V("M.F", ">", ">="),
            V("M.G", ">", ">="),
        };

        var identities = MutationRatchet.Identities(variants);

        Assert.Equal(
            [
                ("RelationalSwap", "> -> >=", 1),
                ("RelationalSwap", "< -> <=", 1),
                ("RelationalSwap", "> -> >=", 2),
                ("RelationalSwap", "> -> >=", 1),
            ],
            variants.Select(v => identities[v]));
    }
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Read_PreservesPartialRefusalEvidence(int requiredBoundaries)
    {
        var sample = new DocSamplingEvidence(1285, 1000, 0, 0, 0, 0,
            requiredBoundaries, false, [], new string('0', 64), [], null, null, null);
        var variant = new DocMutationVariant("M.F", ["M.F"], "ArithmeticSwap", "+ -> -", 1,
            DocMutationVerdict.Indistinguishable, DocEquivalenceVerdict.Refused,
            "TRULIC3015", "unsupported inputs", null, null, sample);
        var entry = new MutationRatchet.Entry("0000000000000000", "0000000000000000",
            DocMutationCounts.Of([variant]), [variant]);
        var json = MutationRatchet.Write(new Dictionary<string, MutationRatchet.Entry> { ["M.F"] = entry });
        var result = MutationRatchet.Read(json);
        Assert.Null(result.Problem);
        Assert.Equal(json, MutationRatchet.Write(result.Stored!.Entries));
    }

    [Theory]
    [InlineData("count")]
    [InlineData("variantMissing")]
    [InlineData("unknownVerdict")]
    [InlineData("unknownOperator")]
    [InlineData("duplicate")]
    [InlineData("duplicateOwner")]
    [InlineData("otherSubject")]
    [InlineData("negativeRows")]
    [InlineData("falseProved")]
    [InlineData("loss")]
    [InlineData("incomplete")]
    [InlineData("attempts")]
    [InlineData("overflow")]
    [InlineData("boundaries")]
    [InlineData("digest")]
    [InlineData("zeroBoundaries")]
    [InlineData("missingProverCode")]
    [InlineData("missingProverCause")]
    public void Read_DeclinesIncompleteOrContradictoryEvidence(string defect)
    {
        var sample = new DocSamplingEvidence(1285, 1000, 1000, 1000, 0, 0, 1, true,
            ["n = 0"], new string('0', 64), ["n: Integer"], null, "TRULIC3015", "unknown");
        var variant = new DocMutationVariant("M.F", ["M.F"], "ArithmeticSwap", "+ -> -", 1,
            DocMutationVerdict.Indistinguishable, DocEquivalenceVerdict.Refused,
            "TRULIC3006", "1000 compared", null, null, sample);
        var entry = new MutationRatchet.Entry("0000000000000000", "0000000000000000", DocMutationCounts.Of([variant]), [variant]);
        var json = System.Text.Json.Nodes.JsonNode.Parse(MutationRatchet.Write(new Dictionary<string, MutationRatchet.Entry> { ["M.F"] = entry }))!;
        Assert.Null(MutationRatchet.Read(json.ToJsonString()).Problem);
        var stored = json["Declarations"]!["M.F"]!;
        var detail = stored["Variants"]![0]!;
        switch (defect)
        {
            case "count": stored["Verdicts"]!["Variants"] = 2; break;
            case "variantMissing": stored["Variants"] = null; break;
            case "unknownVerdict": detail["Verdict"] = "Unknown"; break;
            case "unknownOperator": detail["Op"] = "Unknown"; break;
            case "duplicate": stored["Variants"]!.AsArray().Add(detail.DeepClone()); break;
            case "duplicateOwner": detail["Owners"]!.AsArray().Add("M.F"); break;
            case "otherSubject": detail["Subject"] = "M.G"; break;
            case "negativeRows": detail["OracleRows"] = -1; break;
            case "falseProved": detail["Equivalence"] = "Proved"; break;
            case "loss": detail["Sampling"]!["Lost"] = 1; break;
            case "incomplete": detail["Sampling"]!["BoundariesComplete"] = false; break;
            case "overflow":
                detail["Sampling"]!["Compared"] = int.MaxValue;
                detail["Sampling"]!["Excluded"] = int.MaxValue;
                detail["Sampling"]!["Lost"] = 1002;
                detail["Sampling"]!["Limitation"] = "lost inputs";
                break;
            case "attempts": detail["Sampling"]!["Attempted"] = 999; break;
            case "boundaries": detail["Sampling"]!["BoundaryInputs"]!.AsArray().Clear(); break;
            case "digest": detail["Sampling"]!["InputDigest"] = new string('z', 64); break;
            case "zeroBoundaries":
                detail["Sampling"]!["RequiredBoundaryCases"] = 0;
                detail["Sampling"]!["BoundaryInputs"]!.AsArray().Clear();
                break;
            case "missingProverCode": detail["Sampling"]!["ProverDiagnosticCode"] = null; break;
            case "missingProverCause": detail["Sampling"]!["ProverCause"] = " "; break;
            default: throw new ArgumentOutOfRangeException(nameof(defect));
        }
        Assert.Equal((null, MutationRatchet.ReadProblem.Malformed), MutationRatchet.Read(json.ToJsonString()));
    }

}
