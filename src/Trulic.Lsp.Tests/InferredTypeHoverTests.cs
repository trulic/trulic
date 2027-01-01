using Trulic.Compiler.Syntax.Views;
using Trulic.Lsp.Handlers;

namespace Trulic.Lsp.Tests;

/// <summary>
/// The editor shows the type the typing pass gives an expression (#1241, D5):
/// hover over every expression kind, a hint after each <c>let</c> that
/// writes no type, and a greyed annotation the compiler would infer (D10).
/// </summary>
public class InferredTypeHoverTests
{
    private const string Uri = "file:///hover.trulic";
    private const char Marker = '‸';

    /// <summary>One row for each expression kind: a statement with the
    /// cursor at a character the node owns, and the type the hover shows.</summary>
    public static TheoryData<string, string, string> ExpressionKinds() => new()
    {
        { nameof(LiteralExpressionSyntax), "let v = ‸42;", "Integer" },
        { nameof(NameExpressionSyntax), "let v = ‸n;", "Integer" },
        { nameof(QualifiedNameExpressionSyntax), "let v = Status.‸Pending;", "Status" },
        { nameof(BinaryExpressionSyntax), "let v = n ‸+ 1;", "Integer" },
        { nameof(UnaryExpressionSyntax), "let v = ‸-n;", "Integer" },
        { nameof(CallExpressionSyntax), "let v = xs.any‸(x => x.Amount > 0.0);", "Boolean" },
        { nameof(MemberAccessExpressionSyntax), "let v = m‸.Amount;", "Decimal" },
        { nameof(WithExpressionSyntax), "let v = m ‸with { Amount: 2.5 };", "Money" },
        { nameof(MatchExpressionSyntax), "let v = ‸match s {\n    Pending => 1\n    Done => 2\n  };", "Integer" },
        { nameof(TableExpressionSyntax), "let v = ‸match (n, n) {\n    (0, _) => \"zero\"\n    (_, _) => \"some\"\n  };", "String" },
        { nameof(ConstructExpressionSyntax), "let v = Money ‸{ Amount: 1.5, Currency: \"SEK\" };", "Money" },
        { nameof(SomeExpressionSyntax), "let v = ‸Some(n);", "Option<Integer>" },
        { nameof(NoneExpressionSyntax), "let v: Option<Integer> = ‸None;", "Option<Integer>" },
        { nameof(TernaryExpressionSyntax), "let v = n > 0 ‸? 1 : 2;", "Integer" },
        { nameof(SetExpressionSyntax), "let v = Set<Integer> ‸{ n, 2 };", "Set<Integer>" },
        { nameof(ListExpressionSyntax), "let v = ‸[n, 2];", "List<Integer>" },
        { nameof(LambdaExpressionSyntax), "let v = xs.sum(x ‸=> x.Amount);", "(x: Money) => Decimal" },
        { nameof(RoundedExpressionSyntax), "let v = 1.0 / 3.0 ‸rounded HalfUp to 2;", "Rational" },
    };

    /// <summary>The kinds a hover cannot show a type for, each with why.</summary>
    private static readonly Dictionary<string, string> NotHovered = new(StringComparer.Ordinal)
    {
        [nameof(ItExpressionSyntax)] = "`it` names the subject function: its hover is the function's signature",
        [nameof(IndexExpressionSyntax)] = "no value has an index form: the typing pass reports TRULIC2157 at one",
        [nameof(ParenthesizedExpressionSyntax)] = "parentheses unwrap to their inner expression: hover shows the inner expression's type",
    };

    [Theory]
    [MemberData(nameof(ExpressionKinds))]
    public void Hover_OnEachExpressionKind_ShowsItsInferredType(string kind, string statement, string type)
    {
        var (workspace, line, column) = Open(statement);

        var hover = HoverProvider.GetHover(workspace, Uri, line, column);

        Assert.True(hover is not null, $"{kind}: no hover");
        Assert.Equal($"```trulic\n{type}\n```", hover.Markdown);
    }

    /// <summary>Every expression kind the syntax tree has is a row of the grid, or is
    /// named with the reason a hover shows no type for it.</summary>
    [Fact]
    public void TheGrid_CoversEveryExpressionKind()
    {
        var kinds = typeof(ExpressionSyntax).Assembly.GetTypes()
            .Where(type => !type.IsAbstract && typeof(ExpressionSyntax).IsAssignableFrom(type))
            .Select(type => type.Name)
            .Order(StringComparer.Ordinal)
            .ToList();
        var covered = ExpressionKinds().Select(row => (string)row[0]).Concat(NotHovered.Keys)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(kinds, covered);
    }

