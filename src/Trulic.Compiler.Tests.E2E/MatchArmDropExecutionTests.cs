using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// What the <c>SubjectIsBoolean</c> annotation DOES, asserted by RUNNING the
/// emitted code and comparing values (#602 review round 17).
/// <para>
/// Every other test in this area asks whether a program compiles. That is the
/// wrong instrument for this consequence: the annotation feeds
/// <c>MatchArmSubsumption.ClosingArmIndex</c>, which makes an unguarded
/// <c>true</c>/<c>false</c> pair CLOSE the match — and <c>LiveArms</c> then
/// DROPS every arm after it. If the annotation were ever set on a subject that
/// is not Boolean, the emitted switch would silently lose arms that can still
/// fire: a program that builds and computes something different. A compile-clean
/// wrong answer outranks a broken build, and only an executed value can catch
/// it.
/// </para>
/// <para>
/// So both directions are executed. A Boolean subject's trailing arm is
/// genuinely dead and must not change any result; a NON-Boolean subject's
/// trailing arm is live and must still fire. The second is the one that goes red
/// if anything ever lets the Boolean closer fire on a subject that is not
/// Boolean — which is exactly what a name- or shape-based classification would
/// do if it were wrong.
/// </para>
/// </summary>
public class MatchArmDropExecutionTests
{
    private const string Source = """
        module Test.Drop

        type Flag: Boolean

        // The trailing arm here IS dead: `true` and `false` exhaust a Boolean,
        // so dropping it is correct and every input must still map as written.
        pure BooleanClosed(b: Boolean): Integer
          verify "the pair closes it" {
            (true) == 1
            (false) == 2
          }
        {
          return match b {
            true => 1
            false => 2
            _ => 99
          };
        }

        // The same shape over a refined ALIAS of Boolean — still exhausted after
        // the `.Value` unwrap, so still correctly closed.
        pure AliasClosed(f: Flag): Integer
          verify "an alias over Boolean closes it too" {
            (true) == 1
            (false) == 2
          }
        {
          return match f {
            true => 1
            false => 2
            _ => 99
          };
        }

        // A NON-Boolean subject with literal arms and a trailing catch-all. The
        // trailing arm is LIVE: nothing about two literal arms closes an
        // Integer. If the annotation ever fired here, `LiveArms` would drop it
        // and this function would stop returning 99 — compile-clean, wrong.
        pure IntegerOpen(n: Integer): Integer
          verify "the catch-all is reachable" {
            (1) == 10
            (2) == 20
            (7) == 99
          }
        {
          return match n {
            1 => 10
            2 => 20
            _ => 99
          };
        }

        // The same over a String subject: a second domain no literal pair
        // exhausts, so the same claim is not resting on one type's behaviour.
        pure StringOpen(s: String): Integer
          verify "the catch-all is reachable for strings too" {
            ("a") == 10
            ("b") == 20
            ("z") == 99
          }
        {
          return match s {
            "a" => 10
            "b" => 20
            _ => 99
          };
        }

        // A Boolean-valued INTRINSIC as the subject — the round-16 case whose
        // classification is by NAME. Its arms must behave exactly as the plain
        // Boolean one does.
        pure IntrinsicSubject(ns: List<Integer>): Integer
          verify "membership drives the arms" {
            ([1]) == 1
            ([2]) == 2
          }
        {
          return match ns.contains(1) {
            true => 1
            false => 2
          };
        }

        // A nested join whose arm body reads a PAYLOAD BINDING — round 17's
        // defect. Executed rather than merely compiled, so "it types" and "it
        // computes the right thing" are separate assertions.
        union Toggle {
          Set(Enabled: Boolean)
          Unset
        }

        pure NestedBinding(t: Toggle): Integer
          verify "the binding reaches the outer match" {
            (Toggle.Set(true)) == 1
            (Toggle.Set(false)) == 2
            (Toggle.Unset) == 2
          }
        {
          return match match t {
            Set(enabled) => enabled
            _ => false
          } {
            true => 1
            false => 2
          };
        }
        """;

