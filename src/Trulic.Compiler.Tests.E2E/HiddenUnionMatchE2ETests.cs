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
/// Roslyn, and answers for both variants.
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
