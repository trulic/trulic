using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Tests.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>Mutation variants written as edits of the module's text (ADR 0051): the edit changes the written tokens,
/// the edited text parses, and the variant keeps its identity.</summary>
public class MutationTextEditTests
{
    [Fact]
    public void A_variant_edits_the_written_tokens_and_keeps_the_grouping_with_parentheses()
    {
        const string text = """
            module Probe.Edits

            pure Pick(a: Boolean, b: Boolean, c: Boolean, x: Integer): Boolean
              check x >= 0 rejects Negative
            {
              return a || b && c
            }

            pure Scale(x: Decimal): Decimal {
              return x * 2.0 rounded HalfUp to 2
            }

            pure Step(a: Integer, x: Integer): Integer {
              return a - x * 2
            }
            """;
        var source = SourceModule.Parse(text);

        var variants = MutationVariantGenerator.Generate(source.Module, [source.Module], source)
            .Select(variant => $"{variant.Op} {variant.Original} -> {variant.Replacement}: "
                + (variant.Edit is { } edit ? Changed(text, edit.Text) : "(no edit)"))
            .ToList();

        Assert.Equal(
        [
            "BooleanConnectiveSwap || -> &&: return a && (b && c)",
            "BooleanConnectiveSwap && -> ||: return a || (b || c)",
            "CheckOperandDrop x >= 0 -> true: check true rejects Negative",
            "RelationalSwap >= -> >: check x > 0 rejects Negative",
            "ParameterTransposition (a: Boolean, b: Boolean) -> (b: Boolean, a: Boolean): return b || a && c",
            "ParameterTransposition (b: Boolean, c: Boolean) -> (c: Boolean, b: Boolean): return a || c && b",
            "RoundingModeFlip HalfUp -> HalfDown: return x * 2.0 rounded HalfDown to 2",
            "RoundingDigitStep to 2 -> to 1: return x * 2.0 rounded HalfUp to 1",
            "RoundingDigitStep to 2 -> to 3: return x * 2.0 rounded HalfUp to 3",
            "ArithmeticSwap * -> /: return x / 2.0 rounded HalfUp to 2",
            "ArithmeticSwap - -> +: return a + x * 2",
            // `/` would make an Integer product a Rational, so `*` steps to `+`, which binds less tightly.
            "ArithmeticSwap * -> +: return a - (x + 2)",
            "ParameterTransposition (a: Integer, x: Integer) -> (x: Integer, a: Integer): return x - a * 2",
        ], variants);
    }

    [Fact]
    public void An_edit_of_a_clause_a_shape_adds_to_its_unions_arrows_reaches_each_arrow_with_a_node_of_its_own()
    {
        const string text = """
            module Probe.Decorated

            error OrderError {
              WrongAmount
            }

            union OrderStatus {
              Draft
              Held
              Paid

              transitions {
                init Draft
                Pay {
                  Draft => Paid
                  Held => Paid
                }
              }
            }

            shape Order {
              Status: OrderStatus
              Total: Integer

              transitions on Status {
                Pay(amount: Integer)
                  check amount == Total rejects OrderError.WrongAmount
              }
            }
            """;
        var source = SourceModule.Parse(text);
        var module = Assert.Single(SemanticAnalyzer.Analyze([source.Module]).Modules);

        var variant = Assert.Single(MutationVariantGenerator.Generate(module, [module], source),
            v => v.TargetFqn == "Probe.Decorated.Order" && v.Original == "==");
        Assert.Contains("check amount != Total", variant.Edit!.Text, StringComparison.Ordinal);

        // The edit is applied to the clause where it is written, and the analysis of the variant folds the edited
        // clause into each arrow.
        var order = Assert.IsType<ShapeDeclarationSyntax>(variant.Module.Declarations.Single(d => d is ShapeDeclarationSyntax));
        var written = Assert.Single(order.Transitions!.Entries.Single(e => e.Name == "Pay").Clauses!.Checks);
        Assert.Equal("!=", Assert.IsType<BinaryExpressionSyntax>(written.Condition).Operator);
        var bound = Assert.Single(SemanticAnalyzer.Analyze([variant.Module]).Hir);
        var boundOrder = bound.DeclarationsOf<Trulic.Compiler.Hir.BoundShapeDecl>().Single();
        var boundUnion = bound.DeclarationsOf<Trulic.Compiler.Hir.BoundUnionDecl>().Single();
        var displayed = boundOrder.Transitions!.Displayed(boundUnion);
        var conditions = displayed.Entries.Single(e => e.Name == "Pay").Arrows
            .SelectMany(arrow => arrow.Checks).Select(check => Assert.IsType<Trulic.Compiler.Hir.BoundBinary>(check.Condition)).ToList();
        Assert.Equal(["!=", "!="], conditions.Select(condition => condition.Operator));
        // The union's own graph is preserved structurally and the variant's SyntaxTree round-trips the edited text.
        Assert.Null(AstShape.Difference(
            module.Declarations.Single(d => d is UnionDeclarationSyntax),
            variant.Module.Declarations.Single(d => d is UnionDeclarationSyntax)));
        Assert.Equal(variant.Edit!.Text, variant.Module.SyntaxTree.Root.ToFullString());
    }

