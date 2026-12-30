using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Lsp.Handlers;
using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// Every LSP feature over a fact's head and an arrow's source (#744 with
/// #1241, D8 and D16), as a class (Codex 4399744373 on 0718aca0): a head and
/// a source are patterns of the <c>match</c> grammar, so each name one writes
/// (a payload field, a variant, a type case's type with its arguments, and
/// the union that heads a fact group) is renamed, found, resolved, hovered
/// and coloured as the same name in a <c>match</c> arm is. A rename is
/// applied and the result analysed, so an occurrence it misses is an error.
/// The second fixture puts a decorating block in another module than its
/// union, its events and the types they hold.
/// </summary>
public class FactHeadAndSourcePatternLspTests
{
    private const string Uri = "file:///heads.trulic";

    private const string Module = """
        module Lsp.Heads

        error MoneyError {
          Negative
        }

        type Money: Integer
          check value >= 0 rejects MoneyError.Negative

        shape Chargeback {
          Amount: Integer
        }

        union Ev(Chargeback, List<Money>) {
          Captured(Amount: Integer)
          Tick
        }

        union Lot(Chargeback) {
          Empty
          Parked(Until: Integer)
          Done

          transitions {
            init Empty
            Park(n: Integer): Empty => Parked(n)
            Hand(given: Chargeback): Empty => given
            Leave {
              Parked { Until: u } => Done when u > 0
              Chargeback { Amount: m } => Done when m > 0
              Chargeback c => Empty
              Parked => Empty
            }
            Ev {
              Captured { Amount: a }: Parked { Until: u } => Parked(u + a)
              Captured c: _ => unchanged
              Chargeback { Amount: k }: Chargeback held => Done when k > held.Amount
              Chargeback cb: _ => unchanged
              List<Money> xs: _ => unchanged
              Tick: _ => unchanged
            }

            verify "lots" {
              Park(Empty, 3) == Parked(3)
              Hand(Empty, Chargeback { Amount: 1 }) == Chargeback { Amount: 1 }
              Leave(Parked(3)) == Done
              Leave(Parked(0)) == Empty
              [Ev.Captured(2)] from Parked(1) == Parked(3)
              [Chargeback { Amount: 5 }] from Chargeback { Amount: 1 } == Done
            }
          }
        }

        pure Seen(e: Ev, l: Lot): Integer
        {
          let x = match e {
            Captured { Amount: a } => a
            Chargeback { Amount: k } => k
            List<Money> xs => 1
            Tick => 0
          }
          let y = match l {
            Parked { Until: u } => u
            Chargeback { Amount: w } => w
            _ => 0
          }
          return x + y

          verify "s" {
            (Ev.Tick, Lot.Empty) == 0
            (Ev.Captured(2), Lot.Parked(3)) == 5
          }
        }
        """;

    // ---- Positions ----------------------------------------------------------

    /// <summary>The 1-based column of the <paramref name="nth"/> (from 1)
    /// whole-word occurrence of <paramref name="word"/> on 1-based
    /// <paramref name="line"/> of <paramref name="text"/>.</summary>
    private static (int Line, int Column) At(string text, int line, string word, int nth = 1)
    {
        var source = text.Split('\n')[line - 1];
        var seen = 0;
        for (var i = source.IndexOf(word, StringComparison.Ordinal); i >= 0;
             i = source.IndexOf(word, i + 1, StringComparison.Ordinal))
        {
            var before = i == 0 || !char.IsLetterOrDigit(source[i - 1]);
            var after = i + word.Length >= source.Length || !char.IsLetterOrDigit(source[i + word.Length]);
            if (before && after && ++seen == nth)
                return (line, i + 1);
        }
        throw new ArgumentException($"no occurrence {nth} of `{word}` on line {line}: {source}");
    }

    private static (int Line, int Column) H(int line, string word, int nth = 1) => At(Module, line, word, nth);

