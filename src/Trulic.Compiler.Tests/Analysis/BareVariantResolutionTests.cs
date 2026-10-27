using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The resolution a bare variant value takes from its slot (#1116), read
/// through <see cref="BareVariants.Resolve"/> (the typing pass) — the answer the code-gen
/// rewrite qualifies and the LSP graph references. The emitted programs run in
/// <c>BareVariantValueTests</c> (E2E); this class pins which names the answer
/// covers.
/// </summary>
public class BareVariantResolutionTests
{
    private const string Header = """
        module Test.Resolve

        union Holder {
          Holds(Slot: Integer)
          Nothing
        }

        union Other {
          Nothing
          Kept(Count: Integer)
        }

        """;

    private static IReadOnlyDictionary<SourceLocation, BareVariantValue> Resolve(string source)
    {
        var module = TrulicParser.Parse(source);
        return BareVariants.Resolve(module, [module], moduleLookup: null, calleeEmits: null);
    }

    private static List<Diagnostic> Errors(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();

    [Fact]
    public void EachSpelling_ResolvesToTheUnionOfItsSlot_KeyedByTheNameLocation()
    {
        var source = Header + """
            pure F(n: Integer): Holder {
              return Nothing;
            }

            pure G(n: Integer): Other {
              return Nothing;
            }

            pure H(n: Integer): Holder {
              return if (n == 0) { Holds(n) } else { Holds { Slot: n } };
            }
            """;

        var resolved = Resolve(source)
            .OrderBy(entry => entry.Key.Line).ThenBy(entry => entry.Key.Column)
            .Select(entry => (entry.Key.Line, entry.Key.Column, entry.Value.Variant, entry.Value.Union.Name))
            .ToList();

        Assert.Equal(
            [
                (13, 10, "Nothing", "Holder"),
                (17, 10, "Nothing", "Other"),
                (21, 24, "Holds", "Holder"),
                (21, 42, "Holds", "Holder"),
            ],
            resolved);
        Assert.Empty(Errors(source));
    }

    /// <summary>A value spelled like a variant reads the value, never the
    /// variant. A value name starts lowercase (#1241, D16), so each such
    /// name is also refused at its declaration, once.</summary>
    [Fact]
    public void ANameBoundAtThePosition_IsNotResolved()
    {
        var source = Header + """
            pure F(Nothing: Holder): Holder {
              return Nothing;
            }

            pure G(xs: List<Holder>): List<Holder> {
              return xs.map(Holds => Holds);
            }
            """;

        Assert.Empty(Resolve(source));
        Assert.Equal(
            [DiagnosticCodes.PascalCaseValueName, DiagnosticCodes.PascalCaseValueName],
            Errors(source).Select(d => d.Code));
    }

    [Fact]
    public void AFunctionOfTheSameName_IsTheFunction()
    {
        var source = Header + """
            pure Kept(n: Integer): Integer {
              return n;
            }

            pure F(n: Integer): Integer {
              return Kept(n);
            }
            """;

        Assert.Empty(Resolve(source));
        Assert.Empty(Errors(source));
    }

    /// <summary>The function wins at a slot its namesake variant's union
    /// gives too: the resolution is the typing pass's, and the pass reads a
    /// call head a function names as that function (probe 763, #1241
    /// D15).</summary>
    [Fact]
    public void AFunctionOfTheSameName_IsTheFunction_AtItsVariantsUnionSlot()
    {
        var source = Header + """
            pure Kept(n: Integer): Other {
              return Other.Nothing;
            }

            pure F(n: Integer): Other {
              return Kept(n);
            }
            """;

        Assert.Empty(Resolve(source));
        Assert.Empty(Errors(source));
    }

    /// <summary>With no function of the name, the same call at the same slot
    /// is the variant, and takes the slot's union.</summary>
    [Fact]
    public void WithNoFunctionOfTheName_TheCallAtTheUnionSlot_IsTheVariant()
    {
        var source = Header + """
            pure F(n: Integer): Other {
              return Kept(n);
            }
            """;

        var resolved = Assert.Single(Resolve(source));
        Assert.Equal(("Kept", "Other"), (resolved.Value.Variant, resolved.Value.Union.Name));
        Assert.Empty(Errors(source));
    }

    [Fact]
    public void AModuleWithNoBareVariantValue_ResolvesNothing()
    {
        var source = Header + """
            pure F(h: Holder): Integer {
              return match h {
                Holds(s) => s
                Nothing => 0
              };
            }
            """;

        Assert.Empty(Resolve(source));
        Assert.Empty(Errors(source));
    }

    /// <summary>
    /// A <c>verify … forall</c> row is a root the bare-variant rule reads, in
    /// the claim's scope: a bare variant there resolves from the row's slot,
    /// and a <c>forall</c> binding of the same name is that binding.
    /// </summary>
    [Theory]
    [InlineData("forall (n)")]
    [InlineData("forall (n) where n >= 0")]
    public void AClaimRow_ResolvesItsBareVariant(string quantifier)
    {
        var source = Header + $$"""
            pure F(n: Integer): Holder
              verify "r" {
                (0) == Holder.Nothing
              }
              verify "always nothing" {{quantifier}} {
                (n) == Nothing
              }
            {
              return Holder.Nothing;
            }
            """;

        var resolved = Resolve(source).Single();
        Assert.Equal((17, 12, "Nothing", "Holder"),
            (resolved.Key.Line, resolved.Key.Column, resolved.Value.Variant, resolved.Value.Union.Name));
    }

    [Fact]
    public void AForallBindingNamedLikeAVariant_IsTheBinding()
    {
        var source = Header + """
            pure F(h: Holder): Holder
              verify "r" {
                (Holder.Nothing) == Holder.Nothing
              }
              verify "p" forall (Nothing: Holder) {
                (Nothing) == Nothing
              }
            {
              return h;
            }
            """;

        Assert.Empty(Resolve(source));
        Assert.DoesNotContain(Errors(source), d => d.Code == DiagnosticCodes.BareVariantValueWithoutUnion);
    }

    [Fact]
    public void AClaimRowWithNoSingleUnion_IsRefused()
    {
        const int column = 41;
        var source = Header + """
            pure F(n: Integer): Holder
              verify "r" {
                (0) == Holder.Nothing
              }
              verify "p" forall (n) where n >= 0 && Nothing != Nothing {
                (n) == Holder.Nothing
              }
            {
              return Holder.Nothing;
            }
            """;

        var refusals = Errors(source).Where(d => d.Code == DiagnosticCodes.BareVariantValueWithoutUnion).ToList();
        Assert.Equal([(16, column), (16, column + 11)], refusals.Select(d => (d.Location.Line, d.Location.Column)).ToArray());
    }

    /// <summary>A refusal on a claim row names the row's kind.</summary>
    [Theory]
    [InlineData("forall (n)")]
    [InlineData("forall (n) where n >= 0")]
    public void AForeignVariantInAClaimRow_NamesTheRowKind(string quantifier)
    {
        var source = Header + $$"""
            pure F(n: Integer): Holder
              verify "r" {
                (0) == Holder.Holds(0)
              }
              verify "never" {{quantifier}} {
                (n) == Kept(1)
              }
            {
              return Holder.Holds(0);
            }
            """;

        var refusal = Assert.Single(Errors(source));
        Assert.Equal(
            "Value 'Kept' is a variant of 'Other', not of 'Holder' — the declared union of the expected "
            + "value of a forall row on function 'F'. The value can never be a 'Holder'; use a variant of "
            + "'Holder'.",
            refusal.Message);
    }

    /// <summary>Two owners that share a name are qualified by module, as an
    /// owner that shares the required union's name is.</summary>
    [Fact]
    public void TwoOwnersSharingAName_AreQualifiedInTheMessage()
    {
        static VariantDomain Union(string module, string name, params string[] variants) =>
            new(name, IsError: false,
                variants.Select(v => new UnionVariant(v, [], null, new SourceLocation(1, 1))).ToList())
            {
                DeclaringModule = module,
            };

        var message = TypeChecker.ForeignVariantMessage(
            "Nothing",
            [Union("P.L1", "Other", "Nothing"), Union("P.L2", "Other", "Nothing")],
            Union("P.A", "Holder", "Holds"),
            "the return type of function 'F'");

        Assert.Equal(
            "Value 'Nothing' is a variant of 'P.L1.Other' and 'P.L2.Other', not of 'Holder' — the declared "
            + "union of the return type of function 'F'. The value can never be a 'Holder'; use a variant of "
            + "'Holder'.",
            message);
    }

    [Fact]
    public void TheRefusal_IsNonOverridable()
    {
        Assert.False(Trulic.Compiler.Config.ConfigSeverityPolicy
            .ConfigSeverityPolicyFunctions.IsOverridable(2, DiagnosticCodes.BareVariantValueWithoutUnion));
        Assert.StartsWith("TRULIC2", DiagnosticCodes.BareVariantValueWithoutUnion, StringComparison.Ordinal);
    }
}