    private static Type LoadFunctions()
    {
        var module = TrulicParser.Parse(Source);

        var analysis = SemanticAnalyzer.Analyze([module]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "The fixture must be analysis-clean before it is emitted — production aborts on "
            + "analysis errors before any verify phase runs:\n"
            + string.Join(Environment.NewLine, errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var compilation = CSharpCompilation.Create(
            "ArmDropExec_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var result = compilation.Emit(peStream);
        Assert.True(result.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                result.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Id} {d.Location}: {d.GetMessage()}")));

        var assembly = Assembly.Load(peStream.ToArray());
        var functions = assembly.GetType("Test.Drop.DropFunctions");
        Assert.NotNull(functions);
        return functions!;
    }

    private static long Call(Type functions, string name, params object[] args)
    {
        var method = functions.GetMethod(name, BindingFlags.Public | BindingFlags.Static);
        Assert.True(method is not null, $"{name} was not emitted.");
        return (long)method!.Invoke(null, args)!;
    }

    [Fact]
    public void ALiveTrailingArmStillFires_AndADeadOneChangesNothing()
    {
        var functions = LoadFunctions();

        // Closed by the pair: every input maps as written, and the dead arm's
        // 99 is unreachable by construction.
        Assert.Equal(1L, Call(functions, "BooleanClosed", true));
        Assert.Equal(2L, Call(functions, "BooleanClosed", false));

        var flag = functions.Assembly.GetType("Test.Drop.Flag")!;
        var fromBool = flag.GetMethod("From", BindingFlags.Public | BindingFlags.Static)
            ?? flag.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .First(m => m.GetParameters().Length == 1
                    && m.GetParameters()[0].ParameterType == typeof(bool));
        Assert.Equal(1L, Call(functions, "AliasClosed", fromBool.Invoke(null, [true])!));
        Assert.Equal(2L, Call(functions, "AliasClosed", fromBool.Invoke(null, [false])!));

        // NOT closed: the catch-all is live and MUST fire. This is the value
        // assertion — a dropped arm here is a wrong answer, not a build break.
        Assert.Equal(10L, Call(functions, "IntegerOpen", 1L));
        Assert.Equal(20L, Call(functions, "IntegerOpen", 2L));
        Assert.Equal(99L, Call(functions, "IntegerOpen", 7L));
        Assert.Equal(99L, Call(functions, "IntegerOpen", 0L));
        Assert.Equal(99L, Call(functions, "IntegerOpen", -3L));

        Assert.Equal(10L, Call(functions, "StringOpen", "a"));
        Assert.Equal(20L, Call(functions, "StringOpen", "b"));
        Assert.Equal(99L, Call(functions, "StringOpen", "z"));
        Assert.Equal(99L, Call(functions, "StringOpen", ""));
    }

    [Fact]
    public void TheNameClassifiedIntrinsicSubject_ComputesWhatItsArmsSay()
    {
        var functions = LoadFunctions();
        var listType = typeof(Trulic.Runtime.TrulicList<long>);
        var of = typeof(Trulic.Runtime.TrulicList)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .First(m => m.Name == "Of" && m.IsGenericMethodDefinition)
            .MakeGenericMethod(typeof(long));

        object Members(params long[] values) => of.Invoke(null, [values])!;

        Assert.Equal(1L, Call(functions, "IntrinsicSubject", Members(1L)));
        Assert.Equal(2L, Call(functions, "IntrinsicSubject", Members(2L)));
        Assert.Equal(1L, Call(functions, "IntrinsicSubject", Members(3L, 1L)));
        Assert.Equal(2L, Call(functions, "IntrinsicSubject", Members()));
        Assert.NotNull(listType);
    }

    [Fact]
    public void TheNestedPayloadBinding_ReachesTheOuterMatch()
    {
        var functions = LoadFunctions();
        var toggle = functions.Assembly.GetType("Test.Drop.Toggle")!;
        var set = toggle.GetMethod("Set", BindingFlags.Public | BindingFlags.Static);
        Assert.True(set is not null, "Toggle.Set factory was not emitted.");
        var unset = toggle.GetField("Unset", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
            ?? toggle.GetProperty("Unset", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        Assert.True(unset is not null, "Toggle.Unset value was not emitted.");

        Assert.Equal(1L, Call(functions, "NestedBinding", set!.Invoke(null, [true])!));
        Assert.Equal(2L, Call(functions, "NestedBinding", set.Invoke(null, [false])!));
        Assert.Equal(2L, Call(functions, "NestedBinding", unset!));
    }
}
