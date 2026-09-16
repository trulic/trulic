using Trulic.Lsp.Handlers;

namespace Trulic.Lsp.Tests;

public class HoverHandlerTests
{
    public static IEnumerable<object[]> HoverLineEndings()
    {
        var declarations = new (string Source, string Signature)[]
        {
            ("shape Sample { Value: Decimal }", "shape Sample\n  Value: Decimal"),
            ("union Sample {\n First\n Second(Value: Integer)\n}", "union Sample\n  First\n  Second(Value: Integer)"),
            ("error Sample {\n First\n Second(Value: Integer)\n}", "error Sample\n  First\n  Second(Value: Integer)"),
            ("trait Sample { Value: Decimal }", "trait Sample\n  Value: Decimal"),
            ("type Sample: Decimal", "type Sample: Decimal"),
            ("pure Sample(n: Integer): Integer { return n; }", "pure Sample(n: Integer): Integer"),
        };
        foreach (var newline in new[] { "\n", "\r\n" })
            foreach (var (source, signature) in declarations)
                yield return new object[] { newline, source, signature };
    }

    [Theory]
    [MemberData(nameof(HoverLineEndings))]
    public void Handle_UsesLfForSignaturesAndDocumentation(string newline, string declaration, string signature)
    {
        var workspace = new TrulicWorkspace();
        var source = string.Join(newline, "module Test.Hover", "/// First line.", "/// Second line.", declaration.ReplaceLineEndings(newline));
        workspace.OpenDocument("file:///line-endings.trulic", source);

        var column = declaration.IndexOf("Sample", StringComparison.Ordinal) + 1;
        var result = HoverProvider.GetHover(workspace, "file:///line-endings.trulic", 4, column);

        Assert.NotNull(result);
        Assert.Equal($"```trulic\n{signature}\n```\n---\nFirst line.\nSecond line.\n", result.Markdown);
    }

    private const string TestModule = """
        module Test.Hover

        /// The monetary amount type.
        type Money: Decimal

        trait Billable {
            Total: Decimal
        }

        union OrderStatus {
            Draft
            Confirmed
            Paid
        }

        /// Represents a customer order.
        shape Order : Billable {
            Id: String
            Status: OrderStatus
            Total: Decimal
        }

        /// Calculates the total for an order.
        pure CalculateTotal(order: Order): Money {
            return order.Total;
        }
        """;

