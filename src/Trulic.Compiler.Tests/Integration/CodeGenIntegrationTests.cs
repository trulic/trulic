using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.TestGen;

namespace Trulic.Compiler.Tests.Integration;

/// <summary>
/// Tests that generated C# code has the correct structural patterns
/// for each Trulic declaration type.
/// </summary>
public class CodeGenIntegrationTests
{
    private static IReadOnlyList<(string HintName, string SourceText)> EmitFromSource(string source)
    {
        var module = TrulicParser.Parse(source);
        return CSharpEmitter.Emit(module).ToList();
    }

    private static string AllSource(IReadOnlyList<(string HintName, string SourceText)> outputs) =>
        string.Join("\n", outputs.Select(o => o.SourceText));

    // =========================================================================
    // Type alias -> readonly record struct with Create method
    // =========================================================================

    [Fact]
    public void TypeAlias_GeneratesReadonlyRecordStruct()
    {
        var source = """
            module Test.TypeAlias

            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("Money cannot be negative")
            """;
        var outputs = EmitFromSource(source);
        var code = AllSource(outputs);

        Assert.Contains("readonly record struct Money", code);
        Assert.Contains("Create", code);
    }

    // =========================================================================
    // Shape -> sealed record implementing trait interface
    // =========================================================================

    [Fact]
    public void Shape_GeneratesSealedRecord()
    {
        var source = """
            module Test.Shape

            shape Product {
              Name: String
              Price: Decimal
            }
            """;
        var outputs = EmitFromSource(source);
        var code = AllSource(outputs);

        Assert.Contains("sealed record Product", code);
        Assert.Contains("Name", code);
        Assert.Contains("Price", code);
    }

    [Fact]
    public void Shape_WithTrait_ImplementsInterface()
    {
        var source = """
            module Test.ShapeTrait

            trait Billable {
              Total: Decimal
            }

            shape Order : Billable {
              Id: String
              Total: Decimal
            }
            """;
        var outputs = EmitFromSource(source);
        var code = AllSource(outputs);

        Assert.Contains("sealed record Order", code);
        Assert.Contains("IBillable", code);
    }

    // =========================================================================
    // Union -> abstract record with sealed variant records
    // =========================================================================

    [Fact]
    public void Union_GeneratesAbstractAndVariantRecords()
    {
        var source = """
            module Test.Union

            union Status {
              Active
              Inactive
              Suspended(Reason: String)
            }
            """;
        var outputs = EmitFromSource(source);
        var code = AllSource(outputs);

        Assert.Contains("abstract record Status", code);
        Assert.Contains("sealed record Active", code);
        Assert.Contains("sealed record Inactive", code);
        Assert.Contains("sealed record Suspended", code);
    }

    // =========================================================================
    // Error -> same pattern as union
    // =========================================================================

    [Fact]
    public void Error_GeneratesSamePatternAsUnion()
    {
        var source = """
            module Test.Error

            error PaymentError {
              InsufficientFunds(Available: Decimal)
              CardDeclined(Reason: String)
            }
            """;
        var outputs = EmitFromSource(source);
        var code = AllSource(outputs);

        Assert.Contains("abstract record PaymentError", code);
        Assert.Contains("sealed record InsufficientFunds", code);
        Assert.Contains("sealed record CardDeclined", code);
    }

    // =========================================================================
    // Trait -> interface with I prefix
    // =========================================================================

    [Fact]
    public void Trait_GeneratesInterfaceWithIPrefix()
    {
        var source = """
            module Test.Trait

            trait Auditable {
              CreatedAt: DateTime
            }
            """;
        var outputs = EmitFromSource(source);
        var hintNames = outputs.Select(o => o.HintName).ToList();

        Assert.Contains("IAuditable.g.cs", hintNames);
        var code = AllSource(outputs);
        Assert.Contains("interface IAuditable", code);
    }

    // =========================================================================
    // Pure function -> static method
    // =========================================================================

    [Fact]
    public void PureFunction_GeneratesStaticMethod()
    {
        var source = """
            module Test.PureFunc

            pure Add(a: Integer, b: Integer): Integer {
              return a + b
            }
            """;
        var outputs = EmitFromSource(source);
        var code = AllSource(outputs);

        Assert.Contains("static", code);
        Assert.Contains("Add", code);
        Assert.Contains("PureFuncFunctions", code);
    }

