using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// The trust entries only a build knows (#1047): the forall claims refused or
/// only sampled, and the survivors the mutation baseline accepts (#776).
/// </summary>
public class DocTrustEntriesTests
{
    private static readonly List<ModuleDecl> Modules =
    [
        TrulicParser.Parse("""
            module Test.Claims

            pure Half(amount: Decimal): Decimal
              verify "halves" {
                (4.00) == 2.00
              }
              verify "never grows" forall (amount) where amount >= 0.0 {
                (amount) <= amount
              }
            {
              return amount / 2.0;
            }

            pure Greeting(name: String): String
              verify "greets" {
                ("a") == "Hello, a"
              }
              verify "is never empty" forall (name) {
                (name) != ""
              }
              verify "is never short" forall (name) {
                (name) != "x"
              }
            {
              return "Hello, " + name;
            }

            type Money: Decimal
            """),
    ];

    [Fact]
    public void FromRun_NamesEachRefusedOrSampledClaim_ByItsRow()
    {
        var half = Modules[0].Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Half").ForallBlocks[0].Location;
        var greeting = Modules[0].Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Greeting").ForallBlocks;
        VerificationResult[] results =
        [
            new("forall_Half_0", "c.trulic", half.Line, half.Column, VerificationState.Verified,
                Message: "200 case(s) held" + " (Z3 refused to prove it: Decimal division (ADR-0009))",
                TargetFunction: "Test.Claims.Half", SampledCases: 200),
            new("forall_Greeting_0", "c.trulic", greeting[0].Location.Line, greeting[0].Location.Column, VerificationState.Refused,
                Message: "no sampler for String", TargetFunction: "Test.Claims.Greeting"),
            // Proved: nothing to trust.
            new("forall_Greeting_1", "c.trulic", greeting[1].Location.Line, greeting[1].Location.Column, VerificationState.Verified,
                Message: "proved", TargetFunction: "Test.Claims.Greeting"),
            // A verify row at another location is not a forall claim's.
            new("Greeting_greets", "c.trulic", 1, 1, VerificationState.Refused,
                Message: "not a claim", TargetFunction: "Test.Claims.Greeting"),
        ];

        Assert.Equal(
            [
                new ModuleTrustEntry("Test.Claims", new TrustEntry(
                    TrustKind.Sampled, "Half", "never grows",
                    "held on 200 sampled case(s); Z3 refused to prove it: Decimal division (ADR-0009)")),
                new ModuleTrustEntry("Test.Claims", new TrustEntry(
                    TrustKind.Refused, "Greeting", "is never empty", "no sampler for String")),
            ],
            DocTrustEntries.FromRun(Modules, results));
    }

    [Fact]
    public void AcceptedSurvivors_NamesEachAcceptance_OfADeclarationInTheModules()
    {
        const string baseline = """
            {
              "SchemaVersion": "0.2",
              "Declarations": {
                "Test.Claims.Half": {
                  "Logic": "0000000000000001",
                  "Rows": "0000000000000002",
                  "Accepted": [
                    { "Op": "RelationalSwap", "Edit": ">= -> >", "Occurrence": 1, "Reason": "the boundary is unobservable" },
                    { "Op": "ArithmeticSwap", "Edit": "/ -> *", "Occurrence": 2, "Reason": "x" }
                  ]
                },
                "Test.Claims.Money": {
                  "Logic": "0000000000000003",
                  "Rows": "0000000000000004",
                  "Accepted": [
                    { "Op": "NegationRemoval", "Edit": "not x -> x", "Occurrence": 1, "Reason": "alias check" }
                  ]
                },
                "Test.Claims.Greeting": { "Logic": "0000000000000005", "Rows": "0000000000000006" },
                "Test.Gone.Old": {
                  "Logic": "0000000000000007",
                  "Rows": "0000000000000008",
                  "Accepted": [
                    { "Op": "RelationalSwap", "Edit": "< -> <=", "Occurrence": 1, "Reason": "gone" }
                  ]
                }
              }
            }
            """;

        Assert.Equal(
            [
                new ModuleTrustEntry("Test.Claims", new TrustEntry(
                    TrustKind.AcceptedSurvivor, "Half", "RelationalSwap >= -> > #1", "the boundary is unobservable")),
                new ModuleTrustEntry("Test.Claims", new TrustEntry(
                    TrustKind.AcceptedSurvivor, "Half", "ArithmeticSwap / -> * #2", "x")),
                new ModuleTrustEntry("Test.Claims", new TrustEntry(
                    TrustKind.AcceptedSurvivor, "Money", "NegationRemoval not x -> x #1", "alias check")),
            ],
            DocTrustEntries.AcceptedSurvivors(Modules, baseline));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    public void AMissingOrUnreadableBaseline_HasNoEntries(string? baseline)
    {
        Assert.Empty(DocTrustEntries.AcceptedSurvivors(Modules, baseline));
    }
}
