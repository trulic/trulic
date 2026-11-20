using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A private declaration (#1247) emits as <c>internal</c>: the host cannot
/// call or name it. The emitted project is compiled and loaded, and its whole
/// host surface, every exported type and every public member of the
/// module's types, is pinned, beside the accessibility of every type the
/// module declares.
/// </summary>
public class PrivateDeclarationEmitTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PrivateAndPublicImports_EmitThePublicFieldType(bool reverse)
    {
        var imports = reverse ? "import Links.Right\nimport Links.Left" : "import Links.Left\nimport Links.Right";
        var modules = new[] {
            "module Links.Left\nprivate shape Item { V: Integer }",
            "module Links.Right\nshape Item { V: String }",
            $"module Links.Use\n{imports}\nshape Box {{ Value: Item }}"
        }.Select(TrulicParser.Parse).ToList();
        Assert.Empty(SemanticAnalyzer.Analyze(modules).Diagnostics);
        var emitted = CodeGenPipeline.EmitProject(modules, modules.Select(m => m.Name + ".trulic").ToList(), config: null).ToList();
        var compilation = CSharpCompilation.Create("PublicImport_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)), RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, stream, emitted, "private and public imports");
        var assembly = Assembly.Load(stream.ToArray());
        Assert.Equal("Links.Right.Item", assembly.GetType("Links.Use.Box")!.GetProperty("Value")!.PropertyType.FullName);
    }

    private const string Lib = """
        module Probe.Emit

        private type Cents: Integer
          check value >= 0 rejects "negative"

        type Dollars: Integer

        private shape Box {
          Size: Integer

          example One {
            Size: 1
          }
        }

        shape Crate {
          Size: Integer
        }

        private entity Order {
          OrderId: Uuid
        }

        private union Light {
          Red
          Green
        }

        union Signal {
          Go
          Stop
        }

        private union Boxed(Box)

        private enum Level {
          Low
          High
        }

        private error Oops {
          Bad
        }

        private trait Named {
          Name: String
        }

        private shape Tag: Named {
          Name: String
        }

        shape Label: Named {
          Name: String
        }

        private pure Helper(n: Integer): Integer
        {
          return n + 1;
        }

        private pure Risky(n: Integer): Integer
          rejects Oops
          check n > 0 rejects Oops.Bad
          verify "its own rows" {
            (1) == 1
            (0) rejects Oops.Bad
          }
        {
          return n;
        }

        pure Visible(n: Integer): Integer
          verify "through the helpers" {
            (1) == 2
          }
        {
          return Helper(n);
        }
        """;

    private static Assembly CompileAndLoad()
    {
        var module = TrulicParser.Parse(Lib)!;
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.Empty(analysis.Diagnostics.Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));

        var emitted = CodeGenPipeline.EmitProject([module], ["Probe.Emit.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "PrivateEmit_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "private declarations");
        return Assembly.Load(peStream.ToArray());
    }

    /// <summary>Each private declaration, its companions and its case
    /// classes are internal, or nested in an internal type; the host sees the
    /// public declarations and the one public function, and no private
    /// function on the functions class.</summary>
    private static readonly string[] Expected =
    [
        "== declared",
        "internal Box",
        "internal Boxed",
        "internal BoxedWireForm",
        "internal Cents",
        "internal INamed",
        "internal Level",
        "internal LevelBoundary",
        "internal Light",
        "internal Oops",
        "internal Order",
        "internal Tag",
        "public Crate",
        "public Dollars",
        "public EmitFunctions",
        "public Label",
        "public Light+Variants",
        "public Light+Variants+Green",
        "public Light+Variants+Red",
        "public Oops+Variants",
        "public Oops+Variants+Bad",
        "public Signal",
        "public Signal+Variants",
        "public Signal+Variants+Go",
        "public Signal+Variants+Stop",
        "== exported",
        "Probe.Emit.Crate",
        "Probe.Emit.Dollars",
        "Probe.Emit.EmitFunctions",
        "Probe.Emit.Label",
        "Probe.Emit.Signal",
        "Probe.Emit.Signal+Variants",
        "Probe.Emit.Signal+Variants+Go",
        "Probe.Emit.Signal+Variants+Stop",
        "== host functions",
        "Probe.Emit.EmitFunctions.Visible",
    ];

    /// <summary>The type's own accessibility; a nested public type of an
    /// internal type is as unreachable as its owner, which its line beside
    /// the owner's shows.</summary>
    private static string Access(Type t) =>
        t.IsPublic || t.IsNestedPublic ? "public"
        : t.IsNotPublic || t.IsNestedAssembly ? "internal"
        : "other";

    [Fact]
    public void EveryPrivateDeclaration_EmitsInternal_AndTheHostSurfaceHoldsOnlyThePublicOnes()
    {
        var assembly = CompileAndLoad();
        var declared = assembly.GetTypes()
            .Where(t => t.Namespace == "Probe.Emit"
                && !t.FullName!.Contains('<', StringComparison.Ordinal)
                && !t.Name.StartsWith("__", StringComparison.Ordinal))
            .Select(t => $"{Access(t)} {t.FullName![(t.Namespace!.Length + 1)..]}")
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();
        var exported = assembly.GetExportedTypes()
            .Select(t => t.FullName!)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();
        var functions = assembly.GetExportedTypes()
            .Where(t => t.Name.EndsWith("Functions", StringComparison.Ordinal))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Select(m => $"{t.FullName}.{m.Name}"))
            .Distinct()
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();

        string[] actual = [
            "== declared", .. declared,
            "== exported", .. exported,
            "== host functions", .. functions,
        ];
        Assert.Equal(Expected, actual);
    }
    [Fact]
    public void VisibilitySurfaceAxes_CoverTheDeclaredOwnersAndTypeKinds()
    {
        var ast = typeof(Trulic.Compiler.Ast.AstNode);
        var types = ast.Assembly.GetTypes().Where(ast.IsAssignableFrom).ToArray();
        Assert.Equal(new[] { "EntityDecl", "ShapeDecl", "UnionDecl" }, types
            .Where(t => t.GetProperty("Transitions") is not null).Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "EntityDecl", "EnumDecl", "ErrorDecl", "ShapeDecl", "TraitDecl", "TypeAliasDecl", "UnionDecl" }, types
            .Where(t => t.GetProperty("Visibility") is not null && t != typeof(Trulic.Compiler.Ast.FunctionDecl))
            .Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.Equal(3, Enum.GetValues<Trulic.Compiler.Ast.Visibility>().Length);
        Assert.Equal(420, TransitionVisibilitySurfaces().Count());
        Assert.Equal(216, RejectionVisibilitySurfaces().Count());
        Assert.Equal(18, FactVisibilitySurfaces().Count());
    }

    public static IEnumerable<object[]> TransitionVisibilitySurfaces()
    {
        foreach (var carrier in new[] { "shape", "entity", "union", "decorated shape", "decorated entity" })
        foreach (var visibility in Enum.GetValues<Trulic.Compiler.Ast.Visibility>())
        foreach (var hidden in new[] { false, true })
        foreach (var secretKind in new[] { "type", "shape", "entity", "union", "enum", "error", "trait" })
        foreach (var nested in new[] { false, true })
            yield return [carrier, visibility, hidden, secretKind, nested];
    }

    [Theory]
    [MemberData(nameof(TransitionVisibilitySurfaces))]
    public void TransitionParameters_RespectVisibility(string carrier, Trulic.Compiler.Ast.Visibility visibility,
        bool hidden, string secretKind, bool nested)
    {
        const string reference = "~Secret";
        var type = nested ? $"List<{reference}>" : reference;
        var secret = secretKind switch
        {
            "type" => "type Secret: Integer",
            "entity" => "entity Secret { Id: Uuid }",
            "union" or "error" => $"{secretKind} Secret {{ One }}",
            "enum" => "enum Secret { Low }",
            _ => $"{secretKind} Secret {{ Value: Integer }}",
        };
        var command = $"Finish(secret: {type}): Ready => Done";
        var decorated = carrier.StartsWith("decorated", StringComparison.Ordinal);
        var kind = carrier.Split(' ')[^1];
        var status = $"union Flow {{\n Ready\n Done\n{(decorated ? $" transitions {{\n {command}\n }}" : "")}\n}}";
        var surface = kind == "union" ? $"union Surface {{\n Ready\n Done\n transitions {{\n {command}\n }}\n}}"
            : $"{kind} Surface {{\n {(kind == "entity" ? "Id: Uuid" : "")}\n State: Flow\n transitions on State {{\n {(decorated ? "" : command)}\n }}\n}}";
        SurfaceCase($"module Probe.Surface\n{(hidden ? "private " : "")}{secret}\n{status}\n{surface}",
            visibility, hidden, decorated ? ["Flow", "Surface"] : ["Surface"],
            decorated ? ["Flow", "Surface"] : ["Surface"], "transition 'Finish' parameter 'secret'", "Secret");
    }

    public static IEnumerable<object[]> RejectionVisibilitySurfaces()
    {
        foreach (var surface in new[] { "function error", "function landing", "alias check", "shape check", "entity check",
            "shape arrow", "entity arrow", "union arrow", "shape otherwise", "entity otherwise", "union otherwise", "fact rejection", "function landing shape", "function landing entity", "decorated shape", "decorated entity", "decorated clauses shape", "decorated clauses entity" })
        foreach (var visibility in Enum.GetValues<Trulic.Compiler.Ast.Visibility>())
        foreach (var hidden in new[] { false, true })
        foreach (var qualified in new[] { false, true })
            yield return [surface, visibility, hidden, qualified];
    }

    [Theory]
    [MemberData(nameof(RejectionVisibilitySurfaces))]
    public void RejectionOwners_RespectVisibility(string form, Trulic.Compiler.Ast.Visibility visibility, bool hidden, bool qualified)
    {
        var landing = form.StartsWith("function landing", StringComparison.Ordinal);
        var owner = landing ? "Secret" : "Fault";
        var prefix = qualified ? "Probe.Surface." : "";
        var channel = landing ? (qualified ? "Bad" : "Secret.Bad") : (qualified ? "Fault.Bad" : "Fault");
        var member = prefix + owner + ".Bad";
        var prelude = landing ? "type Secret: Integer\n check value > 0 rejects Bad(\"positive\")"
            : "error Fault { Bad }";
        if (form is "function landing shape" or "function landing entity")
            prelude = $"{form.Split(' ')[^1]} Secret {{\n {(form.EndsWith("entity", StringComparison.Ordinal) ? "Id: Uuid" : "")}\n Value: Integer\n check Value > 0 rejects Bad(\"positive\")\n}}";
        var landed = form == "function landing shape" ? "Secret { Value: n }"
            : form == "function landing entity" ? "Secret { Value: n, Id: \"11111111-1111-1111-1111-111111111111\" }" : "Secret(n)";
        string surface;
        string position;
        if (form.StartsWith("function", StringComparison.Ordinal))
        {
            surface = $"pure Surface(n: Integer): Integer rejects ~{channel}\n"
                + $" verify \"rows\" {{ (1) == 1\n (0) rejects {member} }}\n"
                + (landing ? $"{{ let value = {landed}; return n; }}" : $" check n > 0 rejects {member}\n{{ return n; }}");
            position = "rejects clause";
        }
        else if (form.EndsWith("check", StringComparison.Ordinal))
        {
            surface = form == "alias check" ? $"type Surface: Integer\n check value > 0 rejects ~{member}"
                : $"{form.Split(' ')[0]} Surface {{\n {(form == "entity check" ? "Id: Uuid" : "")}\n Value: Integer\n check Value > 0 rejects ~{member}\n}}";
            position = "check rejection";
        }
        else
        {
            var kind = form.Split(' ')[0];
            var state = kind == "union" ? "Ready" : "Surface { State: Flow.Ready"
                + (kind == "entity" ? ", Id: \"11111111-1111-1111-1111-111111111111\"" : "") + " }";
            var result = kind == "union" ? "Done" : "{ State: Flow.Done }";
            var rows = $"verify \"rows\" {{ Finish({state}, 1) is {result}\n Finish({state}, 0) rejects {member}\n }}";
            var entry = form.EndsWith("otherwise", StringComparison.Ordinal)
                ? $"Finish(n: Integer) {{\n Ready => Done when n > 0\n otherwise rejects ~{member}\n }}"
                : $"Finish(n: Integer): Ready => Done\n check n > 0 rejects ~{member}";
            entry += "\n" + rows;
            if (form.StartsWith("decorated clauses", StringComparison.Ordinal))
            {
                var start = "Surface { State: Flow.Ready" + (form.EndsWith("entity", StringComparison.Ordinal) ? ", Id: \"11111111-1111-1111-1111-111111111111\"" : "") + " }";
                var back = start.Replace("Flow.Ready", "Flow.Done", StringComparison.Ordinal);
                surface = $"union Flow {{\n Ready\n Done\n transitions {{ Finish(n: Integer) {{ Ready => Done\n Done => Ready }} }}\n}}\n{form.Split(' ')[^1]} Surface {{\n {(form.EndsWith("entity", StringComparison.Ordinal) ? "Id: Uuid" : "")}\n State: Flow\n transitions on State {{\n Finish\n check n > 0 rejects ~{member}\n verify \"rows\" {{ Finish({start}, 1) is {{ State: Flow.Done }}\n Finish({back}, 1) is {{ State: Flow.Ready }}\n Finish({start}, 0) rejects {member}\n }}\n }}\n}}";
                position = "transition rejection";
            }
            else if (form.StartsWith("decorated", StringComparison.Ordinal))
            {
                entry = $"Finish(n: Integer): Ready => Done\n check n > 0 rejects ~{member}\n verify \"rows\" {{ Finish(Ready, 1) is Done\n Finish(Ready, 0) rejects {member}\n }}";
                surface = $"union Flow {{\n Ready\n Done\n transitions {{\n {entry}\n }}\n}}\n{form.Split(' ')[^1]} Surface {{\n {(form.EndsWith("entity", StringComparison.Ordinal) ? "Id: Uuid" : "")}\n State: Flow\n ^transitions on State {{ }}\n}}";
                position = "transition rejection";
            }
            else if (form == "fact rejection")
            {
                surface = $"union Event {{ Tick(N: Integer) }}\nunion Surface {{\n Ready\n Done\n transitions {{\n Event {{\n Tick t: _ => Done\n check t.N > 0 rejects ~{member}\n }}\n verify \"rows\" {{ [Event.Tick(1)] from Ready is Done\n [Event.Tick(0)] from Ready rejects {member}\n }}\n }}\n}}";
                position = "fact rejection";
            }
            else
            {
                surface = kind == "union" ? $"union Surface {{\n Ready\n Done\n transitions {{\n {entry}\n }}\n}}"
                    : $"union Flow {{\n Ready\n Done\n}}\n{kind} Surface {{\n {(kind == "entity" ? "Id: Uuid" : "")}\n State: Flow\n transitions on State {{\n {entry}\n }}\n}}";
                position = "transition rejection";
            }
        }
        SurfaceCase($"module Probe.Surface\n{(hidden ? "private " : "")}{prelude}\n{surface}", visibility,
            hidden, form.StartsWith("decorated", StringComparison.Ordinal) ? ["Flow", "Surface"] : ["Surface"],
            form.StartsWith("decorated", StringComparison.Ordinal) && !form.StartsWith("decorated clauses", StringComparison.Ordinal) ? ["Flow", "Surface"] : ["Surface"], position, owner);
    }

    public static IEnumerable<object[]> FactVisibilitySurfaces()
    {
        foreach (var carrier in new[] { "shape", "entity", "union" })
        foreach (var visibility in Enum.GetValues<Trulic.Compiler.Ast.Visibility>())
        foreach (var hidden in new[] { false, true })
            yield return [carrier, visibility, hidden];
    }

    [Theory]
    [MemberData(nameof(FactVisibilitySurfaces))]
    public void FactParameters_RespectVisibility(string carrier, Trulic.Compiler.Ast.Visibility visibility, bool hidden)
    {
        var facts = "~Event { Tick: Ready => Ready }";
        var seed = carrier == "union" ? "init Ready" : "init { State: Flow.Ready"
            + (carrier == "entity" ? ", Id: \"11111111-1111-1111-1111-111111111111\"" : "") + " }";
        var surface = carrier == "union" ? $"union Surface {{ Ready\n transitions {{ {seed}\n {facts} }}\n}}"
            : $"union Flow {{ Ready }}\n{carrier} Surface {{ {(carrier == "entity" ? "Id: Uuid" : "")}\n State: Flow\n transitions on State {{ {seed}\n {facts} }}\n}}";
        SurfaceCase($"module Probe.Surface\n{(hidden ? "private " : "")}union Event {{ Tick }}\n{surface}",
            visibility, hidden, ["Surface"], ["Surface"], "fact parameter", "Event");
    }

    private static void SurfaceCase(string marked, Trulic.Compiler.Ast.Visibility visibility, bool hidden,
        string[] apiNames, string[] leakingNames, string position, string privateName)
    {
        var at = marked.IndexOf('~');
        Assert.Equal(at, marked.LastIndexOf('~'));
        var line = marked[..at].Count(c => c == '\n') + 1;
        var column = at - marked.LastIndexOf('\n', at);
        var caret = marked.IndexOf('^');
        var caretLine = caret < 0 ? line : marked[..caret].Count(c => c == '\n') + 1;
        var caretColumn = caret < 0 ? column : caret - marked.LastIndexOf('\n', caret);
        var source = marked.Remove(at, 1).Replace("^", "", StringComparison.Ordinal);
        var module = TrulicParser.Parse(source)!;
        module = module with { Declarations = module.Declarations.Select(d => d switch
        {
            Trulic.Compiler.Ast.FunctionDecl f when apiNames.Contains(f.Name) => f with { Visibility = visibility },
            Trulic.Compiler.Ast.TypeAliasDecl t when apiNames.Contains(t.Name) => t with { Visibility = visibility },
            Trulic.Compiler.Ast.ShapeDecl s when apiNames.Contains(s.Name) => s with { Visibility = visibility },
            Trulic.Compiler.Ast.EntityDecl e when apiNames.Contains(e.Name) => e with { Visibility = visibility },
            Trulic.Compiler.Ast.UnionDecl u when apiNames.Contains(u.Name) => u with { Visibility = visibility },
            _ => d,
        }).ToList() };
        var expected = hidden && visibility != Trulic.Compiler.Ast.Visibility.Private
            ? leakingNames.Select(name => $"TRULIC2177 Error {(caret >= 0 && name == "Surface" ? caretLine : line)}:{(caret >= 0 && name == "Surface" ? caretColumn : column)} '{name}' is {visibility.ToString().ToLowerInvariant()}, but its {position} names the private type '{privateName}': a module that reaches '{name}' cannot name '{privateName}'").ToArray()
            : [];
        var analysis = SemanticAnalyzer.Analyze([module]);
        var actual = analysis.Diagnostics
            .Select(d => $"{d.Code} {d.Severity} {d.Location.Line}:{d.Location.Column} {d.Message}").Order(StringComparer.Ordinal).ToArray();
        Assert.True(expected.Order(StringComparer.Ordinal).SequenceEqual(actual),
            "Expected:\n" + string.Join('\n', expected) + "\nActual:\n" + string.Join('\n', actual));
        if (expected.Length != 0) return;
        var emitted = CodeGenPipeline.EmitProject([module], ["Surface.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create("Surface_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)), RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, source);
    }

}