    [Fact]
    public void Hover_OnALetName_ShowsTheBindingWithItsType()
    {
        var (workspace, line, column) = Open("let ‸total = xs.sum(x => x.Amount);");

        var hover = HoverProvider.GetHover(workspace, Uri, line, column);

        Assert.NotNull(hover);
        Assert.Equal("```trulic\nlet total: Rational\n```", hover.Markdown);
    }

    /// <summary>
    /// A name a fact's head or an arrow's source binds (#744 with #1241, D16)
    /// shows the type the case it matches gives it, where it is bound and
    /// where it is read, as a match arm's binder does.
    /// </summary>
    [Theory]
    [InlineData(14, 19)]
    [InlineData(14, 38)]
    [InlineData(16, 14)]
    [InlineData(16, 57)]
    [InlineData(16, 31)]
    [InlineData(16, 49)]
    public void Hover_OnANamePatternBinds_ShowsItsType(int line, int column)
    {
        const string source = """
            module Test.Patterns

            union Ev {
              Bumped(By: Integer)
              Reset
            }

            union St {
              Idle
              Holding(Count: Integer)

              transitions {
                init Idle
                Drop: Holding(held) => Idle when held > 0
                Ev {
                  Bumped(amount): Holding(count) => Holding(count + amount)
                  Bumped: Idle => unchanged
                  Reset: _ => Idle
                }
              }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);

        var hover = HoverProvider.GetHover(workspace, Uri, line, column);

        Assert.NotNull(hover);
        Assert.Equal("```trulic\nInteger\n```", hover.Markdown);
    }

    /// <summary>A name that declares something keeps its declaration hover.</summary>
    [Fact]
    public void Hover_OnADeclaredName_StillShowsTheDeclaration()
    {
        var (workspace, line, column) = Open("let v = ‸Money { Amount: 1.5, Currency: \"SEK\" };");

        var hover = HoverProvider.GetHover(workspace, Uri, line, column);

        Assert.NotNull(hover);
        Assert.StartsWith("```trulic\nshape Money", hover.Markdown, StringComparison.Ordinal);
    }

    /// <summary>A position the typing pass gives no type shows nothing, and a
    /// value it cannot type shows no guess.</summary>
    [Fact]
    public void Hover_WhereNoTypeIsKnown_ShowsNothing()
    {
        var (workspace, line, column) = Open("let v = ‸missing + 1;");

        Assert.Null(HoverProvider.GetHover(workspace, Uri, line, column));
        Assert.Null(HoverProvider.GetHover(workspace, Uri, 1, 1));
    }

    /// <summary>A field written bare as the receiver of a call in a <c>check</c> shows the field's type, and the call
    /// shows its result.</summary>
    [Theory]
    [InlineData(10, "String")]
    [InlineData(17, "Integer")]
    public void Hover_OnABareFieldReceiverInACheck_ShowsTheFieldType(int column, string type)
    {
        const string source = """
            module Test.ReceiverHover

            error NameFault {
              Short
            }

            pure Len(s: String): Integer
            {
              return s.Length

              verify "len" {
                ("ab") == 2
              }
            }

            shape Name {
              Text: String

              check Text.Len() > 0 rejects NameFault.Short
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);

        var hover = HoverProvider.GetHover(workspace, Uri, 19, column);

        Assert.NotNull(hover);
        Assert.Equal($"```trulic\n{type}\n```", hover.Markdown);
    }

    [Fact]
    public void InlayHints_FollowEachLetThatWritesNoType()
    {
        var (workspace, _, _) = Open("let total = xs.sum(x => x.Amount);\n  let count: Integer = xs.count();\n  let names = xs.map(x => x.Currency);");

        var hints = InferredTypeProvider.LetHints(workspace, Uri);

        Assert.Equal(
            [
                new LetTypeHint(Body - 1, 8, ": Money"),
                new LetTypeHint(Body, 12, ": Rational"),
                new LetTypeHint(Body + 2, 12, ": List<String>"),
            ],
            hints);
    }

    [Fact]
    public void InlayHints_SkipALetTheCompilerCannotType()
    {
        var (workspace, _, _) = Open("let v = missing;");

        Assert.DoesNotContain(InferredTypeProvider.LetHints(workspace, Uri), hint => hint.Line == Body);
    }

