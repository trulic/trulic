using Trulic.Lsp.Handlers;
using CompKind = Trulic.Lsp.Handlers.CompletionItemKind;

namespace Trulic.Lsp.Tests;

/// <summary>
/// Contract tests pinning the completion suggestion lists to what the
/// parser/analyzer actually accept (#507). The lists drifted into suggesting
/// unsupported constructs (`foreach`, `exists`) and undeclared domain names;
/// these tests fail if either returns as a built-in, or if a suggested
/// keyword or built-in type is not real.
/// </summary>
public class CompletionContractTests
{
    // #675 withdrew these spellings from the built-in vocabulary. They remain
    // ordinary domain names and enter completion only from declarations.
    private static readonly string[] WithdrawnDomainNames =
        ["Money", "Quantity", "Sku", "Email", "Weight", "Length", "Volume"];

    // Released words that have no statement/expression production (#917):
    // body completion must not suggest them as keywords.
    private static readonly string[] ReleasedKeywords = ["foreach", "exists", "and", "or", "in"];

    private const string TypePositionSource = """
        module Test.Contract

        shape S {
          Field:
        }
        """;

    private const string BodySource = """
        module Test.Contract

        pure F(): Integer {

        }
        """;

    private static TrulicWorkspace WorkspaceWith(string uri, string source)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);
        return workspace;
    }

    [Fact]
    public void TypePosition_DoesNotSuggestUndeclaredDomainNamesAsBuiltIns()
    {
        var workspace = WorkspaceWith("file:///c.trulic", TypePositionSource);

        // Cursor after `Field: ` (line 4)
        var completions = CompletionProvider.GetCompletions(workspace, "file:///c.trulic", 4, 10);

        foreach (var name in WithdrawnDomainNames)
            Assert.DoesNotContain(completions, c => c.Label == name);
    }

    [Fact]
    public void TypePosition_SuggestsDeclaredDomainNamesFromTheWorkspace()
    {
        var source = "module Test.Contract\n\n"
            + string.Join("\n", WithdrawnDomainNames.Select(name => $"type {name}: String"))
            + "\n\nshape S {\n  Field: String\n}\n";
        var workspace = WorkspaceWith("file:///c.trulic", source);

        var completions = CompletionProvider.GetCompletions(workspace, "file:///c.trulic", 12, 10);

        foreach (var name in WithdrawnDomainNames)
        {
            var completion = Assert.Single(completions, c => c.Label == name);
            Assert.Equal(CompKind.Type, completion.Kind);
            Assert.Equal("Test.Contract", completion.Detail);
        }
    }

    [Fact]
    public void FunctionBody_NeverSuggestsReservedKeywordsWithoutProduction()
    {
        var workspace = WorkspaceWith("file:///c.trulic", BodySource);

        // Cursor inside the function body (line 4)
        var completions = CompletionProvider.GetCompletions(workspace, "file:///c.trulic", 4, 3);

        foreach (var word in ReleasedKeywords)
            Assert.DoesNotContain(completions, c => c.Label == word && c.Kind == CompKind.Keyword);
    }

    [Fact]
    public void EverySuggestedBuiltInType_ResolvesInTheAnalyzer()
    {
        var workspace = WorkspaceWith("file:///c.trulic", TypePositionSource);
        var completions = CompletionProvider.GetCompletions(workspace, "file:///c.trulic", 4, 10);

        // The types the completion labels "built-in" must be types the analyzer
        // actually resolves — otherwise accepting one yields an undefined-type
        // error. A fresh SymbolTable knows the built-in universe.
        var table = new SymbolTable("Test.Contract");
        var builtIns = completions
            .Where(c => c.Kind == CompKind.Type && c.Detail == "built-in")
            .Select(c => c.Label)
            .ToList();

        Assert.NotEmpty(builtIns);
        foreach (var name in builtIns)
            Assert.True(
                table.ResolveType(name, includeErrorTypes: true) is not null,
                $"completion suggests built-in type '{name}' that the analyzer does not resolve");
    }

    [Fact]
    public void TypePosition_OffersEveryNumericBuiltin()
    {
        var workspace = WorkspaceWith("file:///c.trulic", TypePositionSource);
        var completions = CompletionProvider.GetCompletions(workspace, "file:///c.trulic", 4, 10);
        Assert.Equal(new[] { "Decimal", "Integer", "Rational" }, completions
            .Where(item => item.Kind == CompKind.Type && item.Detail == "built-in"
                && Trulic.Compiler.Analysis.ConversionLatticePolicy.ConversionLatticePolicyFunctions.RankOf(item.Label) > 0)
            .Select(item => item.Label).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void EverySuggestedKeyword_IsARealLexerKeyword()
    {
        var workspace = WorkspaceWith("file:///c.trulic", BodySource);
        var completions = CompletionProvider.GetCompletions(workspace, "file:///c.trulic", 4, 3);

        // A suggested keyword must lex as a keyword — a typo can't sneak into the
        // list undetected.
        var keywords = completions
            .Where(c => c.Kind == CompKind.Keyword)
            .Select(c => c.Label)
            .ToList();

        Assert.NotEmpty(keywords);
        foreach (var kw in keywords)
            Assert.True(
                Token.Keywords.ContainsKey(kw) || Token.ContextualKeywords.ContainsKey(kw),
                $"completion suggests keyword '{kw}' that is not a Trulic keyword");
    }

    private static readonly string TransitionsSource = """
        module Test.Contract

        union Door {
          Open
          Closed

          transitions {
            Close: Open => Closed

          }
        }
        """.ReplaceLineEndings("\n");

    [Fact]
    public void TransitionsBlock_SuggestsItsMembersAndStates_NotTypes()
    {
        // #744: inside a transitions block the members, the clauses and the
        // union's states are offered; a type is never what a block holds.
        // A group of facts is headed by its union's name (PR 4), so no
        // keyword opens one; `from` names the state a row of facts folds from.
        var workspace = WorkspaceWith("file:///t.trulic", TransitionsSource);
        var completions = CompletionProvider.GetCompletions(workspace, "file:///t.trulic", 9, 5);

        Assert.Equal(
            ["init", "never", "ever", "unchanged", "verify", "using", "check", "rejects", "with",
             "because", "fulfills", "NotAllowed", "when", "otherwise", "from"],
            completions.Where(c => c.Kind == CompKind.Keyword).Select(c => c.Label));
        Assert.Equal(
            ["Open", "Closed"],
            completions.Where(c => c.Kind == CompKind.EnumMember).Select(c => c.Label));
        Assert.DoesNotContain(completions, c => c.Kind == CompKind.Type);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void TransitionsBlock_AfterAnArrowColon_SuggestsStates(string newline)
    {
        Assert.Equal(1, TransitionsSource.Split("Close: Open => Closed\n", StringSplitOptions.None).Length - 1);
        // A colon in a transitions block starts an arrow, not a type: the
        // cursor sits right after `Reopen: `.
        var source = TransitionsSource.Replace("Close: Open => Closed\n", "Close: Open => Closed\n    Reopen: Closed => Open");
        var workspace = WorkspaceWith("file:///t.trulic", source.ReplaceLineEndings(newline));
        var completions = CompletionProvider.GetCompletions(workspace, "file:///t.trulic", 9, 13);

        Assert.Contains(completions, c => c.Label == "Closed" && c.Kind == CompKind.EnumMember);
        Assert.DoesNotContain(completions, c => c.Kind == CompKind.Type);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void InsideAFactGroup_SuggestsTheVariantsOfItsUnion(string newline)
    {
        Assert.Equal(1, TransitionsSource.Split("Close: Open => Closed\n\n", StringSplitOptions.None).Length - 1);
        // A fact group (#744) holds one member per variant of the union that
        // heads it, so its variants are offered there, before the states its
        // arrows name.
        var source = TransitionsSource
            .Replace("union Door {", "union Bell {\n  Rang\n  Hushed\n}\n\nunion Door {", StringComparison.Ordinal)
            .Replace("Close: Open => Closed\n\n", "Close: Open => Closed\n    Bell {\n      Rang: _ => unchanged\n\n    }\n", StringComparison.Ordinal);
        var workspace = WorkspaceWith("file:///t.trulic", source.ReplaceLineEndings(newline));
        var completions = CompletionProvider.GetCompletions(workspace, "file:///t.trulic", 16, 7);

        Assert.Equal(
            [("Rang", "Bell"), ("Hushed", "Bell"), ("Open", "Door"), ("Closed", "Door")],
            completions.Where(c => c.Kind == CompKind.EnumMember).Select(c => (c.Label, c.Detail)));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void InsideAFactGroup_SuggestsTypeCases_AsMembersAndAsStates(string newline)
    {
        Assert.Equal(1, TransitionsSource.Split("Close: Open => Closed\n\n", StringSplitOptions.None).Length - 1);
        // A type case (#744 with #1241, D8) is a member of a group over its
        // union and a state of a block over its union, named by its type in
        // both, so it is offered with the inline cases, type cases first.
        var source = TransitionsSource
            .Replace("union Door {", "shape Card {\n  Number: Integer\n}\n\nshape Chime {\n  Tone: Integer\n}\n\nunion Bell(Chime) {\n  Rang\n}\n\nunion Door(Card) {", StringComparison.Ordinal)
            .Replace("Close: Open => Closed\n\n", "Close: Open => Closed\n    Bell {\n      Rang: _ => unchanged\n\n    }\n", StringComparison.Ordinal);
        var workspace = WorkspaceWith("file:///t.trulic", source.ReplaceLineEndings(newline));
        var completions = CompletionProvider.GetCompletions(workspace, "file:///t.trulic", 23, 7);

        Assert.Equal(
            [("Chime", "Bell"), ("Rang", "Bell"), ("Card", "Door"), ("Open", "Door"), ("Closed", "Door")],
            completions.Where(c => c.Kind == CompKind.EnumMember).Select(c => (c.Label, c.Detail)));
    }

    [Fact]
    public void FieldMachine_OverAnImportedUnion_SuggestsTheImportedStates()
    {
        // The governed union resolves as the compiler resolves it: through the
        // module's imports, not by a raw name among the module's own unions.
        const string shared = """
            module Test.Shared

            union Status {
              Draft
              Shipped
            }
            """;
        const string consumer = """
            module Test.Consumer

            import Test.Shared { Status }

            shape Order {
              State: Status

              transitions on State {
                Ship: Draft => Shipped

              }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///shared.trulic", shared);
        workspace.OpenDocument("file:///consumer.trulic", consumer);
        var completions = CompletionProvider.GetCompletions(workspace, "file:///consumer.trulic", 10, 5);

        Assert.Equal(
            ["Draft", "Shipped"],
            completions.Where(c => c.Kind == CompKind.EnumMember).Select(c => c.Label));
    }

    [Fact]
    public void EveryTransitionsKeyword_IsALexerKeywordOrAContextualWordTheParserReads()
    {
        var workspace = WorkspaceWith("file:///t.trulic", TransitionsSource);
        var completions = CompletionProvider.GetCompletions(workspace, "file:///t.trulic", 9, 5);

        // `ever`, `unchanged`, `NotAllowed`, `otherwise` and `from` (a row
        // of facts' start state, #744) are read by position, not reserved.
        string[] contextual = ["ever", "unchanged", "NotAllowed", "otherwise", "from"];
        foreach (var keyword in completions.Where(c => c.Kind == CompKind.Keyword).Select(c => c.Label))
            Assert.True(
                Token.Keywords.ContainsKey(keyword) || Token.ContextualKeywords.ContainsKey(keyword) || contextual.Contains(keyword),
                $"transitions completion suggests '{keyword}', which neither lexes as a keyword nor is a contextual word");
    }

    [Fact]
    public void OnAnArrow_SuggestsTheNamesItsHeadAndSourceBind()
    {
        // A fact's head and an arrow's source are patterns (#744 with #1241,
        // D16): the names they bind are in scope on that arrow alone.
        const string source = """
            module Test.Patterns

            union Ev {
              Bumped(By: Integer)
            }

            union St {
              Idle
              Holding(Count: Integer)

              transitions {
                init Idle
                Ev {
                  Bumped(amount): Holding(count) => Holding(count + amount)
                  Bumped: Idle => unchanged
                }
              }
            }
            """;
        var workspace = WorkspaceWith("file:///p.trulic", source);

        var onArrow = CompletionProvider.GetCompletions(workspace, "file:///p.trulic", 14, 49);
        Assert.Contains(onArrow, c => c.Label == "amount" && c.Kind == CompKind.Variable);
        Assert.Contains(onArrow, c => c.Label == "count" && c.Kind == CompKind.Variable);

        var elsewhere = CompletionProvider.GetCompletions(workspace, "file:///p.trulic", 15, 23);
        Assert.DoesNotContain(elsewhere, c => c.Label is "amount" or "count");
    }

    [Fact]
    public void OnAnArrowsClauseBelowIt_SuggestsTheNamesItsHeadAndSourceBind()
    {
        // The usual layout writes an arrow's `with` and `check` on the lines
        // below it, where its names are in scope too (#744 with #1241, D16;
        // local review N4 of c90d0c02).
        const string source = """
            module Test.Patterns

            union Ev {
              Bumped(By: Integer)
            }

            shape Tally {
              Total: Integer

              transitions {
                init { Total: 0 }
                Ev {
                  Bumped(amount) {
                    _ => unchanged
                      with { Total: Total + amount }
                  }
                }
              }
            }
            """;
        var workspace = WorkspaceWith("file:///p.trulic", source);

        var onClause = CompletionProvider.GetCompletions(workspace, "file:///p.trulic", 15, 33);
        Assert.Contains(onClause, c => c.Label == "amount" && c.Kind == CompKind.Variable);

        var afterTheBlock = CompletionProvider.GetCompletions(workspace, "file:///p.trulic", 18, 5);
        Assert.DoesNotContain(afterTheBlock, c => c.Label == "amount");
    }
}
