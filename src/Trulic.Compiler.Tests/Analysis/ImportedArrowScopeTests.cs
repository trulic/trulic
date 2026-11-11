using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The names a fact's head and an arrow's source bind (#744, #1241 D16) are
/// typed by the union the pattern matches, and that union may be one the
/// module imports (Codex 4405054657). Each case is written twice: once split
/// over two modules, once in one, and the analysis reads both the same.
/// </summary>
public class ImportedArrowScopeTests
{
    private const string Positive = """
        type Positive: Integer
          check value > 0 rejects InvalidPositive("must be positive")

        """;

    /// <summary>A fact's head binds an imported case's payload: its alias's
    /// check holds of the binder.</summary>
    private const string FactHeadLibrary = Positive + """
        union Ev {
          Captured(Amount: Positive)
          Tick
        }
        """;

    private const string FactHeadApp = """
        shape Ledger {
          Total: Rational

          transitions {
            init { Total: 0.0 }
            Ev {
              Captured(amount): _ => with { Total: 100 / amount }
              Tick: _ => unchanged
            }
            verify "ledger" {
              [Ev.Captured(4)] is { Total: 25.0 }
            }
          }
        }
        """;

    /// <summary>An arrow's source binds the payload of the governed field's
    /// imported union.</summary>
    private const string SourceLibrary = Positive + """
        union Phase {
          Owing(Amount: Positive)
          Settled
        }
        """;

    private const string SourceApp = """
        shape Account {
          Status: Phase
          Total: Rational

          transitions on Status {
            Settle: Owing(amount) => Settled with { Total: 100 / amount }
          }
        }
        """;

    /// <summary>A later arrow of one fact reads the earlier arrow's guard
    /// through the payload path each binder names, which the imported union
    /// spells.</summary>
    private const string ChainLibrary = """
        union Ev {
          Captured(Amount: Integer)
          Tick
        }
        """;

    private const string ChainApp = """
        shape Ledger {
          Total: Rational

          transitions {
            init { Total: 0.0 }
            Ev {
              Captured(a): _ => unchanged when a == 0
              Captured(b): _ => with { Total: 100 / b }
              Tick: _ => unchanged
            }
            verify "ledger" {
              [Ev.Captured(4)] is { Total: 25.0 }
              [Ev.Captured(0)] is { Total: 0.0 }
            }
          }
        }
        """;

    public static TheoryData<string, bool> Cases()
    {
        var data = new TheoryData<string, bool>();
        foreach (var name in new[] { "fact head", "source", "chain guard" })
        {
            data.Add(name, true);
            data.Add(name, false);
        }
        return data;
    }

    private static (string Library, string App) Case(string name) => name switch
    {
        "fact head" => (FactHeadLibrary, FactHeadApp),
        "source" => (SourceLibrary, SourceApp),
        "chain guard" => (ChainLibrary, ChainApp),
        _ => throw new System.ArgumentOutOfRangeException(nameof(name)),
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void ABinderOfAnImportedUnion_ReadsWhatItsUnionSays(string name, bool split)
    {
        var (library, app) = Case(name);
        IReadOnlyList<Diagnostic> diagnostics = split
            ? SemanticAnalyzer.Analyze([
                TrulicParser.Parse($"module Probe.Lib\n\n{library}\n"),
                TrulicParser.Parse($"module Probe.App\n\nimport Probe.Lib\n\n{app}\n"),
            ]).Diagnostics
            : SemanticAnalyzer.Analyze([TrulicParser.Parse($"module Probe.App\n\n{library}\n\n{app}\n")]).Diagnostics;

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.DivisionByZeroNotGuarded);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error
            && d.Code is not (DiagnosticCodes.MissingHappyPathVerification or DiagnosticCodes.MissingRejectionVerification));
    }

    /// <summary>The enumerator types a fact head's payload binder by the
    /// imported case's field when it is given the module set, and the
    /// alias-typed name is in the root's scope.</summary>
    [Fact]
    public void TheRoots_OverTheModuleSet_TypeAnImportedPayloadBinder()
    {
        var library = TrulicParser.Parse($"module Probe.Lib\n\n{FactHeadLibrary}\n");
        var app = TrulicParser.Parse($"module Probe.App\n\nimport Probe.Lib\n\n{FactHeadApp}\n");

        var root = Assert.Single(
            CodeRootEnumerator.Enumerate(app, [library, app]),
            root => root.Types is { } types && types.ContainsKey("amount"));
        Assert.Equal("Positive", root.Types!["amount"].Name);
        Assert.Equal("Positive", root.Scope["amount"]);
    }
}
