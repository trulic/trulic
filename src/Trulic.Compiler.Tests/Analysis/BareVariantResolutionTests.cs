using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The resolution a bare variant value takes from its slot (#1116), read
/// through <see cref="TypeChecker.BareVariantValues"/> — the answer the code-gen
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
        return TypeChecker.BareVariantValues(module, [module], moduleLookup: null, calleeEmits: null);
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
        Assert.Empty(Errors(source));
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

    [Fact]
    public void TheRefusal_IsNonOverridable()
    {
        Assert.False(Trulic.Compiler.Config.ConfigSeverityPolicy
            .ConfigSeverityPolicyFunctions.IsOverridable(2, DiagnosticCodes.BareVariantValueWithoutUnion));
        Assert.StartsWith("TRULIC2", DiagnosticCodes.BareVariantValueWithoutUnion, StringComparison.Ordinal);
    }
}