    // =========================================================================
    // Contextual function -> static method with nullable capability params
    // =========================================================================

    [Fact]
    public void ContextualFunction_GeneratesStaticMethodWithCapabilities()
    {
        var source = """
            module Test.ContextualFunc

            contextual DoWork(input: String): String
              using [Moment]
            {
              return input
            }
            """;
        var outputs = EmitFromSource(source);
        var code = AllSource(outputs);

        Assert.Contains("static", code);
        Assert.Contains("DoWork", code);
        Assert.Contains("ContextualFuncFunctions", code);
    }

    // =========================================================================
    // Transition -> static method with state check
    // =========================================================================

    [Fact]
    public void Transition_GeneratesTransitionClass()
    {
        var source = """
            module Test.Trans

            union Status {
              Draft
              Active
            }

            shape Item {
              Id: String
              Status: Status

              transitions on Status {
                Activate() {
                  Draft => Active
                }
              }
            }
            """;
        var outputs = EmitFromSource(source);
        var code = AllSource(outputs);

        Assert.Contains("ItemTransitions", code);
        Assert.Contains("Activate", code);
    }

    // =========================================================================
    // Projection -> Apply method and Initial property
    // =========================================================================

    [Fact]
    public void Projection_GeneratesApplyAndInitial()
    {
        var source = """
            module Test.Proj

            union MyEvent {
              Created(At: DateTime)
              Updated(At: DateTime)
            }

            shape Counter {
              Count: Integer
            }

            projection Counter handles MyEvent {
              init {
                Count: 0,
              }

              when Created(evt) {
                return state with { Count: state.Count + 1 }
              }

              when Updated(evt) {
                return state
              }
            }
            """;
        var outputs = EmitFromSource(source);
        var code = AllSource(outputs);

        Assert.Contains("Apply", code);
        Assert.Contains("Initial", code);
    }

    // =========================================================================
    // Tag -> Attribute class
    // =========================================================================

    [Fact]
    public void Tag_GeneratesAttributeClass()
    {
        var source = """
            module Test.Tags

            tag Sensitive propagates
            """;
        var outputs = EmitFromSource(source);
        var hintNames = outputs.Select(o => o.HintName).ToList();

        Assert.Contains("SensitiveAttribute.g.cs", hintNames);
        var code = AllSource(outputs);
        Assert.Contains("Attribute", code);
    }

    // =========================================================================
    // Verify block -> xUnit test class with Fact methods
    // =========================================================================

    [Fact]
    public void VerifyBlock_GeneratesXUnitTestClass()
    {
        var source = """
            module Test.Verify

            pure Double(n: Integer): Integer
              verify "Double value" {
                (2) == 4
                (5) == 10
              }
            {
              return n * 2
            }
            """;
        var module = TrulicParser.Parse(source);
        var outputs = XUnitTestEmitter.Emit(module).ToList();

        Assert.NotEmpty(outputs);
        var code = string.Join("\n", outputs.Select(o => o.SourceText));
        Assert.Contains("DoubleTests", code);
        Assert.Contains("[Fact]", code);
        Assert.Contains("Assert.", code);
    }

    // =========================================================================
    // Full example files: code gen structural verification
    // =========================================================================

    [Fact]
    public void Shared_CodeGen_AllTypesEmitted()
    {
        var source = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "examples", "Shared.trulic"));
        var outputs = EmitFromSource(source);
        var hintNames = outputs.Select(o => o.HintName).ToList();

        Assert.Contains("Money.g.cs", hintNames);
        Assert.Contains("Quantity.g.cs", hintNames);
        Assert.Contains("Sku.g.cs", hintNames);
        Assert.Contains("Email.g.cs", hintNames);
        Assert.Contains("ZipCode.g.cs", hintNames);
        Assert.Contains("Rate.g.cs", hintNames);
    }

    [Fact]
    public void Core_CodeGen_UnionAndErrorEmitted()
    {
        var source = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "examples", "Core.trulic"));
        var outputs = EmitFromSource(source);
        var hintNames = outputs.Select(o => o.HintName).ToList();

        Assert.Contains("OrderStatus.g.cs", hintNames);
        Assert.Contains("OrderError.g.cs", hintNames);
        Assert.Contains("IBillable.g.cs", hintNames);
    }
}