    [Fact]
    public void ARedundantAnnotation_IsAnUnnecessaryHintWithNoCode()
    {
        var (workspace, _, _) = Open("let total: Rational = xs.sum(x => x.Amount);");

        var diagnostics = TrulicLanguageServer.BuildMergedDiagnostics(workspace, null, Uri);

        var hint = Assert.Single(diagnostics, d => d.Tags is not null);
        Assert.Equal(OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Hint, hint.Severity);
        Assert.Equal([OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticTag.Unnecessary], hint.Tags!);
        Assert.Null(hint.Code);
        Assert.Equal((Body - 1, 11, Body - 1, 21),
            (hint.Range.Start.Line, hint.Range.Start.Character, hint.Range.End.Line, hint.Range.End.Character));
    }

    /// <summary>An annotation a later use would pin is greyed too: the
    /// compiler infers the element from the use (D1, D10).</summary>
    [Fact]
    public void AnAnnotationALaterUsePins_IsGreyed()
    {
        var (workspace, _, _) = Open("let tags: List<String> = [];\n  let more = tags.add(\"a\");");

        var annotation = Assert.Single(InferredTypeProvider.RedundantAnnotations(workspace, Uri));
        Assert.Equal(new RedundantAnnotation(Body, 11, Body, 25, "List<String>"), annotation);
    }

    /// <summary>An annotation that changes the type, or that a hole needs,
    /// is not greyed (D10: `let rate: Decimal = 1` makes a Decimal).</summary>
    [Theory]
    [InlineData("let rate: Decimal = 1;")]
    [InlineData("let tags: List<String> = [];")]
    [InlineData("let none: Option<Integer> = None;")]
    public void AnAnnotationTheCompilerNeeds_IsNotGreyed(string statement)
    {
        var (workspace, _, _) = Open(statement);

        Assert.Empty(InferredTypeProvider.RedundantAnnotations(workspace, Uri));
        Assert.DoesNotContain(TrulicLanguageServer.BuildMergedDiagnostics(workspace, null, Uri), d => d.Tags is not null);
    }

    /// <summary>A <c>let</c> over a list of a generic shape holds the instance (§3.15.3, #1473):
    /// its hint, a hover on its name where it is read, and a hover on a callback's parameter
    /// over it show the type arguments.</summary>
    [Theory]
    [InlineData("let q = [Box { V: n }]\n  return q.map(x => ‸x.V).Length", "Box<Integer>")]
    [InlineData("let q = [Box { V: n }]\n  return ‸q.map(x => x.V).Length", "List<Box<Integer>>")]
    [InlineData("let q = n > 0 ? [Box { V: n }] : []\n  return ‸q.fold(0, (acc, x) => acc + x.V)", "List<Box<Integer>>")]
    [InlineData("let q = n > 0 ? [Box { V: n }] : []\n  return q.fold(0, (acc, x) => ‸acc + x.V)", "Integer")]
    [InlineData("let q = n > 0 ? [Box { V: n }] : []\n  return q.fold(0, (acc, x) => acc + ‸x.V)", "Box<Integer>")]
    public void ALetOverAGenericConstruction_ShowsItsInstance(string body, string type)
    {
        var lines = $"module Test.Generic\n\nshape Box<T> {{ V: T }}\n\npure Probe(n: Integer): Integer\n{{\n  {body}\n}}".Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains(Marker));
        var column = lines[line].IndexOf(Marker) + 1;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, string.Join('\n', lines).Replace(Marker.ToString(), "", StringComparison.Ordinal));

        var hover = HoverProvider.GetHover(workspace, Uri, line + 1, column);

        Assert.NotNull(hover);
        Assert.Equal($"```trulic\n{type}\n```", hover.Markdown);
        var hint = Assert.Single(InferredTypeProvider.LetHints(workspace, Uri));
        Assert.Equal(": List<Box<Integer>>", hint.Label);
    }

    /// <summary>The line of the first body statement.</summary>
    private const int Body = 16;

    private static (TrulicWorkspace Workspace, int Line, int Column) Open(string statement)
    {
        var lines = $$"""
            module Test.Hover

            shape Money {
              Amount: Decimal
              Currency: String
            }

            union Status {
              Pending
              Done
            }

            pure Probe(n: Integer, xs: List<Money>, s: Status, prices: Map<String, Integer>): Integer
            {
              let m = Money { Amount: 1.5, Currency: "SEK" }
              {{statement}}
              return n
            }
            """.Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains(Marker));
        var column = line < 0 ? 0 : lines[line].IndexOf(Marker) + 1;
        var source = string.Join('\n', lines).Replace(Marker.ToString(), "", StringComparison.Ordinal);
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        return (workspace, line + 1, column);
    }
}
