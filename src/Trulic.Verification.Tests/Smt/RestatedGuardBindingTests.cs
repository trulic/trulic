using System;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A record check is spelled over the values a landing builds the record
/// from (review N3). A field the landing does not set to a value read here,
/// as a <c>with</c> whose nested path rebuilds it, has no spelling: the check
/// is not restated by a guard that names the field bare, which would read a
/// name of the function, and no remedy spells it so. The arrow path reads
/// such a field by the same rule (<see cref="NestedArrowUpdateProofTests"/>).
/// </summary>
public sealed class RestatedGuardBindingTests
{
    private const string Source = """
        module Rg.Bind

        shape Address {
          City: String
        }

        shape Person {
          Home: Address
          Age: Integer

          check Home.City != "" rejects Homeless
        }

        pure Move(p: Person): Person
          verify "moves" {
            (Person { Home: Address { City: "a" }, Age: 1 }) is { Age: 1 }
          }
        {
          return p with { Home.City: "" };
        }
        """;

    private static (LandingProofGenerator.Owed Landing, CheckedType Record) Landing()
    {
        var module = TrulicParser.Parse(Source);
        // The fixture is a program analysis admits, as the pipeline gates it.
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification);
        var person = module.Declarations.OfType<ShapeDecl>().Single(s => s.Name == "Person");
        var record = CheckedType.OfRecord(person)!;
        var move = module.Declarations.OfType<FunctionDecl>().Single();
        var with = move.Body!.Statements.OfType<ReturnStatement>().Single().Value as WithExpr;
        Assert.NotNull(with);
        return (new LandingProofGenerator.Owed(with!, with!, record, module, record.Checks, InLambda: false, move, 0), record);
    }

    [Fact]
    public void AFieldANestedPathRebuilds_IsNotReadBare()
    {
        var (landing, record) = Landing();
        var bindings = LandingProofGenerator.CheckBindings(record, landing.Value);
        Assert.False(bindings.ContainsKey("Home"));
        // The guard the check would read as, if the field were read bare.
        var holding = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<AstNode>>(StringComparer.Ordinal)
        {
            ["Home.City != \"\""] = [record.Checks[0].Condition],
        };
        Assert.False(LandingProofGenerator.Restates(record, landing.Value, record.Checks[0], holding, (_, _) => true));
    }

    [Fact]
    public void AFieldANestedPathRebuilds_IsNotSpelledBareInTheRemedies()
    {
        var (landing, _) = Landing();
        var remedies = LandingProofGenerator.Remedies(landing);
        Assert.DoesNotContain("Home.City", remedies, StringComparison.Ordinal);
        Assert.StartsWith("Remedies, in order: 1) take the record as a `Person` parameter", remedies, StringComparison.Ordinal);
    }
}
