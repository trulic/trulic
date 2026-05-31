using System.Collections.Generic;
using Xunit;

namespace Trulic.Verification.Tests;

public class WitnessPrettyPrinterTests
{
    [Fact]
    public void Primitive_RendersInline()
    {
        var witness = new WitnessModel(WitnessKind.Primitive, PrimitiveValue: "42");

        Assert.Equal("42", WitnessPrettyPrinter.Format(witness));
    }

    [Fact]
    public void Shape_RendersFieldsAlphabetically_InMultilineBlock()
    {
        var witness = new WitnessModel(
            WitnessKind.Shape,
            Fields: new Dictionary<string, WitnessModel>
            {
                ["zebra"] = new(WitnessKind.Primitive, PrimitiveValue: "1"),
                ["alpha"] = new(WitnessKind.Primitive, PrimitiveValue: "2"),
            });

        var expected = "{\n  alpha: 2\n  zebra: 1\n}";
        Assert.Equal(expected, WitnessPrettyPrinter.Format(witness));
    }

    [Fact]
    public void EmptyShape_RendersAsBraces()
    {
        var witness = new WitnessModel(WitnessKind.Shape);

        Assert.Equal("{}", WitnessPrettyPrinter.Format(witness));
    }

    [Fact]
    public void Variant_PrefixesNameBeforeFields()
    {
        var witness = new WitnessModel(
            WitnessKind.Variant,
            VariantName: "Approved",
            Fields: new Dictionary<string, WitnessModel>
            {
                ["id"] = new(WitnessKind.Primitive, PrimitiveValue: "7"),
            });

        Assert.Equal("Approved {\n  id: 7\n}", WitnessPrettyPrinter.Format(witness));
    }

    [Fact]
    public void List_RendersOneElementPerLine()
    {
        var witness = new WitnessModel(
            WitnessKind.List,
            Elements: new[]
            {
                new WitnessModel(WitnessKind.Primitive, PrimitiveValue: "1"),
                new WitnessModel(WitnessKind.Primitive, PrimitiveValue: "2"),
            });

        Assert.Equal("[\n  1\n  2\n]", WitnessPrettyPrinter.Format(witness));
    }

    [Fact]
    public void EmptyList_RendersAsBrackets()
    {
        var witness = new WitnessModel(WitnessKind.List);

        Assert.Equal("[]", WitnessPrettyPrinter.Format(witness));
    }

    [Fact]
    public void NestedShape_IndentsChildBlock()
    {
        var inner = new WitnessModel(
            WitnessKind.Shape,
            Fields: new Dictionary<string, WitnessModel>
            {
                ["x"] = new(WitnessKind.Primitive, PrimitiveValue: "1"),
            });
        var outer = new WitnessModel(
            WitnessKind.Shape,
            Fields: new Dictionary<string, WitnessModel>
            {
                ["inner"] = inner,
            });

        var expected = "{\n  inner: {\n    x: 1\n  }\n}";
        Assert.Equal(expected, WitnessPrettyPrinter.Format(outer));
    }

    [Fact]
    public void FormatActualExpected_ShortPayloads_RendersOnTwoLines()
    {
        var rendered = WitnessPrettyPrinter.FormatActualExpected(
            expected: "42",
            actual: "43");

        Assert.Equal("expected: 42\nactual:   43", rendered);
    }

    [Fact]
    public void FormatActualExpected_MultilinePayload_RendersAsFencedBlocks()
    {
        var rendered = WitnessPrettyPrinter.FormatActualExpected(
            expected: "Order {\n  Id: 1\n}",
            actual: "Order {\n  Id: 2\n}");

        var expected =
            "expected:\n  Order {\n    Id: 1\n  }\n" +
            "actual:\n  Order {\n    Id: 2\n  }";
        Assert.Equal(expected, rendered);
    }

    [Fact]
    public void FormatActualExpected_NullSide_RendersQuestionMark()
    {
        var rendered = WitnessPrettyPrinter.FormatActualExpected(
            expected: null,
            actual: "42");

        Assert.Equal("expected: ?\nactual:   42", rendered);
    }

    [Fact]
    public void FormatResult_EmptyOnVerifiedResult()
    {
        var result = new VerificationResult(
            "F.entry", "F.trulic", 1, 1, VerificationState.Verified);

        Assert.Equal(string.Empty, WitnessPrettyPrinter.FormatResult(result));
    }

    [Fact]
    public void FormatResult_RendersActualExpected_OnFailedRowWithoutWitness()
    {
        var result = new VerificationResult(
            "F.entry", "F.trulic", 1, 1,
            VerificationState.Failed,
            Actual: "10",
            Expected: "9");

        var rendered = WitnessPrettyPrinter.FormatResult(result);
        Assert.Equal("expected: 9\nactual:   10", rendered);
    }

    [Fact]
    public void FormatResult_RendersWitnessBlock_OnFailedRowWithWitness()
    {
        var witness = new WitnessModel(WitnessKind.Primitive, PrimitiveValue: "0");
        var result = new VerificationResult(
            "F.entry", "F.trulic", 1, 1,
            VerificationState.Failed,
            Witness: witness);

        var rendered = WitnessPrettyPrinter.FormatResult(result);
        Assert.Equal("witness:\n  0", rendered);
    }

    [Fact]
    public void FormatResult_SeparatesActualExpectedFromWitness_WithBlankLine()
    {
        var witness = new WitnessModel(WitnessKind.Primitive, PrimitiveValue: "0");
        var result = new VerificationResult(
            "F.entry", "F.trulic", 1, 1,
            VerificationState.Failed,
            Actual: "10",
            Expected: "9",
            Witness: witness);

        var rendered = WitnessPrettyPrinter.FormatResult(result);
        Assert.Equal("expected: 9\nactual:   10\n\nwitness:\n  0", rendered);
    }

    [Fact]
    public void Format_IsDeterministic_AcrossRepeatedCalls_OnReorderedFields()
    {
        var a = new WitnessModel(
            WitnessKind.Shape,
            Fields: new Dictionary<string, WitnessModel>
            {
                ["b"] = new(WitnessKind.Primitive, PrimitiveValue: "2"),
                ["a"] = new(WitnessKind.Primitive, PrimitiveValue: "1"),
            });
        var b = new WitnessModel(
            WitnessKind.Shape,
            Fields: new Dictionary<string, WitnessModel>
            {
                ["a"] = new(WitnessKind.Primitive, PrimitiveValue: "1"),
                ["b"] = new(WitnessKind.Primitive, PrimitiveValue: "2"),
            });

        Assert.Equal(WitnessPrettyPrinter.Format(a), WitnessPrettyPrinter.Format(b));
    }

    [Fact]
    public void FormatActualExpected_PayloadEndingInNewline_LeavesNoTrailingIndent()
    {
        // A multi-line payload whose text ends in '\n' must not emit a final
        // indent-only line: that left "  \n" (whitespace-only) trailing the
        // expected block, which the diff editor / `trulic why` would render as
        // stray trailing whitespace.
        var rendered = WitnessPrettyPrinter.FormatActualExpected("a\nb\n", "x");

        Assert.Equal("expected:\n  a\n  b\n\nactual:\n  x", rendered);
        Assert.DoesNotContain("  \n", rendered);
        Assert.False(rendered.EndsWith(' '), "output should not end with trailing spaces");
    }
}
