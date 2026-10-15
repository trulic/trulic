using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The executing twin of
/// <c>TaintAnalyzerTests.WithUpdate_IntoUntaggedField_DrawsTRULIC2023_LikeTheConstruction</c>
/// (#979). A <c>with</c> update and the construction of the same value are one
/// flow, so the pipeline must answer them the same way: the same diagnostic
/// from analysis, and the same value out of the emitted code.
/// </summary>
public class TaintWithUpdateE2ETests
{
    public static IEnumerable<object[]> UpdateBases()
    {
        string[] bases = [
            "User { Email: email, Note: clean }",
            "u",
            "(u with { Email: email })",
            "box.User",
            "Identity(u)",
            "(if (true) { u } else { u })",
        ];
        foreach (var expression in bases)
        foreach (var field in new[] { "Email", "Note" })
        foreach (var value in new[] { "email", "clean" })
        foreach (var imported in new[] { false, true })
            yield return [expression, field, value, imported];
    }

    [Theory]
    [MemberData(nameof(UpdateBases))]
    public void WithUpdate_BaseResolution_PreservesFieldTaint(
        string expression, string field, string value, bool imported)
    {
        const string declarations = """
            tag PII propagates
            shape User {
              @PII
              Email: String
              Note: String
            }
            shape Box { @PII User: User }
            pure Identity(u: User): User
              verify "identity" { (User { Email: "private", Note: "public" }) is { Note: "public" } }
            { return u; }
            """;
        var source = $$"""
            module Test.Update
            {{(imported ? "import Test.Types" : declarations)}}
            pure Run(email: @PII String, clean: String): User
              verify "update" { ("private", "public") is { {{field}}: "{{(value == "email" ? "private" : "public")}}" } }
            {
              let u: User = User { Email: email, Note: clean };
              let box: Box = Box { User: u };
              return {{expression}} with { {{field}}: {{value}} };
            }
            """;
        var modules = imported
            ? new[] { TrulicParser.Parse("module Test.Types\n" + declarations), TrulicParser.Parse(source) }
            : new[] { TrulicParser.Parse(source) };
        var analysis = SemanticAnalyzer.Analyze(modules);
        var expected = field == "Note" && value == "email";
        var diagnostics = analysis.Diagnostics;
        if (expected)
        {
            var diagnostic = Assert.Single(diagnostics);
            Assert.Equal(DiagnosticCodes.TagPropagationViolation, diagnostic.Code);
            Assert.Equal("Propagating tag '@PII' on data flows into field 'Note' of 'User' which is not tagged with '@PII'", diagnostic.Message);
            Assert.Equal(Compiler.Diagnostics.DiagnosticSeverity.Warning, diagnostic.Severity);
            var lines = source.Split('\n');
            var line = Array.FindIndex(lines, text => text.Contains("return " + expression + " with", StringComparison.Ordinal));
            Assert.Equal(line + 1, diagnostic.Location.Line);
            Assert.Equal(lines[line].LastIndexOf(field + ": " + value, StringComparison.Ordinal) + 1, diagnostic.Location.Column);
        }
        else
        {
            Assert.Empty(diagnostics);
        }
        var assembly = CompileUpdate(analysis.Modules);
        var result = assembly.GetType("Test.Update.UpdateFunctions")!.GetMethod("Run")!.Invoke(null, ["private", "public"]);
        Assert.NotNull(result);
        Assert.Equal(field == "Email" && value == "clean" ? "public" : "private", result.GetType().GetProperty("Email")!.GetValue(result));
        Assert.Equal(expected ? "private" : "public", result.GetType().GetProperty("Note")!.GetValue(result));
    }

