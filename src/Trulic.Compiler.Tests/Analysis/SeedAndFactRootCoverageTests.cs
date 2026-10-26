using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A record seed (<c>init { … }</c>) and a fact's arrows (#744) lower code as
/// a command's arrows do, so every rule that reads a command's arrows reads
/// them too (Codex P2 on #1269 at c9e44713). A rule that walks its own roots
/// instead of the shared enumerator missed both: a seed or a fact that
/// builds a variant with a field it does not declare passed, and the emitter
/// dropped the field. Each case below is one rule, at the seed and at a
/// fact's arrow, on a whole record and on a union's own block.
/// </summary>
public class SeedAndFactRootCoverageTests
{
    private static List<Diagnostic> Errors(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)];

    private const string Pairs = """
        module Test.Roots

        union Pair {
          Both(Left: Integer, Right: Integer)
          One(Value: Integer)
          Neither
        }

        union Ev {
          Seen(By: Integer)
        }

        """;

    private static string Tally(string seed, string fact) => Pairs + $$"""
        shape Tally {
          Value: Pair
          Count: Integer

          transitions {
            init { {{seed}}, Count: 0 }
            handles Ev {
              Seen(evt): _ => with { {{fact}}, Count: Count + evt.By }
            }

            verify "seen" {
              [Ev.Seen(1)] is { Count: 1 }
            }
          }
        }
        """;

    private const string Good = "Value: Pair.Both { Left: 1, Right: 2 }";

    /// <summary>A construction names exactly the variant's fields
    /// (TRULIC2070), positional only below two fields (TRULIC2067), with
    /// the variant's count (TRULIC2071), in a seed and in a fact.</summary>
    [Theory]
    [InlineData("Value: Pair.Both { Left: 1, Right: 2, Extra: 3 }", DiagnosticCodes.InvalidVariantConstructionField)]
    [InlineData("Value: Pair.Both(1, 2)", DiagnosticCodes.PositionalVariantConstruction)]
    [InlineData("Value: Pair.One(1, 2)", DiagnosticCodes.PositionalVariantArity)]
    public void AVariantBuiltInASeedOrAFact_IsCheckedAsAnyConstruction(string value, string code)
    {
        Assert.Equal([], Errors(Tally(Good, Good)).Select(d => $"{d.Code} {d.Message}"));

        var seed = Assert.Single(Errors(Tally(value, Good)));
        Assert.Equal(code, seed.Code);
        Assert.Equal(17, seed.Location.Line);

        var fact = Assert.Single(Errors(Tally(Good, value)));
        Assert.Equal(code, fact.Code);
        Assert.Equal(19, fact.Location.Line);
    }

    /// <summary>A fact's target payload, guard and check build variants as a
    /// command's do, on a union's own block.</summary>
    [Fact]
    public void AVariantBuiltInAFactsTargetGuardOrCheck_IsChecked()
    {
        var errors = Errors("""
            module Test.UnionRoots

            error Refused {
              Nope(Left: Integer, Right: Integer)
            }

            union Ev {
              Seen(By: Integer)
            }

            union Box {
              Empty
              Held(Left: Integer, Right: Integer)

              transitions {
                init Empty
                handles Ev rejects Refused {
                  Seen(evt) {
                    Empty => Held { Left: evt.By, Right: 0, Extra: 1 } when Box.Held { Left: 1, Right: 2, Odd: 3 } != Box.Empty
                      check evt.By > 0 rejects Refused.Nope { Left: evt.By, Right: 0, Stray: 2 }
                    _ => unchanged
                  }
                }

                verify "seen" {
                  [Ev.Seen(1)] == Box.Held { Left: 1, Right: 0 }
                  [Ev.Seen(0)] rejects Refused.Nope
                }
              }
            }
            """);

        Assert.Equal(
            [
                (DiagnosticCodes.InvalidVariantConstructionField, "Extra"),
                (DiagnosticCodes.InvalidVariantConstructionField, "Odd"),
                (DiagnosticCodes.InvalidVariantConstructionField, "Stray"),
            ],
            errors
                .Where(d => d.Code == DiagnosticCodes.InvalidVariantConstructionField)
                .Select(d => (d.Code, new[] { "Extra", "Odd", "Stray" }.Single(name => d.Message.Contains($"'{name}'", StringComparison.Ordinal))))
                .OrderBy(pair => pair.Item2, StringComparer.Ordinal));
    }

    /// <summary>`it` is a function row's subject only (TRULIC2069): a seed and a
    /// fact have none.</summary>
    [Fact]
    public void TheSubjectKeyword_InASeedOrAFact_IsRefused()
    {
        var seed = Errors(Tally(Good, Good).Replace("Count: 0 }", "Count: it }", StringComparison.Ordinal));
        Assert.Contains(seed, d => d.Code == DiagnosticCodes.SubjectKeywordOutsideVerify && d.Location.Line == 17);

        var fact = Errors(Tally(Good, Good).Replace("Count: Count + evt.By", "Count: it", StringComparison.Ordinal));
        Assert.Contains(fact, d => d.Code == DiagnosticCodes.SubjectKeywordOutsideVerify && d.Location.Line == 19);
    }

    /// <summary>A fact's check labels share the block's one label scope with
    /// the commands' (TRULIC2074), and each must be a label (TRULIC2075).</summary>
    [Fact]
    public void AFactsCheckLabels_AreCheckedInTheBlocksLabelScope()
    {
        static string Ledger(string factLabel) => $$"""
            module Test.Labels

            error LedgerError {
              Overdrawn
            }

            union Ev {
              Withdrawn(Amount: Integer)
            }

            shape Ledger {
              Balance: Integer

              transitions {
                init { Balance: 0 }
                Deposit(amount: Integer) {
                  _ => with { Balance: Balance + amount }
                    check "positive" amount > 0 rejects LedgerError.Overdrawn
                }
                handles Ev rejects LedgerError {
                  Withdrawn(evt): _ => with { Balance: Balance - evt.Amount }
                    check "{{factLabel}}" evt.Amount <= Balance rejects LedgerError.Overdrawn
                }

                verify "ledger" {
                  Deposit(Ledger { Balance: 0 }, 2) is { Balance: 2 }
                  Deposit(Ledger { Balance: 0 }, 0) rejects LedgerError.Overdrawn
                  [Ev.Withdrawn(0)] is { Balance: 0 }
                  [Ev.Withdrawn(1)] rejects LedgerError.Overdrawn
                }
              }
            }
            """;

        Assert.Equal([], Errors(Ledger("covered")).Select(d => $"{d.Code} {d.Message}"));
        Assert.Equal(
            [DiagnosticCodes.DuplicateCheckLabel, DiagnosticCodes.DuplicateCheckLabel],
            Errors(Ledger("positive")).Select(d => d.Code));
        Assert.Equal(
            [DiagnosticCodes.InvalidCheckLabelFormat],
            Errors(Ledger("1 bad")).Select(d => d.Code));
    }

    /// <summary>A division into an Integer field rounds explicitly
    /// (TRULIC2076), in a seed and in a fact's <c>with</c>.</summary>
    [Fact]
    public void ADivisionIntoAnIntegerField_InASeedOrAFact_MustRound()
    {
        var seed = Assert.Single(Errors(Tally(Good, Good).Replace("Count: 0 }", "Count: 7 / 2 }", StringComparison.Ordinal)));
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, seed.Code);
        Assert.Equal(17, seed.Location.Line);

        var fact = Assert.Single(Errors(Tally(Good, Good).Replace("Count: Count + evt.By", "Count: Count / 2", StringComparison.Ordinal)));
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, fact.Code);
        Assert.Equal(19, fact.Location.Line);
    }

    /// <summary>`==` on a trait-typed operand is refused (TRULIC2079) in a
    /// seed, as it is in a fact.</summary>
    [Fact]
    public void EqualityOnATraitValue_InASeed_IsRefused()
    {
        var errors = Errors("""
            module Test.TraitSeed

            trait Named {
              Name: String
            }

            shape Person : Named {
              Name: String
            }

            pure Anyone(): Named
            {
              return Person { Name: "a" };
            }

            union Ev {
              Seen
            }

            shape Tally {
              Same: Boolean

              transitions {
                init { Same: Anyone() == Anyone() }
                handles Ev {
                  Seen: _ => unchanged
                }
              }
            }
            """);

        var error = Assert.Single(errors, d => d.Code == DiagnosticCodes.TraitOperandEquality);
        Assert.Equal(24, error.Location.Line);
    }

    /// <summary>The names an entity's checks and transitions bind, which LSP
    /// rename reads to tell a field's bare read from a binding that shadows
    /// it, include a fact's binding and the names its arrows bind.</summary>
    [Fact]
    public void AnEntitysBindingNames_IncludeAFactsBindingAndItsArrowsBinders()
    {
        var module = TrulicParser.Parse("""
            module Test.EntityFacts

            union Ev {
              Renamed(Name: Option<String>)
            }

            entity Customer {
              CustomerId: Uuid
              Name: String

              transitions {
                init { CustomerId: Uuid.Empty, Name: "" }
                handles Ev {
                  Renamed(evt): _ => with { Name: match evt.Name { Some(other) => other, None => Name } }
                }
              }
            }
            """);
        var entity = module.Declarations.OfType<EntityDecl>().Single();

        var names = EntityIdentityAnalyzer.CollectCheckAndTransitionBindingNames(entity);

        Assert.Contains("evt", names);
        Assert.Contains("other", names);
    }
}
