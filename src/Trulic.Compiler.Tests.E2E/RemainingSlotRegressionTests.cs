namespace Trulic.Compiler.Tests.E2E;

using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

/// <summary>
/// Runtime and diagnostic pins for the slot positions admitted by #1036.
/// The position lists are hand-kept; another slot route must extend the
/// corresponding theory before this class covers it.
/// </summary>
public sealed class RemainingSlotRegressionTests
{
    [Theory]
    [InlineData("argument")]
    [InlineData("let")]
    [InlineData("return")]
    [InlineData("field")]
    [InlineData("list element")]
    public void AListLiteralInsideSome_TakesEveryNestedListSlot(string position)
    {
        var use = position switch
        {
            "argument" => "return Take(Some([1.5]));",
            "let" => "let x: Option<List<Price>> = Some([1.5]);\n  return Take(x);",
            "return" => "return Take(Make());",
            "field" => "let box = Box { Payload: Some([1.5]) };\n  return Take(box.Payload);",
            "list element" => "return TakeMany([Some([1.5])]);",
            _ => throw new ArgumentOutOfRangeException(nameof(position)),
        };
        var module = $$"""
            module Probe.NestedSlot

            type Price: Decimal

            shape Box { Payload: Option<List<Price>> }

            pure Take(x: Option<List<Price>>): Boolean
            {
              return x == Some([1.5]);
            }

            pure TakeMany(xs: List<Option<List<Price>>>): Boolean
            {
              return xs == [Some([1.5])];
            }

            pure Make(): Option<List<Price>>
            {
              return Some([1.5]);
            }

            pure Run(): Boolean
              verify "runs" { () == true }
            {
              {{use}}
            }
            """;

        Assert.Equal(["runs: Pass"], ListSlotElementGridTests.RunRows([module], withActual: false));
    }

    [Theory]
    [InlineData("if", "let")]
    [InlineData("if", "return")]
    [InlineData("if", "argument")]
    [InlineData("if", "field")]
    [InlineData("match", "let")]
    [InlineData("match", "return")]
    [InlineData("match", "argument")]
    [InlineData("match", "field")]
    public void ABranchListLiteralAtABytesSlot_MaterializesBytes(string branch, string position)
    {
        var value = branch == "if"
            ? "if (c) { [1, 2] } else { [] }"
            : "match c {\n  true => [1, 2]\n  false => []\n}";
        var body = position switch
        {
            "let" => $"let bytes: Bytes = {value};\n  return bytes;",
            "return" => $"return {value};",
            "argument" => $"return Take({value});",
            "field" => $"let box = Box {{ Payload: {value} }};\n  return box.Payload;",
            _ => throw new ArgumentOutOfRangeException(nameof(position)),
        };
        var module = $$"""
            module Probe.BytesBranch

            shape Box { Payload: Bytes }

            pure Take(bytes: Bytes): Bytes { return bytes; }

            pure F(c: Boolean): Bytes
              verify "full" { (true) == [1, 2] }
              verify "empty" { (false) == [] }
            {
              {{body}}
            }
            """;

        Assert.Equal(["full: Pass", "empty: Pass"], ListSlotElementGridTests.RunRows([module], withActual: false));
    }

    [Theory]
    [InlineData("Int32", "let")]
    [InlineData("Int32", "return")]
    [InlineData("Int32", "argument")]
    [InlineData("Int64", "let")]
    [InlineData("Int64", "return")]
    [InlineData("Int64", "argument")]
    [InlineData("Decimal", "let")]
    [InlineData("Decimal", "return")]
    [InlineData("Decimal", "argument")]
    public void AListBuilderChainAtADeclaredSlot_TakesTheElementWidth(string element, string position)
    {
        var expression = "List.Repeat(1, 1).add(2)";
        var body = position switch
        {
            "let" => $"let xs: List<{element}> = {expression};\n  return xs;",
            "return" => $"return {expression};",
            "argument" => $"return Take({expression});",
            _ => throw new ArgumentOutOfRangeException(nameof(position)),
        };
        var module = $$"""
            module Probe.BuilderSlot

            pure Take(xs: List<{{element}}>): List<{{element}}> { return xs; }

            pure F(): List<{{element}}>
              verify "runs" { () == [1, 2] }
            {
              {{body}}
            }
            """;

        Assert.Equal(["runs: Pass"], ListSlotElementGridTests.RunRows([module], withActual: false));
    }

