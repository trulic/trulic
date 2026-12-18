using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Syntax;

public class ParserTests
{
    private static ParsedModule Parse(string source) => TrulicParser.Parse(source);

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

    [Fact]
    public void ModuleDeclaration_IsExternFalseByDefault()
    {
        var module = Parse("module Test.Plain");
        Assert.False(module.IsExtern);
    }

    [Fact]
    public void ExternModuleDeclaration_SetsIsExternTrue()
    {
        var module = Parse("extern module Standard.Encoding");
        Assert.Equal("Standard.Encoding", module.Name);
        Assert.True(module.IsExtern);
    }

    [Fact]
    public void ExternModule_AcceptsExternDeclarations()
    {
        var module = Parse(@"
extern module Test.Externs

extern Sha256(data: Bytes): Bytes
");
        Assert.True(module.IsExtern);
        Assert.Single(module.Declarations);
        var fn = Assert.IsType<FunctionDeclarationSyntax>(module.Declarations[0]);
        Assert.Equal(FunctionKind.Extern, fn.FunctionKind);
        Assert.Equal("Sha256", fn.Name);
    }

    [Fact]
    public void NonExternModule_StillAcceptsExternDeclarationAtParseLevel()
    {
        // The parser must accept this so the analyser can report the semantic error.
        var module = Parse(@"
module Test.App

extern Sha256(data: Bytes): Bytes
");
        Assert.False(module.IsExtern);
        Assert.Single(module.Declarations);
        var fn = Assert.IsType<FunctionDeclarationSyntax>(module.Declarations[0]);
        Assert.Equal(FunctionKind.Extern, fn.FunctionKind);
    }

    // -----------------------------------------------------------------------
    // ADR-0005: `impl "…"` clause and `public` extern visibility
    // -----------------------------------------------------------------------

    [Fact]
    public void ExternModule_WithoutImplClause_HasEmptyImplPaths()
    {
        var module = Parse("extern module Standard.Encoding");
        Assert.Empty(module.ImplPaths);
    }

    [Fact]
    public void ExternModule_ImplClause_BindsSingleImplFile()
    {
        var module = Parse("extern module Standard.Security impl \"Security.impl.cs\"");
        Assert.True(module.IsExtern);
        Assert.Equal(new[] { "Security.impl.cs" }, module.ImplPaths);
    }

    [Fact]
    public void ExternModule_ImplClause_BindsMultipleImplFiles()
    {
        var module = Parse("extern module Standard.Security impl \"a.cs\", \"b.cs\"");
        Assert.Equal(new[] { "a.cs", "b.cs" }, module.ImplPaths);
    }

    [Fact]
    public void ExternModule_ImplClause_AllowsExternDeclarationsAfterClause()
    {
        var module = Parse(@"
extern module Test.Externs impl ""Test.impl.cs""

extern Sha256(data: Bytes): Bytes
");
        Assert.Equal(new[] { "Test.impl.cs" }, module.ImplPaths);
        Assert.Single(module.Declarations);
        var fn = Assert.IsType<FunctionDeclarationSyntax>(module.Declarations[0]);
        Assert.Equal("Sha256", fn.Name);
    }

    // -----------------------------------------------------------------------
    // ADR-0014: the `namespace` clause was removed from the language. A file
    // still carrying one is reported (TRULIC1010) and the clause is skipped so
    // the rest of the file still parses.
    // -----------------------------------------------------------------------

    [Fact]
    public void NamespaceClause_Removed_ReportsTRULIC1010()
    {
        // The migration diagnostic is an error, so (like any parse error) the
        // module is withheld and the file must be fixed. Its position points at
        // the clause and the help names the trulic.json home for the value.
        var (module, diagnostics) = TrulicParser.TryParse(@"
module Refunds
namespace Acme.Billing.Domain
");
        Assert.Null(module);
        var diag = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.NamespaceClauseRemoved, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(3, diag.Location.Line);
        Assert.Contains("namespace_prefix", diag.Help);
    }

    [Fact]
    public void NamespaceClause_Removed_RecoversAndReportsLaterErrors()
    {
        // The parser skips the clause rather than bailing, so an independent
        // error further down is still reported — one parse, every error.
        var (_, diagnostics) = TrulicParser.TryParse(@"
module Test.Orders
namespace Acme.Sales

import Test.Shared

shape Order {
  Id:
}
");
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.NamespaceClauseRemoved);
        // A malformed field type below the clause is still surfaced.
        Assert.Contains(diagnostics, d => d.Location.Line > 3);
        Assert.True(diagnostics.Count >= 2);
    }

    [Fact]
    public void NamespaceClause_Removed_OnExternModule_Reports()
    {
        var (_, diagnostics) = TrulicParser.TryParse(@"
extern module Standard.Security impl ""Security.impl.cs""
namespace Acme.Crypto

extern Sha256(data: Bytes): Bytes
");
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.NamespaceClauseRemoved);
    }

    // The clause is reported wherever it appears — after imports, between
    // imports, after declarations, duplicated — never as a generic
    // expected-a-declaration error (#400).

    [Fact]
    public void NamespaceClause_AfterImports_ReportsRemoved()
    {
        var (module, diagnostics) = TrulicParser.TryParse(@"
module Test.Orders

import Test.Shared

namespace Acme.Billing

shape Order {
  Id: String
}
");
        Assert.Null(module);
        var diag = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.NamespaceClauseRemoved, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(6, diag.Location.Line);
        Assert.Equal(1, diag.Location.Column);
        Assert.Contains("namespace", diag.Message, StringComparison.Ordinal);
        Assert.Contains("namespace_prefix", diag.Help);
    }

    [Fact]
    public void NamespaceClause_BetweenImports_ReportsRemoved_AndKeepsParsingImports()
    {
        // The clause is skipped in place, so the import after it still parses
        // cleanly — the removal diagnostic is the only error.
        var (_, diagnostics) = TrulicParser.TryParse(@"
module Test.Orders

import Test.Shared
namespace Acme.Billing
import Test.Common
");
        var diag = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.NamespaceClauseRemoved, diag.Code);
        Assert.Equal(5, diag.Location.Line);
    }

    [Fact]
    public void NamespaceClause_AfterDeclarations_ReportsRemoved()
    {
        var (_, diagnostics) = TrulicParser.TryParse(@"
module Test.Orders

shape Order {
  Id: String
}

namespace Acme.Billing
");
        var diag = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.NamespaceClauseRemoved, diag.Code);
        Assert.Equal(8, diag.Location.Line);
        Assert.Equal(1, diag.Location.Column);
        Assert.Contains("namespace", diag.Message, StringComparison.Ordinal);
        Assert.Contains("namespace_prefix", diag.Help);
    }

    [Fact]
    public void NamespaceClause_Duplicate_ReportsEachOccurrence()
    {
        // One parse reports every independent error: each clause gets its own
        // removal diagnostic at its own position.
        var (_, diagnostics) = TrulicParser.TryParse(@"
module Test.Orders
namespace Acme.Billing
namespace Acme.Sales
");
        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, d =>
            Assert.Equal(DiagnosticCodes.NamespaceClauseRemoved, d.Code));
        Assert.Equal(new[] { 3, 4 }, diagnostics.Select(d => d.Location.Line).ToArray());
    }

    [Fact]
    public void NamespaceClause_AfterDeclarations_RecoversAndReportsLaterErrors()
    {
        var (_, diagnostics) = TrulicParser.TryParse(@"
module Test.Orders

shape Order {
  Id: String
}

namespace Acme.Billing

shape Item {
  Sku:
}
");
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.NamespaceClauseRemoved);
        // The malformed field below the clause is still surfaced.
        Assert.Contains(diagnostics, d => d.Location.Line > 8);
    }

    [Fact]
    public void NamespaceClause_AfterDocComment_ReportsRemoved()
    {
        // A doc comment in front of the clause must not defeat detection: the
        // clause (with its stray doc) is rejected and the declaration after it
        // still parses, so the removal diagnostic is the only error.
        var (_, diagnostics) = TrulicParser.TryParse(@"
module Test.Orders

/// stray doc
namespace Acme.Billing

shape Order {
  Id: String
}
");
        var diag = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.NamespaceClauseRemoved, diag.Code);
        Assert.Equal(5, diag.Location.Line);
        Assert.Equal(1, diag.Location.Column);
        Assert.Contains("namespace_prefix", diag.Help);
    }

    [Fact]
    public void NamespaceClause_AfterTagApplication_ReportsRemoved()
    {
        var (_, diagnostics) = TrulicParser.TryParse(@"
module Test.Orders

@Legacy
namespace Acme.Billing
");
        var diag = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.NamespaceClauseRemoved, diag.Code);
        Assert.Equal(5, diag.Location.Line);
    }

    [Fact]
    public void NamespaceClause_Diagnostic_SpansTheWholeClause()
    {
        // The diagnostic's Length covers `namespace` plus its dotted operand,
        // so renderers underline the clause and `compile fix` can strip exactly
        // the clause span — never a declaration sharing the line.
        var (_, withOperand) = TrulicParser.TryParse("module M\nnamespace Acme.Billing\n");
        Assert.Equal("namespace Acme.Billing".Length, Assert.Single(withOperand).Length);

        var (_, bare) = TrulicParser.TryParse("module M\nnamespace\n");
        Assert.Equal("namespace".Length, Assert.Single(bare).Length);
    }

    [Fact]
    public void NamespaceClause_SharingLineWithDeclaration_ReportsRemoved_AndKeepsDeclarationParsing()
    {
        var (_, diagnostics) = TrulicParser.TryParse(
            "module M\nnamespace Acme shape S { Sku: String }\n");
        var diag = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.NamespaceClauseRemoved, diag.Code);
        Assert.Equal(2, diag.Location.Line);
        Assert.Equal(1, diag.Location.Column);
    }

    [Fact]
    public void ModuleWithoutNamespaceClause_ParsesCleanly()
    {
        var (module, diagnostics) = TrulicParser.TryParse("module Examples.Core");
        Assert.NotNull(module);
        Assert.Equal("Examples.Core", module!.Name);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ExternFunction_IsInternalByDefault()
    {
        var module = Parse(@"
extern module Test.Externs impl ""Test.impl.cs""

extern Helper(x: Int): Int
");
        var fn = Assert.IsType<FunctionDeclarationSyntax>(module.Declarations[0]);
        Assert.Equal(Visibility.Internal, fn.Visibility);
    }

    [Fact]
    public void ExternFunction_PublicModifier_SetsPublicVisibility()
    {
        var module = Parse(@"
extern module Test.Externs impl ""Test.impl.cs""

public extern Sha256(data: Bytes): Bytes
");
        var fn = Assert.IsType<FunctionDeclarationSyntax>(module.Declarations[0]);
        Assert.Equal(Visibility.Public, fn.Visibility);
        Assert.Equal(FunctionKind.Extern, fn.FunctionKind);
    }

    [Fact]
    public void ExternFunction_BecauseClause_IsCaptured_OnTheSignatureLineOrBelowIt()
    {
        var module = Parse(@"
extern module Test.Externs impl ""Test.impl.cs""

public extern Sha256(data: Bytes): Bytes because ""the BCL digest is deterministic""
  verify ""empty"" {
    (Bytes.Empty) == Bytes.Empty
  }

public extern Sha512(data: Bytes): Bytes
  verify ""empty"" {
    (Bytes.Empty) == Bytes.Empty
  }
  because ""returns 64 bytes""

extern Helper(x: Int): Int
");
        var fns = module.Declarations.OfType<FunctionDeclarationSyntax>().ToList();
        Assert.Equal(
            ["Sha256: the BCL digest is deterministic", "Sha512: returns 64 bytes", "Helper: "],
            fns.Select(f => f.Name + ": " + f.Because));
        Assert.Equal([1, 1, 0], fns.Select(f => f.VerifyBlocks.Count));
    }

    [Fact]
    public void ExternFunction_WithVerifyAndConjecture_CapturesBothBlocks()
    {
        var module = Parse(@"
extern module Test.Externs impl ""Test.impl.cs""

public extern Sha256(data: Bytes): Bytes
  verify ""empty"" {
    (Bytes.Empty) == Bytes.FromHex(""e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"")
  }
  verify ""deterministic"" forall (d) {
    (d) == d
  }

public extern Sha512(data: Bytes): Bytes
");
        var sha256 = module.Declarations.OfType<FunctionDeclarationSyntax>().Single(f => f.Name == "Sha256");
        Assert.Equal(FunctionKind.Extern, sha256.FunctionKind);
        Assert.Single(sha256.VerifyBlocks);
        Assert.Equal("empty", sha256.VerifyBlocks[0].Name);
        Assert.Single(sha256.ForallBlocks);
        // A following extern still parses as its own declaration.
        Assert.Contains(module.Declarations.OfType<FunctionDeclarationSyntax>(), f => f.Name == "Sha512");
    }

    [Fact]
    public void ExternFunction_WithCheckClauses_CapturesChecksAndVerifies()
    {
        var module = Parse(@"
extern module Test.Externs impl ""Test.impl.cs""

error HashError {
  WeakSalt(ActualLength: Integer, MinimumLength: Integer)
}

public extern Derive(password: String, salt: Bytes): Result<String, HashError>
  check salt.Length >= 8 rejects HashError.WeakSalt(salt.Length, 8)
  verify ""floor boundary"" {
    (""pw"", Bytes.FromString(""saltsalt"")) == ""x""
  }
");
        var fn = module.Declarations.OfType<FunctionDeclarationSyntax>().Single(f => f.Name == "Derive");
        Assert.Equal(FunctionKind.Extern, fn.FunctionKind);
        var check = Assert.Single(fn.Checks);
        Assert.NotNull(check.Condition);
        Assert.NotNull(check.RejectsExpr);
        Assert.Single(fn.VerifyBlocks);
    }

    [Fact]
    public void ExternFunction_CheckAfterVerify_StillParses()
    {
        // Clause order is free on externs, matching pure/contextual functions.
        var module = Parse(@"
extern module Test.Externs impl ""Test.impl.cs""

error HashError {
  WeakSalt(ActualLength: Integer, MinimumLength: Integer)
}

public extern Derive(password: String, salt: Bytes): Result<String, HashError>
  verify ""floor boundary"" {
    (""pw"", Bytes.FromString(""saltsalt"")) == ""x""
  }
  check salt.Length >= 8 rejects HashError.WeakSalt(salt.Length, 8)
");
        var fn = module.Declarations.OfType<FunctionDeclarationSyntax>().Single(f => f.Name == "Derive");
        Assert.Single(fn.Checks);
        Assert.Single(fn.VerifyBlocks);
    }

    [Fact]
    public void ExternFunction_WithProofBlock_ParsesForSemanticRejection()
    {
        // The parser accepts proof on an extern uniformly; the analyser rejects
        // it (TRULIC2043) so the message can point at verify/conjecture.
        var module = Parse(@"
extern module Test.Externs impl ""Test.impl.cs""

public extern Sha256(data: Bytes): Bytes
  verify ""nope"" forall (d) {
    (d) == d
  }
");
        var fn = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.Single(fn.ForallBlocks);
    }

    [Fact]
    public void ExternModule_MixedVisibility_ParsesPerFunction()
    {
        var module = Parse(@"
extern module Test.Externs impl ""Test.impl.cs""

public extern Sha256(data: Bytes): Bytes
extern Helper(x: Int): Int
");
        var pub = Assert.IsType<FunctionDeclarationSyntax>(module.Declarations[0]);
        var intern = Assert.IsType<FunctionDeclarationSyntax>(module.Declarations[1]);
        Assert.Equal(Visibility.Public, pub.Visibility);
        Assert.Equal(Visibility.Internal, intern.Visibility);
    }

    // -----------------------------------------------------------------------
    // Import
    // -----------------------------------------------------------------------

    [Fact]
    public void Import_ParsesModulePathAndTypes()
    {
        var module = Parse(@"
module Test.Imports

import Examples.Shared as Shared { Money, Quantity }
");
        Assert.Single(module.Imports);
        Assert.Equal("Examples.Shared", module.Imports[0].ModulePath);
        Assert.Equal("Shared", module.Imports[0].Alias);
        Assert.Equal(2, module.Imports[0].TypeList.Count);
        Assert.Contains("Money", module.Imports[0].TypeList);
        Assert.Contains("Quantity", module.Imports[0].TypeList);
    }

    [Fact]
    public void Import_BareModulePath_ParsesWithoutAliasOrTypes()
    {
        var module = Parse(@"
module Test.Imports

import Examples.Shared
");
        Assert.Single(module.Imports);
        Assert.Equal("Examples.Shared", module.Imports[0].ModulePath);
        Assert.Null(module.Imports[0].Alias);
        Assert.Empty(module.Imports[0].TypeList);
    }

    [Fact]
    public void Import_WithAliasOnly_ParsesWithoutTypes()
    {
        var module = Parse(@"
module Test.Imports

import Examples.Shared as S
");
        Assert.Single(module.Imports);
        Assert.Equal("Examples.Shared", module.Imports[0].ModulePath);
        Assert.Equal("S", module.Imports[0].Alias);
        Assert.Empty(module.Imports[0].TypeList);
    }

    [Fact]
    public void Import_SelectiveWithoutAlias_ParsesTypes()
    {
        var module = Parse(@"
module Test.Imports

import Examples.Shared { Money }
");
        Assert.Single(module.Imports);
        Assert.Equal("Examples.Shared", module.Imports[0].ModulePath);
        Assert.Null(module.Imports[0].Alias);
        Assert.Single(module.Imports[0].TypeList);
        Assert.Contains("Money", module.Imports[0].TypeList);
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
        var decl = module.Declarations.OfType<TypeAliasDeclarationSyntax>().Single();
        Assert.Equal("Money", decl.Name);
        Assert.Equal("Decimal", decl.BaseType!.Name);
    }

    [Fact]
    public void TypeAlias_WithCheck_Parses()
    {
        var module = Parse(@"
module Test.Types

type Quantity: Integer
  check value >= 0 rejects InvalidQuantity(""Negative"")
");
        var decl = module.Declarations.OfType<TypeAliasDeclarationSyntax>().Single();
        Assert.Equal("Quantity", decl.Name);
        Assert.NotEmpty(decl.Checks);
    }

    [Fact]
    public void TypeAlias_WithVerify_Parses()
    {
        var module = Parse("""
            module Test.Types

            type Quantity: Integer
              check value > 0 rejects InvalidQuantity
              verify "boundary" {
                (0) rejects InvalidQuantity
                (1) == 1
              }
            """);

        var decl = module.Declarations.OfType<TypeAliasDeclarationSyntax>().Single();
        var verify = Assert.Single(decl.VerifyBlocks);
        Assert.Equal("boundary", verify.Name);
        Assert.Equal(2, verify.Assertions.Count);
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
        var decl = module.Declarations.OfType<UnionDeclarationSyntax>().Single();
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
        var decl = module.Declarations.OfType<UnionDeclarationSyntax>().Single();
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
        var decl = module.Declarations.OfType<TraitDeclarationSyntax>().Single();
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
        var decl = module.Declarations.OfType<ErrorDeclarationSyntax>().Single();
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
        var decl = module.Declarations.OfType<ShapeDeclarationSyntax>().Single();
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
        var decl = module.Declarations.OfType<ShapeDeclarationSyntax>().Single();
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
        var decl = module.Declarations.OfType<ShapeDeclarationSyntax>().Single();
        Assert.Single(decl.Examples);
        Assert.Equal("Standard", decl.Examples[0].Name);
        Assert.Null(decl.Examples[0].Type);
    }

    [Fact]
    public void Shape_WithSpelledExampleType_Parses()
    {
        // #700: the type after the name carries its arguments, and the
        // assignments still follow.
        var module = Parse(@"
module Test.Shapes

shape Box<T> {
  Payload: T

  example One: Box<List<Integer>> {
    Payload: [1]
  }
}
");
        var example = module.Declarations.OfType<ShapeDeclarationSyntax>().Single().Examples.Single();
        Assert.Equal("One", example.Name);
        Assert.Equal("Box<List<Integer>>", example.Type!.Format());
        Assert.Equal((7, 16), (example.Type.Location.Line, example.Type.Location.Column));
        Assert.Equal(["Payload"], example.Assignments.Select(a => a.Path[0]));
    }

    // -----------------------------------------------------------------------
    // Entity
    // -----------------------------------------------------------------------

    [Fact]
    public void Entity_ConventionalId_Parses()
    {
        var module = Parse(@"
module Test.Entities

entity Order {
  Id: Uuid
  Status: String
}
");
        var decl = module.Declarations.OfType<EntityDeclarationSyntax>().Single();
        Assert.Equal("Order", decl.Name);
        Assert.Equal(2, decl.Fields.Count);
        Assert.Null(decl.ExplicitIdentityFields);
    }

    [Fact]
    public void Entity_ExplicitSingleIdentity_Parses()
    {
        var module = Parse(@"
module Test.Entities

entity Customer(Email) {
  Email: Email
  Name: String
}
");
        var decl = module.Declarations.OfType<EntityDeclarationSyntax>().Single();
        Assert.Equal("Customer", decl.Name);
        Assert.NotNull(decl.ExplicitIdentityFields);
        Assert.Equal(["Email"], decl.ExplicitIdentityFields);
    }

    [Fact]
    public void Entity_ExplicitCompositeIdentity_Parses()
    {
        var module = Parse(@"
module Test.Entities

entity Enrollment(StudentId, CourseId) {
  StudentId: Uuid
  CourseId: Uuid
  Grade: Option<String>
}
");
        var decl = module.Declarations.OfType<EntityDeclarationSyntax>().Single();
        Assert.Equal(["StudentId", "CourseId"], decl.ExplicitIdentityFields);
        Assert.Equal(3, decl.Fields.Count);
    }

    [Fact]
    public void Entity_WithTrait_Parses()
    {
        var module = Parse(@"
module Test.Entities

entity Order : Billable {
  Id: Uuid
  Total: Money
}
");
        var decl = module.Declarations.OfType<EntityDeclarationSyntax>().Single();
        Assert.Single(decl.TraitImpls);
        Assert.Equal("Billable", decl.TraitImpls[0].Name);
        Assert.Null(decl.ExplicitIdentityFields);
    }

    [Fact]
    public void Entity_WithExample_Parses()
    {
        var module = Parse(@"
module Test.Entities

entity Order {
  Id: Uuid
  Status: String

  example Draft {
    Id: ""11111111-1111-1111-1111-111111111111""
    Status: ""Draft""
  }
}
");
        var decl = module.Declarations.OfType<EntityDeclarationSyntax>().Single();
        Assert.Single(decl.Examples);
        Assert.Equal("Draft", decl.Examples[0].Name);
    }

    [Fact]
    public void Entity_WithGenericTypeParam_Parses()
    {
        var module = Parse(@"
module Test.Entities

entity Page<T> {
  PageId: Uuid
  Items: List<T>
}
");
        var decl = module.Declarations.OfType<EntityDeclarationSyntax>().Single();
        Assert.Equal("Page", decl.Name);
        Assert.Single(decl.TypeParams);
        Assert.Equal("T", decl.TypeParams[0]);
    }

    [Fact]
    public void Entity_ExplicitIdentityWithTrait_Parses()
    {
        var module = Parse(@"
module Test.Entities

entity Customer(Email) : Auditable {
  Email: Email
  Name: String
}
");
        var decl = module.Declarations.OfType<EntityDeclarationSyntax>().Single();
        Assert.Equal(["Email"], decl.ExplicitIdentityFields);
        Assert.Single(decl.TraitImpls);
        Assert.Equal("Auditable", decl.TraitImpls[0].Name);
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
  return a + b
}
");
        var decl = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.Equal(FunctionKind.Pure, decl.FunctionKind);
        Assert.Equal("Add", decl.Name);
        Assert.Equal(2, decl.Params.Count);
        Assert.Equal("Integer", decl.ReturnType!.Name);
    }

    [Fact]
    public void PureFunction_WithRejects_Parses()
    {
        var module = Parse(@"
module Test.Functions

pure CreateOrder(name: String): Order
  rejects OrderError
{
  return Order { Name: name }
}
");
        var decl = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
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
  return order
}
");
        var decl = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.Equal(FunctionKind.Contextual, decl.FunctionKind);
        Assert.Equal(2, decl.Capabilities.Count);
        Assert.Contains("Moment", decl.Capabilities);
        Assert.Contains("CauseId", decl.Capabilities);
    }

    // -----------------------------------------------------------------------
    // Return-type tag annotations (#117)
    // -----------------------------------------------------------------------

    [Fact]
    public void PureFunction_ReturnTypeTag_Parses()
    {
        var module = Parse(@"
module Test.Functions

pure Anonymize(input: @PII String): @Public String
{
  return ""REDACTED""
}
");
        var decl = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.Equal("String", decl.ReturnType!.Name);
        var tag = Assert.Single(decl.ReturnTags);
        Assert.Equal("Public", tag.Name);
    }

    [Fact]
    public void PureFunction_MultipleReturnTypeTags_Parse()
    {
        var module = Parse(@"
module Test.Functions

pure Merge(a: @PII String, b: @Secret String): @PII @Secret String
{
  return a
}
");
        var decl = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.Equal("String", decl.ReturnType!.Name);
        Assert.Equal(2, decl.ReturnTags.Count);
        Assert.Equal("PII", decl.ReturnTags[0].Name);
        Assert.Equal("Secret", decl.ReturnTags[1].Name);
    }

    [Fact]
    public void PureFunction_NoReturnTypeTags_EmptyList()
    {
        var module = Parse(@"
module Test.Functions

pure Identity(a: Integer): Integer
{
  return a
}
");
        var decl = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.Empty(decl.ReturnTags);
    }

    [Fact]
    public void PureFunction_ReturnTypeTag_OnGenericReturn_Parses()
    {
        var module = Parse(@"
module Test.Functions

pure Wrap(input: @PII String): @PII List<String>
{
  return [input]
}
");
        var decl = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.Equal("List", decl.ReturnType!.Name);
        Assert.Single(decl.ReturnType!.TypeArgs);
        var tag = Assert.Single(decl.ReturnTags);
        Assert.Equal("PII", tag.Name);
    }

    [Fact]
    public void ContextualFunction_ReturnTypeTag_Parses()
    {
        var module = Parse(@"
module Test.Functions

contextual Load(id: String): @PII String
  using [Moment]
{
  return id
}
");
        var decl = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        var tag = Assert.Single(decl.ReturnTags);
        Assert.Equal("PII", tag.Name);
    }

    [Fact]
    public void ExternFunction_ReturnTypeTag_Parses()
    {
        var module = Parse(@"
extern module Test.Externs impl ""Test.impl.cs""

public extern Redact(input: @PII String): @Public String
");
        var decl = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.Equal(FunctionKind.Extern, decl.FunctionKind);
        Assert.Equal("String", decl.ReturnType!.Name);
        var tag = Assert.Single(decl.ReturnTags);
        Assert.Equal("Public", tag.Name);
    }

    [Fact]
    public void UnionVariant_TaggedField_Parses()
    {
        var module = Parse(@"
module Test.Tags

tag PII propagates

union AuditEvent {
  UserSeen(Id: String, @PII Email: String)
}
");
        var union = module.Declarations.OfType<UnionDeclarationSyntax>().Single();
        var variant = Assert.Single(union.Variants);
        Assert.Equal(2, variant.Fields.Count);
        Assert.Empty(variant.Fields[0].Tags);
        var tag = Assert.Single(variant.Fields[1].Tags);
        Assert.Equal("PII", tag.Name);
    }

    [Fact]
    public void ErrorVariant_TaggedField_Parses()
    {
        var module = Parse(@"
module Test.Tags

tag PII propagates

error ValidationError {
  BadEmail(@PII Address: String)
}
");
        var error = module.Declarations.OfType<ErrorDeclarationSyntax>().Single();
        var variant = Assert.Single(error.Variants);
        var field = Assert.Single(variant.Fields);
        Assert.Equal("PII", Assert.Single(field.Tags).Name);
    }

    [Fact]
    public void ReturnTypeTag_Location_IsPopulated()
    {
        var module = Parse(@"
module Test.Functions

pure Anonymize(input: @PII String): @Public String
{
  return ""REDACTED""
}
");
        var decl = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        var tag = Assert.Single(decl.ReturnTags);
        Assert.Equal(4, tag.Location.Line);
        Assert.True(tag.Location.Column > 0);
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
        var decl = module.Declarations.OfType<TagDeclarationSyntax>().Single();
        Assert.Equal("PII", decl.Name);
        Assert.True(decl.Propagates);
    }

    [Fact]
    public void Tag_WithRedaction_Parses()
    {
        var module = Parse(@"
module Test.Tags

tag Secret propagates redacts
");
        var decl = module.Declarations.OfType<TagDeclarationSyntax>().Single();
        Assert.Equal("Secret", decl.Name);
        Assert.True(decl.Propagates);
        Assert.True(decl.Redacts);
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
    return state with { Count: state.Count + 1 }
  }
}
");
        var decl = module.Declarations.OfType<ProjectionDeclarationSyntax>().Single();
        Assert.Equal("Dashboard", decl.Name);
        Assert.Equal("OrderEvent", decl.EventUnion!.Name);
        Assert.Single(decl.Handlers);
        Assert.Equal("OrderSubmitted", decl.Handlers[0].EventVariantName);
        Assert.Empty(decl.VerifyBlocks);
    }

    [Fact]
    public void ProjectionVerifyBlock_Parses()
    {
        var module = Parse("""
            module Test.Projections

            projection Dashboard handles OrderEvent {
              init {
                Count: 0
              }

              when OrderSubmitted(evt) {
                return state with { Count: state.Count + 1 }
              }

              verify "counts submissions" {
                [ OrderEvent.OrderSubmitted { Id: 1 } ] is { Count: 1 }
                [ OrderEvent.OrderSubmitted { Id: 1 }, OrderEvent.OrderSubmitted { Id: 2 } ]
                  is { Count: 2 }
              }
            }
            """);
        var decl = module.Declarations.OfType<ProjectionDeclarationSyntax>().Single();
        var verify = Assert.Single(decl.VerifyBlocks);
        Assert.Equal("counts submissions", verify.Name);
        Assert.Equal(2, verify.Assertions.Count);

        var events = Assert.IsType<VerifyFactSequenceSyntax>(verify.Assertions[0].Inputs[0]);
        Assert.Single(events.Elements);
        Assert.NotNull(verify.Assertions[0].Expected!.PatternItems);
    }

    // #370: a projection may declare the error union its handlers produce.
    // The spelling mirrors a function's — the `rejects <TypeRef>` clause
    // follows the declaration's result-shaping header (`handles <Union>`).
    [Fact]
    public void Projection_RejectsContract_Parses()
    {
        var module = Parse("""
            module Test.Projections

            projection Dashboard handles OrderEvent rejects DashboardError {
              init {
                Count: 0
              }

              when OrderSubmitted(evt) {
                if (evt.Amount < 0) {
                  reject DashboardError.NegativeAmount { Amount: evt.Amount }
                }
                return state with { Count: state.Count + 1 }
              }
            }
            """);
        var decl = module.Declarations.OfType<ProjectionDeclarationSyntax>().Single();
        Assert.Equal("OrderEvent", decl.EventUnion!.Name);
        Assert.NotNull(decl.Rejects);
        Assert.Equal("DashboardError", decl.Rejects!.Name);
        // The clause's location points at the type, not the projection header,
        // so a contract diagnostic can underline the union the author wrote.
        Assert.Equal(3, decl.Rejects.Location.Line);
    }

    [Fact]
    public void Projection_WithoutRejectsContract_HasNullRejects()
    {
        var module = Parse("""
            module Test.Projections

            projection Dashboard handles OrderEvent {
              init {
                Count: 0
              }

              when OrderSubmitted(evt) {
                return state
              }
            }
            """);
        var decl = module.Declarations.OfType<ProjectionDeclarationSyntax>().Single();
        Assert.Null(decl.Rejects);
    }

    // #370: with a contract declared, a projection verify row may state a
    // rejection expectation — the fold's result type is Result<State, E>.
    [Fact]
    public void ProjectionVerify_RejectsExpectation_ParsesWhenContractDeclared()
    {
        var module = Parse("""
            module Test.Projections

            projection Dashboard handles OrderEvent rejects DashboardError {
              init {
                Count: 0
              }

              when OrderSubmitted(evt) {
                reject DashboardError.NegativeAmount { Amount: evt.Amount }
              }

              verify "a negative amount aborts the fold" {
                [ OrderEvent.OrderSubmitted { Id: 1 } ] rejects DashboardError.NegativeAmount
              }
            }
            """);
        var decl = module.Declarations.OfType<ProjectionDeclarationSyntax>().Single();
        var verify = Assert.Single(decl.VerifyBlocks);
        var assertion = Assert.Single(verify.Assertions);
        Assert.NotNull(assertion.Expected!.RejectsValue);
        Assert.Null(assertion.Expected.PatternItems);
        Assert.Null(assertion.Expected.EqualityValue);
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
  return a + b
}
");
        var decl = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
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
  return a + b
}
");
        var decl = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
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
  return n
}

/// First doc line.
/// Second doc line.
pure Second(n: Integer): Integer {
  return n
}
");
        Assert.Equal(2, module.Declarations.OfType<FunctionDeclarationSyntax>().Count());
        var second = module.Declarations.OfType<FunctionDeclarationSyntax>().Last();
        Assert.NotNull(second.Doc);
    }

    [Fact]
    public void DocComments_AttachToNamedNestedBlocks()
    {
        var module = Parse("""
            module Test.Docs

            union State {
              A
              B
            }
            shape Sample {
              Status: State
              Value: Integer
              /// A canonical fixture.
              example One {
                Status: State.A
                Value: 1
              }
              transitions on Status {
                /// Moves the sample to B.
                Go() { A => B }
                /// The transition examples.
                verify "go" { Go(Sample.One) is { Status: State.B } }
              }
            }

            pure Identity(n: Integer): Integer
            {
              return n

              /// The function examples.
              verify "identity" { (1) == 1 }
            }
            """);

        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().Single();
        Assert.Equal("A canonical fixture.", Assert.Single(shape.Examples).Doc!.Text);
        Assert.Equal("Moves the sample to B.", Assert.Single(shape.Transitions!.Entries).Doc!.Text);
        Assert.Equal("The transition examples.", Assert.Single(shape.Transitions.VerifyBlocks).Doc!.Text);

        var function = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.Equal("The function examples.", Assert.Single(function.VerifyBlocks).Doc!.Text);
    }

    [Theory]
    [InlineData("shape S { /// orphan\n check 1 > 0 rejects E.Bad }")]
    [InlineData("pure F(): Integer\n /// orphan\n { return 1; }")]
    public void DocComments_OnUnnamedNestedSyntax_ReportOneLocalDiagnostic(string declaration)
    {
        var (_, diagnostics) = TrulicParser.TryParse("module Test.Docs\n" + declaration);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Contains("doc comment", diagnostic.Message, StringComparison.Ordinal);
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
{
  return a / b

  verify ""Rejects on zero"" {
    (10, 0) rejects DivError.DivByZero
  }
}
");
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.Single(func.VerifyBlocks);
        var assertion = func.VerifyBlocks[0].Assertions[0];
        Assert.NotNull(assertion.Expected!.RejectsValue);
    }

    [Fact]
    public void VerifyBlock_TaggedAssertion_Parses_NotTaggedIsFalse()
    {
        var module = Parse(@"
module Test.Verify

tag PII propagates

pure ExtractDomain(email: @PII String): String
{
  return email

  verify ""PII propagates"" {
    (""alice@example.com"") is ""example.com"" tagged [@PII]
  }
}
");
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        var expected = func.VerifyBlocks[0].Assertions[0].Expected!;
        Assert.NotNull(expected.TaggedWith);
        Assert.Equal("PII", Assert.Single(expected.TaggedWith!).Name);
        Assert.False(expected.NotTagged);
    }

    [Fact]
    public void VerifyBlock_NotTaggedAssertion_Parses()
    {
        var module = Parse(@"
module Test.Verify

tag PII propagates
tag Public

pure Anonymize(input: @PII String): @Public String
{
  return ""REDACTED""

  verify ""Declassification"" {
    (""sensitive"") is ""REDACTED"" not tagged [@PII]
  }
}
");
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        var expected = func.VerifyBlocks[0].Assertions[0].Expected!;
        Assert.NotNull(expected.EqualityValue);
        Assert.NotNull(expected.TaggedWith);
        Assert.Equal("PII", Assert.Single(expected.TaggedWith!).Name);
        Assert.True(expected.NotTagged);
    }

    [Fact]
    public void VerifyBlock_NotTaggedAssertion_MultipleTags_Parse()
    {
        var module = Parse(@"
module Test.Verify

tag PII propagates
tag Secret propagates

pure Scrub(input: @PII String): String
{
  return ""clean""

  verify ""Scrubbed"" {
    (""x"") is ""clean"" not tagged [@PII, @Secret]
  }
}
");
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        var expected = func.VerifyBlocks[0].Assertions[0].Expected!;
        Assert.True(expected.NotTagged);
        Assert.Equal(2, expected.TaggedWith!.Count);
    }

    [Fact]
    public void VerifyBlock_BareIsValue_ParsesAsEquality()
    {
        var module = Parse(@"
module Test.Verify

union Status { Draft, Active }

pure Activate(s: Status): Status
{
  return Status.Active

  verify ""bare is"" {
    (Status.Draft) is Active
  }
}
");
        var expected = module.Declarations.OfType<FunctionDeclarationSyntax>().Single()
            .VerifyBlocks[0].Assertions[0].Expected!;
        Assert.NotNull(expected.EqualityValue);
        Assert.Equal("==", expected.ComparisonOp);
        Assert.Null(expected.TaggedWith);
    }

    [Fact]
    public void VerifyBlock_IsNotValue_ParsesAsInequality()
    {
        var module = Parse(@"
module Test.Verify

union Status { Draft, Active }

pure Activate(s: Status): Status
{
  return Status.Active

  verify ""is not"" {
    (Status.Draft) is not Draft
  }
}
");
        var expected = module.Declarations.OfType<FunctionDeclarationSyntax>().Single()
            .VerifyBlocks[0].Assertions[0].Expected!;
        Assert.NotNull(expected.EqualityValue);
        Assert.Equal("!=", expected.ComparisonOp);
    }

    [Fact]
    public void VerifyBlock_ImplicitLhsComparison_ParsesOperator()
    {
        var module = Parse(@"
module Test.Verify

pure Age(years: Integer): Integer
{
  return years

  verify ""old enough"" {
    (20) > 18
  }
}
");
        var expected = module.Declarations.OfType<FunctionDeclarationSyntax>().Single()
            .VerifyBlocks[0].Assertions[0].Expected!;
        Assert.NotNull(expected.EqualityValue);
        Assert.Equal(">", expected.ComparisonOp);
    }

    [Fact]
    public void VerifyBlock_PatternWithPredicates_ParsesMixedItems()
    {
        var module = Parse(@"
module Test.Verify

shape Order {
  Total: Decimal
  Status: String
  Items: List<String>
}

pure Build(): Order
{
  return Order { Total: 60.00, Status: ""Submitted"", Items: [""widget""] }

  verify ""order constraints"" {
    () is {
      Total > 50.00,
      Status: ""Submitted"",
      Items.contains(""widget""),
    }
  }
}
");
        var expected = module.Declarations.OfType<FunctionDeclarationSyntax>().Single()
            .VerifyBlocks[0].Assertions[0].Expected!;
        Assert.NotNull(expected.PatternItems);
        Assert.Equal(3, expected.PatternItems!.Count);
        // Item 0: predicate `Total > 50.00`
        Assert.Null(expected.PatternItems[0].Value);
        Assert.IsType<BinaryExpressionSyntax>(expected.PatternItems[0].Predicate);
        // Item 1: equality `Status: "Submitted"`
        Assert.NotNull(expected.PatternItems[1].Value);
        Assert.Equal("Status", string.Join(".", expected.PatternItems[1].Path!));
        // Item 2: predicate `Items.contains("widget")`
        Assert.Null(expected.PatternItems[2].Value);
        Assert.IsType<CallExpressionSyntax>(expected.PatternItems[2].Predicate);
        Assert.True(expected.TrailingComma);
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
{
  return ""ok""

  verify ""Payment mismatch"" {
    (50.00, 100.00) rejects OrderError.InvalidPayment(100.00, 50.00)
  }
}
");
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        var assertion = func.VerifyBlocks[0].Assertions[0];
        Assert.NotNull(assertion.Expected!.RejectsValue);
        Assert.IsType<CallExpressionSyntax>(assertion.Expected.RejectsValue);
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
{
  return a / b

  verify ""Divides"" {
    (10, 2) == 5
  }
  verify ""Rejects zero"" {
    (10, 0) rejects DivError.DivByZero
  }
}
");
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.Equal(2, func.VerifyBlocks.Count);
        Assert.NotNull(func.VerifyBlocks[0].Assertions[0].Expected!.EqualityValue);
        Assert.NotNull(func.VerifyBlocks[1].Assertions[0].Expected!.RejectsValue);
    }


    [Fact]
    public void ExampleFile_Shared_ParsesSuccessfully()
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "examples", "Shared.trulic"));
        var module = Parse(source);
        Assert.Equal("Examples.Shared", module.Name);
        Assert.NotEmpty(module.Declarations);
    }

    [Fact]
    public void ExampleFile_Core_ParsesSuccessfully()
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "examples", "Core.trulic"));
        var module = Parse(source);
        Assert.Equal("Examples.Core", module.Name);
        Assert.NotEmpty(module.Declarations);
    }

    [Fact]
    public void ExampleFile_EventsAndProjections_ParsesSuccessfully()
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "examples", "EventsAndProjections.trulic"));
        var module = Parse(source);
        Assert.Equal("Examples.EventsAndProjections", module.Name);
        Assert.NotEmpty(module.Declarations);
    }

    [Fact]
    public void ExampleFile_AdvancedPatterns_ParsesSuccessfully()
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "examples", "AdvancedPatterns.trulic"));
        var module = Parse(source);
        Assert.Equal("Examples.AdvancedPatterns", module.Name);
        Assert.NotEmpty(module.Declarations);
    }

    [Fact]
    public void ExampleFile_Governance_ParsesSuccessfully()
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "examples", "Governance.trulic"));
        var module = Parse(source);
        Assert.Equal("Examples.Governance", module.Name);
        Assert.NotEmpty(module.Declarations);
    }

    [Fact]
    public void StdlibFile_Security_ParsesSuccessfully()
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "stdlib", "Security.trulic"));
        var module = Parse(source);
        Assert.Equal("Standard.Security", module.Name);
    }

    [Fact]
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
  return a + b
}
");
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.NotNull(func.Body);
    }

    [Fact]
    public void LetBinding_InFunction_Parses()
    {
        var module = Parse(@"
module Test.Expr

pure Compute(x: Integer): Integer
{
  let value = x * 2
  return value
}
");
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.True(func.Body!.Statements.Count >= 1);
    }

    [Fact]
    public void IfExpression_InFunction_Parses()
    {
        var module = Parse(@"
module Test.Expr

pure Max(a: Integer, b: Integer): Integer
{
  if (a > b) {
    return a
  } else {
    return b
  }
}
");
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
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
  return user.Name
}
");
        Assert.Single(module.Declarations.OfType<TypeAliasDeclarationSyntax>());
        Assert.Single(module.Declarations.OfType<UnionDeclarationSyntax>());
        Assert.Single(module.Declarations.OfType<TraitDeclarationSyntax>());
        Assert.Single(module.Declarations.OfType<ShapeDeclarationSyntax>());
        Assert.Single(module.Declarations.OfType<FunctionDeclarationSyntax>());
    }

    private static string FindRepoRoot()
    {
        var dir = Directory.GetCurrentDirectory();
        while (dir != null && !Directory.Exists(Path.Combine(dir, "examples")))
            dir = Directory.GetParent(dir)?.FullName;
        return dir ?? throw new InvalidOperationException("Cannot find repo root");
    }

    // =========================================================================
    // v0.3 — Physical Units
    // =========================================================================

    [Fact]
    public void UnitLiteral_Weight_Kilograms_Parses()
    {
        var module = Parse("""
            module Test.Units
            pure GetWeight(): Weight {
              return 10.kg
            }
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.NotNull(func.Body);
    }

    [Fact]
    public void UnitLiteral_Weight_Grams_Parses()
    {
        var module = Parse("""
            module Test.Units
            pure GetWeight(): Weight {
              return 500.grams
            }
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.NotNull(func.Body);
    }

    [Fact]
    public void UnitLiteral_Length_Meters_Parses()
    {
        var module = Parse("""
            module Test.Units
            pure GetLength(): Length {
              return 100.meters
            }
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.NotNull(func.Body);
    }

    [Fact]
    public void UnitLiteral_Volume_Liters_Parses()
    {
        var module = Parse("""
            module Test.Units
            pure GetVolume(): Volume {
              return 10.liters
            }
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.NotNull(func.Body);
    }

    [Fact]
    public void UnitLiteral_Addition_ParsesBinaryExpr()
    {
        var module = Parse("""
            module Test.Units
            pure CombineWeight(): Weight {
              return 500.grams + 1.kg
            }
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.NotNull(func.Body);
    }

    // =========================================================================
    // v0.3 — Trait Field Aliasing (implement block)
    // =========================================================================

    [Fact]
    public void Shape_WithImplementBlock_Parses()
    {
        var module = Parse("""
            module Test.Traits

            trait Taxable {
              Total: Decimal
              Country: String
            }

            shape Order : Taxable {
              Id: Uuid
              OrderTotal: Decimal
              ShipCountry: String

              implement Taxable {
                Total = OrderTotal
                Country = ShipCountry
              }
            }
            """);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().Single();
        Assert.Equal("Order", shape.Name);
    }

    [Fact]
    public void Shape_WithImplementBlock_DotPath_Parses()
    {
        var module = Parse("""
            module Test.Traits

            trait Taxable {
              Total: Decimal
              Country: String
            }

            shape Address { Country: String }

            shape Order : Taxable {
              OrderTotal: Decimal
              ShipTo: Address

              implement Taxable {
                Total = OrderTotal
                Country = ShipTo.Country
              }
            }
            """);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().Single(s => s.Name == "Order");
        Assert.Equal("Order", shape.Name);
    }

    [Fact]
    public void Shape_WithMultipleImplementBlocks_Parses()
    {
        var module = Parse("""
            module Test.Traits

            trait Taxable { Total: Decimal }
            trait Auditable { UpdatedAt: Instant }

            shape Invoice : Taxable, Auditable {
              InvoiceTotal: Decimal
              LastModified: Instant

              implement Taxable {
                Total = InvoiceTotal
              }
              implement Auditable {
                UpdatedAt = LastModified
              }
            }
            """);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().Single(s => s.Name == "Invoice");
        Assert.Equal("Invoice", shape.Name);
    }

    // =========================================================================
    // v0.3 — User-Defined Generic Envelopes
    // =========================================================================

    [Fact]
    public void GenericShape_WithTypeParam_Parses()
    {
        var module = Parse("""
            module Test.Generics

            shape Page<T> {
              Items: List<T>
              PageNumber: Integer
              PageSize: Integer
              TotalCount: Integer
            }
            """);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().Single();
        Assert.Equal("Page", shape.Name);
        Assert.Single(shape.TypeParams);
        Assert.Equal("T", shape.TypeParams[0]);
    }

    [Fact]
    public void GenericUnion_WithTypeParam_Parses()
    {
        var module = Parse("""
            module Test.Generics

            union AsyncState<T> {
              Idle
              Loading
              Loaded(Data: T)
              Failed(Reason: String)
            }
            """);
        var union = module.Declarations.OfType<UnionDeclarationSyntax>().Single();
        Assert.Equal("AsyncState", union.Name);
        Assert.Single(union.TypeParams);
        Assert.Equal("T", union.TypeParams[0]);
    }

    [Fact]
    public void GenericShape_MultipleTypeParams_Parses()
    {
        var module = Parse("""
            module Test.Generics

            shape Pair<A, B> {
              First: A
              Second: B
            }
            """);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().Single();
        Assert.Equal(2, shape.TypeParams.Count);
    }

    // =========================================================================
    // v0.3 — Decision Table Intervals
    // =========================================================================

    [Fact]
    public void Table_ComparisonPredicate_GreaterThan_Parses()
    {
        var module = Parse("""
            module Test.Tables
            pure Classify(amount: Decimal): String {
              return table (amount) {
                (> 100.00) => "high"
                (_)        => "low"
              }
            }
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.NotNull(func.Body);
    }

    [Fact]
    public void Table_ComparisonPredicate_LessEqual_Parses()
    {
        var module = Parse("""
            module Test.Tables
            pure Classify(amount: Decimal): String {
              return table (amount) {
                (<= 50.00) => "low"
                (_)        => "high"
              }
            }
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.NotNull(func.Body);
    }

    [Fact]
    public void Table_MixedPredicates_Parses()
    {
        var module = Parse("""
            module Test.Tables
            pure Shipping(zip: String, weight: Decimal): Decimal {
              return table (zip, weight) {
                ("90210", _)         => 50.00
                (_, > 50.00)         => 100.00
                (_, _)               => 10.00
              }
            }
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.NotNull(func.Body);
    }

    // =========================================================================
    // v0.3 — Deep Path Indexers
    // =========================================================================

    [Fact]
    public void WithExpr_IndexedPath_Parses()
    {
        var module = Parse("""
            module Test.Indexers

            shape LineItem { Quantity: Integer }
            shape Order { Items: List<LineItem> }

            pure UpdateQty(order: Order): Order {
              return order with { Items[0].Quantity: 5 }
            }
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.NotNull(func.Body);
    }

    [Fact]
    public void WithExpr_IndexedPath_Variable_Parses()
    {
        var module = Parse("""
            module Test.Indexers

            shape LineItem { Quantity: Integer }
            shape Order { Items: List<LineItem> }

            pure UpdateQty(order: Order, idx: Integer, qty: Integer): Order {
              return order with { Items[idx].Quantity: qty }
            }
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.NotNull(func.Body);
    }

    // =========================================================================
    // v0.3 — Event Verification Syntax
    // =========================================================================

    [Fact]
    public void Verify_EmitsAssertion_TypeOnly_Parses()
    {
        var module = Parse("""
            module Test.Events

            union OrderEvent { ItemAdded(Sku: String) }

            pure AddItem(sku: String): String
            {
              emit OrderEvent.ItemAdded(sku)
              return sku

              verify "adds item" {
                ("ABC") == "ABC" emits [OrderEvent.ItemAdded]
              }
            }
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.NotEmpty(func.VerifyBlocks);
    }

    [Fact]
    public void Verify_EmitsAssertion_WithFields_Parses()
    {
        var module = Parse("""
            module Test.Events

            union OrderEvent { ItemAdded(Sku: String) }

            pure AddItem(sku: String): String
            {
              emit OrderEvent.ItemAdded(sku)
              return sku

              verify "adds item with fields" {
                ("ABC") == "ABC" emits [OrderEvent.ItemAdded { Sku: "ABC" }]
              }
            }
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.NotEmpty(func.VerifyBlocks);
    }

    [Fact]
    public void Verify_EmitsAssertion_Empty_Parses()
    {
        var module = Parse("""
            module Test.Events

            pure NoEvents(x: Integer): Integer
            {
              return x

              verify "no events" {
                (1) == 1 emits []
              }
            }
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.NotEmpty(func.VerifyBlocks);
    }

    [Fact]
    public void ErrorAndShapeAndFunction_WithRejects_Parses()
    {
        var module = Parse("""
            module Test.Money
            rationale {
              Currency-safe monetary operations.
            }
            error MoneyError {
              CurrencyMismatch(Expected: String, Actual: String)
            }
            shape MoneyValue {
              Amount: Decimal
              Currency: String
            }
            pure Add(a: MoneyValue, b: MoneyValue): MoneyValue
              rejects MoneyError
            {
              return MoneyValue {
                Amount: a.Amount + b.Amount,
                Currency: a.Currency,
              }
            }
            """);
        Assert.Equal("Test.Money", module.Name);
        Assert.Equal(3, module.Declarations.Count);
    }

    // -----------------------------------------------------------------------
    // v0.4: Forbidden transitions
    // -----------------------------------------------------------------------

    [Fact]
    public void ForbiddenTransition_Parses()
    {
        var module = Parse("""
            module Test.Never

            union Status {
              Draft
              Active
              Shipped
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active
                }
                never Shipped => Draft because "Cannot revert"
              }
            }
            """);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().Single();
        Assert.NotNull(shape.Transitions);
        Assert.Single(shape.Transitions.Never);
        var claim = shape.Transitions.Never[0];
        Assert.Equal("Shipped", claim.SourceVariants[0]);
        Assert.Equal("Draft", claim.TargetVariant);
        Assert.Equal("Cannot revert", claim.Because);
    }

    [Fact]
    public void ForbiddenTransition_MultipleSources_Parses()
    {
        var module = Parse("""
            module Test.Never

            union Status {
              Draft
              Active
              Shipped
              Cancelled
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active
                }
                never [Shipped, Cancelled] => Draft because "Terminal states"
              }
            }
            """);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().Single();
        var claim = shape.Transitions!.Never[0];
        Assert.Equal(2, claim.SourceVariants.Count);
        Assert.Contains("Shipped", claim.SourceVariants);
        Assert.Contains("Cancelled", claim.SourceVariants);
    }

    [Fact]
    public void ForbiddenTransition_WithoutBecause_Parses()
    {
        var module = Parse("""
            module Test.Never

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active
                }
                never Active => Draft
              }
            }
            """);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().Single();
        Assert.Single(shape.Transitions!.Never);
        Assert.Null(shape.Transitions.Never[0].Because);
    }

    [Fact]
    public void TransitionVerifyBlock_Parses()
    {
        var module = Parse("""
            module Test.TransitionVerify

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active
                }

                verify "activation rules" {
                  Activate(Order.Pending) == Order.Pending with { Status: Status.Active }
                  Activate(Order.Running) rejects "Invalid state transition"
                }
              }
            }
            """);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().Single();
        var verify = Assert.Single(shape.Transitions!.VerifyBlocks);
        Assert.Equal("activation rules", verify.Name);
        Assert.Equal(2, verify.Assertions.Count);

        var firstCall = Assert.IsType<CallExpressionSyntax>(verify.Assertions[0].Inputs[0]);
        Assert.Equal("Activate", Assert.IsType<NameExpressionSyntax>(firstCall.Target).Name);
        Assert.NotNull(verify.Assertions[0].Expected!.EqualityValue);
        Assert.NotNull(verify.Assertions[1].Expected!.RejectsValue);
    }

    [Fact]
    public void TransitionVerifyBlock_MultipleBlocks_AllParsed()
    {
        var module = Parse("""
            module Test.TransitionVerify

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active
                }

                verify "happy path" {
                  Activate(Order.Pending) is { Status: Status.Active }
                }
                verify "rejection path" {
                  Activate(Order.Running) rejects "Invalid state transition"
                }
              }
            }
            """);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().Single();
        Assert.Equal(2, shape.Transitions!.VerifyBlocks.Count);
        Assert.Single(shape.Transitions.Entries);
        Assert.NotNull(shape.Transitions.VerifyBlocks[0].Assertions[0].Expected!.PatternItems);
    }

    [Fact]
    public void ForbiddenTransition_FlatLocation_StartsAtForbiddenKeyword()
    {
        var module = Parse("""
            module Test.Never

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                never Active => Draft
              }
            }
            """);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().Single();
        var claim = shape.Transitions!.Never[0];
        Assert.Equal(11, claim.Location.Line);
        Assert.Equal(5, claim.Location.Column);
    }

    [Fact]
    public void ForbiddenBlock_Parses()
    {
        var module = Parse("""
            module Test.Never

            union Status {
              Draft
              Active
              Shipped
              Cancelled
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active
                }
                never Shipped => Draft because "Audit trail violation"
                never Cancelled => Active because "Cannot reactivate cancelled"
              }
            }
            """);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().Single();
        Assert.NotNull(shape.Transitions);
        Assert.Equal(2, shape.Transitions.Never.Count);
        Assert.Equal("Shipped", shape.Transitions.Never[0].SourceVariants[0]);
        Assert.Equal("Draft", shape.Transitions.Never[0].TargetVariant);
        Assert.Equal("Audit trail violation", shape.Transitions.Never[0].Because);
        Assert.Equal("Cancelled", shape.Transitions.Never[1].SourceVariants[0]);
        Assert.Equal("Active", shape.Transitions.Never[1].TargetVariant);
        Assert.Equal("Cannot reactivate cancelled", shape.Transitions.Never[1].Because);
    }

    [Fact]
    public void ForbiddenBlock_MultipleSources_Parses()
    {
        var module = Parse("""
            module Test.Never

            union Status {
              Draft
              Active
              Shipped
              Cancelled
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active
                }
                never [Shipped, Cancelled] => Draft because "Terminal states"
              }
            }
            """);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().Single();
        Assert.Single(shape.Transitions!.Never);
        var claim = shape.Transitions.Never[0];
        Assert.Equal(2, claim.SourceVariants.Count);
        Assert.Contains("Shipped", claim.SourceVariants);
        Assert.Contains("Cancelled", claim.SourceVariants);
        Assert.Equal("Draft", claim.TargetVariant);
    }

    [Fact]
    public void ForbiddenBlock_AndFlat_Mixed_Parses()
    {
        var module = Parse("""
            module Test.Never

            union Status {
              Draft
              Active
              Shipped
              Cancelled
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active
                }
                never Shipped => Draft because "No revert"
                never Cancelled => Active because "Dead order"
              }
            }
            """);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().Single();
        Assert.Equal(2, shape.Transitions!.Never.Count);
        Assert.Equal("Shipped", shape.Transitions.Never[0].SourceVariants[0]);
        Assert.Equal("Cancelled", shape.Transitions.Never[1].SourceVariants[0]);
    }

    // -----------------------------------------------------------------------
    // #495: a `with { … }` on a transition arrow is always the transition's
    // own with-clause, regardless of whether it sits on the same line as the
    // target or the next. The two forms must produce one identical AST — the
    // target is the variant, and the update lands in WithUpdates (never folded
    // into the target as an expression `with`-suffix WithExpr).
    // -----------------------------------------------------------------------

    private static TransitionArrowSyntax SingleArrow(string source)
    {
        var module = Parse(source);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().Single();
        var entry = Assert.Single(shape.Transitions!.Entries);
        return Assert.Single(entry.Arrows);
    }

    private const string WithArrowShape = """
        module Test.WithArrow

        union Status {
          Draft
          Submitted
        }

        shape Doc {
          Status: Status
          UpdatedAt: Option<String>
          transitions on Status {
            Submit {
              {ARROW}
            }
          }
        }
        """;

    [Fact]
    public void TransitionArrow_SameLineWith_TargetIsVariant_UpdateInWithUpdates()
    {
        var arrow = SingleArrow(
            WithArrowShape.Replace("{ARROW}", """Draft => Submitted with { UpdatedAt: Some("x") }""", StringComparison.Ordinal));

        var target = Assert.IsType<NameExpressionSyntax>(arrow.TargetVariant);
        Assert.Equal("Submitted", target.Name);
        var update = Assert.Single(arrow.WithUpdates);
        Assert.Equal(["UpdatedAt"], update.Path);
    }

    [Fact]
    public void TransitionArrow_NextLineWith_ProducesIdenticalAst_ToSameLine()
    {
        var sameLine = SingleArrow(
            WithArrowShape.Replace("{ARROW}", """Draft => Submitted with { UpdatedAt: Some("x") }""", StringComparison.Ordinal));
        var nextLine = SingleArrow(
            WithArrowShape.Replace("{ARROW}", "Draft => Submitted\n        with { UpdatedAt: Some(\"x\") }", StringComparison.Ordinal));

        // The line break must not change the AST shape (#495): both are an
        // IdentifierExpr target with exactly one with-update, never a WithExpr.
        Assert.IsType<NameExpressionSyntax>(sameLine.TargetVariant);
        Assert.IsType<NameExpressionSyntax>(nextLine.TargetVariant);
        Assert.Equal(
            ((NameExpressionSyntax)sameLine.TargetVariant!).Name,
            ((NameExpressionSyntax)nextLine.TargetVariant!).Name);
        Assert.Single(sameLine.WithUpdates);
        Assert.Single(nextLine.WithUpdates);
        Assert.Equal(
            sameLine.WithUpdates[0].Path,
            nextLine.WithUpdates[0].Path);
    }

    [Fact]
    public void TransitionArrow_KeepsAnUpdateInsideTheRejectionPayload()
    {
        const string arrowText = "Draft => Submitted check ok rejects E.Bad(doc with { N: 1 }) with { UpdatedAt: None }";
        var arrow = SingleArrow(WithArrowShape.Replace("{ARROW}", arrowText, StringComparison.Ordinal));
        var error = Assert.IsType<CallExpressionSyntax>(Assert.Single(arrow.Checks).RejectsExpr);
        var payload = Assert.IsType<WithExpressionSyntax>(Assert.Single(error.Arguments));
        Assert.Equal(["N"], Assert.IsType<FieldAssignmentSyntax>(Assert.Single(payload.Assignments)).Path);
        Assert.Equal(["UpdatedAt"], Assert.Single(arrow.WithUpdates).Path);
    }

    [Fact]
    public void TransitionArrow_PayloadCarryingTarget_SameLineWith_TargetIsCall()
    {
        var arrow = SingleArrow("""
            module Test.WithArrow

            union Status {
              Draft
              Cancelled(Reason: String)
            }

            shape Doc {
              Status: Status
              UpdatedAt: Option<String>
              transitions on Status {
                Cancel(reason: String) {
                  Draft => Cancelled(reason) with { UpdatedAt: Some("x") }
                }
              }
            }
            """);

        // A payload-carrying target parses as a CallExpr, and the with-update is
        // still the transition's clause — not swallowed into the target.
        var call = Assert.IsType<CallExpressionSyntax>(arrow.TargetVariant);
        Assert.Equal("Cancelled", Assert.IsType<NameExpressionSyntax>(call.Target).Name);
        Assert.Single(arrow.WithUpdates);
    }

    // -----------------------------------------------------------------------
    // v0.4: Fulfills on functions and transitions
    // -----------------------------------------------------------------------

    [Fact]
    public void FulfillsOnFunction_Parses()
    {
        var module = Parse("""
            module Test.Fulfills

            pure Double(n: Integer): Integer
              fulfills("SPEC-101")
            {
              return n + n

              verify "Basic" {
                (2) == 4
              }
            }
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.Single(func.Fulfills);
        Assert.Equal("SPEC-101", func.Fulfills[0]);
    }

    [Fact]
    public void FulfillsMultipleRefs_Parses()
    {
        var module = Parse("""
            module Test.Fulfills

            pure Double(n: Integer): Integer
              fulfills("SPEC-101", "GH-42")
            {
              return n + n

              verify "Basic" {
                (2) == 4
              }
            }
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.Equal(2, func.Fulfills.Count);
        Assert.Equal("SPEC-101", func.Fulfills[0]);
        Assert.Equal("GH-42", func.Fulfills[1]);
    }

    [Fact]
    public void FulfillsOnFunctionVerifyHeader_Parses()
    {
        var module = Parse("""
            module Test.Fulfills

            pure Double(n: Integer): Integer
            {
              return n + n

              verify "Basic" fulfills("SPEC-104-B", "GH-123") {
                (2) == 4
              }
            }
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        var verify = Assert.Single(func.VerifyBlocks);
        Assert.Equal("Basic", verify.Name);
        Assert.Equal(["SPEC-104-B", "GH-123"], verify.Fulfills);
        Assert.Single(verify.Assertions);
    }

    [Fact]
    public void FulfillsOnTransitionVerifyHeader_Parses()
    {
        var module = Parse("""
            module Test.Fulfills

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active
                }

                verify "activation rules" fulfills("JIRA-42") {
                  Activate(Order.Pending) == Order.Pending with { Status: Status.Active }
                }
              }
            }
            """);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().Single();
        var verify = Assert.Single(shape.Transitions!.VerifyBlocks);
        Assert.Equal("activation rules", verify.Name);
        Assert.Equal(["JIRA-42"], verify.Fulfills);
        Assert.Single(verify.Assertions);
    }

    [Fact]
    public void FulfillsOnProjectionVerifyHeader_Parses()
    {
        var module = Parse("""
            module Test.Fulfills

            projection Dashboard handles OrderEvent {
              init {
                Count: 0
              }

              when OrderSubmitted(evt) {
                return state with { Count: state.Count + 1 }
              }

              verify "counts submissions" fulfills("REQ-9") {
                [ OrderEvent.OrderSubmitted { Id: 1 } ] is { Count: 1 }
              }
            }
            """);
        var decl = module.Declarations.OfType<ProjectionDeclarationSyntax>().Single();
        var verify = Assert.Single(decl.VerifyBlocks);
        Assert.Equal("counts submissions", verify.Name);
        Assert.Equal(["REQ-9"], verify.Fulfills);
        Assert.Single(verify.Assertions);
    }

    [Fact]
    public void VerifyHeaderWithoutFulfills_HasNoReferences()
    {
        var module = Parse("""
            module Test.Fulfills

            pure Double(n: Integer): Integer
            {
              return n + n

              verify "Basic" {
                (2) == 4
              }
            }
            """);
        var verify = Assert.Single(module.Declarations.OfType<FunctionDeclarationSyntax>().Single().VerifyBlocks);
        Assert.Empty(verify.Fulfills);
    }

    [Fact]
    public void FulfillsOnTransition_Parses()
    {
        var module = Parse("""
            module Test.Fulfills

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active fulfills("JIRA-42")
                }
              }
            }
            """);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().Single();
        var arrow = shape.Transitions!.Entries[0].Arrows[0];
        Assert.Single(arrow.Fulfills);
        Assert.Equal("JIRA-42", arrow.Fulfills[0]);
    }

    [Fact]
    public void FulfillsOnTransition_MultipleFulfills_Parses()
    {
        var module = Parse("""
            module Test.MultiFulfills

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active fulfills("JIRA-42", "REQ-01")
                }
              }
            }
            """);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().Single();
        var arrow = shape.Transitions!.Entries[0].Arrows[0];
        Assert.Equal(2, arrow.Fulfills.Count);
        Assert.Equal("JIRA-42", arrow.Fulfills[0]);
        Assert.Equal("REQ-01", arrow.Fulfills[1]);
    }

    // -----------------------------------------------------------------------
    // Function-level check clauses
    // -----------------------------------------------------------------------

    [Fact]
    public void FunctionCheckClause_SingleCheck_ParsesAndAttachesToFunction()
    {
        var module = Parse("""
            module Test.Checks

            error OrderError {
              TooManyItems(Actual: Integer, Max: Integer)
            }

            pure AddItem(order: String, item: String): String
              rejects OrderError
              check order.Length < 10
                rejects OrderError.TooManyItems(order.Length + 1, 10)
            {
              return order
            }
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.Single(func.Checks);
        Assert.IsType<BinaryExpressionSyntax>(func.Checks[0].Condition);
        Assert.IsType<CallExpressionSyntax>(func.Checks[0].RejectsExpr);
        Assert.Null(func.Checks[0].Because);
    }

    [Fact]
    public void FunctionCheckClause_WithBecause_ParsesBecause()
    {
        var module = Parse("""
            module Test.Checks

            error OrderError {
              TooManyItems(Actual: Integer, Max: Integer)
            }

            pure AddItem(order: String, item: String): String
              rejects OrderError
              check order.Length < 10
                rejects OrderError.TooManyItems(order.Length + 1, 10)
                because "Orders are capped at 10 line items"
            {
              return order
            }
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.Single(func.Checks);
        Assert.Equal("Orders are capped at 10 line items", func.Checks[0].Because);
    }

    [Fact]
    public void FunctionCheckClause_MultipleChecks_AllParsed()
    {
        var module = Parse("""
            module Test.Checks

            error CalcError {
              InvalidInput
              Overflow
            }

            pure Compute(a: Integer, b: Integer): Integer
              rejects CalcError
              check a >= 0
                rejects CalcError.InvalidInput
              check b >= 0
                rejects CalcError.InvalidInput
            {
              return a + b
            }
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.Equal(2, func.Checks.Count);
    }

    [Fact]
    public void FunctionCheckClause_MixedWithVerify_BothParsed()
    {
        var module = Parse("""
            module Test.Checks

            error OrderError {
              TooManyItems(Actual: Integer, Max: Integer)
            }

            pure AddItem(order: String, item: String): String
              rejects OrderError
              check order.Length < 10
                rejects OrderError.TooManyItems(order.Length + 1, 10)
            {
              return order

              verify "Happy path" {
                ("x", "y") == "x"
              }
            }
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.Single(func.Checks);
        Assert.Single(func.VerifyBlocks);
    }

    [Fact]
    public void FunctionWithoutCheckClause_HasEmptyChecks()
    {
        var module = Parse("""
            module Test.Checks

            pure Add(a: Integer, b: Integer): Integer {
              return a + b
            }
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.Empty(func.Checks);
    }

    // -----------------------------------------------------------------------
    // Optional check labels (#210) — a leading string literal between `check`
    // and the condition, on all four check surfaces.
    // -----------------------------------------------------------------------

    [Fact]
    public void CheckLabel_OnTypeAlias_ParsesLabelAndKeepsConditionAndRejects()
    {
        var module = Parse("""
            module Test.Labels

            type Age: Integer
              check "at-least-18" value >= 18 rejects InvalidAge
            """);
        var alias = module.Declarations.OfType<TypeAliasDeclarationSyntax>().Single();
        var check = Assert.Single(alias.Checks);
        Assert.Equal("at-least-18", check.Label);
        Assert.IsType<BinaryExpressionSyntax>(check.Condition);
        Assert.IsType<NameExpressionSyntax>(check.RejectsExpr);
        Assert.Null(check.Because);
    }

    [Fact]
    public void CheckLabel_OnShape_ParsesLabel()
    {
        var module = Parse("""
            module Test.Labels

            shape Order {
              Items: List
              check "non-empty" Items.Length > 0 rejects EmptyOrder
            }
            """);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().Single();
        var check = Assert.Single(shape.Checks);
        Assert.Equal("non-empty", check.Label);
    }

    [Fact]
    public void CheckLabel_OnFunctionPrecondition_ParsesLabelAndBecause()
    {
        var module = Parse("""
            module Test.Labels

            error OrderError {
              TooManyItems(Actual: Integer, Max: Integer)
            }

            pure AddItem(order: String, item: String): String
              rejects OrderError
              check "within-cap" order.Length < 10
                rejects OrderError.TooManyItems(order.Length + 1, 10)
                because "Orders are capped at 10 line items"
            {
              return order
            }
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        var check = Assert.Single(func.Checks);
        Assert.Equal("within-cap", check.Label);
        Assert.Equal("Orders are capped at 10 line items", check.Because);
    }

    [Fact]
    public void CheckLabel_OnTransitionArrow_ParsesLabel()
    {
        var module = Parse("""
            module Test.Labels

            shape Doc {
              State: DocState
              transitions on State {
                Submit(user: User) {
                  Draft => Submitted
                    check "active-user" user.IsActive rejects OrderError.Unauthorized
                }
              }
            }
            """);
        var shape = module.Declarations.OfType<ShapeDeclarationSyntax>().Single();
        var arrow = shape.Transitions!.Entries.Single().Arrows.Single();
        var check = Assert.Single(arrow.Checks);
        Assert.Equal("active-user", check.Label);
    }

    [Fact]
    public void CheckWithoutLabel_HasNullLabel()
    {
        var module = Parse("""
            module Test.Labels

            type Age: Integer
              check value >= 18 rejects InvalidAge
            """);
        var alias = module.Declarations.OfType<TypeAliasDeclarationSyntax>().Single();
        Assert.Null(Assert.Single(alias.Checks).Label);
    }

    [Fact]
    public void CheckLabel_SnakeCase_ParsesLabel()
    {
        var module = Parse("""
            module Test.Labels

            type Age: Integer
              check "at_least_18" value >= 18 rejects InvalidAge
            """);
        var alias = module.Declarations.OfType<TypeAliasDeclarationSyntax>().Single();
        Assert.Equal("at_least_18", Assert.Single(alias.Checks).Label);
    }

    // A `check` condition can itself begin with a string literal (string-vs-field
    // comparison, or an intrinsic on a string). Such a leading string is the
    // start of the condition, NOT a label — the label rule only fires when the
    // token after the string cannot continue an expression.

    [Fact]
    public void CheckCondition_StringEquality_IsNotAlabel()
    {
        var module = Parse("""
            module Test.Labels

            pure Ship(Country: String): String
              rejects OrderError
              check "US" == Country rejects OrderError.BadCountry
            {
              return Country
            }
            """);
        var check = Assert.Single(module.Declarations.OfType<FunctionDeclarationSyntax>().Single().Checks);
        Assert.Null(check.Label);
        var cond = Assert.IsType<BinaryExpressionSyntax>(check.Condition);
        Assert.Equal("==", cond.Operator);
    }

    [Fact]
    public void CheckCondition_StringIntrinsic_IsNotAlabel()
    {
        var module = Parse("""
            module Test.Labels

            type Code: String
              check "x".Length > 0 rejects InvalidCode
            """);
        var check = Assert.Single(module.Declarations.OfType<TypeAliasDeclarationSyntax>().Single().Checks);
        Assert.Null(check.Label);
        var cond = Assert.IsType<BinaryExpressionSyntax>(check.Condition);
        Assert.Equal(">", cond.Operator);
    }

    [Fact]
    public void CheckCondition_StringMemberCall_IsNotAlabel()
    {
        var module = Parse("""
            module Test.Labels

            type Code: String
              check "x".contains(value) rejects InvalidCode
            """);
        var check = Assert.Single(module.Declarations.OfType<TypeAliasDeclarationSyntax>().Single().Checks);
        Assert.Null(check.Label);
    }

    [Fact]
    public void CheckLabel_ParenthesizedCondition_KeepsTheLabel()
    {
        var module = Parse("""
            module Test.Labels

            type Age: Integer
              check "at-least-18" (value >= 18) rejects InvalidAge
            """);
        var check = Assert.Single(module.Declarations.OfType<TypeAliasDeclarationSyntax>().Single().Checks);
        Assert.Equal("at-least-18", check.Label);
        var condition = Assert.IsType<BinaryExpressionSyntax>(check.Condition);
        Assert.Equal(">=", condition.Operator);
        Assert.Equal("value", Assert.IsType<NameExpressionSyntax>(condition.Left).Name);
    }

    [Theory]
    [InlineData("(value >= 18)")]
    [InlineData("(value >= 18) && (value < 130)")]
    [InlineData("(value + 1) > 19")]
    [InlineData("(value).Length > 0")]
    public void CheckLabel_ParenthesizedCondition_KeepsTheLabelInEveryShape(string condition)
    {
        var module = Parse($"""
            module Test.Labels

            type Age: Integer
              check "bounded" {condition} rejects InvalidAge
            """);
        var check = Assert.Single(module.Declarations.OfType<TypeAliasDeclarationSyntax>().Single().Checks);
        Assert.Equal("bounded", check.Label);
        Assert.IsType<BinaryExpressionSyntax>(check.Condition);
    }

    [Fact]
    public void CheckCondition_StringIndex_IsNotAlabel()
    {
        var module = Parse("""
            module Test.Labels

            type Code: String
              check "ABC"[0] == value rejects InvalidCode
            """);
        var check = Assert.Single(module.Declarations.OfType<TypeAliasDeclarationSyntax>().Single().Checks);
        Assert.Null(check.Label);
        var condition = Assert.IsType<BinaryExpressionSyntax>(check.Condition);
        Assert.IsType<IndexExpressionSyntax>(condition.Left);
    }

    [Fact]
    public void CheckLabel_ParenthesizedConditionOnAFunction_KeepsTheLabel()
    {
        var module = Parse("""
            module Test.Labels

            error OrderError {
              TooLong
            }

            pure Trim(order: String): String
              rejects OrderError
              check "within-cap" (order.Length < 10) rejects OrderError.TooLong
            {
              return order
            }
            """);
        var check = Assert.Single(module.Declarations.OfType<FunctionDeclarationSyntax>().Single().Checks);
        Assert.Equal("within-cap", check.Label);
        Assert.IsType<BinaryExpressionSyntax>(check.Condition);
    }
}
