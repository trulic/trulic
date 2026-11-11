using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A type case in a fact's head and in an arrow's source (#744 with #1241,
/// D8 and D16), spelled each way the grammar gives it: whole
/// (<c>Positive n</c>, <c>Card c</c>, <c>List&lt;Positive&gt; xs</c>) and by
/// its record's field (<c>Card { Number: n }</c>), over a scalar, a record
/// and a list holder, in one module and split over two. Each binds a name of
/// the type the case holds, so the holder's checks hold of it (Codex
/// 4405584912: a whole scalar case lost its type, TRULIC2053). Positional
/// patterns over a type case read as a <c>match</c> arm's do.
/// </summary>
public class TypeCaseBindingTests
{
    private const string Library = """
        type Positive: Integer
          check value > 0 rejects InvalidPositive("must be positive")

        shape Card {
          Number: Positive
        }

        union Ev(Positive, Card, List<Positive>) {
          Tick
        }

        union St(Positive, Card, List<Positive>) {
          Free
        }
        """;

    /// <summary>The case a spelling names, how the fact owes its other
    /// cases, and the expression the arrow divides by.</summary>
    internal static readonly Dictionary<string, (string Case, string Pattern, string Binder, string Holds, string Divisor)> Spellings = new()
    {
        ["scalar whole"] = ("Positive", "Positive n", "n", "Positive", "n"),
        ["record whole"] = ("Card", "Card c", "c", "Card", "c.Number"),
        ["record field"] = ("Card", "Card { Number: n }", "n", "Positive", "n"),
        ["list whole"] = ("List<Positive>", "List<Positive> xs", "xs", "List<Positive>", "xs.Length"),
    };

    private static readonly Dictionary<string, string> Owed = new()
    {
        ["Positive"] = "Positive: _ => unchanged",
        ["Card"] = "Card: _ => unchanged",
        ["List<Positive>"] = "List<Positive> ys: _ => unchanged",
    };

    internal static string App(string spelling, string position, string value)
    {
        var (@case, pattern, _, _, _) = Spellings[spelling];
        if (position == "head")
        {
            var owed = string.Join("\n      ", Owed.Where(o => o.Key != @case).Select(o => o.Value));
            return $$"""
                shape Ledger {
                  Total: Rational

                  transitions {
                    init { Total: 0.0 }
                    Ev {
                      {{pattern}}: _ => with { Total: {{value}} }
                      {{owed}}
                      Tick: _ => unchanged
                    }
                  }
                }
                """;
        }
        return $$"""
            shape Account {
              Status: St
              Total: Rational

              transitions on Status {
                Release: {{pattern}} => Free with { Total: {{value}} }
              }
            }
            """;
    }

    internal static List<ModuleDecl> Modules(string app, bool split) => split
        ?
        [
            TrulicParser.Parse($"module Probe.Lib\n\n{Library}\n"),
            TrulicParser.Parse($"module Probe.App\n\nimport Probe.Lib\n\n{app}\n"),
        ]
        : [TrulicParser.Parse($"module Probe.App\n\n{Library}\n\n{app}\n")];

    private static IReadOnlyList<Diagnostic> Errors(IReadOnlyList<ModuleDecl> modules) =>
        [.. SemanticAnalyzer.Analyze(modules).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error
            && d.Code is not (DiagnosticCodes.MissingHappyPathVerification or DiagnosticCodes.MissingRejectionVerification))];

    public static TheoryData<string, string, bool> Cases()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var spelling in Spellings.Keys)
            foreach (var position in new[] { "head", "source" })
                foreach (var split in new[] { false, true })
                    data.Add(spelling, position, split);
        return data;
    }

    /// <summary>Each spelling analyses clean, and its binder holds the type
    /// the case holds, in the typed table.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void ATypeCaseBinding_HoldsTheTypeItsCaseHolds(string spelling, string position, bool split)
    {
        var (_, _, binder, holds, _) = Spellings[spelling];
        var modules = Modules(App(spelling, position, "1.0"), split);
        Assert.Empty(Errors(modules));

        var app = modules[^1];
        var typed = ModuleAnalysis.Build(app, modules).Typed;
        var host = app.Declarations.OfType<ShapeDecl>().Single(shape => shape.Transitions is not null);
        var pattern = position == "head"
            ? host.Transitions!.Handles.Single().Facts[0].HeadPattern!
            : host.Transitions!.Entries.Single().Arrows.Single().SourcePatterns!.Single();
        var name = Assert.Single(TransitionPatterns.Binders(pattern), b => b.Name == binder);
        Assert.Equal(holds, typed.TypeOf(name)?.Type.Format());
    }

    /// <summary>The holder's checks hold of a name a type case binds: the
    /// scalar case's value, and its record's field, are each a
    /// <c>Positive</c>, so dividing by it needs no guard (Codex
    /// 4405584912 for the whole scalar case; Codex 4405054657 split).</summary>
    [Theory]
    [InlineData("scalar whole", "head", false)]
    [InlineData("scalar whole", "head", true)]
    [InlineData("scalar whole", "source", false)]
    [InlineData("scalar whole", "source", true)]
    [InlineData("record field", "head", false)]
    [InlineData("record field", "head", true)]
    [InlineData("record field", "source", false)]
    [InlineData("record field", "source", true)]
    public void ADivisionByATypeCaseBinder_ReadsItsHoldersChecks(string spelling, string position, bool split)
    {
        var divisor = Spellings[spelling].Divisor;
        Assert.Empty(Errors(Modules(App(spelling, position, $"100 / {divisor}"), split)));
    }

    /// <summary>A positional pattern over a type case reads as a
    /// <c>match</c> arm's does over the same union: a source says what an
    /// arm says. A head is the pre-D16 whole binding it meant (TRULIC2160,
    /// documented with its fix).</summary>
    [Theory]
    [InlineData("Positive(n)")]
    [InlineData("Card(n)")]
    public void APositionalTypeCase_ReadsAsAMatchArmDoes(string pattern)
    {
        var source = Errors(Modules($$"""
            shape Account {
              Status: St
              Total: Integer

              transitions on Status {
                Release: {{pattern}} => Free with { Total: n + 0 }
              }
            }
            """, split: false)).Select(d => d.Code).Distinct().OrderBy(c => c, StringComparer.Ordinal);
        var arm = Errors(Modules($$"""
            pure F(s: St): Integer {
              return match s {
                {{pattern}} => n + 0
                _ => 0
              };
            }
            """, split: false)).Select(d => d.Code).Distinct().OrderBy(c => c, StringComparer.Ordinal);
        Assert.Equal(arm, source);

        var head = Errors(Modules($$"""
            shape Ledger {
              Total: Integer

              transitions {
                init { Total: 0 }
                Ev {
                  {{pattern}}: _ => unchanged
                  Positive: _ => unchanged
                  Card: _ => unchanged
                  List<Positive> ys: _ => unchanged
                  Tick: _ => unchanged
                }
              }
            }
            """, split: false));
        Assert.Contains(head, d => d.Code == DiagnosticCodes.RetiredTransitionSpelling);
    }
}
