using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// <c>==</c> / <c>!=</c> over two DIFFERENT governed scalars is refused
/// (#789, TRULIC2116). Without the refusal the emitter lowers through
/// <c>TrulicEquality.AreEqual&lt;T&gt;</c> and Roslyn reports CS0411 —
/// a C# type-inference failure naming nothing the author wrote.
/// <para>
/// Legal pairs are identical declared bases only (after alias chains).
/// §3.1 numeric widenings apply to slots, not equality — so
/// <c>Integer</c>↔<c>Int64</c> and <c>Integer</c>↔<c>Decimal</c> fire.
/// Positive determination on BOTH operands; an untyped side declines.
/// </para>
/// </summary>
public class ScalarEqualityAnalyzerTests
{
    // -------------------------------------------------------------------------
    // The acceptance that was the defect
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("Duration", "Integer", "\"180.00:00:00\"", "42")]
    [InlineData("Integer", "String", "42", "\"42\"")]
    [InlineData("Boolean", "Integer", "true", "42")]
    [InlineData("Instant", "Duration", "\"2026-01-20T12:00:00Z\"", "\"180.00:00:00\"")]
    // Cross-numeric: the host would widen `long`, but owner A refuses at
    // equality — widen into one declared base first.
    [InlineData("Integer", "Int64", "42", "42")]
    [InlineData("Int64", "Integer", "42", "42")]
    [InlineData("Integer", "Decimal", "42", "1.50")]
    [InlineData("Decimal", "Integer", "1.50", "42")]
    [InlineData("Int32", "Integer", "42", "42")]
    public void MismatchedScalarEquality_WasAnalysisCleanAndIsNowRefused(
        string left, string right, string leftSample, string rightSample)
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", $$"""
            module Test.MismatchedEquality

            pure Op(a: {{left}}, b: {{right}}): Boolean
              verify "the shape of the signature, not its values" {
                ({{SampleCall(left, leftSample)}}, {{SampleCall(right, rightSample)}}) == false
              }
            {
              return a == b;
            }
            """)]);

        Assert.Equal(
            $"rejected [{DiagnosticCodes.MismatchedScalarEquality}]",
            outcome.Render());
    }

    [Theory]
    [InlineData("==")]
    [InlineData("!=")]
    public void TheRefusal_NamesBothTypesAndTheOperator(string op)
    {
        var hit = Assert.Single(
            Diagnostics($$"""
                module Test.EqualityMessage
                pure Op(a: Duration, b: Integer): Boolean { return a {{op}} b; }
                """),
            d => d.Code == DiagnosticCodes.MismatchedScalarEquality);

        Assert.Contains("Duration", hit.Message, StringComparison.Ordinal);
        Assert.Contains("Integer", hit.Message, StringComparison.Ordinal);
        Assert.Contains(op, hit.Message, StringComparison.Ordinal);
        Assert.Equal(2, hit.Location.Line);
    }

    [Fact]
    public void CrossNumericRefusal_NamesBothTypesAndPointsAtASlot()
    {
        var hit = Assert.Single(
            Diagnostics("""
                module Test.CrossNumericMessage
                pure Op(a: Integer, b: Int64): Boolean { return a == b; }
                """),
            d => d.Code == DiagnosticCodes.MismatchedScalarEquality);

        Assert.Contains("Integer", hit.Message, StringComparison.Ordinal);
        Assert.Contains("Int64", hit.Message, StringComparison.Ordinal);
        Assert.Contains("let", hit.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Decimal", "price: Decimal", "price == 0", "0.00", "true")]
    [InlineData("Int32", "n: Int32", "n != 0", "0", "false")]
    [InlineData("Int64", "n: Int64", "n == 0", "0", "true")]
    public void ANumericLiteral_TargetTypesAgainstTheOtherOperand(
        string scalar, string param, string body, string input, string expected)
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", $$"""
            module Test.NumericLiteralEquality

            pure Op({{param}}): Boolean
              verify "shape" {
                ({{input}}) == {{expected}}
              }
            {
              return {{body}};
            }
            """)]);

        Assert.True(outcome.Render() == "clean",
            $"Zero-guard `{body}` over `{scalar}` must stay legal after numeric "
            + $"literal target-typing (#789).\n{outcome.Detail}");
    }

    [Fact]
    public void ANegatedNumericLiteral_TargetTypesOnAVerifyRow()
    {
        // expressions.trulic snapshot: Int32 function, expectation `== -7`.
        // Without unwrapping unary negation the row was Int32 == Integer.
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", """
            module Test.NegatedLiteralRow

            pure Negate(a: Int32): Int32
              verify "negation" {
                (7) == -7
              }
            {
              return -a;
            }
            """)]);

        Assert.True(outcome.Render() == "clean",
            $"Verify-row `== -7` over Int32 must target-type the negated literal.\n{outcome.Detail}");
    }

    [Fact]
    public void ANegatedNumericLiteral_TargetTypesInABinaryExpr()
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", """
            module Test.NegatedLiteralBinary

            pure IsMinusOne(n: Int32): Boolean
              verify "shape" {
                (-1) == true
              }
            {
              return n == -1;
            }
            """)]);

        Assert.True(outcome.Render() == "clean",
            $"`n == -1` over Int32 must target-type the negated literal.\n{outcome.Detail}");
    }

    [Fact]
    public void AVerifyRowEquality_OverMismatchedScalars_IsRefused()
    {
        var hit = Assert.Single(
            Diagnostics("""
                module Test.RowEquality
                pure Window(a: Duration): Duration
                  verify "row equality over mismatched scalars" {
                    ("180.00:00:00") == 42
                  }
                { return a; }
                """),
            d => d.Code == DiagnosticCodes.MismatchedScalarEquality);

        Assert.Contains("Duration", hit.Message, StringComparison.Ordinal);
        Assert.Contains("Integer", hit.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheIssueExample_DoesNotReportMismatchedScalarEquality()
    {
        var diagnostics = EqualityDiagnostics("""
                module Test.RowParameterEquality

                pure Pick(x: Uuid, y: Uuid): Uuid
                  verify "picks the first" {
                    (x, y) == y
                  }
                {
                  return x;
                }
                """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void AUuidEqualityProof_EmitCompiles()
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", """
            module Test.UuidEquality

            pure Pick(x: Uuid, y: Uuid): Uuid
              verify "picks the first" {
                ("00000000-0000-0000-0000-000000000001", "00000000-0000-0000-0000-000000000002")
                  == "00000000-0000-0000-0000-000000000001"
              }
              verify "uuid equality is legal" forall (x: Uuid, y: Uuid) {
                (x, y) == y
              }
            {
              return x;
            }
            """)]);

        Assert.Equal("clean", outcome.Render());
    }

    public static TheoryData<string, string, string, string?> RowAndWhereCells() => new()
    {
        { "String", "\"a\"", "5", DiagnosticCodes.MismatchedScalarEquality },
        { "Duration", "\"PT1H\"", "5", DiagnosticCodes.MismatchedScalarEquality },
        { "Integer", "1", "\"a\"", DiagnosticCodes.MismatchedScalarEquality },
        { "Decimal", "1.5", "5", null },
        { "String", "\"a\"", "n", DiagnosticCodes.MismatchedScalarEquality },
        { "Integer", "1", "n", null },
        { "Duration", "\"PT1H\"", "n", DiagnosticCodes.MismatchedScalarEquality },
        { "Bytes", "Bytes.FromHex(\"00ff\")", "Uuid.Empty", DiagnosticCodes.MismatchedScalarEquality },
        { "Uuid", "Uuid.Empty", "Bytes.Empty", DiagnosticCodes.MismatchedScalarEquality },
    };

    [Theory]
    [MemberData(nameof(RowAndWhereCells))]
    public void AProofRowAndItsWhereTwin_ReportOneEqualityAnswer(
        string type, string literal, string expected, string? code)
    {
        var row = EqualityDiagnostics(EqualityModule(type, literal,
            $"verify \"equality\" forall (v: {type}, n: Integer) {{\n    (v, n) == {expected}\n  }}"));
        var where = EqualityDiagnostics(EqualityModule(type, literal,
            $"verify \"equality\" forall (v: {type}, n: Integer) where (Keep(v, n) == {expected}) {{\n    (v, n) == v\n  }}"));

        Assert.Equal(
            where.Select(d => (d.Code, d.Message, d.Severity)).ToList(),
            row.Select(d => (d.Code, d.Message, d.Severity)).ToList());
        Assert.Equal(code is null ? 0 : 1, row.Count);
        if (code is not null)
        {
            Assert.Equal(code, row[0].Code);
            Assert.Equal(DiagnosticSeverity.Error, row[0].Severity);
            Assert.Equal((8, 5), (row[0].Location.Line, row[0].Location.Column));
        }
    }

    /// <summary>
    /// A forall row reads every enclosing parameter: Z3 quantifies it and the
    /// sampler draws it (#922), so `n` is an `Integer` here and the row's
    /// equality is judged against it.
    /// </summary>
    [Fact]
    public void AForallReadsAnUnquantifiedParameter_AndItsEqualityIsJudged()
    {
        var diagnostics = EqualityDiagnostics("""
            module Test.ForallEqualityScope

            pure Keep(v: String, n: Integer): String
              verify "scope" forall (v: String) {
                (v, n) == n
              }
            {
              return v;
            }
            """);

        var hit = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.MismatchedScalarEquality, hit.Code);
        Assert.Equal((5, 5), (hit.Location.Line, hit.Location.Column));
    }

    [Fact]
    public void ARowOverSiblingAliases_ReportsDistinctAliasMixingInsteadOfScalarEquality()
    {
        var diagnostics = Diagnostics("""
            module Test.RowAliasEquality

            type CustomerId: String
            type OrderNumber: Integer

            pure Keep(id: CustomerId, order: OrderNumber): CustomerId
              verify "aliases remain nominal" forall (id: CustomerId, order: OrderNumber) {
                (id, order) == order
              }
            {
              return id;
            }
            """);

        var hit = Assert.Single(diagnostics, d =>
            d.Code == DiagnosticCodes.DistinctAliasMixing
            || d.Code == DiagnosticCodes.MismatchedScalarEquality);
        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, hit.Code);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Equal((8, 5), (hit.Location.Line, hit.Location.Column));
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MismatchedScalarEquality);
    }

    [Fact]
    public void AClaimWhereOverSiblingAliases_MatchesTheRowDiagnostic()
    {
        const string claim = "verify";
        var row = AliasComparisonDiagnostics(claim, "(id, order) == order", where: null);
        var where = AliasComparisonDiagnostics(claim, "(id, order) == id", "id == order");

        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, row.Code);
        Assert.Equal(row.Code, where.Code);
        Assert.Equal(row.Message, where.Message);
        Assert.Equal(row.Severity, where.Severity);
        Assert.Equal((8, 5), (row.Location.Line, row.Location.Column));
        Assert.Equal((7, 85),
            (where.Location.Line, where.Location.Column));
    }

    [Fact]
    public void AComparisonNestedInAClaimRow_ReportsDistinctAliasMixingOnce()
    {
        var diagnostic = AliasComparisonDiagnostics(
            "verify", "(id == order, order) == id", where: null);

        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal((8, 6), (diagnostic.Location.Line, diagnostic.Location.Column));
    }

    [Theory]
    [InlineData("String", "\"value\"")]
    [InlineData("Integer", "1")]
    [InlineData("Integer", "-1")]
    [InlineData("Boolean", "true")]
    public void AnAliasRowAgainstItsBaseLiteral_RemainsLegal(string type, string literal)
    {
        var diagnostics = Diagnostics($$"""
            module Test.AliasLiteralRow

            type Wrapped: {{type}}

            pure Keep(value: Wrapped): Wrapped
              verify "a literal targets the result slot" {
                ({{literal}}) == {{literal}}
              }
            {
              return value;
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code is
            DiagnosticCodes.DistinctAliasMixing
            or DiagnosticCodes.AliasBaseComparison
            or DiagnosticCodes.MismatchedScalarEquality);
    }

    [Fact]
    public void AnIncompatibleAliasRowLiteral_KeepsTheScalarDiagnostic()
    {
        var hit = Assert.Single(RelevantAliasDiagnostics("""
            module Test.IncompatibleAliasLiteral
            type Wrapped: Integer
            pure Keep(value: Wrapped): Wrapped
              verify "incompatible literal" {
                (1) == "one"
              }
            { return value; }
            """));

        Assert.Equal(DiagnosticCodes.MismatchedScalarEquality, hit.Code);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Equal((5, 5), (hit.Location.Line, hit.Location.Column));
    }

    private static Diagnostic AliasComparisonDiagnostics(
        string claim, string row, string? where)
    {
        var whereClause = where is null ? "" : $" where {where}";
        var diagnostics = Diagnostics($$"""
            module Test.ClaimAliasEquality

            type CustomerId: String
            type OrderNumber: Integer

            pure Keep(id: CustomerId, order: OrderNumber): CustomerId
              {{claim}} "aliases remain nominal" forall (id: CustomerId, order: OrderNumber){{whereClause}} {
                {{row}}
              }
            {
              return id;
            }
            """);

        return Assert.Single(diagnostics, d =>
            d.Code == DiagnosticCodes.DistinctAliasMixing
            || d.Code == DiagnosticCodes.MismatchedScalarEquality);
    }

    [Theory]
    [InlineData("verify", true)]
    [InlineData("example", true)]
    [InlineData("tag", true)]
    [InlineData("verify", false)]
    [InlineData("example", false)]
    [InlineData("tag", false)]
    public void NonCodeExpressionRoots_ReportOneExactAliasDiagnostic(
        string position, bool siblings)
    {
        var expression = siblings ? "Left() == Right()" : "Left() == Raw()";
        var site = position switch
        {
            "verify" => $$"""
                pure Observe(flag: Boolean): Boolean
                  verify "comparison" {
                    ({{expression}}) == true
                  }
                { return flag; }
                """,
            "example" => $$"""
                shape Sample {
                  Flag: Boolean
                  example Bad { Flag: {{expression}} }
                }
                """,
            _ => $$"""
                tag Mark { Flag: Boolean }
                shape Sample {
                  @Mark(Flag: {{expression}})
                  Flag: Boolean
                }
                """,
        };
        var diagnostics = Diagnostics($$"""
            module Test.NonCodeAliasEquality
            type A: String
            type B: String
            pure Left(): A { return "x"; }
            pure Right(): B { return "x"; }
            pure Raw(): String { return "x"; }
            {{site}}
            """);
        var code = siblings
            ? DiagnosticCodes.DistinctAliasMixing
            : DiagnosticCodes.AliasBaseComparison;
        var hit = Assert.Single(diagnostics, d => d.Code == code);

        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MismatchedScalarEquality);
        Assert.Equal(siblings
            ? "operator `==` mixes distinct constrained aliases `A` and `B` — sibling aliases are nominally distinct even when they share a base type, so comparing them defeats the distinction the aliases exist to create"
            : "operator `==` compares `A` with its base type `String` — the base operand has not passed `A`'s validation, so the comparison crosses the alias's nominal boundary",
            hit.Message);
        var expectedLocation = position switch
        {
            "verify" => (9, 6),
            "example" => (9, 23),
            _ => (9, 15),
        };
        Assert.Equal(expectedLocation, (hit.Location.Line, hit.Location.Column));
    }

    [Fact]
    public void NonCodeRoots_DoNotExpandAliasCallArgumentChecks()
    {
        var diagnostics = Diagnostics("""
            module Test.NonCodeAliasCall
            type A: String
            type B: String
            pure Left(): A { return "x"; }
            pure Consume(value: B): Boolean { return true; }
            tag Mark { Flag: Boolean }
            shape Sample {
              @Mark(Flag: Consume(Left()))
              Flag: Boolean
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.DistinctAliasMixing);
    }

    [Theory]
    [InlineData("verify", "==", "A", "id", "raw")]
    [InlineData("verify", "!=", "A", "id", "Raw()")]
    [InlineData("verify", "!=", "A", "id", "box.Value")]
    [InlineData("verify", "==", "String", "raw", "id")]
    public void BoundAliasBaseClaimRows_MatchTheirWhereTwins(
        string claim, string op, string resultType, string result, string comparand)
    {
        var rowSource = AliasBaseClaimSource(
            claim, resultType, result, where: null, $"(id, raw, box) {op} {comparand}");
        var whereSource = AliasBaseClaimSource(
            claim, resultType, result, $"Keep(id, raw, box) {op} {comparand}",
            $"(id, raw, box) == {result}");
        var row = RelevantAliasDiagnostics(rowSource);
        var where = RelevantAliasDiagnostics(whereSource);

        Assert.Equal(row.Select(d => (d.Code, d.Message, d.Severity)),
            where.Select(d => (d.Code, d.Message, d.Severity)));
        var rowHit = Assert.Single(row);
        var whereHit = Assert.Single(where);
        Assert.Equal(DiagnosticCodes.AliasBaseComparison, rowHit.Code);
        Assert.Equal(DiagnosticSeverity.Error, rowHit.Severity);
        Assert.Equal((8, 5), (rowHit.Location.Line, rowHit.Location.Column));
        Assert.Equal(7, whereHit.Location.Line);
        Assert.Equal(72, whereHit.Location.Column);
    }

    [Fact]
    public void AComputedConcreteExpectation_UsesTheAliasLandingSlot()
    {
        var diagnostics = RelevantAliasDiagnostics("""
            module Test.ConcreteAliasLanding
            type A: String
            pure Raw(): String { return "x"; }
            pure Keep(): A
              verify "computed expectation" { () == Raw() }
            { return "x"; }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void AConcreteSiblingAliasRow_ReportsOneExactOwnerDiagnostic()
    {
        var diagnostics = RelevantAliasDiagnostics("""
            module Test.ConcreteSiblingRow
            type A: String
            type B: String
            pure Left(): A { return "x"; }
            pure Right(): B { return "x"; }
            pure Keep(): A
              verify "siblings remain nominal" { () == Right() }
            { return Left(); }
            """);
        var hit = Assert.Single(diagnostics);

        Assert.Equal(DiagnosticCodes.DistinctAliasMixing, hit.Code);
        Assert.Equal(
            "operator `==` mixes distinct constrained aliases `A` and `B` — sibling aliases are nominally distinct even when they share a base type, so comparing them defeats the distinction the aliases exist to create",
            hit.Message);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Equal((7, 38), (hit.Location.Line, hit.Location.Column));
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MismatchedScalarEquality);
    }

    private static string AliasBaseClaimSource(
        string claim, string resultType, string result, string? where, string row)
    {
        var whereClause = where is null ? "" : $" where ({where})";
        return $$"""
            module Test.ClaimAliasBase
            type A: String
            shape Box { Value: String }
            pure Raw(): String { return "x"; }

            pure Keep(id: A, raw: String, box: Box): {{resultType}}
              {{claim}} "alias boundary" forall (id: A, raw: String, box: Box){{whereClause}} {
                {{row}}
              }
            {
              return {{result}};
            }
            """;
    }

    private static List<Diagnostic> RelevantAliasDiagnostics(string source) =>
        Diagnostics(source).Where(d => d.Code is
            DiagnosticCodes.DistinctAliasMixing
            or DiagnosticCodes.AliasBaseComparison
            or DiagnosticCodes.MismatchedScalarEquality).ToList();

    [Fact]
    public void SiblingAliases_KeepOnlyDistinctAliasMixing()
    {
        var diags = Diagnostics("""
            module Test.SiblingAliasEquality
            type Meters: Decimal
            type Seconds: Integer
            pure Op(a: Meters, b: Seconds): Boolean { return a == b; }
            """);

        Assert.Single(diags, d => d.Code == DiagnosticCodes.DistinctAliasMixing);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.MismatchedScalarEquality);
    }

    [Fact]
    public void BothMismatchedSites_AreReported()
    {
        var hits = Diagnostics("""
            module Test.BothSites
            pure Left(a: Duration, b: Integer): Boolean { return a == b; }
            pure Right(a: Integer, b: String): Boolean { return a != b; }
            """)
            .Where(d => d.Code == DiagnosticCodes.MismatchedScalarEquality)
            .ToList();

        Assert.Equal(2, hits.Count);
        Assert.Contains(hits, d => d.Message.Contains("Duration", StringComparison.Ordinal)
            && d.Message.Contains("Integer", StringComparison.Ordinal));
        Assert.Contains(hits, d => d.Message.Contains("Integer", StringComparison.Ordinal)
            && d.Message.Contains("String", StringComparison.Ordinal));
    }

    // -------------------------------------------------------------------------
    // Silence corpus — legal programs a non-overridable error must not touch
    // -------------------------------------------------------------------------

    public static TheoryData<string, string, string> SilenceRows()
    {
        var data = new TheoryData<string, string, string>();
        // Same-base pairs only. Cross-numeric pairs fire TRULIC2116.
        data.Add("same-integer", "a: Integer, b: Integer", "a == b");
        data.Add("same-int32", "a: Int32, b: Int32", "a == b");
        data.Add("same-int64", "a: Int64, b: Int64", "a != b");
        data.Add("same-decimal", "a: Decimal, b: Decimal", "a == b");
        data.Add("same-duration", "a: Duration, b: Duration", "a != b");
        data.Add("same-boolean", "a: Boolean, b: Boolean", "a == b");
        data.Add("same-string", "a: String, b: String", "a == b");
        data.Add("same-bytes", "a: Bytes, b: Bytes", "a == b");
        data.Add("same-instant", "a: Instant, b: Instant", "a == b");
        data.Add("same-uuid", "a: Uuid, b: Uuid", "a == b");
        data.Add("same-zone", "a: Zone, b: Zone", "a == b");
        data.Add("same-dayofweek", "a: DayOfWeek, b: DayOfWeek", "a == b");
        data.Add("same-calendarduration", "a: CalendarDuration, b: CalendarDuration", "a == b");
        // Numeric literal target-typing at ==/!=.
        data.Add("decimal-zero-literal", "a: Decimal", "a == 0");
        data.Add("int32-zero-guard", "a: Int32", "a != 0");
        data.Add("int64-zero-literal", "a: Int64", "a == 0");
        // Alias-chain same base: both operands resolve to Integer.
        data.Add("alias-same-base", "a: Qty, b: Qty", "a == b");
        data.Add("alias-chain-same-base", "a: Count, b: Count", "a != b");
        return data;
    }

    [Theory]
    [MemberData(nameof(SilenceRows))]
    public void TheSilenceCorpus(string id, string parameters, string body)
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", $$"""
            module Test.EqualitySilence

            type Qty: Integer
            type Amount: Integer
            type Count: Amount

            pure Op({{parameters}}): Boolean
              verify "the shape of the signature, not its values" {
                ({{SilenceSamples(parameters)}}) == true
              }
            {
              return {{body}};
            }
            """)]);

        Assert.True(outcome.Render() == "clean",
            $"Silence row '{id}' — `{body}` over ({parameters}) — is '{outcome.Render()}' but "
            + "must stay legal. TRULIC2116 is not overridable, so an over-fire here is an error "
            + "the author cannot suppress.\n" + outcome.Detail);
    }

    /// <summary>
    /// The rule answers only where BOTH sides ARE a governed built-in scalar.
    /// An envelope or a shape is not one, so equality over those declines and
    /// the program must still emit-compile.
    /// </summary>
    [Theory]
    [InlineData("option", """
        module Test.EqualityDecline
        pure Op(a: Option<Integer>, b: Option<Integer>): Boolean
          verify "some" { (Some(1), Some(1)) == true }
        { return a == b; }
        """)]
    [InlineData("shape", """
        module Test.EqualityDecline
        shape Pair {
          Left: Integer
          Right: Integer
        }
        pure Op(a: Pair, b: Pair): Boolean
          verify "structural" {
            (Pair { Left: 1, Right: 2 }, Pair { Left: 1, Right: 2 }) == true
          }
        { return a == b; }
        """)]
    public void ANonGovernedOperand_Declines(string id, string source)
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", source)]);

        Assert.True(outcome.Render() == "clean",
            $"Decline row '{id}' is '{outcome.Render()}'. This rule answers only where BOTH "
            + "sides ARE a governed built-in scalar; anything else must decline, and the program "
            + "must still emit-compile.\n" + outcome.Detail);
    }

    [Fact]
    public void TheCode_IsBand2NonOverridable()
    {
        Assert.False(
            Config.ConfigSeverityPolicy.ConfigSeverityPolicyFunctions.IsOverridable(
                2, DiagnosticCodes.MismatchedScalarEquality));
    }

    // -------------------------------------------------------------------------
    // Owner: equality admits identical bases only — not the slot lattice
    // -------------------------------------------------------------------------

    [Fact]
    public void EqualityAccepts_IsIdentityOfBaseNamesOnly()
    {
        foreach (var left in ScalarSlotFit.GovernedNames)
        foreach (var right in ScalarSlotFit.GovernedNames)
        {
            var expected = string.Equals(left, right, StringComparison.Ordinal);
            Assert.True(
                ScalarSlotFit.EqualityAccepts(left, right) == expected,
                $"EqualityAccepts({left}, {right}) must be identity-only; slot widenings "
                + "do not apply at ==/!=.");
        }

        Assert.False(ScalarSlotFit.EqualityAccepts("Integer", "Int64"));
        Assert.False(ScalarSlotFit.EqualityAccepts("Integer", "Decimal"));
        Assert.True(ScalarSlotFit.Accepts("Integer", "Int64"));
        Assert.True(ScalarSlotFit.Accepts("Integer", "Decimal"));
    }

    private static string SampleCall(string type, string sample) => type switch
    {
        "Integer" or "Int32" or "Int64" or "Decimal" or "Boolean" or "String" => sample,
        "Duration" => $"Duration({sample})",
        "Instant" => $"Instant({sample})",
        _ => sample,
    };

    private static string SilenceSamples(string parameters)
    {
        // "a: Integer, b: Integer" → samples for each declared type.
        var parts = parameters.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return string.Join(", ", parts.Select(p =>
        {
            var type = p.Split(':', StringSplitOptions.TrimEntries)[1];
            return type switch
            {
                "Integer" or "Int32" or "Int64" or "Qty" or "Count" or "Amount" => "42",
                "Decimal" => "1.50",
                "Boolean" => "true",
                "String" => "\"abc\"",
                "Bytes" => "Bytes.FromHex(\"00ff\")",
                "Duration" => "\"180.00:00:00\"",
                "Instant" => "\"2026-01-20T12:00:00Z\"",
                "Uuid" => "\"00000000-0000-0000-0000-000000000001\"",
                "Zone" => "Zone.Utc",
                "DayOfWeek" => "DayOfWeek.Sunday",
                "CalendarDuration" => "CalendarDuration.Months(1)",
                _ => throw new ArgumentOutOfRangeException(nameof(parameters), type, "no sample"),
            };
        }));
    }

    private static IReadOnlyList<Diagnostic> Diagnostics(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    private static List<Diagnostic> EqualityDiagnostics(string source) =>
        Diagnostics(source)
            .Where(d => d.Code == DiagnosticCodes.MismatchedScalarEquality)
            .ToList();

    private static string EqualityModule(string type, string literal, string block) => $$"""
        module Test.RowWhereEquality

        pure Keep(v: {{type}}, n: Integer): {{type}}
          verify "keeps its input" {
            ({{literal}}, 1) == {{literal}}
          }
          {{block}}
        {
          return v;
        }
        """;
}