    /// <summary>The positions each rename must rewrite, by the name it
    /// starts from: the head or source occurrence first, then the
    /// declaration and every other spelling, a <c>match</c> arm's among them.</summary>
    public static TheoryData<string, int, string, int, string> Renames() => new()
    {
        // A payload field, written in a fact's head.
        { "field in a head", 35, "Amount", 1, "Sum" },
        // A payload field, written in a command's source and a fact's source.
        { "field in a command's source", 29, "Until", 1, "Till" },
        { "field in a fact's source", 35, "Until", 1, "Till" },
        // A type case's field, in a head and in a command's source.
        { "type case's field in a head", 37, "Amount", 1, "Value" },
        { "type case's field in a source", 30, "Amount", 1, "Value" },
        // A variant, written as a head.
        { "variant in a head", 35, "Captured", 1, "Taken" },
        // A type case's type, as a head, a head's record and a source.
        { "type case in a head", 38, "Chargeback", 1, "Dispute" },
        { "type case's record in a head", 37, "Chargeback", 1, "Dispute" },
        { "type case in a source", 37, "Chargeback", 2, "Dispute" },
        // A closed generic type case's argument.
        { "type argument in a head", 39, "Money", 1, "Cash" },
        // The union that heads a fact group.
        { "union heading a group", 34, "Ev", 1, "Event" },
    };

    private static readonly Dictionary<string, (int Line, int Column)[]> Expected = new()
    {
        ["Sum"] = [H(15, "Amount"), H(35, "Amount"), H(57, "Amount")],
        ["Till"] = [H(21, "Until"), H(29, "Until"), H(35, "Until"), H(63, "Until")],
        ["Value"] =
        [
            H(11, "Amount"), H(30, "Amount"), H(37, "Amount", 1), H(37, "Amount", 2), H(45, "Amount", 1),
            H(45, "Amount", 2), H(49, "Amount", 1), H(49, "Amount", 2), H(58, "Amount"), H(64, "Amount"),
        ],
        ["Taken"] = [H(15, "Captured"), H(35, "Captured"), H(36, "Captured"), H(48, "Captured"), H(57, "Captured"), H(71, "Captured")],
        ["Dispute"] =
        [
            H(10, "Chargeback"), H(14, "Chargeback"), H(19, "Chargeback"), H(27, "Chargeback"), H(30, "Chargeback"),
            H(31, "Chargeback"), H(37, "Chargeback", 1), H(37, "Chargeback", 2), H(38, "Chargeback"),
            H(45, "Chargeback", 1), H(45, "Chargeback", 2), H(49, "Chargeback", 1), H(49, "Chargeback", 2),
            H(58, "Chargeback"), H(64, "Chargeback"),
        ],
        ["Cash"] = [H(7, "Money"), H(14, "Money"), H(39, "Money"), H(59, "Money")],
        ["Event"] = [H(14, "Ev"), H(34, "Ev"), H(48, "Ev"), H(54, "Ev"), H(70, "Ev"), H(71, "Ev")],
    };

    private static TrulicWorkspace Open(params (string Uri, string Text)[] documents)
    {
        var workspace = new TrulicWorkspace();
        foreach (var (uri, text) in documents)
            workspace.OpenDocument(uri, text);
        return workspace;
    }

