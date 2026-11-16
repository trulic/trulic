using System.Text;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A path whose root names an example through an import spelling and through
/// a type of the same name has two readings (#1153).
/// <see cref="ModuleAnalysis.ExampleRoot"/> owns the root: with two readings
/// it gives none, and <c>TRULIC2130</c> refuses the path. With one reading,
/// analysis, the rewriter and the emitter read that one, and the program runs.
/// <para>
/// The spelling axis is <see cref="ImportBindings.QualifiersOf"/> of one
/// import. The namesake axis says which readings the module declares. The
/// position axis is a value (<c>return</c>), a <c>verify</c> row, an
/// <c>example</c> value, and a pattern in a <c>match</c> arm and in a
/// <c>table</c> row over a union, where a value path is <c>TRULIC2131</c>
/// (#1130). The binder axis names the root's head as a parameter, a lambda
/// parameter or a payload binder, which a PascalCase head cannot be (#1241,
/// D16).
/// </para>
/// <para>
/// The namesake, position and binder axes are hand-kept, not derived. A new
/// way to declare a reading, a new position that reads an example root, or a
/// new binder kind is not crossed here until an axis names it.
/// </para>
/// </summary>
public sealed class ExampleRootAmbiguityTests
{
    private const string Import = "import Probe.Lib as Wrap";

    /// <summary>Which readings of <c>{spelling}.Holder.Sample.S</c> exist.</summary>
    private static readonly IReadOnlyDictionary<string, string?> Namesakes = new Dictionary<string, string?>(StringComparer.Ordinal)
    {
        // A type named like the spelling's head, with the example the path names,
        // and the imported `Holder.Sample`: two readings.
        ["both"] = null,
        // The type named like the spelling's head has another example: the import reads.
        ["local-example-differs"] = "String",
        // The imported `Holder` has another example: the type reads.
        ["import-example-differs"] = "Integer",
        // No type named like the spelling's head: the import reads.
        ["no-local-type"] = "String",
        // No import: the type reads.
        ["no-import"] = "Integer",
    };

    private static readonly string[] Positions = ["value", "verify-row", "example-value", "pattern", "table-pattern"];

    private static readonly string[] Binders = ["parameter", "lambda", "payload", "pattern"];

    internal static IReadOnlyList<string> Spellings() =>
        ImportBindings.QualifiersOf(TrulicParser.Parse($"module Host.App\n\n{Import}\n").Imports[0]);

    [Fact]
    public void TheSpellings_AreTheAliasTheLastSegmentAndTheModulePath() =>
        Assert.Equal(["Wrap", "Lib", "Probe.Lib"], Spellings());

