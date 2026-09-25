using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Round-trip pins for where a lowered UFCS call is EMITTED. A UFCS call
/// lowers a member access to a bare call (<c>value.Validate()</c> →
/// <c>Validate(value)</c>), and a bare name resolves only inside the module's
/// own <c>…Functions</c> class — so a lowering that happens inside a refined
/// alias struct, a shape record's <c>Validate</c>, a <c>…Transitions</c> class
/// or a projection class must carry that class or the emitted C# names nothing.
/// <para>
/// Two of the four sites fail LOUDLY (CS0103 / CS0119) and are caught by
/// compiling the fixture at all. The alias site fails SILENTLY: an alias emits
/// its own <c>public static bool Validate(TBase value)</c>, so an unqualified
/// lowered call to a user function named <c>Validate</c> binds to that instead
/// and recurses without a base case. It passes <c>compile check</c>, compiles
/// clean under Roslyn, and only dies at run time — with a stack overflow, which
/// is uncatchable and takes the process with it. The emitted-text assertion
/// below is therefore the pin that fails cleanly; the execution tests confirm
/// the call reaches the user's function and returns its answer.
/// </para>
/// <para>
/// The module under test is the codegen snapshot fixture
/// <c>ufcs-emit-target.trulic</c>, so the exact source whose emitted text is
/// pinned byte-for-byte by <c>CodegenSnapshotTests</c> is also executed here.
/// </para>
/// </summary>
public class UfcsEmitTargetE2ETests
{
    private const string ModuleName = "Test.UfcsEmitTarget";
    private const string FunctionsClass = "UfcsEmitTargetFunctions";

    // -----------------------------------------------------------------------
    // Emitted text — the silent site.
    // -----------------------------------------------------------------------

    [Fact]
    public void AliasValidate_CallsTheModuleFunction_NotItself()
    {
        var aliasFile = EmittedFile("PositivePoint.g.cs");
        var body = MethodBody(aliasFile, "public static bool Validate(Point value)");

        Assert.Contains($"{FunctionsClass}.Validate(value)", body, StringComparison.Ordinal);
        // The unqualified spelling is the self-recursive one: inside
        // `PositivePoint.Validate` a bare `Validate(value)` is this very method.
        Assert.DoesNotContain("!(Validate(value))", body, StringComparison.Ordinal);
    }

    [Theory]
    // Every emit target outside the functions class, and the call each lowers.
    [InlineData("PositivePoint.g.cs", "UfcsEmitTargetFunctions.Validate(value)")]
    [InlineData("Amount.g.cs", "UfcsEmitTargetFunctions.Positive(V)")]
    [InlineData("Crate.g.cs", "UfcsEmitTargetFunctions.BigEnough(self.V)")]
    [InlineData("CounterProjection.g.cs", "UfcsEmitTargetFunctions.Bump(state)")]
    [InlineData("CounterProjection.g.cs", "UfcsEmitTargetFunctions.Double(evt.G)")]
    public void LoweredCall_IsQualifiedWithTheOwningFunctionsClass(string file, string expected)
        => Assert.Contains(expected, EmittedFile(file), StringComparison.Ordinal);

    [Fact]
    public void FunctionBodies_KeepTheirBareCalls()
    {
        // The qualification is scoped to declarations emitted OUTSIDE the
        // functions class; inside it a bare call already resolves to a sibling,
        // and qualifying there would churn every emitted function body.
        var functions = EmittedFile($"{FunctionsClass}.g.cs");
        Assert.DoesNotContain($"{FunctionsClass}.", functions, StringComparison.Ordinal);
    }

    [Fact]
    public void ConstraintDocs_RenderTheSourceSpelling_NotTheLoweredCall()
    {
        // The rewrite exists for the emitted code; a doc comment must read like
        // the source, and match the Markdown / JSON doc artifacts, which are
        // rendered from the un-rewritten AST.
        Assert.Contains(
            "<description>value.Validate() rejects CrateError.Invalid(&quot;not in the positive quadrant&quot;)</description>",
            EmittedFile("PositivePoint.g.cs"),
            StringComparison.Ordinal);
        Assert.Contains(
            "<description>V.Positive() rejects CrateError.Invalid(&quot;must be positive&quot;)</description>",
            EmittedFile("Amount.g.cs"),
            StringComparison.Ordinal);
    }

