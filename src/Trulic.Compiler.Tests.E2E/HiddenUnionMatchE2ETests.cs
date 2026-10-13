using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// An ordinary <c>match</c> over a call into another module, whose result
/// union a selective import leaves out (<c>import Hf.Lib { Make }</c>): the
/// arms are judged against the union the callee declares, so the emitted
/// patterns must name that union too, in every spelling analysis accepts.
/// <para>
/// The grid crosses the IMPORT (with and without an alias), the SUBJECT
/// spelling, and the ARM spelling. Every cell analyses clean, compiles under
/// Roslyn, and answers for both variants. The axes are hand-kept: nothing
/// enumerates the qualifiers an import binds or the spellings a variant arm
/// accepts, so a spelling missing here is a spelling no test runs. The
/// same matches in a verify row, and a callee that returns an alias over the
/// hidden union, have their own cells below.
/// </para>
/// </summary>
public class HiddenUnionMatchE2ETests
{
    private const string LibrarySource = """
        module Hf.Lib

        /// A figure.
        union Fig {
          Circle(R: Integer)
          Square(S: Integer)
        }

        /// Makes a figure.
        pure Make(n: Integer): Fig
          verify "makes" {
            (1) == Fig.Circle(1)
            (-1) == Fig.Square(1)
          }
        {
          if (n < 0) {
            return Fig.Square(0 - n);
          }
          return Fig.Circle(n);
        }
        """;

