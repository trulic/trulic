using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

public class ParserTests
{
    private static ModuleDecl Parse(string source) => TrulicParser.Parse(source);

    // -----------------------------------------------------------------------
    // Module
    // -----------------------------------------------------------------------

    [Fact]
    public void ModuleDeclaration_ParsesName()
    {
        var module = Parse("module Examples.Core");
        Assert.Equal("Examples.Core", module.Name);
    }

    [Fact]
    public void EmptyModule_ParsesSuccessfully()
    {
        var module = Parse("module Test.Empty");
        Assert.Empty(module.Declarations);
    }

    // -----------------------------------------------------------------------
    // Import
    // -----------------------------------------------------------------------

    [Fact]
    public void Import_ParsesModulePathAndTypes()
    {
        var module = Parse(@"
module Test.Imports

import Examples.Shared as Shared {
  types: [Money, Quantity]
}
");
        Assert.Single(module.Imports);
        Assert.Equal("Examples.Shared", module.Imports[0].ModulePath);
        Assert.Equal("Shared", module.Imports[0].Alias);
        Assert.Equal(2, module.Imports[0].TypeList.Count);
        Assert.Contains("Money", module.Imports[0].TypeList);
        Assert.Contains("Quantity", module.Imports[0].TypeList);
    }

    // -----------------------------------------------------------------------
    // Type alias
    // -----------------------------------------------------------------------

    [Fact]
    public void TypeAlias_Simple_Parses()
    {
        var module = Parse(@"
module Test.Types

type Money: Decimal
");
        var decl = module.Declarations.OfType<TypeAliasDecl>().Single();
        Assert.Equal("Money", decl.Name);
        Assert.Equal("Decimal", decl.BaseType.Name);
    }

    [Fact]
    public void TypeAlias_WithCheck_Parses()
    {
        var module = Parse(@"
module Test.Types

type Quantity: Integer
  check value >= 0 rejects InvalidQuantity(""Negative"")
");
        var decl = module.Declarations.OfType<TypeAliasDecl>().Single();
        Assert.Equal("Quantity", decl.Name);
        Assert.NotEmpty(decl.Checks);
    }

    // -----------------------------------------------------------------------
    // Union
    // -----------------------------------------------------------------------

    [Fact]
    public void Union_UnitVariants_Parses()
    {
        var module = Parse(@"
module Test.Unions

union Status {
  Active
  Inactive
}
");
        var decl = module.Declarations.OfType<UnionDecl>().Single();
        Assert.Equal("Status", decl.Name);
        Assert.Equal(2, decl.Variants.Count);
        Assert.Equal("Active", decl.Variants[0].Name);
        Assert.Equal("Inactive", decl.Variants[1].Name);
    }

    [Fact]
    public void Union_DataVariant_Parses()
    {
        var module = Parse(@"
module Test.Unions

union OrderStatus {
  Draft
  Cancelled(Reason: String)
}
");
        var decl = module.Declarations.OfType<UnionDecl>().Single();
        Assert.Equal(2, decl.Variants.Count);
        Assert.Empty(decl.Variants[0].Fields);
        Assert.Single(decl.Variants[1].Fields);
        Assert.Equal("Reason", decl.Variants[1].Fields[0].Name);
    }

    // -----------------------------------------------------------------------
    // Trait
    // -----------------------------------------------------------------------

    [Fact]
    public void Trait_ParsesFields()
    {
        var module = Parse(@"
module Test.Traits

trait Billable {
  Total: Money
}
");
        var decl = module.Declarations.OfType<TraitDecl>().Single();
        Assert.Equal("Billable", decl.Name);
        Assert.Single(decl.Fields);
        Assert.Equal("Total", decl.Fields[0].Name);
    }

    // -----------------------------------------------------------------------
    // Error
    // -----------------------------------------------------------------------

    [Fact]
    public void Error_Parses()
    {
        var module = Parse(@"
module Test.Errors

error OrderError {
  InvalidPayment(Expected: Money, Received: Money)
  TooManyItems(Current: Integer, Max: Integer)
}
");
        var decl = module.Declarations.OfType<ErrorDecl>().Single();
        Assert.Equal("OrderError", decl.Name);
        Assert.Equal(2, decl.Variants.Count);
        Assert.Equal("InvalidPayment", decl.Variants[0].Name);
        Assert.Equal(2, decl.Variants[0].Fields.Count);
    }

    // -----------------------------------------------------------------------
    // Shape
    // -----------------------------------------------------------------------

    [Fact]
    public void Shape_Simple_Parses()
    {
        var module = Parse(@"
module Test.Shapes

shape Order {
  Id: Uuid
  Total: Money
}
");
        var decl = module.Declarations.OfType<ShapeDecl>().Single();
        Assert.Equal("Order", decl.Name);
        Assert.Equal(2, decl.Fields.Count);
    }

    [Fact]
    public void Shape_WithTrait_Parses()
    {
        var module = Parse(@"
module Test.Shapes

shape Order : Billable {
  Id: Uuid
  Total: Money
}
");
        var decl = module.Declarations.OfType<ShapeDecl>().Single();
        Assert.Single(decl.TraitImpls);
        Assert.Equal("Billable", decl.TraitImpls[0].Name);
    }

    [Fact]
    public void Shape_WithExample_Parses()
    {
        var module = Parse(@"
module Test.Shapes

shape LineItem {
  Name: String
  Price: Decimal

  example Standard {
    Name: ""Widget""
    Price: 20.00
  }
}
");
        var decl = module.Declarations.OfType<ShapeDecl>().Single();
        Assert.Single(decl.Examples);
        Assert.Equal("Standard", decl.Examples[0].Name);
    }

    // -----------------------------------------------------------------------
    // Pure function
    // -----------------------------------------------------------------------

    [Fact]
    public void PureFunction_Minimal_Parses()
    {
        var module = Parse(@"
module Test.Functions

pure Add(a: Integer, b: Integer): Integer
{
  return a + b;
}
");
        var decl = module.Declarations.OfType<FunctionDecl>().Single();
        Assert.Equal(FunctionKind.Pure, decl.Kind);
        Assert.Equal("Add", decl.Name);
        Assert.Equal(2, decl.Params.Count);
        Assert.Equal("Integer", decl.ReturnType.Name);
    }

    [Fact]
    public void PureFunction_WithRejects_Parses()
    {
        var module = Parse(@"
module Test.Functions

pure CreateOrder(name: String): Order
  rejects OrderError
{
  return Order { Name: name };
}
");
        var decl = module.Declarations.OfType<FunctionDecl>().Single();
        Assert.NotNull(decl.Rejects);
        Assert.Equal("OrderError", decl.Rejects!.Name);
    }

    // -----------------------------------------------------------------------
    // Contextual function
    // -----------------------------------------------------------------------

    [Fact]
    public void ContextualFunction_WithUsing_Parses()
    {
        var module = Parse(@"
module Test.Functions

contextual Submit(order: Order): Order
  using [Moment, CauseId]
{
  return order;
}
");
        var decl = module.Declarations.OfType<FunctionDecl>().Single();
        Assert.Equal(FunctionKind.Contextual, decl.Kind);
        Assert.Equal(2, decl.Capabilities.Count);
        Assert.Contains("Moment", decl.Capabilities);
        Assert.Contains("CauseId", decl.Capabilities);
    }

    // -----------------------------------------------------------------------
    // Tag
    // -----------------------------------------------------------------------

    [Fact]
    public void Tag_Simple_Parses()
    {
        var module = Parse(@"
module Test.Tags

tag PII propagates
");
        var decl = module.Declarations.OfType<TagDecl>().Single();
        Assert.Equal("PII", decl.Name);
        Assert.True(decl.Propagates);
    }

    [Fact]
    public void Tag_WithBlocks_Parses()
    {
        var module = Parse(@"
module Test.Tags

tag Secret propagates blocks [Logging]
");
        var decl = module.Declarations.OfType<TagDecl>().Single();
        Assert.Equal("Secret", decl.Name);
        Assert.True(decl.Propagates);
        Assert.Single(decl.Blocks);
        Assert.Equal("Logging", decl.Blocks[0]);
    }

    // -----------------------------------------------------------------------
    // Projection
    // -----------------------------------------------------------------------

    [Fact]
    public void Projection_Parses()
    {
        var module = Parse(@"
module Test.Projections

projection Dashboard handles OrderEvent {
  init {
    Count: 0
  }

  when OrderSubmitted(evt) {
    return state with { Count: state.Count + 1 };
  }
}
");
        var decl = module.Declarations.OfType<ProjectionDecl>().Single();
        Assert.Equal("Dashboard", decl.Name);
        Assert.Equal("OrderEvent", decl.EventUnion.Name);
        Assert.Single(decl.Handlers);
        Assert.Equal("OrderSubmitted", decl.Handlers[0].EventVariantName);
    }

    // -----------------------------------------------------------------------
    // Rationale
    // -----------------------------------------------------------------------

    [Fact]
    public void Rationale_Parses()
    {
        var module = Parse(@"
module Test.Rationale

rationale {
  This module demonstrates core patterns.
}
");
        Assert.NotNull(module.Rationale);
    }

    // -----------------------------------------------------------------------
    // Doc comments
    // -----------------------------------------------------------------------

    [Fact]
    public void DocComment_AttachedToFunction()
    {
        var module = Parse(@"
module Test.Docs

/// Adds two numbers.
pure Add(a: Integer, b: Integer): Integer
{
  return a + b;
}
");
        var decl = module.Declarations.OfType<FunctionDecl>().Single();
        Assert.NotNull(decl.Doc);
    }

    [Fact]
    public void MultiLineDocComment_AttachedToFunction()
    {
        var module = Parse(@"
module Test.Docs

/// First line of the doc comment.
/// Second line of the doc comment.
pure Add(a: Integer, b: Integer): Integer
{
  return a + b;
}
");
        var decl = module.Declarations.OfType<FunctionDecl>().Single();
        Assert.NotNull(decl.Doc);
        Assert.Contains("First line", decl.Doc!.Text);
        Assert.Contains("Second line", decl.Doc.Text);
    }

    [Fact]
    public void MultiLineDocComment_AllowsFollowingDeclaration()
    {
        // Regression: two consecutive /// lines followed by a second function must parse.
        var module = Parse(@"
module Test.Docs

pure First(n: Integer): Integer {
  return n;
}

/// First doc line.
/// Second doc line.
pure Second(n: Integer): Integer {
  return n;
}
");
        Assert.Equal(2, module.Declarations.OfType<FunctionDecl>().Count());
        var second = module.Declarations.OfType<FunctionDecl>().Last();
        Assert.NotNull(second.Doc);
    }

    // -----------------------------------------------------------------------
    // Verify block — rejection assertions
    // -----------------------------------------------------------------------

    [Fact]
    public void VerifyBlock_RejectsAssertion_SimpleVariant_Parses()
    {
        var module = Parse(@"
module Test.Verify

error DivError {
  DivByZero
}

pure SafeDiv(a: Integer, b: Integer): Integer
  rejects DivError
  verify ""Rejects on zero"" {
    (10, 0) rejects DivError.DivByZero
  }
{
  return a / b;
}
");
        var func = module.Declarations.OfType<FunctionDecl>().Single();
        Assert.Single(func.VerifyBlocks);
        var assertion = func.VerifyBlocks[0].Assertions[0];
        Assert.NotNull(assertion.Expected.RejectsValue);
    }

    [Fact]
    public void VerifyBlock_RejectsAssertion_WithArguments_Parses()
    {
        var module = Parse(@"
module Test.Verify

error OrderError {
  InvalidPayment(Expected: Decimal, Received: Decimal)
}

pure Pay(amount: Decimal, total: Decimal): String
  rejects OrderError
  verify ""Payment mismatch"" {
    (50.00, 100.00) rejects OrderError.InvalidPayment(100.00, 50.00)
  }
{
  return ""ok"";
}
");
        var func = module.Declarations.OfType<FunctionDecl>().Single();
        var assertion = func.VerifyBlocks[0].Assertions[0];
        Assert.NotNull(assertion.Expected.RejectsValue);
        Assert.IsType<CallExpr>(assertion.Expected.RejectsValue);
    }

    [Fact]
    public void VerifyBlock_HappyAndRejectAssertions_ParseTogether()
    {
        var module = Parse(@"
module Test.Verify

error DivError {
  DivByZero
}

pure SafeDiv(a: Integer, b: Integer): Integer
  rejects DivError
  verify ""Divides"" {
    (10, 2) == 5
  }
  verify ""Rejects zero"" {
    (10, 0) rejects DivError.DivByZero
  }
{
  return a / b;
}
");
        var func = module.Declarations.OfType<FunctionDecl>().Single();
        Assert.Equal(2, func.VerifyBlocks.Count);
        Assert.NotNull(func.VerifyBlocks[0].Assertions[0].Expected.EqualityValue);
        Assert.NotNull(func.VerifyBlocks[1].Assertions[0].Expected.RejectsValue);
    }


    [Fact]
    public void ExampleFile_Shared_ParsesSuccessfully()
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "examples", "Shared.trulic"));
        var module = Parse(source);
        Assert.Equal("Examples.Shared", module.Name);
        Assert.NotEmpty(module.Declarations);
    }

    [Fact(Skip = "Requires v0.2: table expression in function body")]
    public void ExampleFile_Core_ParsesSuccessfully()
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "examples", "Core.trulic"));
        var module = Parse(source);
        Assert.Equal("Examples.Core", module.Name);
        Assert.NotEmpty(module.Declarations);
    }

    [Fact(Skip = "Requires v0.2: contextual function with emits and event verification syntax")]
    public void ExampleFile_EventsAndProjections_ParsesSuccessfully()
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "examples", "EventsAndProjections.trulic"));
        var module = Parse(source);
        Assert.Equal("Examples.EventsAndProjections", module.Name);
        Assert.NotEmpty(module.Declarations);
    }

    [Fact(Skip = "Requires v0.2: generic shape declarations with contextual capabilities")]
    public void ExampleFile_AdvancedPatterns_ParsesSuccessfully()
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "examples", "AdvancedPatterns.trulic"));
        var module = Parse(source);
        Assert.Equal("Examples.AdvancedPatterns", module.Name);
        Assert.NotEmpty(module.Declarations);
    }

    [Fact(Skip = "Requires v0.2: tag declassification and data flow syntax")]
    public void ExampleFile_Governance_ParsesSuccessfully()
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "examples", "Governance.trulic"));
        var module = Parse(source);
        Assert.Equal("Examples.Governance", module.Name);
        Assert.NotEmpty(module.Declarations);
    }

    [Fact(Skip = "Requires v0.2: bodiless function declarations (stdlib intrinsics)")]
    public void StdlibFile_Security_ParsesSuccessfully()
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "stdlib", "Security.trulic"));
        var module = Parse(source);
        Assert.Equal("Standard.Security", module.Name);
    }

    [Fact(Skip = "Requires v0.2: bodiless function declarations (stdlib intrinsics)")]
    public void StdlibFile_Encoding_ParsesSuccessfully()
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "stdlib", "Encoding.trulic"));
        var module = Parse(source);
        Assert.Equal("Standard.Encoding", module.Name);
    }

    // -----------------------------------------------------------------------
    // Expressions
    // -----------------------------------------------------------------------

    [Fact]
    public void BinaryExpression_InFunction_Parses()
    {
        var module = Parse(@"
module Test.Expr

pure Add(a: Integer, b: Integer): Integer
{
  return a + b;
}
");
        var func = module.Declarations.OfType<FunctionDecl>().Single();
        Assert.NotNull(func.Body);
    }

    [Fact]
    public void LetBinding_InFunction_Parses()
    {
        var module = Parse(@"
module Test.Expr

pure Compute(x: Integer): Integer
{
  let value = x * 2;
  return value;
}
");
        var func = module.Declarations.OfType<FunctionDecl>().Single();
        Assert.True(func.Body.Statements.Count >= 1);
    }

    [Fact]
    public void IfExpression_InFunction_Parses()
    {
        var module = Parse(@"
module Test.Expr

pure Max(a: Integer, b: Integer): Integer
{
  if (a > b) {
    return a;
  } else {
    return b;
  }
}
");
        var func = module.Declarations.OfType<FunctionDecl>().Single();
        Assert.NotNull(func.Body);
    }

    // -----------------------------------------------------------------------
    // Multiple declarations
    // -----------------------------------------------------------------------

    [Fact]
    public void MultipleDeclarations_AllParsed()
    {
        var module = Parse(@"
module Test.Multi

type Name: String

union Status {
  Active
  Inactive
}

trait Named {
  Name: Name
}

shape User : Named {
  Id: Uuid
  Name: Name
  Status: Status
}

pure Greet(user: User): String
{
  return user.Name;
}
");
        Assert.Single(module.Declarations.OfType<TypeAliasDecl>());
        Assert.Single(module.Declarations.OfType<UnionDecl>());
        Assert.Single(module.Declarations.OfType<TraitDecl>());
        Assert.Single(module.Declarations.OfType<ShapeDecl>());
        Assert.Single(module.Declarations.OfType<FunctionDecl>());
    }

    private static string FindRepoRoot()
    {
        var dir = Directory.GetCurrentDirectory();
        while (dir != null && !Directory.Exists(Path.Combine(dir, "examples")))
            dir = Directory.GetParent(dir)?.FullName;
        return dir ?? throw new InvalidOperationException("Cannot find repo root");
    }
}