    /// <summary>The documents with <paramref name="edits"/> applied, each
    /// edit a span of one line.</summary>
    private static Dictionary<string, string> Apply(
        IReadOnlyDictionary<string, string> documents, IReadOnlyList<RenameEdit> edits)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (uri, text) in documents)
        {
            var lines = text.Split('\n');
            foreach (var edit in edits.Where(e => e.Uri == uri).OrderByDescending(e => e.Line).ThenByDescending(e => e.Column))
            {
                var line = lines[edit.Line - 1];
                lines[edit.Line - 1] = line[..(edit.Column - 1)] + edit.NewText + line[(edit.Column - 1 + edit.Length)..];
            }
            result[uri] = string.Join('\n', lines);
        }
        return result;
    }

    private static void AssertAnalysesClean(IReadOnlyDictionary<string, string> documents)
    {
        var analysis = SemanticAnalyzer.Analyze([.. documents.Values.Select(text => TrulicParser.Parse(text))]);
        var errors = analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location?.Line}:{d.Location?.Column} {d.Message}").ToList();
        Assert.True(errors.Count == 0, "the renamed module does not analyse clean:\n" + string.Join("\n", errors));
    }

    // ---- Rename -------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Renames))]
    public void Rename_FromAHeadOrASource_RewritesEveryOccurrence(string where, int line, string word, int nth, string newName)
    {
        var workspace = Open((Uri, Module));
        var (atLine, atColumn) = H(line, word, nth);

        var outcome = RenameEngine.Rename(workspace, Uri, atLine, atColumn, newName);

        Assert.True(outcome.Edits is not null, $"{where}: {outcome.Refusal?.Message}");
        var edited = outcome.Edits.Select(e => (e.Line, e.Column)).ToHashSet();
        var missing = Expected[newName].Where(p => !edited.Contains(p)).ToList();
        Assert.True(missing.Count == 0, $"{where}: the rename misses {string.Join(", ", missing)}");
        AssertAnalysesClean(Apply(new Dictionary<string, string> { [Uri] = Module }, outcome.Edits));
    }

    // ---- References and definition ------------------------------------------

    [Theory]
    [MemberData(nameof(Renames))]
    public void References_FromAHeadOrASource_FindEveryOccurrence(string where, int line, string word, int nth, string newName)
    {
        var workspace = Open((Uri, Module));
        var (atLine, atColumn) = H(line, word, nth);

        var found = ReferencesResolver.Resolve(workspace, Uri, atLine, atColumn, includeDeclaration: true)
            .Select(r => (r.Line, r.Column)).ToHashSet();

        var missing = Expected[newName].Where(p => !found.Contains(p)).ToList();
        Assert.True(missing.Count == 0, $"{where}: references miss {string.Join(", ", missing)}");
    }

    /// <summary>Go to definition from a head or a source lands on the
    /// name's declaration: a field's, a variant's, a type's and a union's.</summary>
    [Theory]
    [InlineData(35, "Amount", 1, 15, "Amount")]
    [InlineData(29, "Until", 1, 21, "Until")]
    [InlineData(35, "Until", 1, 21, "Until")]
    [InlineData(37, "Amount", 1, 11, "Amount")]
    [InlineData(30, "Amount", 1, 11, "Amount")]
    [InlineData(35, "Captured", 1, 15, "Captured")]
    [InlineData(38, "Chargeback", 1, 10, "shape")]
    [InlineData(37, "Chargeback", 2, 10, "shape")]
    [InlineData(39, "Money", 1, 7, "type")]
    [InlineData(34, "Ev", 1, 14, "union")]
    public void Definition_FromAHeadOrASource_IsTheDeclaration(
        int line, string word, int nth, int declarationLine, string declarationWord)
    {
        var workspace = Open((Uri, Module));
        var (atLine, atColumn) = H(line, word, nth);

        var definition = DefinitionResolver.Resolve(workspace, Uri, atLine, atColumn);

        Assert.NotNull(definition);
        Assert.Equal((Uri, H(declarationLine, declarationWord)), (definition.Uri, (definition.Line, definition.Column)));
    }

    // ---- Hover and semantic tokens ------------------------------------------

    /// <summary>Each name in a head or a source, beside the same name in a
    /// <c>match</c> arm.</summary>
    public static TheoryData<int, string, int, int, string, int> Twins() => new()
    {
        { 35, "Amount", 1, 57, "Amount", 1 },
        { 29, "Until", 1, 63, "Until", 1 },
        { 35, "Until", 1, 63, "Until", 1 },
        { 37, "Amount", 1, 58, "Amount", 1 },
        { 30, "Amount", 1, 64, "Amount", 1 },
        { 35, "Captured", 1, 57, "Captured", 1 },
        { 37, "Chargeback", 1, 58, "Chargeback", 1 },
        { 37, "Chargeback", 2, 58, "Chargeback", 1 },
        { 31, "Chargeback", 1, 58, "Chargeback", 1 },
        { 39, "List", 1, 59, "List", 1 },
        { 39, "Money", 1, 59, "Money", 1 },
        { 35, "a", 1, 57, "a", 1 },
        { 34, "Ev", 1, 54, "Ev", 1 },
    };

    [Theory]
    [MemberData(nameof(Twins))]
    public void Hover_InAHeadOrASource_IsTheMatchArmsHover(int line, string word, int nth, int twinLine, string twinWord, int twinNth)
    {
        var workspace = Open((Uri, Module));
        var (atLine, atColumn) = H(line, word, nth);
        var (twinAtLine, twinAtColumn) = H(twinLine, twinWord, twinNth);

        var hover = HoverProvider.GetHover(workspace, Uri, atLine, atColumn)?.Markdown;
        var twin = HoverProvider.GetHover(workspace, Uri, twinAtLine, twinAtColumn)?.Markdown;

        Assert.NotNull(twin);
        if (line == 34)
        {
            // The union that heads a fact group says what the group promises.
            Assert.NotNull(hover);
            Assert.StartsWith(twin, hover, StringComparison.Ordinal);
            Assert.Contains("Facts: every state needs an unguarded arrow for each variant of `Ev`", hover, StringComparison.Ordinal);
        }
        else
            Assert.Equal(twin, hover);
    }

    [Theory]
    [MemberData(nameof(Twins))]
    public void SemanticToken_InAHeadOrASource_IsTheMatchArmsToken(int line, string word, int nth, int twinLine, string twinWord, int twinNth)
    {
        var workspace = Open((Uri, Module));
        var data = SemanticTokensEncoder.Encode(workspace.GetTokens(Uri), workspace.GetSymbolTable(Uri), workspace.GetDocumentSource(Uri)?.Tree);
        var types = new Dictionary<(int, int), int>();
        int previousLine = 0, previousColumn = 0;
        for (var i = 0; i < data.Count; i += 5)
        {
            previousColumn = data[i] == 0 ? previousColumn + data[i + 1] : data[i + 1];
            previousLine += data[i];
            types[(previousLine + 1, previousColumn + 1)] = data[i + 3];
        }

        Assert.True(types.TryGetValue(H(line, word, nth), out var token), $"no token at `{word}` on line {line}");
        Assert.True(types.TryGetValue(H(twinLine, twinWord, twinNth), out var twin), $"no token at `{twinWord}` on line {twinLine}");
        Assert.Equal(twin, token);
    }

    // ---- A decorating block in another module -------------------------------

    private const string TypesUri = "file:///types.trulic";
    private const string EventsUri = "file:///events.trulic";
    private const string LotsUri = "file:///lots.trulic";
    private const string DeskUri = "file:///desk.trulic";

    private const string Types = """
        module Cm.Types

        error MoneyError {
          Negative
        }

        type Money: Integer
          check value >= 0 rejects MoneyError.Negative

        shape Chargeback {
          Amount: Integer
        }
        """;

    private const string Events = """
        module Cm.Events

        import Cm.Types { Chargeback, Money }

        union Ev(Chargeback, List<Money>) {
          Captured(Amount: Integer)
          Tick
        }
        """;

    private const string Lots = """
        module Cm.Lots

        import Cm.Types { Chargeback }

        union Lot(Chargeback) {
          Empty
          Parked(Until: Integer)
          Done

          transitions {
            init Empty
            Park(n: Integer): Empty => Parked(n)
            Hand(given: Chargeback): Empty => given
            Leave {
              Parked { Until: u } => Done when u > 0
              Chargeback c => Empty
              Parked => Empty
            }

            verify "lots" {
              Park(Empty, 3) == Parked(3)
              Leave(Parked(3)) == Done
              Leave(Parked(0)) == Empty
            }
          }
        }
        """;

    private const string Desk = """
        module Cm.Desk

        import Cm.Types { Chargeback, Money }
        import Cm.Events { Ev }
        import Cm.Lots { Lot }

        shape Desk {
          Spot: Lot
          Seen: Integer

          transitions on Spot {
            init { Spot: Lot.Empty, Seen: 0 }
            Leave
              with { Seen: Seen + 1 }
            Ev {
              Captured { Amount: a }: Parked { Until: u } => with { Seen: Seen + a + u }
              Captured: _ => unchanged
              Chargeback { Amount: k }: Chargeback held => with { Seen: Seen + k + held.Amount }
              Chargeback: _ => unchanged
              List<Money> xs: _ => unchanged
              Tick: _ => unchanged
            }

            verify "desk" {
              Leave(Desk { Spot: Lot.Parked(3), Seen: 0 }) is { Spot: Lot.Done, Seen: 1 }
              [Chargeback { Amount: 2 }] from Chargeback { Amount: 1 } is { Seen: 3 }
              [Ev.Captured(2)] from Lot.Parked(1) is { Spot: Lot.Parked(1), Seen: 3 }
            }
          }
        }
        """;

    private static readonly Dictionary<string, string> CrossModule = new(StringComparer.Ordinal)
    {
        [TypesUri] = Types,
        [EventsUri] = Events,
        [LotsUri] = Lots,
        [DeskUri] = Desk,
    };

    private static (string Uri, int Line, int Column) In(string uri, int line, string word, int nth = 1)
    {
        var (atLine, atColumn) = At(CrossModule[uri], line, word, nth);
        return (uri, atLine, atColumn);
    }

    /// <summary>A rename started in the decorating block rewrites the name
    /// in the module that declares it and wherever else it is written.</summary>
    public static TheoryData<int, string, int, string> CrossRenames() => new()
    {
        { 16, "Amount", 1, "Sum" },
        { 16, "Until", 1, "Till" },
        { 18, "Amount", 1, "Value" },
        { 16, "Captured", 1, "Taken" },
        { 18, "Chargeback", 2, "Dispute" },
        { 20, "Money", 1, "Cash" },
        { 15, "Ev", 1, "Event" },
    };

    private static readonly Dictionary<string, (string Uri, int Line, int Column)[]> CrossExpected = new()
    {
        ["Sum"] = [In(EventsUri, 6, "Amount"), In(DeskUri, 16, "Amount")],
        ["Till"] = [In(LotsUri, 7, "Until"), In(LotsUri, 15, "Until"), In(DeskUri, 16, "Until")],
        ["Value"] = [In(TypesUri, 11, "Amount"), In(DeskUri, 18, "Amount", 1), In(DeskUri, 18, "Amount", 2), In(DeskUri, 26, "Amount", 1)],
        ["Taken"] = [In(EventsUri, 6, "Captured"), In(DeskUri, 16, "Captured"), In(DeskUri, 17, "Captured"), In(DeskUri, 27, "Captured")],
        ["Dispute"] =
        [
            In(TypesUri, 10, "Chargeback"), In(EventsUri, 5, "Chargeback"), In(LotsUri, 5, "Chargeback"),
            In(LotsUri, 13, "Chargeback"), In(LotsUri, 16, "Chargeback"), In(DeskUri, 3, "Chargeback"),
            In(DeskUri, 18, "Chargeback", 1), In(DeskUri, 18, "Chargeback", 2), In(DeskUri, 19, "Chargeback"),
        ],
        ["Cash"] = [In(TypesUri, 7, "Money"), In(EventsUri, 5, "Money"), In(DeskUri, 3, "Money"), In(DeskUri, 20, "Money")],
        ["Event"] = [In(EventsUri, 5, "Ev"), In(DeskUri, 4, "Ev"), In(DeskUri, 15, "Ev"), In(DeskUri, 27, "Ev")],
    };

    [Theory]
    [MemberData(nameof(CrossRenames))]
    public void Rename_FromADecoratingBlockInAnotherModule_RewritesEveryModule(int line, string word, int nth, string newName)
    {
        var workspace = Open([.. CrossModule.Select(pair => (pair.Key, pair.Value))]);
        var (_, atLine, atColumn) = In(DeskUri, line, word, nth);

        var outcome = RenameEngine.Rename(workspace, DeskUri, atLine, atColumn, newName);

        Assert.True(outcome.Edits is not null, outcome.Refusal?.Message);
        var edited = outcome.Edits.Select(e => (e.Uri, e.Line, e.Column)).ToHashSet();
        var missing = CrossExpected[newName].Where(p => !edited.Contains(p)).ToList();
        Assert.True(missing.Count == 0, $"the rename misses {string.Join(", ", missing)}");
        AssertAnalysesClean(Apply(CrossModule, outcome.Edits));

        var found = ReferencesResolver.Resolve(workspace, DeskUri, atLine, atColumn, includeDeclaration: true)
            .Select(r => (r.Uri, r.Line, r.Column)).ToHashSet();
        var unfound = CrossExpected[newName].Where(p => !found.Contains(p)).ToList();
        Assert.True(unfound.Count == 0, $"references miss {string.Join(", ", unfound)}");
    }

    [Fact]
    public void Hover_OnADecoratingBlockWithValue_ReportsInferredType()
    {
        var workspace = Open([.. CrossModule.Select(pair => (pair.Key, pair.Value))]);
        var (_, seenLine, seenCol) = In(DeskUri, 14, "Seen", 2);
        var (_, oneLine, oneCol) = In(DeskUri, 14, "1", 1);

        Assert.Equal("```trulic\nInteger\n```", HoverProvider.GetHover(workspace, DeskUri, seenLine, seenCol)?.Markdown);
        Assert.Equal("```trulic\nInteger\n```", HoverProvider.GetHover(workspace, DeskUri, oneLine, oneCol)?.Markdown);
    }

    [Fact]
    public void DecoratingClauses_KeepMemberCompletionAndValueRejectionHover()
    {
        const string uri = "file:///decorating-clauses.trulic";
        const string source = """
            module Lsp.DecoratingClauses

            error Fault {
              Blocked
            }

            shape Preferences {
              Step: Integer
            }

            union Gate {
              Open
              Closed

              transitions {
                init Open
                Go: Open => Closed
              }
            }

            shape Desk {
              Gate: Gate
              Seen: Integer
              Options: Preferences
              Problem: Fault
              Active: Boolean

              transitions on Gate {
                init { Gate: Gate.Open, Seen: 0, Options: Preferences { Step: 1 }, Problem: Fault.Blocked, Active: true }
                Go
                  check Active rejects Problem
                  with { Seen: Options.Step }
              }
            }
            """;
        var workspace = Open((uri, source));
        var (withLine, optionsCol) = At(source, 32, "Options", 1);
        var completions = CompletionProvider.GetCompletions(workspace, uri, withLine, optionsCol + "Options.".Length);
        Assert.Contains(completions, item => item.Label == "Step");

        var (checkLine, problemCol) = At(source, 31, "Problem", 1);
        var (_, stepCol) = At(source, 32, "Step", 1);
        Assert.Equal("```trulic\nFault\n```", HoverProvider.GetHover(workspace, uri, checkLine, problemCol)?.Markdown);
        Assert.Equal("```trulic\nInteger\n```", HoverProvider.GetHover(workspace, uri, withLine, stepCol)?.Markdown);
    }

    [Fact]
    public void RenameAndReferences_OnBareErrorArmOfRejectingMatch_FindsAndRenamesTheArm()
    {
        const string uri = "file:///receiver-match.trulic";
        const string source = """
            module Lsp.ReceiverMatch

            error ParseError {
              Empty
            }

            pure Parse(s: String): Integer
              rejects ParseError
              check s.Length > 0 rejects ParseError.Empty
            {
              return s.Length

              verify "ok" {
                ("ab") == 2
                ("") rejects ParseError.Empty
              }
            }

            pure Size(text: String): Integer
            {
              return match Parse(text) {
                Empty => 0,
                n => n
              }

              verify "ok" {
                ("ab") == 2
              }
            }
            """;
        var workspace = Open((uri, source));
        var (declLine, declCol) = At(source, 4, "Empty", 1);
        var (armLine, armCol) = At(source, 22, "Empty", 1);

        var refs = ReferencesResolver.Resolve(workspace, uri, declLine, declCol, includeDeclaration: true);
        Assert.Contains(refs, r => r.Line == armLine && r.Column == armCol);

        var outcome = RenameEngine.Rename(workspace, uri, declLine, declCol, "Blank");
        Assert.True(outcome.Edits is not null, outcome.Refusal?.Message);
        Assert.Contains(outcome.Edits, e => e.Line == armLine && e.Column == armCol);
        AssertAnalysesClean(Apply(new Dictionary<string, string> { [uri] = source }, outcome.Edits));
    }
}
