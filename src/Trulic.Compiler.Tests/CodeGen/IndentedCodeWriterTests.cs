using System.Text.RegularExpressions;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>The writer the emitters write C# through, and the per-body state they emit the core IR with.</summary>
public sealed class IndentedCodeWriterTests
{
    [Fact]
    public void Blocks_IndentTheirLines_AndCloseAtTheLevelTheyOpened()
    {
        var writer = new IndentedCodeWriter(level: 1, newLine: "\n");
        using (writer.Block("if (ready)"))
        {
            writer.WriteLine("Go();");
            writer.WriteLine();
            using (writer.Block("switch (x)", closingSuffix: ";"))
                writer.Write("case 1: ").WriteLine("break;");
        }
        writer.WriteLine("Done();");

        Assert.Equal(
            "    if (ready)\n    {\n        Go();\n\n        switch (x)\n        {\n            case 1: break;\n        };\n    }\n    Done();\n",
            writer.ToString());
        Assert.Equal(1, writer.Level);
    }

    [Fact]
    public void Indent_RaisesTheLevel_WithoutBraces()
    {
        var writer = new IndentedCodeWriter(newLine: "\n");
        writer.WriteLine("return a");
        using (writer.Indent())
            writer.WriteLine("? b").WriteLine(": c;");

        Assert.Equal("return a\n    ? b\n    : c;\n", writer.ToString());
        Assert.Equal(0, writer.Level);
    }

    [Fact]
    public void Directives_StartAtColumnZero_AtAnyLevel()
    {
        var writer = new IndentedCodeWriter(level: 3, newLine: "\n");
        writer.WriteDirective("#line 12 \"a.trulic\"").WriteLine("x = 1;").WriteDirective("#line default");

        Assert.Equal("#line 12 \"a.trulic\"\n            x = 1;\n#line default\n", writer.ToString());
    }

