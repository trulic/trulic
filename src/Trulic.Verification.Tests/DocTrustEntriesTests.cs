using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Mutation;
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
                Message: "200 case(s) held (Z3 refused to prove it: unsupported input domain)",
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
                    "held on 200 sampled case(s); Z3 refused to prove it: unsupported input domain")),
                new ModuleTrustEntry("Test.Claims", new TrustEntry(
                    TrustKind.Refused, "Greeting", "is never empty", "no sampler for String")),
            ],
            DocTrustEntries.FromRun(Modules, results));
    }

    [Fact]
    public void SampledEquivalences_RetainsTypedProvenanceAndOnlySampledVariants()
    {
        var variants = new[] { DocMutationVerdict.EquivalentProved, DocMutationVerdict.EquivalentBySampling, DocMutationVerdict.Indistinguishable }
            .Select((verdict, index) => new DocMutationVariant("Test.Claims.Half", ["Test.Claims.Half"], "ArithmeticSwap", "/ -> *", index + 1,
                verdict, null, null, "comparison evidence", null, null, null)).ToArray();
        var evidence = new Dictionary<string, MutationRatchet.Entry>
        { ["Test.Claims.Half"] = new("0000000000000000", "0000000000000000", DocMutationCounts.Of(variants), variants) };
        var entries = DocTrustEntries.SampledEquivalences(Modules, evidence);
        Assert.Equal(new ModuleTrustEntry("Test.Claims", new TrustEntry(TrustKind.SampledEquivalence, "Half", "ArithmeticSwap / -> * #2", "comparison evidence")
            { Mutation = variants[1] }), Assert.Single(entries));
    }
}
