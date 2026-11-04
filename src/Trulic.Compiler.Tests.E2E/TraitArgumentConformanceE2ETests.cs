using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Conformance is declared, not inferred (§3.8.2, #698): a value fills a
/// trait-typed slot only when its type names the trait in its <c>:</c> list.
/// A type that only carries the trait's members is refused at the slot, in a
/// function body and in a verify row alike, because the two emit paths failed
/// independently in the host. Every legal spelling of a trait argument stays
/// quiet and runs, since a false refusal on a legal trait call would be
/// unworkable.
/// </summary>
public class TraitArgumentConformanceE2ETests
{
    private const string Trait = """
        trait Totalled {
          Total: Integer
        }
        """;

    private static void AssertRowsPass(params string[] sources)
    {
        var rows = ListSlotElementGridTests.RunRows(sources, withActual: true);
        var written = sources.Sum(source => System.Text.RegularExpressions.Regex.Count(
            source, "^\\s*verify \"", System.Text.RegularExpressions.RegexOptions.Multiline));
        Assert.True(written > 0, "the cell writes no verify row");
        Assert.Equal(written, rows.Count);
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
    }

    private static IReadOnlyList<Diagnostic> Errors(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)];

    /// <summary>A shape that carries the trait's member but does not declare
    /// the trait is refused at the argument, in a verify row and in a body.</summary>
    [Theory]
    [InlineData("verify row", "Totalled", "(Bill.Ex) is { Total: 5 }", "return t;", 17, 28)]
    [InlineData("body call", "Bill", "(Bill.Ex) is { Total: 5 }", "return EchoTotalled(Bill.Ex);", 19, 23)]
    public void AnUndeclaredShapeAtATraitArgument_IsRefused(
        string position, string probeParameter, string row, string body, int line, int column)
    {
        _ = position;
        var errors = Errors($$"""
            module Test.Undeclared
            {{Trait}}
            shape Bill {
              Total: Integer
              example Ex {
                Total: 5
              }
            }
            pure EchoTotalled(t: Totalled): Totalled
              verify "a row" { (Bill.Ex) is { Total: 5 } }
            {
              return t;
            }
            pure Probe(t: {{probeParameter}}): Totalled
              verify "the position" { {{row}} }
            {
              {{body}}
            }
            """);

        Assert.All(errors, error => Assert.Equal(DiagnosticCodes.TraitConformanceNotDeclared, error.Code));
        Assert.Contains(errors, error => (error.Location.Line, error.Location.Column) == (line, column));
        Assert.Equal(
            "A value of type `Bill` cannot fill the `Totalled` slot required here by parameter 't' of function "
            + "'EchoTotalled': `Bill` does not declare `Totalled`, and matching members do not make it conform. "
            + "Add `: Totalled` to the declaration of `Bill`, or pass a value of a type that declares it.",
            errors[0].Message);
    }

    /// <summary>A shape and an entity that declare the trait fill it at a
    /// verify row and in a body.</summary>
    [Fact]
    public void ADeclaredShapeOrEntity_FillsTheTrait()
    {
        AssertRowsPass($$"""
            module Test.Declared
            {{Trait}}
            shape Bill : Totalled {
              Total: Integer
              example Ex {
                Total: 5
              }
            }
            entity Account : Totalled {
              Id: Integer
              Total: Integer
              example Ex {
                Id: 1
                Total: 7
              }
            }
            pure TotalOf(t: Totalled): Integer
              verify "a shape row" { (Bill.Ex) == 5 }
              verify "an entity row" { (Account.Ex) == 7 }
            {
              return t.Total;
            }
            pure BillTotal(): Integer
              verify "a shape call" { () == 5 }
            {
              return TotalOf(Bill.Ex);
            }
            pure AccountTotal(): Integer
              verify "an entity call" { () == 7 }
            {
              return TotalOf(Account.Ex);
            }
            """);
    }

    /// <summary>A trait-typed value fills a slot of the same trait.</summary>
    [Fact]
    public void ATraitTypedValue_FillsTheSameTrait()
    {
        AssertRowsPass($$"""
            module Test.TraitToTrait
            {{Trait}}
            shape Bill : Totalled {
              Total: Integer
              example Ex {
                Total: 5
              }
            }
            pure TotalOf(t: Totalled): Integer
              verify "a row" { (Bill.Ex) == 5 }
            {
              return t.Total;
            }
            pure Forward(t: Totalled): Integer
              verify "forwarded" { (Bill.Ex) == 5 }
            {
              return TotalOf(t);
            }
            """);
    }

    /// <summary>A trait declared in another module is filled by a type that
    /// declares it there, and refused for one that does not.</summary>
    [Fact]
    public void ACrossModuleTrait_IsJudgedByTheDeclaration()
    {
        const string core = """
            module Test.Core
            trait Totalled {
              Total: Integer
            }
            pure TotalOf(t: Totalled): Integer
              verify "unused" { (Test.Core.Unit.Ex) == 1 }
            {
              return t.Total;
            }
            shape Unit : Totalled {
              Total: Integer
              example Ex {
                Total: 1
              }
            }
            """;
        var declared = InvariantClassifier.ClassifySources([("Core.trulic", core), ("Billing.trulic", """
            module Test.Billing
            import Test.Core { Totalled, TotalOf }
            shape Bill : Totalled {
              Total: Integer
              example Ex {
                Total: 5
              }
            }
            pure BillTotal(): Integer
              verify "a call" { () == 5 }
            {
              return TotalOf(Bill.Ex);
            }
            """)]);
        // Quiet, and the emitted C# compiles: the rows run in the host.
        Assert.Equal("clean", declared.Status);

        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(core), TrulicParser.Parse("""
            module Test.Billing
            import Test.Core { Totalled, TotalOf }
            shape Bill {
              Total: Integer
              example Ex {
                Total: 5
              }
            }
            pure BillTotal(): Integer
              verify "a call" { () == 5 }
            {
              return TotalOf(Bill.Ex);
            }
            """)]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.Equal(DiagnosticCodes.TraitConformanceNotDeclared, Assert.Single(errors).Code);
    }

    /// <summary>An alias over a declaring shape fills the trait, because the
    /// alias's base declares it.</summary>
    [Fact]
    public void AnAliasOverADeclaringShape_FillsTheTrait()
    {
        AssertRowsPass($$"""
            module Test.Alias
            {{Trait}}
            shape Bill : Totalled {
              Total: Integer
              example Ex {
                Total: 5
              }
            }
            type Invoice: Bill
            pure TotalOf(t: Totalled): Integer
              verify "a row" { (Bill.Ex) == 5 }
            {
              return t.Total;
            }
            pure InvoiceTotal(i: Invoice): Integer
              verify "an alias" { (Bill.Ex) == 5 }
            {
              return TotalOf(i);
            }
            """);
    }

    /// <summary>A <c>Some</c> at an <c>Option</c> of a trait is judged at its
    /// payload, as a bare value at the trait is.</summary>
    [Fact]
    public void AnUndeclaredSomePayloadAtAnOptionOfATrait_IsRefused()
    {
        var errors = Errors($$"""
            module Test.OptionTrait
            {{Trait}}
            shape Bill {
              Total: Integer
              example Ex {
                Total: 5
              }
            }
            pure Wrap(b: Bill): Option<Totalled>
              verify "a row" { (Bill.Ex) == None }
            {
              return Some(b);
            }
            """);

        var refusal = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.TraitConformanceNotDeclared, refusal.Code);
    }

    /// <summary>An alias value in a result of an <c>if</c> or a <c>match</c>
    /// at a trait slot unwraps to its base in that result, beside a result
    /// of the base itself.</summary>
    [Fact]
    public void AnAliasResultOfABranchAtATraitSlot_FillsTheTrait()
    {
        AssertRowsPass($$"""
            module Test.AliasBranch
            {{Trait}}
            shape Bill : Totalled {
              Total: Integer
              example Ex {
                Total: 5
              }
            }
            type Invoice: Bill
            pure TotalOf(t: Totalled): Integer
              verify "a row" { (Bill.Ex) == 5 }
            {
              return t.Total;
            }
            pure Either(i: Invoice, b: Bill, c: Boolean): Integer
              verify "the alias" { (Bill.Ex, Bill.Ex, true) == 5 }
              verify "the base" { (Bill.Ex, Bill.Ex, false) == 5 }
            {
              return TotalOf(if (c) { i } else { b });
            }
            pure Both(i: Invoice, j: Invoice, c: Boolean): Integer
              verify "either alias" { (Bill.Ex, Bill.Ex, true) == 5 }
            {
              return TotalOf(match c {
                true => i
                false => j
              });
            }
            """);
    }

    /// <summary>A branching <c>Some</c> payload is judged in each result, and
    /// a payload that builds a list at an <c>Option</c> of a list of the trait
    /// in each element, whichever list builder writes it.</summary>
    [Theory]
    [InlineData("Option<Totalled>", "Some(if (c) { b } else { t })")]
    [InlineData("Option<Totalled>", "Some(match c {\n    true => b\n    false => t\n  })")]
    [InlineData("Option<List<Totalled>>", "Some([b])")]
    [InlineData("Option<List<Totalled>>", "Some(List.Repeat(b, 1))")]
    [InlineData("Option<List<Totalled>>", "Some([t].add(b))")]
    [InlineData("Option<List<Totalled>>", "Some(if (c) { [b] } else { [t] })")]
    [InlineData("Option<Option<List<Totalled>>>", "Some(Some([b]))")]
    [InlineData("Option<List<List<Totalled>>>", "Some([[b]])")]
    [InlineData("Option<List<Option<List<Totalled>>>>", "Some([Some([b])])")]
    public void AnUndeclaredResultOrElementOfASomePayload_IsRefused(string slot, string value)
    {
        var errors = Errors($$"""
            module Test.SomeLeaves
            {{Trait}}
            shape Bill {
              Total: Integer
              example Ex {
                Total: 5
              }
            }
            pure Wrap(b: Bill, t: Totalled, c: Boolean): {{slot}}
              verify "a row" { (Bill.Ex, Bill.Ex, true) == None }
            {
              return {{value}};
            }
            """);

        Assert.Contains(errors, error => error.Code == DiagnosticCodes.TraitConformanceNotDeclared);
    }

    /// <summary>A <c>Some</c> of a list at an <c>Option</c> of a list of the
    /// trait takes the list from the slot, so a declaring shape fills it
    /// beside a trait-typed value, through every list builder and every
    /// <c>Option</c> and list layer.</summary>
    [Fact]
    public void ASomeOfAMixedListAtAnOptionOfAListOfATrait_FillsTheSlot()
    {
        AssertRowsPass($$"""
            module Test.SomeMixed
            {{Trait}}
            shape Bill : Totalled {
              Total: Integer
              example Ex {
                Total: 5
              }
            }
            pure Literal(b: Bill, t: Totalled): Option<List<Totalled>>
              verify "a literal" { (Bill.Ex, Bill.Ex) != None }
            {
              return Some([b, t]);
            }
            pure Added(b: Bill): Option<List<Totalled>>
              verify "an add" { (Bill.Ex) != None }
            {
              return Some([b].add(b));
            }
            pure Nested(b: Bill, t: Totalled): Option<Option<List<Totalled>>>
              verify "a nested literal" { (Bill.Ex, Bill.Ex) != None }
            {
              return Some(Some([b, t]));
            }
            pure Inner(b: Bill, t: Totalled): Option<List<List<Totalled>>>
              verify "an inner literal" { (Bill.Ex, Bill.Ex) != None }
            {
              return Some([[b, t]]);
            }
            pure Repeated(b: Bill): Option<List<Totalled>>
              verify "a repeat" { (Bill.Ex) != None }
            {
              return Some(List.Repeat(b, 2));
            }
            """);
    }

    /// <summary>An enum declares no traits, so the refusal points at a
    /// conforming value rather than at a <c>:</c> list it cannot have.</summary>
    [Fact]
    public void AnEnumAtATraitSlot_IsRefusedWithoutADeclarationEdit()
    {
        var errors = Errors($$"""
            module Test.EnumAtTrait
            {{Trait}}
            enum Tone {
              Warm
              Cold
            }
            pure Take(t: Totalled): Integer
              verify "a row" { (Tone.Warm) == 0 }
            {
              return t.Total;
            }
            """);

        var refusal = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.TraitConformanceNotDeclared, refusal.Code);
        Assert.EndsWith(
            "An enum declares no traits, so pass a value of a type that declares `Totalled`.",
            refusal.Message, StringComparison.Ordinal);
    }

    /// <summary>A recursive alias over an <c>Option</c> is refused as itself,
    /// and the walk that peels <c>Option</c> layers for a list of a trait
    /// ends on it rather than overflowing.</summary>
    [Fact]
    public void ARecursiveOptionAlias_EndsThePayloadWalk()
    {
        var errors = Errors("""
            module Test.Recursive
            type A: Option<A>
            pure Make(): Option<A>
              verify "a row" { () == None }
            {
              return Some(None);
            }
            """);

        Assert.DoesNotContain(errors, error => error.Code == DiagnosticCodes.TraitConformanceNotDeclared);
        Assert.NotEmpty(errors);
    }

    /// <summary>A conformance entry is bound in the module that writes it: a
    /// consumer that declares its own trait of the same name does not change
    /// what an imported shape conforms to.</summary>
    [Fact]
    public void AnImportedShapesConformance_IsReadInItsOwnModule()
    {
        var outcome = InvariantClassifier.ClassifySources([("Core.trulic", """
            module Test.Core
            trait Totalled {
              Total: Integer
            }
            shape Bill : Totalled {
              Total: Integer
              example Ex {
                Total: 5
              }
            }
            pure Take(xs: List<Totalled>): Integer
              verify "a row" { ([Bill.Ex]) == 1 }
            {
              return xs.Length;
            }
            """), ("Consumer.trulic", """
            module Test.Consumer
            import Test.Core { Bill, Take }
            trait Totalled {
              Name: String
            }
            pure One(): Integer
              verify "a call" { () == 1 }
            {
              return Take([Bill.Ex]);
            }
            """)]);

        Assert.Equal("clean", outcome.Status);
    }
}