    // A change that would join the text beside it into other tokens gets a space on that side; one that would not is
    // written as it is.
    [Theory]
    [InlineData("x*/* scale */2.0", "*", "/", "x / /* scale */2.0")]
    [InlineData("a*// note\nb", "*", "/", "a / // note\nb")]
    [InlineData("a+*b", "+", "/", "a / *b")]
    [InlineData("a+=b", "+", "<", "a < =b")]
    [InlineData("a+=b", "+", ">", "a > =b")]
    [InlineData("a+>b", "+", "=", "a = >b")]
    [InlineData("x.1", "x", "2", "2 .1")]
    [InlineData("a+b", "+", "or", "a or b")]
    [InlineData("!x", "!", "not", "not x")]
    [InlineData("a+b", "+", "", "a b")]
    [InlineData("a+-b", "+", "-", "a--b")]
    [InlineData("a + b", "+", "-", "a - b")]
    [InlineData("a<b", "<", "<=", "a<=b")]
    public void A_change_that_would_join_its_neighbours_gets_a_space(string text, string old, string replacement, string expected)
    {
        var at = text.IndexOf(old, StringComparison.Ordinal);
        var change = new Trulic.Compiler.Syntax.Tree.TextChange(new Trulic.Compiler.Syntax.Tree.SourceSpan(at, old.Length), replacement);

        var separated = MutationSource.Separate(text, Lexer.Tokenize(text).Tokens, [change]);

        var edited = Trulic.Compiler.Syntax.Tree.TextChange.Apply(text, separated);
        Assert.Equal(expected.Replace(" ", ""), edited.Replace(" ", ""));
        Assert.Equal(Spelled(expected), Spelled(edited));
        // A space goes in only where the text would otherwise lex as other tokens.
        Assert.Equal(Spelled(text.Remove(at, old.Length).Insert(at, replacement)) == Spelled(edited), edited == text.Remove(at, old.Length).Insert(at, replacement));
    }

    private static string Spelled(string text) =>
        string.Join(" ", Lexer.Tokenize(text).Tokens.Where(t => t.Kind != TokenKind.Eof).Select(t => $"{t.Kind}:{t.Value}"));

    [Fact]
    public void An_operator_swap_beside_a_block_comment_keeps_the_comment()
    {
        var source = SourceModule.Parse("""
            module Probe.Commented

            pure Scale(x: Decimal): Rational {
              return x*/* scale */2.0
            }
            """);

        var swap = Assert.Single(MutationVariantGenerator.Generate(source), v => v.Original == "*" && v.Replacement == "/");

        Assert.Contains("return x/ /* scale */2.0", swap.Edit!.Text, StringComparison.Ordinal);
        var function = Assert.IsType<FunctionDeclarationSyntax>(Assert.Single(swap.Module.Declarations));
        Assert.Equal("/", Assert.IsType<BinaryExpressionSyntax>(Assert.IsType<ReturnStatementSyntax>(Assert.Single(function.Body!.Statements)).Value).Operator);
    }