    [Theory]
    [InlineData("let x: Int32 = 3000000000;", "3000000000", "Int32", "[-2147483648, 2147483647]")]
    [InlineData("let x: Int32 = -2147483649;", "-2147483649", "Int32", "[-2147483648, 2147483647]")]
    [InlineData("let x: Int64 = 9223372036854775808;", "9223372036854775808", "Int64", "[-9223372036854775808, 9223372036854775807]")]
    [InlineData("return Take(Some(3000000000));", "3000000000", "Int32", "[-2147483648, 2147483647]")]
    public void AnIntegerLiteralOutsideABoundedSlot_IsRefused(
        string statement, string literal, string slot, string range)
    {
        var module = $$"""
            module Probe.RangeSlot

            pure Take(x: Option<Int32>): Boolean { return true; }

            pure F(): Boolean
            {
              {{statement}}
              return true;
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]);
        var diagnostic = Assert.Single(analysis.Diagnostics, d => d.Code == DiagnosticCodes.IntegerCheckOutOfRange);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            $"integer literal `{literal}` is outside the runtime range {range} of the `{slot}` slot required here",
            diagnostic.Message);
    }

    [Theory]
    [InlineData("let x: Int32 = 2147483647;")]
    [InlineData("let x: Int32 = -2147483648;")]
    [InlineData("let x: Int64 = 9223372036854775807;")]
    public void AnIntegerLiteralAtABoundedSlotBoundary_IsAccepted(string statement)
    {
        var module = $$"""
            module Probe.RangeBoundary

            pure F(): Boolean
            {
              {{statement}}
              return true;
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Code == DiagnosticCodes.IntegerCheckOutOfRange);
    }

    [Theory]
    [InlineData("[1] == [1.5]", "`List<Integer> == List<Decimal>` is not an equality this language defines. Its element equality `Integer == Decimal` is not defined. Bring both element values to one type first, then compare.")]
    [InlineData("[1] == [Some(1)]", "`List<Integer> == List<Option<Integer>>` is not an equality this language defines. Its element types `Integer` and `Option<Integer>` do not have one equality. Bring both element values to one type first, then compare.")]
    [InlineData("Some(2) == Some(2.0)", "`Option<Integer> == Option<Decimal>` is not an equality this language defines. Its payload equality `Integer == Decimal` is not defined. Bring both payload values to one type first, then compare.")]
    public void IncompatibleContainerEqualities_AreRefused(string expression, string message)
    {
        var module = $$"""
            module Probe.ContainerEquality

            pure F(): Boolean
            {
              return {{expression}};
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]);
        var diagnostic = Assert.Single(analysis.Diagnostics, d => d.Code == DiagnosticCodes.MismatchedScalarEquality);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(message, diagnostic.Message);
    }

    [Theory]
    [InlineData("x == None")]
    [InlineData("None == x")]
    [InlineData("[x] == [None]")]
    [InlineData("[None] == [x]")]
    public void NoneOutsideAnOptionComparison_IsRefused(string comparison)
    {
        var module = $$"""
            module Probe.NoneEquality

            pure F(x: Integer): Boolean
            {
              return {{comparison}};
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]);
        var diagnostic = Assert.Single(analysis.Diagnostics, d => d.Code == DiagnosticCodes.MismatchedScalarEquality);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            "`None` can compare only with an `Option` value. The other operand has type `Integer`.",
            diagnostic.Message);
    }

    [Theory]
    [InlineData("V")]
    [InlineData("LibGrid")]
    [InlineData("Test.LibGrid")]
    public void QualifiedBraceConstruction_UsesEveryImportQualifier(string qualifier)
    {
        var library = """
            module Test.LibGrid

            shape Crate { Weight: Integer }
            """;
        var application = $$"""
            module Probe.ConstructGrid

            import Test.LibGrid as V { Crate }

            pure Make(n: Integer): Crate
              verify "makes" { (4) is { Weight: 4 } }
            {
              return {{qualifier}}.Crate { Weight: n };
            }
            """;

        Assert.Equal(["makes: Pass"], ListSlotElementGridTests.RunRows(
            [library, application], withActual: false));
    }
}