    [Theory]
    // Every constraint in the fixture whose condition lowers a UFCS call, as
    // the AUTHOR wrote it. The three surfaces below must all render this.
    [InlineData("value.Validate()")]
    [InlineData("V.Positive()")]
    public void ConstraintCondition_ReadsTheSame_OnAllThreeDocSurfaces(string sourceSpelling)
    {
        // `<remarks>` renders from the rewritten AST while the Markdown and
        // JSON artifacts render from the un-rewritten one, so the three can
        // disagree silently — qualifying the lowered call moved the C# doc
        // comment to `…Functions.Validate(value)` while the artifacts kept the
        // source spelling, and nothing compared them. Asserting each surface
        // separately pins three facts; asserting they AGREE pins the invariant.
        // Doc-comment lines only — the emitted *code* legitimately contains the
        // lowered call, so comparing whole files would assert nothing.
        var xmlDoc = string.Join("\n", Emitted.Value
            .SelectMany(e => e.SourceText.Split('\n'))
            .Where(l => l.Contains("<description>", StringComparison.Ordinal)));
        var (markdown, json) = DocArtifacts.Value;

        Assert.Contains(XmlEscape(sourceSpelling), xmlDoc, StringComparison.Ordinal);
        Assert.Contains(sourceSpelling, markdown, StringComparison.Ordinal);
        Assert.Contains(JsonEscape(sourceSpelling), json, StringComparison.Ordinal);

        // …and the lowered spelling reaches none of them.
        var lowered = LoweredSpelling(sourceSpelling);
        Assert.DoesNotContain(lowered, xmlDoc, StringComparison.Ordinal);
        Assert.DoesNotContain(lowered, markdown, StringComparison.Ordinal);
        Assert.DoesNotContain(lowered, json, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>x.F()</c> as the emitter would lower it: <c>Functions.F(x)</c>. A doc
    /// surface rendering this instead of the source spelling is the regression.
    /// </summary>
    private static string LoweredSpelling(string sourceSpelling)
    {
        var dot = sourceSpelling.IndexOf('.');
        var receiver = sourceSpelling.Substring(0, dot);
        var method = sourceSpelling.Substring(dot + 1).TrimEnd('(', ')');
        return $"{FunctionsClass}.{method}({receiver})";
    }

    private static string XmlEscape(string s) => s.Replace("\"", "&quot;", StringComparison.Ordinal);

    private static string JsonEscape(string s) => s.Replace("\"", "\\u0022", StringComparison.Ordinal);

    // -----------------------------------------------------------------------
    // Execution — the lowered call reaches the user's function.
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("Up", true)]
    [InlineData("Origin", false)]
    public void RefinedAlias_ValidatesThroughTheModuleFunction(string example, bool expected)
    {
        var validate = Type("PositivePoint")
            .GetMethod("Validate", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(expected, (bool)validate.Invoke(null, [Example("Point", example)])!);
    }

    [Fact]
    public void RefinedAlias_CreateRejectsTheExcludedValue()
    {
        var create = Type("PositivePoint").GetMethod("Create", BindingFlags.Public | BindingFlags.Static)!;
        Assert.NotNull(create.Invoke(null, [Example("Point", "Up")]));

        var thrown = Assert.Throws<TargetInvocationException>(
            () => create.Invoke(null, [Example("Point", "Origin")]));
        Assert.IsType<AliasValidationException>(thrown.InnerException);
    }

    [Theory]
    [InlineData(5L, 0)]
    [InlineData(0L, 1)]
    public void ShapeCheck_ValidatesThroughTheModuleFunction(long v, int expectedErrors)
    {
        var amount = Activator.CreateInstance(Type("Amount"), v)!;
        var errors = (System.Collections.ICollection)amount.GetType()
            .GetMethod("Validate", BindingFlags.Public | BindingFlags.Instance)!
            .Invoke(amount, null)!;
        Assert.Equal(expectedErrors, errors.Count);
    }

    [Theory]
    [InlineData("Big", true)]
    [InlineData("Small", false)]
    public void TransitionCheck_ReadsTheHostFieldThroughSelf(string example, bool expectOk)
    {
        // `check V.BigEnough()` lowers to `BigEnough(self.V)`: the call needs
        // the functions class, and the receiver needs `self` — the two halves
        // of the same emit-target question.
        var result = Type("CrateTransitions")
            .GetMethod("Seal", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [Example("Crate", example)])!;
        var isError = (bool)result.GetType()
            .GetProperty("IsError", BindingFlags.Public | BindingFlags.Instance)!
            .GetValue(result)!;
        Assert.Equal(expectOk, !isError);
    }

    [Theory]
    [InlineData(3L, 7L)]    // Bump(state) -> 1, plus Double(3) -> 6
    [InlineData(0L, 1L)]
    public void ProjectionHandler_LowersCallsOnStateAndOnTheEventPayload(long tick, long expectedTotal)
    {
        var projection = Type("CounterProjection");
        var initial = projection.GetProperty("Initial", BindingFlags.Public | BindingFlags.Static)!
            .GetValue(null)!;
        var @event = Type("Ev").GetMethod("Tick", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [tick])!;

        var next = projection.GetMethod("Apply", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [initial, @event])!;
        var total = next.GetType().GetProperty("Total", BindingFlags.Public | BindingFlags.Instance)!
            .GetValue(next)!;
        Assert.Equal(expectedTotal, (long)total);
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private static readonly string FixturePath =
        Path.Combine(AppContext.BaseDirectory, "snapshots", "ufcs-emit-target.trulic");

    private static readonly Lazy<List<(string HintName, string SourceText)>> Emitted =
        new(() => EmitFixture(File.ReadAllText(FixturePath)));

    private static readonly Lazy<Assembly> Compiled = new(() => CompileEmitted(Emitted.Value));

    private static readonly Lazy<(string Markdown, string Json)> DocArtifacts = new(() =>
    {
        ModuleDecl module = TrulicParser.Parse(File.ReadAllText(FixturePath));
        var analysis = SemanticAnalyzer.Analyze([module]);
        return (DocumentationMarkdownEmitter.Emit(module),
                DocumentationJsonEmitter.Emit([module], analysis));
    });

    private static string EmittedFile(string hintName) =>
        Emitted.Value.Single(e => e.HintName == hintName).SourceText;

    /// <summary>
    /// The body of the method whose signature line is
    /// <paramref name="signature"/>, from its opening brace to the matching
    /// close — so an assertion about one method cannot be satisfied by text
    /// belonging to another.
    /// </summary>
    private static string MethodBody(string source, string signature)
    {
        var at = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(at >= 0, $"Signature not found in emitted source: {signature}");
        var open = source.IndexOf('{', at);
        Assert.True(open >= 0, $"No body follows: {signature}");

        var depth = 0;
        for (var i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0)
                return source.Substring(open, i - open + 1);
        }
        throw new InvalidOperationException($"Unbalanced body for: {signature}");
    }

    private static Type Type(string name) =>
        Compiled.Value.GetType($"{ModuleName}.{name}")
        ?? throw new InvalidOperationException($"Type '{ModuleName}.{name}' not found");

    private static object Example(string typeName, string exampleName) =>
        Type(typeName).GetField(exampleName, BindingFlags.Public | BindingFlags.Static)!
            .GetValue(null)!;

    private static List<(string HintName, string SourceText)> EmitFixture(string trulicSource)
    {
        ModuleDecl module = TrulicParser.Parse(trulicSource);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Unexpected analysis errors:\n" + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);
        return emitted;
    }

    private static Assembly CompileEmitted(List<(string HintName, string SourceText)> emitted)
    {
        var trees = emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)).ToList();
        var compilation = CSharpCompilation.Create(
            "UfcsEmitTarget_" + Guid.NewGuid().ToString("N"),
            trees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted,
            "A lowered UFCS call emitted C# that does not compile");
        pe.Seek(0, SeekOrigin.Begin);
        return Assembly.Load(pe.ToArray());
    }
}