    // `/* outer` and `/* end */` are one comment over two lines. A `/` written against it starts `//`, a line comment
    // that ends at the line end, so every token after the edit stays in place and only the operator itself is gone.
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void An_operator_swap_before_a_block_comment_over_two_lines_keeps_its_operator(string lineEnd)
    {
        var text = string.Join(lineEnd,
            "module Probe.Commented",
            "",
            "pure Scale(x: Decimal): Rational {",
            "  return x*/* outer",
            "/* end */2.0;",
            "}");
        var source = SourceModule.Parse(text);

        var swap = Assert.Single(MutationVariantGenerator.Generate(source), v => v.Original == "*" && v.Replacement == "/");

        Assert.Contains($"return x / /* outer{lineEnd}/* end */2.0;", swap.Edit!.Text, StringComparison.Ordinal);
        var function = Assert.IsType<FunctionDeclarationSyntax>(Assert.Single(swap.Module.Declarations));
        var product = Assert.IsType<BinaryExpressionSyntax>(Assert.IsType<ReturnStatementSyntax>(Assert.Single(function.Body!.Statements)).Value);
        Assert.Equal("/", product.Operator);
        Assert.Equal("2.0", Assert.IsType<LiteralExpressionSyntax>(product.Right).RawValue);
    }

    // An argument moved to the receiver's place takes the `.Member` after it. A dotted name or a bare case name there
    // reads as a qualified name (`Ready.Choose(a)` calls `Choose` of `Ready`), and a number, a unary or a binary
    // operation takes the member into itself; only the name of a parameter or local reads as written.
    [Theory]
    [InlineData("Status", "return a.Choose(Ready);", "return (Ready).Choose(a);")]
    [InlineData("Status", "return a.Choose(Status.Ready);", "return (Status.Ready).Choose(a);")]
    [InlineData("Integer", "return n.Pick(2);", "return (2).Pick(n);")]
    [InlineData("Integer", "return n.Pick(-m);", "return (-m).Pick(n);")]
    [InlineData("Integer", "return n.Pick(m + 1);", "return (m + 1).Pick(n);")]
    [InlineData("Integer", "return n.Pick(m.Pick(1));", "return m.Pick(1).Pick(n);")]
    [InlineData("Integer", "return n.Pick(m);", "return m.Pick(n);")]
    [InlineData("Integer", "let k = m + 1;\n  return n.Pick(k);", "return k.Pick(n);")]
    [InlineData("Integer", "return n.mod(3);", "return (3).mod(n);")]
    [InlineData("Integer", "return n.mod(m);", "return m.mod(n);")]
    public void An_argument_moved_to_the_receiver_is_in_parentheses_unless_it_is_a_local_name(string type, string body, string expected)
    {
        var source = SourceModule.Parse($$"""
            module Probe.Receiver

            enum Status { Ready, Pending }

            pure Choose(a: Status, b: Status): Status {
              return a
            }

            pure Pick(a: Integer, b: Integer): Integer {
              return a
            }

            pure Probe(a: Status, n: Integer, m: Integer): {{type}} {
              {{body}}
            }
            """);
        var module = Assert.Single(SemanticAnalyzer.Analyze([source.Module]).Modules);

        var transposition = Assert.Single(MutationVariantGenerator.Generate(module, [module], source),
            v => v.Op == MutationOp.ArgumentTransposition && v.TargetFqn == "Probe.Receiver.Probe"
                && v.Original.StartsWith(type == "Status" ? "a." : "n.", StringComparison.Ordinal));

        Assert.Contains(expected, transposition.Edit!.Text, StringComparison.Ordinal);
        var probe = transposition.Module.Declarations.OfType<FunctionDeclarationSyntax>().Single(f => f.Name == "Probe");
        var call = Assert.IsType<CallExpressionSyntax>(Assert.IsType<ReturnStatementSyntax>(probe.Body!.Statements[^1]).Value);
        Assert.IsType<MemberAccessExpressionSyntax>(call.Target);
    }

