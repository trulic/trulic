using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Analysis.Mutation;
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
        var publicModule = TrulicParser.Parse("module Probe.Visibility pure Same(n: Integer): Integer verify \"one\" { (1) == 1 } { return n; }");
        var privateModule = publicModule with
        {
            Declarations = [((FunctionDecl)publicModule.Declarations.Single()) with { Visibility = Visibility.Private }],
        };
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
          verify "identity" {
            (1) == 1
          }
        {
          return n;
        }

        /// Successor.
        pure Next(n: Integer): Integer
          verify "successor" {
            (1) == 2
          }
        {
          return n + 1;
        }
        """;

    private static Trulic.Compiler.Ast.ModuleDecl Parse(string source)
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
        var withAcceptance = new Dictionary<string, MutationRatchet.Entry>(current, StringComparer.Ordinal)
        {
            ["Probe.RatchetFixture.Next"] = current["Probe.RatchetFixture.Next"] with
            {
                Accepted = [new MutationRatchet.Acceptance("ArithmeticSwap", "+ -> -", 1, "a reason")],
            },
        };

        var first = MutationRatchet.Write(withAcceptance);
        Assert.Equal(first, MutationRatchet.Write(withAcceptance));

        var logic = LogicHasher.ComputeTargetHashes(new[] { module });
        var rows = LogicHasher.ComputeRowHashes(new[] { module });
        string Hash(ulong h) => MutationRatchet.FormatLogicHash(h);
        // Sorted by name, an acceptance only where there is one, and every
        // break a bare line feed with a final one: the file reproduces byte
        // for byte from `--update-baseline` on any platform.
        Assert.Equal(
            "{\n  \"SchemaVersion\": \"0.3\",\n  \"Catalog\": 2,\n  \"Declarations\": {\n"
            + "    \"Probe.RatchetFixture.Next\": {\n"
            + $"      \"Logic\": \"{Hash(logic["Probe.RatchetFixture.Next"])}\",\n"
            + $"      \"Rows\": \"{Hash(rows["Probe.RatchetFixture.Next"])}\",\n"
            + "      \"Accepted\": [\n        {\n"
            + "          \"Op\": \"ArithmeticSwap\",\n          \"Edit\": \"+ -> -\",\n"
            + "          \"Occurrence\": 1,\n          \"Reason\": \"a reason\"\n        }\n      ]\n    },\n"
            + "    \"Probe.RatchetFixture.Same\": {\n"
            + $"      \"Logic\": \"{Hash(logic["Probe.RatchetFixture.Same"])}\",\n"
            + $"      \"Rows\": \"{Hash(rows["Probe.RatchetFixture.Same"])}\"\n"
            + "    }\n  }\n}\n",
            first);

        var (read, problem) = MutationRatchet.Read(first);
        Assert.Null(problem);
        Assert.Equal(MutationRatchet.CatalogVersion, read!.Catalog);
        Assert.Equal(MutationRatchet.Write(read.Entries), first);
    }

    [Fact]
    public void Read_TakesASchema02File_AsMeasuredByCatalog1()
    {
        var (read, problem) = MutationRatchet.Read(
            """{ "SchemaVersion": "0.2", "Declarations": { "A.B": { "Logic": "0000000000000000", "Rows": "0000000000000000" } } }""");

        Assert.Null(problem);
        Assert.Equal(1, read!.Catalog);
        Assert.Equal(["A.B"], read.Entries.Keys);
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
            (2, "ArgumentTransposition ArithmeticSwap ArrowGuardEdit ArrowReorder ArrowTargetSwap "
                + "BooleanConnectiveSwap CollationCapabilityElision GuardDeletion IntrinsicCallReplacement "
                + "MatchArmResultStep NegationRemoval ParameterTransposition RejectionKindSwap RelationalSwap "
                + "RoundingDigitStep RoundingModeFlip TableCellFlip VariantValueStep"),
            (MutationRatchet.CatalogVersion,
                string.Join(" ", Enum.GetNames<MutationOp>().Order(StringComparer.Ordinal))));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{}")]
    [InlineData("""{ "SchemaVersion": "9.9", "Declarations": {} }""")]
    // Schema 0.3 names its catalog, from 1; schema 0.2 predates the field.
    [InlineData("""{ "SchemaVersion": "0.3", "Declarations": {} }""")]
    [InlineData("""{ "SchemaVersion": "0.3", "Catalog": 0, "Declarations": {} }""")]
    [InlineData("""{ "SchemaVersion": "0.2", "Catalog": 2, "Declarations": {} }""")]
    [InlineData("""{ "Declarations": { "A.B": { "Logic": "0000000000000000", "Rows": "0000000000000000" } } }""")]
    // A malformed stored HASH is a decline too — read as a hash it would
    // misreport the declaration as changed instead of rejecting the file.
    [InlineData("""{ "SchemaVersion": "0.2", "Declarations": { "A.B": { "Logic": "not-a-hash", "Rows": "0000000000000000" } } }""")]
    [InlineData("""{ "SchemaVersion": "0.2", "Declarations": { "A.B": { "Logic": "00000000DEADBEEF", "Rows": "0000000000000000" } } }""")]
    [InlineData("""{ "SchemaVersion": "0.2", "Declarations": { "A.B": { "Logic": "0000000000000000" } } }""")]
    [InlineData("""{ "SchemaVersion": "0.2", "Declarations": { "A.B": { "Logic": "0000000000000000", "Rows": "0000" } } }""")]
    // An acceptance must name a variant: a known operator, an edit, an
    // occurrence from 1, a reason (which may be empty), and no variant twice.
    [InlineData("""{ "SchemaVersion": "0.2", "Declarations": { "A.B": { "Logic": "0000000000000000", "Rows": "0000000000000000", "Accepted": [ { "Op": "Nope", "Edit": "> -> >=", "Occurrence": 1, "Reason": "r" } ] } } }""")]
    [InlineData("""{ "SchemaVersion": "0.2", "Declarations": { "A.B": { "Logic": "0000000000000000", "Rows": "0000000000000000", "Accepted": [ { "Op": "RelationalSwap", "Edit": "", "Occurrence": 1, "Reason": "r" } ] } } }""")]
    [InlineData("""{ "SchemaVersion": "0.2", "Declarations": { "A.B": { "Logic": "0000000000000000", "Rows": "0000000000000000", "Accepted": [ { "Op": "RelationalSwap", "Edit": "> -> >=", "Occurrence": 0, "Reason": "r" } ] } } }""")]
    [InlineData("""{ "SchemaVersion": "0.2", "Declarations": { "A.B": { "Logic": "0000000000000000", "Rows": "0000000000000000", "Accepted": [ { "Op": "RelationalSwap", "Edit": "> -> >=", "Occurrence": 1 } ] } } }""")]
    [InlineData("""{ "SchemaVersion": "0.2", "Declarations": { "A.B": { "Logic": "0000000000000000", "Rows": "0000000000000000", "Accepted": [ { "Op": "RelationalSwap", "Edit": "> -> >=", "Occurrence": 1, "Reason": "r" }, { "Op": "RelationalSwap", "Edit": "> -> >=", "Occurrence": 1, "Reason": "s" } ] } } }""")]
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
    public void Read_TakesAnEmptyReason_ForTheBuildToReport()
    {
        var (read, problem) = MutationRatchet.Read(
            """{ "SchemaVersion": "0.2", "Declarations": { "A.B": { "Logic": "0000000000000000", "Rows": "0000000000000000", "Accepted": [ { "Op": "RelationalSwap", "Edit": "> -> >=", "Occurrence": 1, "Reason": "" } ] } } }""");

        Assert.Null(problem);
        Assert.Equal("", Assert.Single(read!.Entries["A.B"].Accepted!).Reason);
    }

    [Fact]
    public void IsChanged_ClassifiesTheFullGrid()
    {
        MutationRatchet.Entry E(string logic, string rows) => new(logic, rows);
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

    private const string JudgedSource = """
        module Probe.Judged

        pure Inner(n: Integer): Integer
          verify "inner" {
            (1) == 2
          }
        {
          return n + 1;
        }

        pure Outer(n: Integer): Integer
          verify "outer" {
            (1) == 4
          }
        {
          return Inner(n) * 2;
        }

        pure Apart(n: Integer): Integer
          verify "apart" {
            (1) == 1
          }
        {
          return n;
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
        var before = LogicHasher.ComputeRowHashes([Parse(JudgedSource)]);
        var after = LogicHasher.ComputeRowHashes([Parse(JudgedSource.Replace("return n;", "return n + 0;", StringComparison.Ordinal))]);

        Assert.Equal(before["Probe.Judged.Apart"], after["Probe.Judged.Apart"]);
    }

    [Fact]
    public void Identities_CountEachEditPerDeclaration_InTheOrderGiven()
    {
        var module = Parse(Source);
        MutationVariant V(string target, string original, string replacement) =>
            new(module, target, MutationOp.RelationalSwap, new Trulic.Compiler.Ast.SourceLocation(1, 1), null, original, replacement);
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
}
