using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class SiblingSlotMatrixTests
{
    public static IEnumerable<object[]> Cases()
    {
        foreach (var shape in new[] { "{0}", "List<{0}>", "Option<{0}>", "Map<{0}, String>", "Map<String, {0}>",
                     "List<Result<{0}, String>>", "List<Result<String, {0}>>", "List<Option<{0}>>", "Option<Map<String, List<{0}>>>" })
        foreach (var site in new[] { "field", "case", "argument", "input", "return", "rejects", "emits" })
        foreach (var reverse in new[] { false, true })
        foreach (var imported in new[] { false, true })
        foreach (var differentBase in new[] { false, true })
            yield return [shape, site, reverse, imported, differentBase];
    }

    [Fact]
    public void Population_IsTheCompleteCross() => Assert.Equal(504, Cases().Count());

    [Theory]
    [MemberData(nameof(Cases))]
    public void SiblingElements_CannotFillTypedSlots(string shape, string site, bool reverse, bool imported, bool differentBase)
    {
        var target = reverse ? "OrderId" : "UserId";
        var source = reverse ? "UserId" : "OrderId";
        var slot = string.Format(System.Globalization.CultureInfo.InvariantCulture, shape, target);
        var actual = string.Format(System.Globalization.CultureInfo.InvariantCulture, shape, source);
        string Literal(bool text)
        {
            var item = text ? "\"one\"" : "1";
            return shape switch
            {
                "{0}" => item,
                "Option<{0}>" => $"Some({item})",
                "Map<{0}, String>" => $"Map {{ {item}: \"one\" }}",
                "Map<String, {0}>" => $"Map {{ \"one\": {item} }}",
                "List<Option<{0}>>" => $"[Some({item})]",
                "Option<Map<String, List<{0}>>>" => $"Some(Map {{ \"one\": [{item}] }})",
                _ when shape.Contains("Result", StringComparison.Ordinal) => "[]",
                _ => $"[{item}]",
            };
        }
        var literal = Literal(differentBase && reverse);
        var given = Literal(differentBase && !reverse);
        var aliases = "type UserId: Integer\ntype OrderId: " + (differentBase ? "String" : "Integer");
        var body = site switch
        {
            "field" => $"shape Box {{ Items: {slot} }}\npure Same(): Box verify \"cell\" {{ () == Box {{ Items: @@Other() }} }} {{ return Box {{ Items: {literal} }}; }}",
            "case" => $"union Held {{ Items(Value: {slot}) }}\npure Same(): Held verify \"cell\" {{ () == Held.Items(@@Other()) }} {{ return Held.Items({literal}); }}",
            "argument" => $"private pure Identity(x: {slot}): {slot} {{ return x; }}\npure Same(): {slot} verify \"cell\" {{ () == Identity(@@Other()) }} {{ return {literal}; }}",
            "input" => $"pure Same(x: {slot}): Integer verify \"cell\" {{ (@@Other()) == 1 }} {{ return 1; }}",
            "return" => $"pure Same(): {slot} verify \"cell\" {{ () == {literal} }} {{ return @@Other(); }}",
            "rejects" => $"error E {{ Bad(Value: {slot}) }}\npure Same(n: Integer): Integer rejects E check n > 0 rejects E.Bad({literal}) verify \"cell\" {{ (0) rejects E.Bad(@@Other()) }} verify \"happy\" {{ (1) == 1 }} {{ return n; }}",
            "emits" => $"union Event {{ Seen(Value: {slot}) }}\npure Same(): Integer verify \"cell\" {{ () == 1 emits [Event.Seen(@@Other())] }} {{ emit Event.Seen({literal}); return 1; }}",
            _ => throw new ArgumentOutOfRangeException(nameof(site)),
        };
        var marked = $"module Probe\n{(imported ? "import Ids" : aliases)}\nprivate pure Other(): {actual} {{ return {given}; }}\n{body}";
        var index = marked.IndexOf("@@", StringComparison.Ordinal);
        var module = TrulicParser.Parse(marked.Replace("@@", "", StringComparison.Ordinal));
        var modules = imported ? new[] { TrulicParser.Parse("module Ids\n" + aliases), module } : new[] { module };
        if (differentBase)
        {
            DifferentBaseAliasDiagnostics.AssertBaseline($"slot|{shape}|{site}|{reverse}|{imported}", SemanticAnalyzer.Analyze(modules).Diagnostics);
            return;
        }
        var message = shape == "{0}" && !differentBase && site != "argument"
            ? $"`Other()` is `{source}`, and this slot is `{target}`: an alias converts to its base, never to another alias"
            : $"`Other()` cannot land at `{slot}`: sibling aliases `{source}` and `{target}` never coerce to each other";
        Assert.Equal([new Diagnostic(site == "argument" ? DiagnosticCodes.DistinctAliasMixing : DiagnosticCodes.DeclaredTypeMismatch,
            message,
            DiagnosticSeverity.Error, new SourceLocation(marked[..index].Count(c => c == '\n') + 1, index - marked.LastIndexOf('\n', index)))],
            SemanticAnalyzer.Analyze(modules).Diagnostics);
    }
}