    // The guard under every edit: the new parse must read as the node the label spells. A receiver written bare
    // reads as a qualified name; the edit then tries each value it writes in parentheses, and that reads as meant.
    [Fact]
    public void An_edit_whose_parse_reads_as_another_program_is_put_in_parentheses_or_refused()
    {
        const string text = """
            module Probe.Guard

            enum Status { Ready, Pending }

            pure Choose(a: Status, b: Status): Status {
              return a
            }

            pure WithReady(a: Status): Status {
              return a.Choose(Ready)
            }
            """;
        var source = SourceModule.Parse(text);
        var module = Assert.Single(SemanticAnalyzer.Analyze([source.Module]).Modules);
        var transposition = Assert.Single(MutationVariantGenerator.Generate(module, [module], source),
            v => v.Op == MutationOp.ArgumentTransposition);
        var edit = transposition.Edit!;
        var at = text.IndexOf("a.Choose(Ready)", StringComparison.Ordinal);
        TextChange Write(int offset, int length, string newText) => new(new SourceSpan(at + offset, length), newText);
        MutationTextEdit Edit(params TextChange[] changes) =>
            new(new MutationSource(source), module, edit.Declaration, edit.Part, changes, edit.Intended);

        var bare = Edit(Write(0, 1, "Ready"), Write(9, 5, "a"));
        Assert.Contains("return (Ready).Choose((a))", bare.Text, StringComparison.Ordinal);
        Assert.Null(AstShape.Difference(edit.Apply(), bare.Apply()));

        var other = Edit(Write(9, 5, "Pending"));
        var refused = Assert.Throws<InvalidOperationException>(() => other.Apply());
        Assert.Contains("reads as another program", refused.Message, StringComparison.Ordinal);
    }

    // The corpus written as tightly as it lexes the same, and with a block comment over a line end in each gap
    // between two tokens of a line: every edit lands against the text beside it, and each variant still reads as its
    // label. Spacing that keeps tokens apart, the order of an insertion and the replacement after it, and the
    // comment that swallows an operator all show here, where the tidy corpus shows none.
    [Theory]
    [InlineData("tight")]
    [InlineData("comment \n")]
    [InlineData("comment \r\n")]
    public void A_variant_reads_as_its_label_over_the_corpus_written_against_its_edits(string form)
    {
        var failures = new List<string>();
        var variants = 0;
        foreach (var (name, written) in Programs())
        {
            var rewritten = written.Select(source => Rewrite(source.Text, form)).ToList();
            if (rewritten.Any(text => text is null))
                continue;
            var sources = rewritten.Select(text => SourceModule.TryParse(text!).Module).ToList();
            if (sources.Any(source => source is null))
                continue;
            var parsed = sources.Select(source => source!.Module).ToList();
            var analyzed = SemanticAnalyzer.Analyze(parsed).Modules;
            var modules = analyzed.Count == parsed.Count ? analyzed : parsed;
            for (var m = 0; m < modules.Count; m++)
                foreach (var variant in MutationVariantGenerator.Generate(modules[m], modules, sources[m]))
                {
                    variants++;
                    try
                    {
                        _ = variant.Module;
                    }
                    catch (InvalidOperationException e)
                    {
                        failures.Add($"{name} {modules[m].Name}: {variant.Op} {variant.Original} -> {variant.Replacement}: {e.Message}");
                    }
                }
        }

        Assert.True(failures.Count == 0, $"{failures.Count} failures:\n" + string.Join("\n", failures.Take(40)));
        Assert.True(variants > 1000, $"only {variants} variants");
    }

