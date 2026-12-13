using System.Collections;
using System.Reflection;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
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
              return a || b && c;
            }

            pure Scale(x: Decimal): Decimal {
              return x * 2.0 rounded HalfUp to 2;
            }

            pure Step(a: Integer, x: Integer): Integer {
              return a - x * 2;
            }
            """;
        var source = SourceModule.Parse(text);

        var variants = MutationVariantGenerator.Generate(source.Module, [source.Module], source)
            .Select(variant => $"{variant.Op} {variant.Original} -> {variant.Replacement}: "
                + (variant.Edit is { } edit ? Changed(text, edit.Text) : "(no edit)"))
            .ToList();

        Assert.Equal(
        [
            "BooleanConnectiveSwap || -> &&: return a && (b && c);",
            "BooleanConnectiveSwap && -> ||: return a || (b || c);",
            "CheckOperandDrop x >= 0 -> true: check true rejects Negative",
            "RelationalSwap >= -> >: check x > 0 rejects Negative",
            "ParameterTransposition (a: Boolean, b: Boolean) -> (b: Boolean, a: Boolean): return b || a && c;",
            "ParameterTransposition (b: Boolean, c: Boolean) -> (c: Boolean, b: Boolean): return a || c && b;",
            "RoundingModeFlip HalfUp -> HalfDown: return x * 2.0 rounded HalfDown to 2;",
            "RoundingDigitStep to 2 -> to 1: return x * 2.0 rounded HalfUp to 1;",
            "RoundingDigitStep to 2 -> to 3: return x * 2.0 rounded HalfUp to 3;",
            "ArithmeticSwap * -> /: return x / 2.0 rounded HalfUp to 2;",
            "ArithmeticSwap - -> +: return a + x * 2;",
            // `/` would make an Integer product a Rational, so `*` steps to `+`, which binds less tightly.
            "ArithmeticSwap * -> +: return a - (x + 2);",
            "ParameterTransposition (a: Integer, x: Integer) -> (x: Integer, a: Integer): return x - a * 2;",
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

        var order = Assert.IsType<ShapeDecl>(variant.Module.Declarations.Single(d => d is ShapeDecl));
        var conditions = order.Transitions!.Entries.Single(e => e.Name == "Pay").Arrows
            .SelectMany(arrow => arrow.Checks).Select(check => Assert.IsType<BinaryExpr>(check.Condition)).ToList();
        Assert.Equal(["!=", "!="], conditions.Select(condition => condition.Operator));
        Assert.False(ReferenceEquals(conditions[0], conditions[1]));
        // The union's own graph is not edited.
        Assert.Same(module.Declarations.Single(d => d is UnionDecl), variant.Module.Declarations.Single(d => d is UnionDecl));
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
              return x*/* scale */2.0;
            }
            """);

        var swap = Assert.Single(MutationVariantGenerator.Generate(source), v => v.Original == "*" && v.Replacement == "/");

        Assert.Contains("return x/ /* scale */2.0;", swap.Edit!.Text, StringComparison.Ordinal);
        var function = Assert.IsType<FunctionDecl>(Assert.Single(swap.Module.Declarations));
        Assert.Equal("/", Assert.IsType<BinaryExpr>(Assert.IsType<ReturnStatement>(Assert.Single(function.Body!.Statements)).Value).Operator);
    }

    // The parser's authoring rules hold an author to how code is written; a variant's text is held to the grammar
    // alone. RoundedDivisionByOne is the one rule a mutation can reach: a swap of `*` to `/` before `1 rounded`.
    [Fact]
    public void A_variant_that_divides_by_one_before_rounded_parses_while_the_written_division_is_refused()
    {
        var source = SourceModule.Parse("""
            module Probe.RoundedOne

            pure Round(x: Decimal): Decimal {
              return x * 1.0 rounded HalfUp to 1;
            }
            """);

        var swap = Assert.Single(MutationVariantGenerator.Generate(source), v => v.Original == "*" && v.Replacement == "/");

        Assert.Contains("return x / 1.0 rounded HalfUp to 1;", swap.Edit!.Text, StringComparison.Ordinal);
        var function = Assert.IsType<FunctionDecl>(Assert.Single(swap.Module.Declarations));
        var rounded = Assert.IsType<RoundedExpr>(Assert.IsType<ReturnStatement>(Assert.Single(function.Body!.Statements)).Value);
        Assert.Equal("/", Assert.IsType<BinaryExpr>(rounded.Operand).Operator);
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
              return a && b;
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
    // stays the original's.
    private static string? Difference(ModuleDecl variant, ModuleDecl original, AstNode edited)
    {
        if (variant.Declarations.Count != original.Declarations.Count)
            return $"{variant.Declarations.Count} declarations, the original has {original.Declarations.Count}";
        for (var k = 0; k < variant.Declarations.Count; k++)
        {
            var kept = ReferenceEquals(variant.Declarations[k], original.Declarations[k]);
            if (kept == ReferenceEquals(original.Declarations[k], edited))
                return $"declaration {k} is {(kept ? "kept" : "edited")}";
            if (!kept && Structure(original.Declarations[k], variant.Declarations[k], $"declaration {k}") is null)
                return $"declaration {k} reads as the original";
        }
        return null;
    }

    private static string? Structure(object? expected, object? actual, string path)
    {
        // A place compares as no difference, also where one side has none.
        if (expected is SourceLocation or NameSpan || actual is SourceLocation or NameSpan)
            return null;
        if (expected is null || actual is null)
            return expected is null && actual is null ? null : $"{path}: {actual ?? "null"}, expected {expected ?? "null"}";
        // A list compares by its items: two parses can build one list as two collection types.
        if (expected is IEnumerable expectedItems and not string && actual is IEnumerable)
        {
            var left = expectedItems.Cast<object?>().ToList();
            var right = ((IEnumerable)actual).Cast<object?>().ToList();
            if (left.Count != right.Count)
                return $"{path}: {right.Count} items, expected {left.Count}";
            for (var i = 0; i < left.Count; i++)
                if (Structure(left[i], right[i], $"{path}[{i}]") is { } difference)
                    return difference;
            return null;
        }
        if (expected.GetType() != actual.GetType())
            return $"{path}: {actual.GetType().Name}, expected {expected.GetType().Name}";
        if (expected is string || expected.GetType().IsPrimitive || expected.GetType().IsEnum)
            return Equals(expected, actual) ? null : $"{path}: {actual}, expected {expected}";
        foreach (var property in expected.GetType().GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            // An `else if` whose `if` a guard deletion removes is written `else { }`, which no longer reads as
            // `else if`; only the formatter read the flag.
            if (property.GetIndexParameters().Length > 0 || property.Name == "EqualityContract"
                || expected is Block && property.Name == nameof(Block.IsElseIf))
                continue;
            if (Structure(property.GetValue(expected), property.GetValue(actual), $"{path}.{property.Name}") is { } difference)
                return difference;
        }
        return null;
    }
}