    public static TheoryData<string, string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string, string>();
        string[] bareArms = ["Circle(r) => r", "Circle { R: r } => r"];
        string[] fullArms = ["Hf.Lib.Fig.Circle(r) => r", "Hf.Lib.Fig.Circle { R: r } => r"];
        string[] aliasArms = ["L.Fig.Circle(r) => r", "L.Fig.Circle { R: r } => r"];
        data.Add("import Hf.Lib { Make }", "Hf.Lib.Make(n)", "Circle(r) => r", "Square(s) => 0 - s");
        data.Add("import Hf.Lib { Make }", "Make(n)", "Lib.Fig.Circle(r) => r", "Lib.Fig.Square(s) => 0 - s");
        foreach (var arm in bareArms.Concat(fullArms))
        {
            data.Add("import Hf.Lib { Make }", "Make(n)", arm, "Square(s) => 0 - s");
            data.Add("import Hf.Lib as L { Make }", "Make(n)", arm, "Square(s) => 0 - s");
            data.Add("import Hf.Lib as L { Make }", "L.Make(n)", arm, "Square(s) => 0 - s");
        }
        foreach (var arm in aliasArms)
        {
            data.Add("import Hf.Lib as L { Make }", "Make(n)", arm, "L.Fig.Square(s) => 0 - s");
            data.Add("import Hf.Lib as L { Make }", "L.Make(n)", arm, "L.Fig.Square(s) => 0 - s");
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void EveryCell_IsCleanCompilesAndAnswers(string import, string subject, string circleArm, string squareArm)
    {
        var app = $$"""
            module Hf.App

            {{import}}

            /// The host.
            pure Host(n: Integer): Integer
              verify "answers" {
                (2) == 2
                (-3) == -3
              }
            {
              return match {{subject}} {
                {{circleArm}}
                {{squareArm}}
              };
            }
            """;
        var assembly = Load(
            [TrulicParser.Parse(LibrarySource), TrulicParser.Parse(app)], ["Lib.trulic", "App.trulic"],
            $"{import} / {subject} / {circleArm}");

        var host = Function(assembly, "Hf.App", "AppFunctions", "Host");
        Assert.Equal(2L, host.Invoke(null, [2L]));
        Assert.Equal(-3L, host.Invoke(null, [-3L]));
    }

    /// <summary>
    /// A value of the hidden union, built through a module qualifier: a module
    /// qualifier reaches every type its module declares, and the import list
    /// names what is visible bare (#694). The value is matched directly and
    /// through a <c>let</c>, in the positional and the named-record spelling.
    /// </summary>
    [Theory]
    [InlineData("import Hf.Lib as L { Make }", "L.Fig.Circle(n)", "Circle(r) => r", "Square(s) => 0 - s")]
    [InlineData("import Hf.Lib as L { Make }", "L.Fig.Circle { R: n }", "Circle(r) => r", "Square(s) => 0 - s")]
    [InlineData("import Hf.Lib as L { Make }", "L.Fig.Circle(n)", "L.Fig.Circle(r) => r", "L.Fig.Square(s) => 0 - s")]
    [InlineData("import Hf.Lib as L { Make }", "Hf.Lib.Fig.Circle(n)", "Circle { R: r } => r", "Square(s) => 0 - s")]
    [InlineData("import Hf.Lib { Make }", "Lib.Fig.Circle(n)", "Lib.Fig.Circle(r) => r", "Square(s) => 0 - s")]
    [InlineData("import Hf.Lib { Make }", "Hf.Lib.Fig.Circle { R: n }", "Circle(r) => r", "Hf.Lib.Fig.Square(s) => 0 - s")]
    public void AValueOfTheHiddenUnion_BuiltThroughAQualifier_Runs(
        string import, string value, string circleArm, string squareArm)
    {
        foreach (var body in (string[])[
                     $"return match {value} {{\n    {circleArm}\n    {squareArm}\n  }};",
                     $"let f = {value};\n  return match f {{\n    {circleArm}\n    {squareArm}\n  }};"])
        {
            var app = $$"""
                module Hf.App

                {{import}}

                /// The host.
                pure Host(n: Integer): Integer
                  verify "answers" {
                    (2) == 2
                  }
                {
                  {{body}}
                }
                """;
            var assembly = Load(
                [TrulicParser.Parse(LibrarySource), TrulicParser.Parse(app)], ["Lib.trulic", "App.trulic"],
                $"{import} / {body}");
            var host = Function(assembly, "Hf.App", "AppFunctions", "Host");
            Assert.Equal(2L, host.Invoke(null, [2L]));
        }
    }

    /// <summary>
    /// Two imports answer to the qualifier <c>Lib</c>, and both modules
    /// declare a <c>Fig</c>. The second import lists its <c>Fig</c>, so
    /// <c>Lib.Fig</c> names that one, and not the <c>Fig</c> the first import
    /// leaves out.
    /// </summary>
    [Fact]
    public void ATypeOneImportLists_WinsTheQualifiedSpellingOverOneAnotherImportLeavesOut()
    {
        var other = """
            module Hg.Lib

            /// A figure of another library.
            union Fig {
              Circle(R: Integer)
              Square(S: Integer)
            }

            /// Answers its input.
            pure Same(n: Integer): Integer
              verify "answers" {
                (1) == 1
              }
            {
              return n;
            }
            """;
        var app = """
            module Hf.App

            import Hf.Lib { Make }
            import Hg.Lib { Fig, Same }

            /// The host.
            pure Host(n: Integer): Integer
              verify "answers" {
                (2) == 2
              }
            {
              let f: Fig = Lib.Fig.Circle(n);
              return match f {
                Circle(r) => r
                Square(s) => 0 - s
              };
            }
            """;
        var assembly = Load(
            [TrulicParser.Parse(LibrarySource), TrulicParser.Parse(other), TrulicParser.Parse(app)],
            ["Lib.trulic", "Other.trulic", "App.trulic"],
            "a listed type over a hidden one under one qualifier");
        var host = Function(assembly, "Hf.App", "AppFunctions", "Host");
        Assert.Equal(2L, host.Invoke(null, [2L]));
    }

    /// <summary>
    /// A verify row builds a value of the hidden union through the qualifier,
    /// in both construction spellings, and passes it to a function of the
    /// library. The verification manifest lowers both.
    /// </summary>
    [Fact]
    public void AVerifyRow_BuildsAValueOfTheHiddenUnion_InBothSpellings()
    {
        var library = """
            module Hf.Lib

            /// A figure.
            union Fig {
              Circle(R: Integer)
              Square(S: Integer)
            }

            /// Measures a figure.
            pure Size(f: Fig): Integer
              verify "measures" {
                (Fig.Circle(1)) == 1
              }
            {
              return match f {
                Circle(r) => r
                Square(s) => s
              };
            }
            """;
        var app = """
            module Hf.App

            import Hf.Lib as L { Size }

            /// The host.
            pure Host(n: Integer): Integer
              verify "answers" {
                (2) == Size(L.Fig.Circle { R: 2 })
                (3) == Size(L.Fig.Circle(3))
              }
            {
              return n;
            }
            """;
        var assembly = Load(
            [TrulicParser.Parse(library), TrulicParser.Parse(app)], ["Lib.trulic", "App.trulic"],
            "a hidden-union construction in a verify row");
        var host = Function(assembly, "Hf.App", "AppFunctions", "Host");
        Assert.Equal(2L, host.Invoke(null, [2L]));
    }

    /// <summary>
    /// A <c>match</c> over the hidden union inside a verify row, over a
    /// construction, a call and an alias-qualified call, with bare,
    /// qualified and named-record arms. The verification manifest names the
    /// union by its global name, as the C# source does.
    /// </summary>
    [Theory]
    [InlineData("L.Fig.Circle(2)", "Circle(r) => r", "Square(s) => s")]
    [InlineData("L.Fig.Circle { R: 2 }", "Circle(r) => r", "Square(s) => s")]
    [InlineData("Make(2)", "Circle(r) => r", "Square(s) => s")]
    [InlineData("Make(2)", "L.Fig.Circle(r) => r", "L.Fig.Square(s) => s")]
    [InlineData("L.Make(2)", "Circle { R: r } => r", "Square(s) => s")]
    public void AMatchOverTheHiddenUnion_InAVerifyRow_Compiles(string subject, string circleArm, string squareArm)
    {
        var app = $$"""
            module Hf.App

            import Hf.Lib as L { Make }

            /// The host.
            pure Host(n: Integer): Integer
              verify "answers" {
                (2) == match {{subject}} {
                  {{circleArm}}
                  {{squareArm}}
                }
              }
            {
              return n;
            }
            """;
        var assembly = Load(
            [TrulicParser.Parse(LibrarySource), TrulicParser.Parse(app)], ["Lib.trulic", "App.trulic"],
            $"a verify row over {subject}");
        var host = Function(assembly, "Hf.App", "AppFunctions", "Host");
        Assert.Equal(2L, host.Invoke(null, [2L]));
    }

    /// <summary>
    /// The callee returns an alias over the hidden union. A <c>match</c> over
    /// the call answers in a function body and in a verify row.
    /// </summary>
    [Fact]
    public void AMatchOverACallReturningAnAliasOfTheHiddenUnion_Runs()
    {
        var library = """
            module Hf.Lib

            /// A figure.
            union Fig {
              Circle(R: Integer)
              Square(S: Integer)
            }

            /// A figure by another name.
            type Shape: Fig

            /// Makes a shape.
            pure MakeS(n: Integer): Shape
              verify "makes" {
                (1) == Fig.Circle(1)
              }
            {
              return Fig.Circle(n);
            }
            """;
        var app = """
            module Hf.App

            import Hf.Lib as L { MakeS }

            /// The host.
            pure Host(n: Integer): Integer
              verify "answers" {
                (3) == match MakeS(3) {
                  Circle(r) => r
                  Square(s) => s
                }
              }
            {
              return match MakeS(n) {
                Circle(r) => r
                Square(s) => s
              };
            }
            """;
        var assembly = Load(
            [TrulicParser.Parse(library), TrulicParser.Parse(app)], ["Lib.trulic", "App.trulic"],
            "an alias over the hidden union");
        var host = Function(assembly, "Hf.App", "AppFunctions", "Host");
        Assert.Equal(2L, host.Invoke(null, [2L]));
    }

    private static Assembly Load(IReadOnlyList<ModuleDecl> modules, IReadOnlyList<string> paths, string what)
    {
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            $"{what}: semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, errors.Select(d => $"  {d.Code} {d.Location}: {d.Message}")));

        var emitted = CodeGenPipeline.EmitProject(modules, paths, config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "HiddenUnionMatch_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var roslyn = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(roslyn.Count == 0,
            $"{what}: the emitted project does not compile:\n" + string.Join(
                Environment.NewLine, roslyn.Select(d => $"  {d.Id} {d.Location}: {d.GetMessage()}")));

        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        Assert.True(result.Success, $"{what}: emit failed");
        return Assembly.Load(pe.ToArray());
    }

    private static MethodInfo Function(Assembly assembly, string ns, string className, string name) =>
        (assembly.GetType($"{ns}.{className}")
         ?? throw new InvalidOperationException($"Type '{ns}.{className}' not found in the emitted assembly"))
            .GetMethod(name, BindingFlags.Public | BindingFlags.Static)
        ?? throw new InvalidOperationException($"Method '{name}' not found on '{ns}.{className}'");
}