    [Fact]
    public void Writer_RefusesALineBreakInsideALine_AndADirectiveMidLine()
    {
        var writer = new IndentedCodeWriter();

        Assert.Throws<ArgumentException>(() => writer.Write("a\nb"));
        Assert.Throws<ArgumentException>(() => writer.WriteDirective("line 1"));
        writer.Write("partial");
        Assert.Throws<InvalidOperationException>(() => writer.WriteDirective("#line default"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new IndentedCodeWriter(level: -1));
    }

    [Fact]
    public void Writer_EndsLinesWithThePlatformNewLine_ByDefault()
    {
        var writer = new IndentedCodeWriter();
        writer.WriteLine("a");

        Assert.Equal("a" + Environment.NewLine, writer.ToString());
    }

    private const string Shadowing = """
        module Emit.Names

        pure Pick(x: Integer, class: Integer): Integer
          verify "pick" {
            (1, 2) == 2
          }
        {
          return match Some(x) {
            Some(x) => x + class
            None => 0
          };
        }
        """;

    [Fact]
    public void ForBody_NamesEachLocal_ShadowedAndSyntheticOnesByTheirId()
    {
        var module = LowerClean(Shadowing);
        var pick = module.DeclarationsOf<CoreFunction>().Single();
        var context = new CoreEmitContext(module, new IndentedCodeWriter()).ForBody(pick.Locals);

        Assert.Equal(
            ["x", "@class", "__match2", "x__3"],
            pick.Locals.Select(context.NameOf));
        Assert.Equal(0, context.Branches!.Count);
        Assert.Equal([0, 1], new[] { context.Branches.Next(), context.Branches.Next() });
        Assert.Throws<InvalidOperationException>(() => context.NameOf(new CoreLocal(99, "stray", null, CoreLocalKind.Let)));
    }

    [Fact]
    public void ForBody_LeavesTheModuleContextAsItWas()
    {
        var module = LowerClean(Shadowing);
        var outer = new CoreEmitContext(module, new IndentedCodeWriter());
        var body = outer.ForBody(module.DeclarationsOf<CoreFunction>().Single().Locals);

        Assert.Null(outer.Branches);
        Assert.Throws<InvalidOperationException>(() => outer.NameOf(new CoreLocal(0, "x", null, CoreLocalKind.Parameter)));
        Assert.Same(outer.Writer, body.Writer);
        Assert.Same(outer.Module, body.Module);
    }

    private const string Landing = """
        module Emit.Landing

        error RadiusError {
          NotPositive
        }

        type RadiusKm: Integer
          check value > 0 rejects RadiusError.NotPositive

        pure Nested(n: Integer): Integer rejects RadiusError
          verify "nested" {
            (1) == 2
            (0) rejects RadiusError.NotPositive
          }
        {
          let r: RadiusKm = RadiusKm(n);
          return r.Value + 1;
        }
        """;

    /// <summary>The frame the writer builds for a body whose landing rejects through the caller is the frame the
    /// function emitter writes for it today, catch clause and all.</summary>
    [Fact]
    public void WriteLandingCatch_WritesTheFrameTheFunctionEmitterWrites()
    {
        var module = LowerClean(Landing);
        var nested = module.DeclarationsOf<CoreFunction>().Single();
        Assert.True(nested.Body!.NeedsLandingCatch);

        const string vc = EmittedTypeNames.VerificationContext;
        var writer = new IndentedCodeWriter(level: 3);
        new CoreEmitContext(module, writer).ForBody(nested.Locals)
            .WithLandingFrame(new LandingFrame("long", "RadiusError", ErrorIsUnion: false, value => $"{vc}.Exited<long, RadiusError>(__call, __stage, __line, {value})"))
            .WriteLandingCatch(nested.Body.NeedsLandingCatch, body => body.Writer.WriteLine("BODY"));

        var emitted = string.Concat(CodeGenPipeline.EmitProject([TrulicParser.Parse(Landing)], ["landing.trulic"]).Select(source => source.SourceText));
        var frame = Regex.Match(
            emitted,
            @"^ {12}try\r?\n {12}\{\r?\n(?:.*\r?\n)*? {12}\}\r?\n {12}catch \(global::Trulic\.Runtime\.LandingRejectionException __landing\)\r?\n {12}\{\r?\n.*\r?\n {12}\}\r?\n",
            RegexOptions.Multiline);
        Assert.True(frame.Success, emitted);
        var wrapped = Regex.Replace(frame.Value, @"(?<=^ {12}\{\r?\n)(?:.*\r?\n)*?(?= {12}\}\r?\n {12}catch)", "                BODY" + Environment.NewLine, RegexOptions.Multiline);
        Assert.Equal(wrapped, writer.ToString());
    }

    [Fact]
    public void WriteLandingCatch_WritesTheBodyAlone_WithoutAFrameOrANeed()
    {
        var module = LowerClean(Landing);
        var locals = module.DeclarationsOf<CoreFunction>().Single().Locals;

        var unframed = new IndentedCodeWriter(newLine: "\n");
        new CoreEmitContext(module, unframed).ForBody(locals).WriteLandingCatch(true, body => body.Writer.WriteLine("BODY"));
        var unneeded = new IndentedCodeWriter(newLine: "\n");
        new CoreEmitContext(module, unneeded).ForBody(locals)
            .WithLandingFrame(new LandingFrame("long", "E", ErrorIsUnion: true))
            .WriteLandingCatch(false, body => body.Writer.WriteLine("BODY"));

        Assert.Equal("BODY\n", unframed.ToString());
        Assert.Equal("BODY\n", unneeded.ToString());
        Assert.Equal(
            $"{EmittedTypeNames.Result}.Error<long, E>(E.From(k))", new LandingFrame("long", "E", ErrorIsUnion: true).Rejection("k"));
    }

    [Fact]
    public void CoreEmitContext_CollisionCheck_ComparesUnescapedKeywordIdentifiers()
    {
        var module = LowerClean(Landing);
        var locals = System.Collections.Immutable.ImmutableArray.Create(
            new CoreLocal(0, "class", null, CoreLocalKind.Parameter),
            new CoreLocal(1, "class__3", null, CoreLocalKind.Parameter),
            new CoreLocal(2, "other", null, CoreLocalKind.Parameter),
            new CoreLocal(3, "class", null, CoreLocalKind.PatternBinder));

        var context = new CoreEmitContext(module, new IndentedCodeWriter()).ForBody(locals);

        Assert.Equal("@class", context.NameOf(locals[0]));
        Assert.Equal("class__3", context.NameOf(locals[1]));
        Assert.Equal("other", context.NameOf(locals[2]));
        Assert.Equal("class__3_2", context.NameOf(locals[3]));
    }

    [Fact]
    public void ForBody_KeepsTheNamesOfLocalsThatKeepThem_AndNamesTheRestAroundThemAndTheReservedNames()
    {
        var module = LowerClean(Landing);
        var locals = System.Collections.Immutable.ImmutableArray.Create(
            new CoreLocal(0, "x", null, CoreLocalKind.LambdaParameter),
            new CoreLocal(1, "y", null, CoreLocalKind.Let),
            new CoreLocal(2, "x", null, CoreLocalKind.LambdaParameter),
            new CoreLocal(3, "x", null, CoreLocalKind.Let),
            new CoreLocal(4, "errors", null, CoreLocalKind.PatternBinder),
            new CoreLocal(5, "y", null, CoreLocalKind.PatternBinder));

        var context = new CoreEmitContext(module, new IndentedCodeWriter())
            .ForBody(locals, reserved: ["errors"], keepsName: local => local.Kind == CoreLocalKind.LambdaParameter);

        Assert.Equal(["x", "y", "x", "x__3", "errors__4", "y__5"], locals.Select(context.NameOf));
    }

    [Fact]
    public void WriteRendered_AppendsWholeRenderedLinesAsTheyStand()
    {
        var writer = new IndentedCodeWriter(level: 1, newLine: "\n");
        writer.WriteRendered(writer.CurrentIndent + "a();\n#line default\n");
        writer.WriteRenderedLine("b(\n        c);");
        writer.WriteRenderedText("g(\n        h)").WriteRenderedText(" ? i").WriteLine(";");

        Assert.Equal("    a();\n#line default\n    b(\n        c);\n    g(\n        h) ? i;\n", writer.ToString());
        Assert.Throws<ArgumentException>(() => writer.WriteRendered("    d();"));
        writer.Write("e");
        Assert.Throws<InvalidOperationException>(() => writer.WriteRendered("    f();\n"));
    }

    private static CoreModule LowerClean(string source)
    {
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        Assert.Empty(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        return CoreLowerer.Lower(result.Hir.Single());
    }
}