    private TrulicWorkspace CreateWorkspace()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", TestModule);
        return workspace;
    }

    [Fact]
    public void Handle_OnShape_ReturnsShapeInfo()
    {
        var workspace = CreateWorkspace();

        // "Order" in "shape Order : Billable {" — line 17
        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 17, 7);
        Assert.NotNull(result);
        Assert.Contains("Order", result.Markdown);
        Assert.Contains("shape", result.Markdown);
    }

    [Fact]
    public void Handle_OnFunction_ReturnsSignature()
    {
        var workspace = CreateWorkspace();

        // "CalculateTotal" in function declaration — line 24
        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 24, 6);
        Assert.NotNull(result);
        Assert.Contains("CalculateTotal", result.Markdown);
        Assert.Contains("Order", result.Markdown);  // param type
        Assert.Contains("Money", result.Markdown);   // return type
    }

    [Fact]
    public void Handle_OnTypeAlias_ReturnsBaseTypeInfo()
    {
        var workspace = CreateWorkspace();

        // "Money" in "type Money: Decimal"
        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 4, 6);
        Assert.NotNull(result);
        Assert.Contains("Money", result.Markdown);
        Assert.Contains("Decimal", result.Markdown);
    }

    [Fact]
    public void Handle_OnUnion_ReturnsVariantList()
    {
        var workspace = CreateWorkspace();

        // "OrderStatus" in union declaration
        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 10, 7);
        Assert.NotNull(result);
        Assert.Contains("OrderStatus", result.Markdown);
        Assert.Contains("Draft", result.Markdown);
        Assert.Contains("Confirmed", result.Markdown);
        Assert.Contains("Paid", result.Markdown);
    }

    [Fact]
    public void Handle_OnTrait_ReturnsTraitFields()
    {
        var workspace = CreateWorkspace();

        // "Billable" in trait declaration
        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 6, 7);
        Assert.NotNull(result);
        Assert.Contains("Billable", result.Markdown);
        Assert.Contains("Total", result.Markdown);
    }

    [Fact]
    public void Handle_WithDocComment_IncludesDocumentation()
    {
        var workspace = CreateWorkspace();

        // "Money" has doc comment "The monetary amount type."
        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 4, 6);
        Assert.NotNull(result);
        Assert.Contains("monetary amount", result.Markdown);
    }

    [Fact]
    public void Handle_OnKeyword_ReturnsNull()
    {
        var workspace = CreateWorkspace();

        // "module" keyword at line 1, col 1
        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 1, 1);
        Assert.Null(result);
    }

    [Fact]
    public void Handle_OnUnknownPosition_ReturnsNull()
    {
        var workspace = CreateWorkspace();

        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 999, 1);
        Assert.Null(result);
    }

    // --- Edge cases ---

    [Fact]
    public void Handle_OnBuiltInType_ReturnsBuiltInInfo()
    {
        var source = """
            module Test.BuiltIn

            type Age: Integer
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", source);

        // "Integer" is a built-in type
        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 3, 11);
        Assert.NotNull(result);
        Assert.Contains("Integer", result.Markdown);
        Assert.Contains("built-in", result.Markdown);
    }

    [Fact]
    public void Handle_OnTag_ReturnsTagInfo()
    {
        var source = """
            module Test.Tags

            tag PII propagates blocks [Logging]
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", source);

        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 3, 5);
        Assert.NotNull(result);
        Assert.Contains("PII", result.Markdown);
        Assert.Contains("propagates", result.Markdown);
    }

    [Fact]
    public void Handle_FunctionWithNoParams_ShowsEmptyParens()
    {
        var source = """
            module Test.NoParams

            pure GetValue(): Integer {
                return 42;
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", source);

        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 3, 6);
        Assert.NotNull(result);
        Assert.Contains("GetValue", result.Markdown);
        Assert.Contains("()", result.Markdown);
    }

    [Fact]
    public void Handle_OnError_ReturnsVariants()
    {
        var source = """
            module Test.Errors

            error OrderError {
                NotFound(Id: String)
                InvalidState
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", source);

        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 3, 7);
        Assert.NotNull(result);
        Assert.Contains("OrderError", result.Markdown);
        Assert.Contains("NotFound", result.Markdown);
        Assert.Contains("InvalidState", result.Markdown);
    }

    [Fact]
    public void Handle_ShapeWithDocComment_IncludesDoc()
    {
        var workspace = CreateWorkspace();

        // "Order" has doc comment "Represents a customer order." — line 17
        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 17, 7);
        Assert.NotNull(result);
        Assert.Contains("customer order", result.Markdown);
    }

    [Fact]
    public void Handle_FunctionWithRejects_ShowsRejectsClause()
    {
        var source = """
            module Test.Rejects

            error FooError {
                Bad
            }

            pure Validate(x: Integer): Integer rejects FooError {
                return x;
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", source);

        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 7, 6);
        Assert.NotNull(result);
        Assert.Contains("Validate", result.Markdown);
        Assert.Contains("rejects", result.Markdown);
        Assert.Contains("FooError", result.Markdown);
    }

    // #370: a projection's declared error channel is part of its contract, so
    // hover must render it — and must not invent one for a total projection.
    // The state shape is left undeclared (as it is while the author is still
    // typing): with it present the same-named shape wins symbol resolution.
    [Theory]
    [InlineData(" rejects LedgerError", "projection Ledger handles LedgerEvent rejects LedgerError")]
    [InlineData("", "projection Ledger handles LedgerEvent")]
    public void Handle_OnProjection_RendersTheRejectionContract(string contract, string expected)
    {
        var source = $$"""
            module Test.Proj

            error LedgerError {
                Overdrawn
            }

            union LedgerEvent {
                Withdrawn(Amount: Integer)
            }

            projection Ledger handles LedgerEvent{{contract}} {
                init {
                    Balance: 0,
                }

                when Withdrawn(evt) {
                    return state;
                }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///test.trulic", source);

        // "Ledger" in the projection header — line 11, column 12.
        var result = HoverProvider.GetHover(workspace, "file:///test.trulic", 11, 12);
        Assert.NotNull(result);
        Assert.Equal($"```trulic\n{expected}\n```", result.Markdown);
    }
}
