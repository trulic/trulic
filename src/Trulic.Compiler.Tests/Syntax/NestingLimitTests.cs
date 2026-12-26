using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>ADR-0104: code that nests too deep gets one diagnostic, and the deepest code that parses passes every
/// stage on the stack of a pool thread.</summary>
public sealed class NestingLimitTests
{
    // The stack that .NET gives a pool thread.
    private const int PoolThreadStack = 1536 << 10;

    [Theory]
    [InlineData("parentheses")]
    [InlineData("not")]
    [InlineData("sum")]
    [InlineData("and")]
    [InlineData("receiver calls")]
    [InlineData("calls")]
    [InlineData("match")]
    [InlineData("match subject")]
    [InlineData("match subject that binds")]
    [InlineData("match subject that binds at each level")]
    [InlineData("match subject of receiver calls")]
    [InlineData("if")]
    [InlineData("else if")]
    [InlineData("conditional")]
    [InlineData("list")]
    [InlineData("lambda")]
    [InlineData("type")]
    [InlineData("pattern")]
    public void TheDeepestCodeThatParses_PassesEveryStage_AndOneMoreLevelIsRefused(string construct)
    {
        var deepest = 0;
        for (var step = 256; step > 0; step /= 2)
            if (TrulicParser.TryParse(Nested(construct, deepest + step)).Diagnostics.Count == 0)
                deepest += step;
        Assert.InRange(deepest, 40, 256);

        var refused = Assert.Single(TrulicParser.TryParse(Nested(construct, deepest + 1)).Diagnostics);
        Assert.Equal(DiagnosticCodes.NestsTooDeep, refused.Code);
        Assert.Equal("this code nests more than 256 levels deep", refused.Message);

        Assert.Equal([], ErrorsOnAPoolThread(Nested(construct, deepest)));
    }

    /// <summary>A call of a value reaches the same depth in the binder, on the path that reports it.</summary>
    [Fact]
    public void TheDeepestCallOfAValue_GetsOneDiagnostic() =>
        Assert.Equal(
            ["TRULIC2157 `a` is a value, and only a function can be called"],
            ErrorsOnAPoolThread(Nested("call of a value", 240)));

    /// <summary>The editor parses each keystroke, so the refusal of a long unfinished nest must not cost its square.</summary>
    [Theory]
    [InlineData("parentheses")]
    [InlineData("sum")]
    [InlineData("match")]
    [InlineData("list")]
    public void CodeFarPastTheLimit_GetsOneDiagnostic(string construct)
    {
        var refused = Assert.Single(TrulicParser.TryParse(Nested(construct, 20_000)).Diagnostics);

        Assert.Equal(DiagnosticCodes.NestsTooDeep, refused.Code);
    }

    private static string[] ErrorsOnAPoolThread(string source)
    {
        string[] errors = ["the stages did not run"];
        var thread = new Thread(() => errors = ErrorsOfEveryStage(source), PoolThreadStack);
        thread.Start();
        thread.Join();
        return errors;
    }

    private static string[] ErrorsOfEveryStage(string source)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Message}")
            .ToArray();
        if (errors.Length > 0) return errors;
        Formatter.Format(source);
        DocSystemBuilder.Build(analysis.Modules);
        CodeGenPipeline.EmitProject(analysis.Modules, ["Nest.trulic"], null, EmitMode.Verification);
        return [];
    }

    private static string Nested(string construct, int depth)
    {
        string Times(string text) => string.Concat(Enumerable.Repeat(text, depth));
        var (declarations, body) = construct switch
        {
            "parentheses" => ("", $"return {Times("(")}a{Times(")")}"),
            "not" => ("", $"return {Times("!(")}b{Times(")")} ? 1 : a"),
            "sum" => ("", $"return a{Times(" + a")}"),
            "and" => ("", $"return b{Times(" && b")} ? 1 : a"),
            "receiver calls" => ("", $"return xs{Times(".filter(x => x > 0)")}.sum(x => x)"),
            "calls" => ("pure G(a: Integer): Integer { return a\n  verify \"g\" { (1) == 1 } }\n",
                $"return {Times("G(")}a{Times(")")}"),
            "call of a value" => ("", $"return a{Times("()")}"),
            "match" => ("", $"return {Times("match a { 1 => ")}a{Times(", _ => 1 }")}"),
            "match subject" => ("", $"return {Times("match ")}a{Times(" { 1 => 1, _ => 0 }")}"),
            "match subject that binds" => ("",
                $"return {Times("match ")}a {{ 1 => 1, x => x }}{string.Concat(Enumerable.Repeat(" { 1 => 1, _ => 0 }", depth - 1))}"),
            "match subject that binds at each level" => ("", $"return {Times("match ")}a{Times(" { 1 => 1, x => x }")}"),
            "match subject of receiver calls" => ("",
                $"return match xs{Times(".filter(x => x > 0)")}.sum(x => x) {{ 1 => 1, x => x }}"),
            "if" => ("", $"{Times("if (b) { ")}return 1{Times(" }")}\n  return a"),
            "else if" => ("", string.Concat(Enumerable.Range(0, depth).Select(i => $"if (a == {i + 2}) {{ return {i} }} else "))
                + "{ return a }"),
            "conditional" => ("", $"return {Times("(b ? 1 : ")}a{Times(")")}"),
            "list" => ("", $"let l = {Times("[")}a{Times("]")}\n  return a"),
            "lambda" => ("", $"return {Times("xs.sum(x => ")}a{Times(")")}"),
            "type" => ($"shape R {{ X: {Times("List<")}Integer{Times(">")} }}\n", "return a"),
            "pattern" => ("", $"let o = {Times("Some(")}a{Times(")")}\n  return match o {{ {Times("Some(")}x{Times(")")} => x, _ => 1 }}"),
            _ => throw new ArgumentOutOfRangeException(nameof(construct), construct, "no such construct"),
        };
        return $$"""
            module Test.Nest

            {{declarations}}
            pure F(a: Integer, xs: List<Integer>, b: Boolean): Integer
            {
              {{body}}

              verify "one" { (1, [1], true) == 1 }
            }
            """;
    }
}