    public static TheoryData<string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var spelling in Spellings())
            foreach (var namesake in Namesakes.Keys)
                foreach (var position in Positions)
                    data.Add(spelling, namesake, position);
        return data;
    }

    [Fact]
    public void TheCells_AreEverySpellingNamesakeAndPosition() =>
        Assert.Equal(Spellings().Count * Namesakes.Count * Positions.Length, Cells().Count);

    [Theory]
    [MemberData(nameof(Cells))]
    public void AnExampleRoot_WithTwoReadingsIsRefused_AndWithOneReadingRuns(
        string spelling, string namesake, string position)
    {
        var path = $"{spelling}.Holder.Sample.S";
        var reads = Namesakes[namesake];
        var app = AppSource(spelling, namesake, position, reads ?? "Integer");
        var modules = new[] { TrulicParser.Parse(app), TrulicParser.Parse(LibSource(namesake)) };
        var (line, column) = LineAndColumn(app, path);
        var errors = Errors(modules);

        if (reads is null)
        {
            Assert.Equal([$"TRULIC2130 {line}:{column} {TwoReadings(spelling)}"], errors);
            return;
        }
        if (position is "pattern" or "table-pattern")
        {
            var subject = position == "pattern" ? "match subject 'n'" : "table input 'n'";
            Assert.Equal([$"TRULIC2131 {line}:{column} Pattern '{path}' is a value, not a variant of the "
                + $"{subject}, whose type 'Mode' has variants. A pattern over a value of type "
                + "'Mode' is a variant of 'Mode' or `_`; compare with a value in an `if` instead."], errors);
            return;
        }
        Assert.Empty(errors);
        Assert.Equal("clean", InvariantClassifier.ClassifySources(
            [("App.trulic", app), ("Lib.trulic", LibSource(namesake))]).Render());
        if (position != "verify-row")
            Assert.Equal(reads == "Integer" ? 3L : "ab", Run(modules));
    }

    public static TheoryData<string, string> BinderCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var spelling in Spellings())
            foreach (var binder in Binders)
                data.Add(spelling, binder);
        return data;
    }

    [Fact]
    public void TheBinderCells_AreEverySpellingAndBinder() =>
        Assert.Equal(Spellings().Count * Binders.Length, BinderCells().Count);

    /// <summary>
    /// A head spelled like an import qualifier is PascalCase, which a value
    /// name is not (#1241, D16), so no binder can take it any more. A
    /// parameter or a lambda parameter is <c>TRULIC2165</c>, once: its reads
    /// still resolve to it, so the path roots no example and nothing else is
    /// said. In a payload the spelling is a case, refused at the pattern
    /// (<c>TRULIC2100</c>), and the body's path then has both of its example
    /// readings (<c>TRULIC2130</c>). In a pattern the path is a value at a
    /// union subject, which is <c>TRULIC2131</c>, beside the parameter's
    /// <c>TRULIC2165</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(BinderCells))]
    public void AHeadSpelledLikeAQualifier_IsNoValueName(string spelling, string binder)
    {
        var path = $"{spelling}.Holder.Sample.S";
        var parts = path.Split('.');
        var head = parts[0];
        var bound = parts.Skip(1).ToArray();
        string TypeAt(int i) => i == bound.Length - 1 ? "Integer" : $"B{i + 1}";
        string ValueAt(int i) => i == bound.Length ? "7" : $"B{i} {{ {bound[i]}: {ValueAt(i + 1)} }}";
        var value = ValueAt(0);
        var app = new StringBuilder("module Host.App\n\n").Append(Import).Append("\n\n")
            .Append(LocalDeclarations(parts, parts[1]));
        for (var i = 0; i < bound.Length; i++)
            app.Append($"shape B{i} {{\n  {bound[i]}: {TypeAt(i)}\n}}\n\n");
        app.Append(binder switch
        {
            "parameter" => $"pure Get({head}: B0): Integer {{\n  return {path};\n}}\n\n"
                + $"pure Read(): Integer {{\n  return Get({value});\n}}\n",
            "lambda" => $"pure Read(): Integer {{\n  return [{value}].sum({head} => {path});\n}}\n",
            "payload" => $"union Box {{\n  Full(V: B0)\n  Empty\n}}\n\n"
                + $"pure Get(b: Box): Integer {{\n  return match b {{\n    Full({head}) => {path}\n    Empty => 0\n  }};\n}}\n\n"
                + $"pure Read(): Integer {{\n  return Get(Box.Full({value}));\n}}\n",
            _ => $"union Mode {{\n  On\n  Off\n}}\n\n"
                + $"pure Pick({head}: B0, n: Mode): Integer {{\n  return match n {{\n    {path} => 1\n    _ => 0\n  }};\n}}\n",
        });
        var source = app.ToString();
        var modules = new[] { TrulicParser.Parse(source), TrulicParser.Parse(LibSource("both")) };
        var (line, column) = LineAndColumn(source, path);
        var errors = Errors(modules);

        string[] expected = binder switch
        {
            "parameter" or "lambda" => ["TRULIC2165"],
            "payload" => ["TRULIC2077", "TRULIC2100", "TRULIC2130"],
            _ => ["TRULIC2131", "TRULIC2165"],
        };
        Assert.Equal(expected, errors.Select(e => e.Split(' ')[0]).Order(StringComparer.Ordinal).ToArray());
        if (binder == "pattern")
            Assert.Contains(errors, e => e.StartsWith($"TRULIC2131 {line}:{column} Pattern '{path}' is a value", StringComparison.Ordinal));
    }

    /// <summary>
    /// The advice names the import alias only when a rename of the alias
    /// removes the reading. When the alias equals the module's last segment,
    /// or another import spells the same qualifier, the rename leaves the
    /// reading, and the advice names the imported type.
    /// </summary>
    [Theory]
    [InlineData("alias", "import Probe.Lib as Wrap", "Wrap", "Probe.Lib", "the import alias 'Wrap'")]
    [InlineData("collapsed", "import Probe.Lib as Lib", "Lib", "Probe.Lib", "the type 'Holder' in the module 'Probe.Lib'")]
    [InlineData("shared", "import Probe.Wrap\nimport Probe.Lib as Wrap", "Wrap", "Probe.Wrap", "the type 'Holder' in the module 'Probe.Wrap'")]
    public void TheRenameAdvice_NamesTheAliasOnlyWhenItAloneSuppliesTheReading(
        string shape, string imports, string spelling, string declaring, string rename)
    {
        _ = shape;
        var path = $"{spelling}.Holder.Sample.S";
        var app = $"module Host.App\n\n{imports}\n\n{LocalDeclarations(path.Split('.'), "Holder")}"
            + $"pure Read(): Integer {{\n  return {path};\n}}\n";
        var modules = new[]
        {
            TrulicParser.Parse(app),
            TrulicParser.Parse(LibSource("both").Replace("module Probe.Lib", $"module {declaring}", StringComparison.Ordinal)),
            TrulicParser.Parse(declaring == "Probe.Lib" ? "module Probe.Wrap\n\nshape Other {\n  N: Integer\n}\n"
                : "module Probe.Lib\n\nshape Other {\n  N: Integer\n}\n"),
        };
        var (line, column) = LineAndColumn(app, path);
        Assert.Equal(
            [$"TRULIC2130 {line}:{column} '{path}' has two readings: '{spelling}.Holder' is the example "
             + $"'Holder' of the type '{spelling}', and '{spelling}.Holder.Sample' is the example 'Sample' "
             + $"of the type 'Holder' in the module '{declaring}'. Rename the type '{spelling}' or {rename}."],
            Errors(modules));
    }

    /// <summary>
    /// A root can have three readings: the bare type, and a qualifier at two
    /// lengths. The message counts them in words and lists them as a series.
    /// </summary>
    [Fact]
    public void ARootWithThreeReadings_ListsEachReading()
    {
        var app = """
            module Host.App

            import Probe.Lib
            import Other.Probe

            shape Probe {
              N: Integer

              example Lib {
                N: 2
              }
            }

            pure Read(): Integer {
              return Probe.Lib.Holder.Sample.S;
            }
            """;
        var modules = new[]
        {
            TrulicParser.Parse(app),
            TrulicParser.Parse(LibSource("both")),
            TrulicParser.Parse("""
                module Other.Probe

                shape Lib {
                  N: Integer

                  example Holder {
                    N: 1
                  }
                }
                """),
        };
        Assert.Equal(
            ["TRULIC2130 15:10 'Probe.Lib.Holder.Sample.S' has three readings: 'Probe.Lib' is the example "
             + "'Lib' of the type 'Probe', 'Probe.Lib.Holder' is the example 'Holder' of the type 'Lib' in "
             + "the module 'Other.Probe', and 'Probe.Lib.Holder.Sample' is the example 'Sample' of the type "
             + "'Holder' in the module 'Probe.Lib'. Rename the type 'Probe', the type 'Lib' in the module "
             + "'Other.Probe' or the type 'Holder' in the module 'Probe.Lib'."],
            Errors(modules));
    }

    private static List<string> Errors(IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> modules) =>
        SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}")
            .ToList();

    /// <summary>The whole message for <c>{spelling}.Holder.Sample.S</c> when
    /// the type named like the spelling's head declares the example after it.</summary>
    private static string TwoReadings(string spelling)
    {
        var parts = $"{spelling}.Holder.Sample.S".Split('.');
        var rename = spelling == "Wrap"
            ? "the import alias 'Wrap'"
            : "the type 'Holder' in the module 'Probe.Lib'";
        return $"'{spelling}.Holder.Sample.S' has two readings: '{parts[0]}.{parts[1]}' is the example "
            + $"'{parts[1]}' of the type '{parts[0]}', and '{spelling}.Holder.Sample' is the example "
            + $"'Sample' of the type 'Holder' in the module 'Probe.Lib'. Rename the type '{parts[0]}' "
            + $"or {rename}.";
    }

    private static string LibSource(string namesake) => $$"""
        module Probe.Lib

        shape Holder {
          S: String

          example {{(namesake == "import-example-differs" ? "Other" : "Sample")}} {
            S: "ab"
          }
        }
        """;

    private static string AppSource(string spelling, string namesake, string position, string type)
    {
        var path = $"{spelling}.Holder.Sample.S";
        var source = new StringBuilder("module Host.App\n\n");
        if (namesake != "no-import")
            source.Append(Import).Append("\n\n");
        if (namesake != "no-local-type")
            source.Append(LocalDeclarations(path.Split('.'), namesake == "local-example-differs" ? "Other" : path.Split('.')[1]));
        var literal = type == "Integer" ? "3" : "\"ab\"";
        source.Append(position switch
        {
            "value" => $"pure Read(): {type}\n  verify \"reads\" {{\n    () == {literal}\n  }}\n"
                + $"{{\n  return {path};\n}}\n",
            "verify-row" => $"pure Echo(n: {type}): {type}\n  verify \"row\" {{\n    ({path}) == {literal}\n  }}\n"
                + "{\n  return n;\n}\n",
            "example-value" => $"shape Box {{\n  V: {type}\n\n  example B {{\n    V: {path}\n  }}\n}}\n\n"
                + $"pure Read(): {type}\n  verify \"reads\" {{\n    () == {literal}\n  }}\n"
                + "{\n  return Box.B.V;\n}\n",
            "pattern" => $"union Mode {{\n  On\n  Off\n}}\n\n"
                + $"pure Pick(n: Mode): Integer {{\n  return match n {{\n    {path} => 1\n    _ => 0\n  }};\n}}\n",
            _ => $"union Mode {{\n  On\n  Off\n}}\n\n"
                + $"pure Pick(n: Mode, k: Integer): Integer {{\n  return table (n, k) {{\n    ({path}, _) => 1\n    (_, _) => 0\n  }};\n}}\n",
        });
        return source.ToString();
    }

    /// <summary>A type named <c>parts[0]</c> with the example
    /// <paramref name="example"/>, whose fields reach <c>parts[2..]</c> and end
    /// at the <c>Integer</c> 3.</summary>
    private static string LocalDeclarations(string[] parts, string example)
    {
        var fields = parts.Skip(2).ToList();
        string TypeAt(int i) => i == fields.Count - 1 ? "Integer" : $"N{i + 1}";
        string ValueAt(int i) => i == fields.Count ? "3" : $"N{i} {{ {fields[i]}: {ValueAt(i + 1)} }}";
        var source = new StringBuilder(
            $"shape {parts[0]} {{\n  {fields[0]}: {TypeAt(0)}\n\n  example {example} {{\n    {fields[0]}: {ValueAt(1)}\n  }}\n}}\n\n");
        for (var i = 1; i < fields.Count; i++)
            source.Append($"shape N{i} {{\n  {fields[i]}: {TypeAt(i)}\n}}\n\n");
        return source.ToString();
    }

    private static (int Line, int Column) LineAndColumn(string source, string text)
    {
        var offset = source.LastIndexOf(text, StringComparison.Ordinal);
        var before = source[..offset];
        return (before.Count(c => c == '\n') + 1, offset - before.LastIndexOf('\n'));
    }

    private static object Run(IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> modules)
    {
        var emitted = modules.SelectMany(module => CSharpEmitter.Emit(module, modules)).ToList();
        var compilation = CSharpCompilation.Create(
            "ExampleRoot_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "the program does not compile");
        return System.Reflection.Assembly.Load(peStream.ToArray())
            .GetType("Host.App.AppFunctions")!
            .GetMethod("Read", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)!
            .Invoke(null, [])!;
    }
}