    // `text` with each gap of spaces between two tokens of a line taken out where the two still lex apart, or written
    // as a block comment over a line end; null when the text then lexes to other tokens.
    private static string? Rewrite(string text, string form)
    {
        static IEnumerable<(TokenKind, string)> Tokens(string source) =>
            Lexer.Tokenize(source).Tokens.Where(t => t.Kind is not (TokenKind.Eof or TokenKind.Newline)).Select(t => (t.Kind, t.Value));
        var tokens = Lexer.Tokenize(text).Tokens;
        var rewritten = new System.Text.StringBuilder(text.Length);
        var cursor = 0;
        for (var i = 0; i + 1 < tokens.Count; i++)
        {
            var (left, right) = (tokens[i], tokens[i + 1]);
            if (right.Kind == TokenKind.Eof || left.Kind == TokenKind.Newline || right.Kind == TokenKind.Newline
                || right.Start == left.End || text[left.End..right.Start].Any(c => c is not (' ' or '\t')))
                continue;
            string gap;
            if (form == "tight")
            {
                if (!Tokens(text[left.Start..left.End] + text[right.Start..right.End]).SequenceEqual(Tokens(text[left.Start..left.End]).Concat(Tokens(text[right.Start..right.End]))))
                    continue;
                gap = "";
            }
            else
            {
                // A slash touching the opening delimiter would start a line comment.
                var separator = left.Kind == TokenKind.Slash ? " " : "";
                gap = $"{separator}/* gap{form["comment ".Length..]}*/";
            }
            rewritten.Append(text, cursor, left.End - cursor).Append(gap);
            cursor = right.Start;
        }
        var result = rewritten.Append(text, cursor, text.Length - cursor).ToString();
        return Tokens(result).SequenceEqual(Tokens(text)) ? result : null;
    }

    // The parser's authoring rules hold an author to how code is written; a variant's text is held to the grammar
    // alone. RoundedDivisionByOne is the one rule a mutation can reach: a swap of `*` to `/` before `1 rounded`.
    [Fact]
    public void A_variant_that_divides_by_one_before_rounded_parses_while_the_written_division_is_refused()
    {
        var source = SourceModule.Parse("""
            module Probe.RoundedOne

            pure Round(x: Decimal): Decimal {
              return x * 1.0 rounded HalfUp to 1
            }
            """);

        var swap = Assert.Single(MutationVariantGenerator.Generate(source), v => v.Original == "*" && v.Replacement == "/");

        Assert.Contains("return x / 1.0 rounded HalfUp to 1", swap.Edit!.Text, StringComparison.Ordinal);
        var function = Assert.IsType<FunctionDeclarationSyntax>(Assert.Single(swap.Module.Declarations));
        var rounded = Assert.IsType<RoundedExpressionSyntax>(Assert.IsType<ReturnStatementSyntax>(Assert.Single(function.Body!.Statements)).Value);
        Assert.Equal("/", Assert.IsType<BinaryExpressionSyntax>(rounded.Operand).Operator);
        var (written, diagnostics) = TrulicParser.TryParse(swap.Edit.Text);
        Assert.Null(written);
        Assert.Contains(diagnostics, d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.RoundedDivisionByOne);
    }

    [Fact]
    public void A_text_parsed_apart_from_the_module_is_refused()
    {
        const string text = """
            module Probe.Apart

            pure Pick(a: Boolean, b: Boolean): Boolean {
              return a && b
            }
            """;
        var module = SourceModule.Parse(text).Module;

        Assert.Throws<ArgumentException>(() => MutationVariantGenerator.Generate(module, [module], SourceModule.Parse(text)));
    }

