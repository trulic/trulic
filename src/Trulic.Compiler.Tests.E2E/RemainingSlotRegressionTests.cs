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

    public static TheoryData<string, string> BoundedBranchCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var branch in new[]
                 {
                     "if (true) { 3000000000 } else { 1 }",
                     "match true {\n  true => 3000000000\n  false => 1\n}",
                 })
        foreach (var envelope in new[] { "direct", "option", "list", "option-list", "list-option" })
            data.Add(branch, envelope);
        return data;
    }

    [Fact]
    public void TheBoundedBranchCube_HasEveryCell()
    {
        var cells = BoundedBranchCells();
        Assert.Equal(10, cells.Count);
        Assert.Equal(5, cells.Count(cell => ((string)cell[0]).StartsWith("if", StringComparison.Ordinal)));
        Assert.Equal(5, cells.Count(cell => ((string)cell[0]).StartsWith("match", StringComparison.Ordinal)));
        foreach (var envelope in new[] { "direct", "option", "list", "option-list", "list-option" })
            Assert.Equal(2, cells.Count(cell => (string)cell[1] == envelope));
        Assert.Equal(cells.Count, cells.Select(cell => string.Join("/", cell)).Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [MemberData(nameof(BoundedBranchCells))]
    public void AnIntegerLiteralInABranch_IsRefusedAtEveryBoundedContainerDepth(
        string branch, string envelope)
    {
        var (returnType, value) = envelope switch
        {
            "direct" => ("Int32", branch),
            "option" => ("Option<Int32>", $"Some({branch})"),
            "list" => ("List<Int32>", $"[{branch}]"),
            "option-list" => ("Option<List<Int32>>", $"Some([{branch}])"),
            "list-option" => ("List<Option<Int32>>", $"[Some({branch})]"),
            _ => throw new ArgumentOutOfRangeException(nameof(envelope)),
        };
        var module = TrulicParser.Parse($$"""
            module Probe.RangeBranch

            pure F(): {{returnType}}
            {
              return {{value}};
            }
            """);

        var diagnostic = Assert.Single(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == DiagnosticCodes.IntegerCheckOutOfRange);
        Assert.Equal(
            "integer literal `3000000000` is outside the runtime range [-2147483648, 2147483647] of the `Int32` slot required here",
            diagnostic.Message);
    }

    [Fact]
    public void EveryIntegerLiteralOutsideANestedSlot_IsReported()
    {
        var module = TrulicParser.Parse("""
            module Probe.RangeAll

            pure F(): Option<List<Int32>>
              verify "one" { () == Some([1]) }
            {
              return Some([3000000000, 4000000000]);
            }
            """);

        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.IntegerCheckOutOfRange)
            .ToArray();
        Assert.Equal(2, diagnostics.Length);
        Assert.Equal([16, 28], diagnostics.Select(d => d.Location.Column).ToArray());
    }

    public static TheoryData<string, string, string, string, bool> BoundedListBuilderCells()
    {
        var data = new TheoryData<string, string, string, string, bool>();
        foreach (var form in new[] { "repeat", "add" })
        foreach (var width in new[] { "Int32", "Int64" })
        foreach (var envelope in new[] { "direct", "option", "list" })
        foreach (var position in new[] { "let", "return", "argument", "field" })
        foreach (var outside in new[] { false, true })
            data.Add(form, width, envelope, position, outside);
        return data;
    }

    [Fact]
    public void TheBoundedListBuilderCube_HasEveryCell()
    {
        var cells = BoundedListBuilderCells();
        Assert.Equal(96, cells.Count);
        foreach (var form in new[] { "repeat", "add" })
            Assert.Equal(48, cells.Count(cell => (string)cell[0] == form));
        foreach (var width in new[] { "Int32", "Int64" })
            Assert.Equal(48, cells.Count(cell => (string)cell[1] == width));
        foreach (var envelope in new[] { "direct", "option", "list" })
            Assert.Equal(32, cells.Count(cell => (string)cell[2] == envelope));
        foreach (var position in new[] { "let", "return", "argument", "field" })
            Assert.Equal(24, cells.Count(cell => (string)cell[3] == position));
        Assert.Equal(48, cells.Count(cell => (bool)cell[4]));
        Assert.Equal(48, cells.Count(cell => !(bool)cell[4]));
        Assert.Equal(cells.Count, cells.Select(cell => string.Join("/", cell)).Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [MemberData(nameof(BoundedListBuilderCells))]
    public void AListBuilderAtABoundedSlot_ChecksEveryElementSource(
        string form, string width, string envelope, string position, bool outside)
    {
        var literal = (width, outside) switch
        {
            ("Int32", false) => "2147483647",
            ("Int32", true) => "3000000000",
            ("Int64", false) => "9223372036854775807",
            ("Int64", true) => "9223372036854775808",
            _ => throw new ArgumentOutOfRangeException(nameof(width)),
        };
        var builder = form switch
        {
            "repeat" => $"List.Repeat({literal}, 1)",
            "add" => $"List.Repeat(1, 1).add({literal})",
            _ => throw new ArgumentOutOfRangeException(nameof(form)),
        };
        var (slot, value) = envelope switch
        {
            "direct" => ($"List<{width}>", builder),
            "option" => ($"Option<List<{width}>>", $"Some({builder})"),
            "list" => ($"List<List<{width}>>", $"[{builder}]"),
            _ => throw new ArgumentOutOfRangeException(nameof(envelope)),
        };
        var expected = envelope switch
        {
            "direct" => "[1]",
            "option" => "Some([1])",
            "list" => "[[1]]",
            _ => throw new ArgumentOutOfRangeException(nameof(envelope)),
        };
        var body = position switch
        {
            "let" => $"let value: {slot} = {value};\n  return value;",
            "return" => $"return {value};",
            "argument" => $"return Take({value});",
            "field" => $"let box = Box {{ Payload: {value} }};\n  return box.Payload;",
            _ => throw new ArgumentOutOfRangeException(nameof(position)),
        };
        var source = $$"""
            module Probe.BuilderRange

            shape Box { Payload: {{slot}} }
            pure Take(value: {{slot}}): {{slot}}
              verify "identity" { ({{expected}}) == {{expected}} }
            { return value; }

            pure F(): {{slot}}
              verify "slot" { () == {{expected}} }
            {
              {{body}}
            }
            """;

        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;
        if (!outside)
        {
            Assert.Empty(diagnostics);
            return;
        }

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.IntegerCheckOutOfRange, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        var range = width == "Int32"
            ? "[-2147483648, 2147483647]"
            : "[-9223372036854775808, 9223372036854775807]";
        Assert.Equal(
            $"integer literal `{literal}` is outside the runtime range {range} of the `{width}` slot required here",
            diagnostic.Message);
        var literalIndex = source.IndexOf(literal, StringComparison.Ordinal);
        Assert.True(literalIndex >= 0);
        Assert.Equal(1 + source[..literalIndex].Count(ch => ch == '\n'), diagnostic.Location.Line);
        var lineStart = source.LastIndexOf('\n', literalIndex);
        Assert.Equal(literalIndex - lineStart, diagnostic.Location.Column);
    }

    [Fact]
    public void AListBuilderReportsTheRepeatAndAddedElementsIndependently()
    {
        const string source = """
            module Probe.BuilderRangeAll

            pure F(): List<Int32>
              verify "slot" { () == [1, 2] }
            {
              return List.Repeat(3000000000, 1).add(4000000000);
            }
            """;

        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;
        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, diagnostic =>
            Assert.Equal(DiagnosticCodes.IntegerCheckOutOfRange, diagnostic.Code));
        Assert.Equal([22, 41], diagnostics.Select(diagnostic => diagnostic.Location.Column).ToArray());
    }

    [Fact]
    public void AListRepeatCountRemainsAnIntegerInsteadOfAnElement()
    {
        const string source = """
            module Probe.BuilderCount

            pure F(): List<Int32>
              verify "slot" { () == [1] }
            {
              return List.Repeat(1, 3000000000);
            }
            """;

        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
    }

    [Fact]
    public void AQualifiedFunctionNamedRepeatDoesNotBecomeTheBuiltInListHead()
    {
        var library = TrulicParser.Parse("""
            module Probe.BuilderLibrary

            pure Repeat(value: Integer, count: Integer): List<Int32>
              verify "one" { (3000000000, 1) == [1] }
            { return [1]; }
            """);
        var application = TrulicParser.Parse("""
            module Probe.BuilderHead

            import Probe.BuilderLibrary as Builders { Repeat }

            pure F(): List<Int32>
              verify "slot" { () == [1] }
            {
              return Builders.Repeat(3000000000, 1);
            }
            """);

        Assert.Empty(SemanticAnalyzer.Analyze([library, application]).Diagnostics);
    }

    [Fact]
    public void ABranchLocalListBuilderReceiver_InheritsItsArmScope()
    {
        var module = TrulicParser.Parse("""
            module Probe.BranchBuilderRange

            pure F(o: Option<List<Integer>>): Option<List<Int32>>
              verify "none" { (None) == Some([]) }
            {
              return Some(match o {
                Some(xs) => xs.add(3000000000)
                None => []
              });
            }
            """);

        var diagnostic = Assert.Single(SemanticAnalyzer.Analyze([module]).Diagnostics);
        Assert.Equal(DiagnosticCodes.IntegerCheckOutOfRange, diagnostic.Code);
        Assert.Equal(7, diagnostic.Location.Line);
        Assert.Equal(24, diagnostic.Location.Column);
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

    public static TheoryData<string, string> IncompatibleOptionPayloadCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var form in new[] { "declared", "builder" })
        foreach (var order in new[] { "integer-first", "decimal-first" })
            data.Add(form, order);
        return data;
    }

    [Fact]
    public void TheIncompatibleOptionPayloadGrid_HasEveryCell()
    {
        var cells = IncompatibleOptionPayloadCells();
        Assert.Equal(4, cells.Count);
        Assert.Equal(2, cells.Count(cell => (string)cell[0] == "declared"));
        Assert.Equal(2, cells.Count(cell => (string)cell[0] == "builder"));
        Assert.Equal(2, cells.Count(cell => (string)cell[1] == "integer-first"));
        Assert.Equal(2, cells.Count(cell => (string)cell[1] == "decimal-first"));
    }

    [Theory]
    [MemberData(nameof(IncompatibleOptionPayloadCells))]
    public void IncompatibleDeclaredOptionPayloads_AreRefused(string form, string order)
    {
        var integer = form == "declared" ? "left" : "Some(i)";
        var fractional = form == "declared" ? "right" : "Some(d)";
        var comparison = order == "integer-first"
            ? $"{integer} == {fractional}"
            : $"{fractional} == {integer}";
        var module = TrulicParser.Parse($$"""
            module Probe.OptionEquality

            pure F(left: Option<Integer>, right: Option<Decimal>, i: Integer, d: Decimal): Boolean
              verify "none" { (None, None, 0, 0.0) == true }
            {
              return {{comparison}};
            }
            """);

        var diagnostic = Assert.Single(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == DiagnosticCodes.MismatchedScalarEquality);
        var leftType = order == "integer-first" ? "Integer" : "Decimal";
        var rightType = order == "integer-first" ? "Decimal" : "Integer";
        Assert.Equal(
            $"`Option<{leftType}> == Option<{rightType}>` is not an equality this language defines. Its payload equality `{leftType} == {rightType}` is not defined. Bring both payload values to one type first, then compare.",
            diagnostic.Message);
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