    private static Assembly CompileUpdate(IReadOnlyList<Compiler.Ast.ModuleDecl> modules)
    {
        var emitted = modules.SelectMany(module => CSharpEmitter.Emit(module, modules)).ToList();
        var compilation = CSharpCompilation.Create(
            "Update_" + Guid.NewGuid().ToString("N"),
            emitted.Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = CompilationCache.Emit(compilation, stream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return Assembly.Load(stream.ToArray());
    }

    public static IEnumerable<object[]> UpdateIndexes()
    {
        foreach (var prefix in new[] { "Items", "Groups[0].Items" })
        foreach (var expression in new[] { "u", "User { Email: email, Note: clean }" })
        foreach (var field in new[] { "Email", "Note" })
        foreach (var value in new[] { "email", "clean" })
            yield return [prefix, expression, field, value];
    }

    [Theory]
    [MemberData(nameof(UpdateIndexes))]
    public void WithUpdate_IndexExpressions_VisitNestedUpdates(
        string prefix, string expression, string field, string value)
    {
        var source = $$"""
            module Test.Update
            tag PII propagates
            shape User {
              @PII
              Email: String
              Note: String
            }
            shape Group { @PII Items: List<User> }
            shape Basket {
              @PII Items: List<User>
              @PII Groups: List<Group>
            }
            pure IndexOf(u: User): Integer
              verify "first item" { (User { Email: "", Note: "" }) == 0 }
            { return 0; }
            pure Run(email: @PII String, clean: String): Basket
              verify "indexed update" {
                ("private", "public") is { Items: [User { Email: "private", Note: "{{(prefix == "Items" ? "x" : "public")}}" }] }
              }
            {
              let u: User = User { Email: email, Note: clean };
              let group: Group = Group { Items: [u] };
              let basket: Basket = Basket { Items: [u], Groups: [group] };
              return basket with { {{prefix}}[IndexOf({{expression}} with { {{field}}: {{value}} })].Note: "x" };
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        if (field == "Note" && value == "email")
        {
            var diagnostic = Assert.Single(analysis.Diagnostics);
            Assert.Equal(DiagnosticCodes.TagPropagationViolation, diagnostic.Code);
            Assert.Equal("Propagating tag '@PII' on data flows into field 'Note' of 'User' which is not tagged with '@PII'", diagnostic.Message);
            Assert.Equal(Compiler.Diagnostics.DiagnosticSeverity.Warning, diagnostic.Severity);
            var lines = source.Split('\n');
            var line = Array.FindIndex(lines, text => text.Contains("return basket with", StringComparison.Ordinal));
            Assert.Equal(line + 1, diagnostic.Location.Line);
            Assert.Equal(lines[line].LastIndexOf(field + ": " + value, StringComparison.Ordinal) + 1, diagnostic.Location.Column);
        }
        else
        {
            Assert.Empty(analysis.Diagnostics);
        }
        var assembly = CompileUpdate(analysis.Modules);
        var basket = assembly.GetType("Test.Update.UpdateFunctions")!.GetMethod("Run")!.Invoke(null, ["private", "public"]);
        Assert.NotNull(basket);
        var item = FirstFieldItem(basket, "Items");
        var nestedItem = FirstFieldItem(FirstFieldItem(basket, "Groups"), "Items");
        Assert.Equal(prefix == "Items" ? "x" : "public", item.GetType().GetProperty("Note")!.GetValue(item));
        Assert.Equal(prefix == "Items" ? "public" : "x", nestedItem.GetType().GetProperty("Note")!.GetValue(nestedItem));
    }

    private static object FirstFieldItem(object instance, string field) =>
        Assert.Single(((System.Collections.IEnumerable)instance.GetType().GetProperty(field)!.GetValue(instance)!).Cast<object>());

    private const string Module = """
        module Test.WithTaint

        tag PII propagates

        shape User {
          @PII
          Email: String
          Note: String
        }

        pure ViaWith(u: User): User
          verify "the update copies the email into the note" {
            (User { Email: "a@b", Note: "" }) is { Note: "a@b" }
          }
        {
          return u with { Note: u.Email };
        }

        pure ViaConstruction(u: User): User
          verify "the construction copies the email into the note" {
            (User { Email: "a@b", Note: "" }) is { Note: "a@b" }
          }
        {
          return User { Email: u.Email, Note: u.Email };
        }
        """;

    [Fact]
    public void WithUpdate_AndConstruction_DrawTheSameTRULIC2023()
    {
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse(Module)]);

        var violations = result.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.TagPropagationViolation)
            .ToList();

        Assert.Equal(2, violations.Count);
        Assert.All(violations, d => Assert.Equal(
            "Propagating tag '@PII' on data flows into field 'Note' of 'User' which is not tagged with '@PII'",
            d.Message));
        Assert.All(violations, d => Assert.Equal(Compiler.Diagnostics.DiagnosticSeverity.Warning, d.Severity));
        Assert.Equal([16, 24], violations.Select(d => d.Location.Line).OrderBy(l => l).ToList());
    }

    /// <summary>
    /// The rule reports a warning, so the program still emits and runs, and
    /// the two spellings produce one value. That is what makes the paired
    /// diagnostic above a statement about one flow rather than two rules.
    /// </summary>
    [Fact]
    public void WithUpdate_AndConstruction_ProduceTheSameValue()
    {
        var module = TrulicParser.Parse(Module);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);

        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var compilation = CSharpCompilation.Create(
            "WithTaintExec_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var emitResult = CompilationCache.Emit(compilation, peStream);
        Assert.True(emitResult.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                emitResult.Diagnostics
                    .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}")));

        var assembly = Assembly.Load(peStream.ToArray());
        var functions = assembly.GetType("Test.WithTaint.WithTaintFunctions");
        Assert.NotNull(functions);

        var userType = assembly.GetType("Test.WithTaint.User");
        Assert.NotNull(userType);
        var input = Activator.CreateInstance(userType!, "alice@example.com", "");

        var viaWith = functions!.GetMethod("ViaWith", BindingFlags.Public | BindingFlags.Static);
        var viaConstruction = functions.GetMethod("ViaConstruction", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(viaWith);
        Assert.NotNull(viaConstruction);

        var updated = viaWith!.Invoke(null, [input]);
        var constructed = viaConstruction!.Invoke(null, [input]);

        Assert.Equal(constructed, updated);
        Assert.Equal("alice@example.com", userType!.GetProperty("Note")!.GetValue(updated));
    }
}
