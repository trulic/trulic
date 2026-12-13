using System.Collections;
using System.Reflection;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Tests.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>Operator swaps written as edits of the module's text (ADR 0051): the edited text parses to the module
/// that rewriting the Ast gives, and the variant keeps its identity.</summary>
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
                + (variant.Edit is { } edit ? Changed(text, edit.Text) : "(Ast)"))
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
    public void A_text_edit_variant_parses_to_the_module_the_Ast_rewrite_gives_over_the_corpus()
    {
        var failures = new List<string>();
        var edits = Enum.GetValues<MutationOp>().ToDictionary(op => op, _ => 0);
        var parenthesized = 0;
        var rewrites = new List<string>();
        foreach (var (name, sources) in Programs())
        {
            // The generator reads the modules the analysis gives, as the build's mutation step does.
            var written = sources.Select(source => source.Module).ToList();
            var analyzed = SemanticAnalyzer.Analyze(written).Modules;
            var modules = analyzed.Count == written.Count ? analyzed : written;
            for (var m = 0; m < modules.Count; m++)
            {
                var module = modules[m];
                var rewritten = MutationVariantGenerator.Generate(module, modules);
                var edited = MutationVariantGenerator.Generate(module, modules, sources[m]);
                if (rewritten.Count != edited.Count)
                {
                    failures.Add($"{name} {module.Name}: {edited.Count} variants with the text, {rewritten.Count} without");
                    continue;
                }
                for (var i = 0; i < edited.Count; i++)
                {
                    var (expected, actual) = (rewritten[i], edited[i]);
                    var at = $"{name} {module.Name}: {actual.Op} {actual.Original} -> {actual.Replacement} at {actual.Location.Line}:{actual.Location.Column}";
                    if (Identity(expected) != Identity(actual))
                        failures.Add($"{at}: identity {Identity(actual)}, expected {Identity(expected)}");
                    if (actual.Edit is not { } edit)
                    {
                        rewrites.Add(at);
                        continue;
                    }
                    edits[actual.Op]++;
                    if (edit.Changes.Count > 1)
                        parenthesized++;
                    if (Difference(expected.Module, actual.Module, module) is { } difference)
                        failures.Add($"{at}: {difference}");
                }
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count} failures:\n" + string.Join("\n", failures.Take(60)));
        Assert.True(rewrites.Count == 0, $"{rewrites.Count} variants rewrite the Ast:\n" + string.Join("\n", rewrites.Take(60)));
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

    // The edited declaration compares by structure, without places; every other declaration stays the original's.
    private static string? Difference(ModuleDecl expected, ModuleDecl actual, ModuleDecl original)
    {
        if (expected.Declarations.Count != actual.Declarations.Count)
            return $"{actual.Declarations.Count} declarations, expected {expected.Declarations.Count}";
        for (var k = 0; k < actual.Declarations.Count; k++)
        {
            var kept = ReferenceEquals(actual.Declarations[k], original.Declarations[k]);
            if (kept != ReferenceEquals(expected.Declarations[k], original.Declarations[k]))
                return $"declaration {k} is {(kept ? "kept" : "edited")}, unlike the Ast rewrite";
            if (!kept && Structure(expected.Declarations[k], actual.Declarations[k], $"declaration {k}") is { } difference)
                return difference;
        }
        return null;
    }

    private static string? Structure(object? expected, object? actual, string path)
    {
        // A place compares as no difference, also where a node the Ast rewrite built has none.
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