    /// <summary>Each variant over the corpus is a text edit that parses, and its module differs from the original in
    /// the edited declaration alone. The variants the generator lists without the text name the same mutations, so
    /// a reader of the identities alone, such as the editor placing a survivor, sees the variants the build runs. The
    /// edits first matched the Ast rewrites they replace, node for node, over this corpus (#1651).</summary>
    [Fact]
    public void A_variant_is_a_text_edit_that_changes_its_declaration_alone_over_the_corpus()
    {
        var failures = new List<string>();
        var edits = Enum.GetValues<MutationOp>().ToDictionary(op => op, _ => 0);
        var parenthesized = 0;
        foreach (var (name, sources) in Programs())
        {
            // The generator reads the modules the analysis gives, as the build's mutation step does.
            var written = sources.Select(source => source.Module).ToList();
            var analyzed = SemanticAnalyzer.Analyze(written).Modules;
            var modules = analyzed.Count == written.Count ? analyzed : written;
            for (var m = 0; m < modules.Count; m++)
            {
                var module = modules[m];
                var listed = MutationVariantGenerator.Generate(module, modules);
                var edited = MutationVariantGenerator.Generate(module, modules, sources[m]);
                if (listed.Count != edited.Count)
                {
                    failures.Add($"{name} {module.Name}: {edited.Count} variants with the text, {listed.Count} without");
                    continue;
                }
                for (var i = 0; i < edited.Count; i++)
                {
                    var (named, variant) = (listed[i], edited[i]);
                    var at = $"{name} {module.Name}: {variant.Op} {variant.Original} -> {variant.Replacement} at {variant.Location.Line}:{variant.Location.Column}";
                    if (Identity(named) != Identity(variant))
                        failures.Add($"{at}: identity {Identity(variant)}, listed {Identity(named)}");
                    if (named.Edit is not null || variant.Edit is not { } edit)
                    {
                        failures.Add($"{at}: not a text edit");
                        continue;
                    }
                    edits[variant.Op]++;
                    if (edit.Changes.Count > 1)
                        parenthesized++;
                    if (variant.Module.SyntaxTree.Root.ToFullString() != edit.Text)
                        failures.Add($"{at}: SyntaxTree text does not match edited text");
                    if (Difference(variant.Module, module, edit.Declaration) is { } difference)
                        failures.Add($"{at}: {difference}");
                }
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count} failures:\n" + string.Join("\n", failures.Take(60)));
        Assert.All(Enum.GetValues<MutationOp>(), op => Assert.True(edits[op] > 0, $"no {op} edit in the corpus"));
        Assert.True(edits.Values.Sum() > 1000, $"only {edits.Values.Sum()} text edits");
        Assert.True(parenthesized > 0, "no edit that adds parentheses");
    }

    // The valid modules of the corpus: the files of one folder as one program, and each documentation snippet alone.
    private static IEnumerable<(string Name, IReadOnlyList<SourceModule> Sources)> Programs()
    {
        var parsed = SyntaxTreeTests.Corpus()
            .Select(entry => (entry.Name, Source: SourceModule.TryParse(entry.Source).Module))
            .Where(entry => entry.Source is not null)
            .ToList();
        foreach (var program in parsed.GroupBy(entry => entry.Name.Contains('#', StringComparison.Ordinal)
                     ? entry.Name
                     : Path.GetDirectoryName(entry.Name) ?? ""))
        {
            // A folder of fixtures can declare one module name twice; each copy is then its own program.
            foreach (var named in program.GroupBy(entry => entry.Source!.Name).SelectMany((group, _) => group.Select((entry, index) => (entry, index))).GroupBy(pair => pair.index))
                yield return (program.Key, named.Select(pair => pair.entry.Source!).ToList());
        }
    }

    private static string Changed(string before, string after)
    {
        var lines = after.Split('\n');
        var original = before.Split('\n');
        return string.Join(" | ", lines.Where((line, i) => i >= original.Length || line != original[i]).Select(line => line.Trim()));
    }

    private static string Identity(MutationVariant v) =>
        $"{v.TargetFqn}|{v.Op}|{v.Location}|{v.End}|{v.Original}|{v.Replacement}|{v.SubjectKind}|{v.RemovedOperand}|{v.RemovedConnective}";

    // The edited declaration differs from the original's in structure, not only in places; every other declaration
    // stays structurally identical to the original's.
    private static string? Difference(ParsedModule variant, ParsedModule original, SyntaxNode edited)
    {
        if (variant.Declarations.Count != original.Declarations.Count)
            return $"{variant.Declarations.Count} declarations, the original has {original.Declarations.Count}";
        for (var k = 0; k < variant.Declarations.Count; k++)
        {
            var isEdited = ReferenceEquals(original.Declarations[k].Node, edited);
            var diff = AstShape.Difference(original.Declarations[k], variant.Declarations[k], $"declaration {k}");
            if (isEdited && diff is null)
                return $"declaration {k} reads as the original";
            if (!isEdited && diff is not null)
                return $"unchanged declaration {k} differs: {diff}";
        }
        return null;
    }
}
