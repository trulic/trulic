using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Xunit;
using CompilerSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Handling <c>match</c> over a callee that both rejects and emits (#1348):
/// the match handles the rejection, merges the callee's intents on success in
/// program-execution order, keeps caller intents emitted before a handled
/// rejection, stays refused in conditional and non-row value positions, works
/// over <c>it</c> in a <c>verify</c> row, and reflects in DocSystem.
/// </summary>
public sealed class HandlingEmittingMatchE2ETests
{
    private const string SharedDeclarations = """
        /// An intent.
        union Ping {
          Pinged(N: Integer)
        }

        /// A domain error.
        error MathError {
          Bad(Why: String)
        }

        /// An outer error for re-rejection tests.
        error OuterError {
          Failed
        }

        /// Pings, doubles, and refuses negatives.
        pure Both(n: Integer): Integer
          rejects MathError
          verify "doubles and pings" {
            (2) == 4 emits [Ping.Pinged { N: 2 }]
            (-1) rejects MathError.Bad("negative")
          }
        {
          emit Ping.Pinged { N: n };
          if (n < 0) {
            reject MathError.Bad("negative");
          }
          return n * 2;
        }
        """;

    [Fact]
    public void HandlingMatch_OverRejectingAndEmittingCall_AllLoweringPositions_ExecutesAndOrdersIntents()
    {
        var source = $$"""
            module HandleEmit.App

            {{SharedDeclarations}}

            /// Return-position handling match.
            pure InReturn(n: Integer): Integer
              verify "return" {
                (2) == 4 emits [Ping.Pinged { N: 10 }, Ping.Pinged { N: 2 }]
                (-1) == 0 emits [Ping.Pinged { N: 10 }]
              }
            {
              emit Ping.Pinged { N: 10 };
              return match Both(n) {
                Bad(why) => 0
                doubled => doubled
              };
            }

            /// Let-assignment handling match.
            pure InLet(n: Integer): Integer
              verify "let" {
                (2) == 5 emits [Ping.Pinged { N: 10 }, Ping.Pinged { N: 2 }, Ping.Pinged { N: 20 }]
                (-1) == 1 emits [Ping.Pinged { N: 10 }, Ping.Pinged { N: 20 }]
              }
            {
              emit Ping.Pinged { N: 10 };
              let v = match Both(n) {
                Bad(why) => 0
                doubled => doubled
              };
              emit Ping.Pinged { N: 20 };
              return v + 1;
            }

            /// Statement-position handling match with arm-level emits.
            pure InStatement(n: Integer): Integer
              verify "statement" {
                (2) == 4 emits [Ping.Pinged { N: 10 }, Ping.Pinged { N: 2 }, Ping.Pinged { N: 30 }]
                (-1) == 0 emits [Ping.Pinged { N: 10 }, Ping.Pinged { N: 99 }]
              }
            {
              emit Ping.Pinged { N: 10 };
              match Both(n) {
                Bad(why) => {
                  emit Ping.Pinged { N: 99 };
                  return 0;
                }
                doubled => {
                  emit Ping.Pinged { N: 30 };
                  return doubled;
                }
              };
            }

            /// Expression-position handling match.
            pure InExpression(n: Integer): Integer
              verify "expr" {
                (2) == 14 emits [Ping.Pinged { N: 10 }, Ping.Pinged { N: 2 }]
                (-1) == 10 emits [Ping.Pinged { N: 10 }]
              }
            {
              emit Ping.Pinged { N: 10 };
              return 10 + match Both(n) {
                Bad(why) => 0
                doubled => doubled
              };
            }

            shape Bag {
              Items: List<Integer>
            }

            /// List-builder match inside a construct (EmitArmSelector path).
            pure InListBuilder(n: Integer): Bag
              verify "list" {
                (2) == Bag { Items: [1, 2] } emits [Ping.Pinged { N: 10 }, Ping.Pinged { N: 2 }]
                (-1) == Bag { Items: [] } emits [Ping.Pinged { N: 10 }]
              }
            {
              emit Ping.Pinged { N: 10 };
              return Bag {
                Items: match Both(n) {
                  Bad(_) => []
                  _ => [1, 2]
                }
              };
            }

            /// Expression-position handling match followed by a sibling emitting+rejecting call
            /// preserves left-to-right intent order ([2, 3], not [3, 2]).
            pure WithSiblingCall(n: Integer): Integer
              rejects MathError
              verify "sibling order" {
                (2) == 10 emits [Ping.Pinged { N: 2 }, Ping.Pinged { N: 3 }]
                (-1) == 6 emits [Ping.Pinged { N: 3 }]
              }
            {
              return (match Both(n) {
                Bad(why) => 0
                doubled => doubled
              }) + Both(3);
            }

            /// Re-rejecting inside the error arm discards all caller intents (§7.2.1 rule 3).
            pure ReRejects(n: Integer): Integer
              rejects OuterError
              verify "re-rejects" {
                (2) == 4 emits [Ping.Pinged { N: 10 }, Ping.Pinged { N: 2 }]
                (-1) rejects OuterError.Failed
              }
            {
              emit Ping.Pinged { N: 10 };
              match Both(n) {
                Bad(why) => {
                  emit Ping.Pinged { N: 99 };
                  reject OuterError.Failed;
                }
                doubled => {
                  return doubled;
                }
              };
            }
            """;

        var module = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == CompilerSeverity.Error)
            .ToList();
        Assert.Empty(errors);

        var assembly = CompileAndLoad([module], ["App.trulic"], "handling-emitting-positions");
        RunAllVerifyEntries(assembly);

        var reRejects = assembly.GetType("HandleEmit.App.AppFunctions")!
            .GetMethod("ReRejects", BindingFlags.Public | BindingFlags.Static)!;
        var failed = reRejects.Invoke(null, [-1L])!;
        Assert.True((bool)failed.GetType().GetProperty("IsError")!.GetValue(failed)!);
    }

    [Fact]
    public void HandlingMatch_OverImportedRejectingAndEmittingCall_WithAliasSuccess_CompilesAndRuns()
    {
        var lib = TrulicParser.Parse("""
            module HandleEmit.Lib

            union Ping {
              Pinged(N: Integer)
            }

            error Fault {
              Low
            }

            type Positive: Integer

            pure MakePositive(n: Integer): Positive
              rejects Fault
              verify "makes positive" {
                (2) == Positive(2) emits [Ping.Pinged { N: 2 }]
                (-1) rejects Fault.Low
              }
            {
              emit Ping.Pinged { N: n };
              if (n <= 0) {
                reject Fault.Low;
              }
              return Positive(n);
            }
            """);

        var app = TrulicParser.Parse("""
            module HandleEmit.App

            import HandleEmit.Lib as L { Ping, Fault, Positive, MakePositive }

            pure Host(n: Integer): Integer
              verify "handles imported emitting call" {
                (2) == 20 emits [Ping.Pinged { N: 2 }]
                (5) == 5 emits [Ping.Pinged { N: 5 }]
                (-1) == 0 emits []
              }
            {
              return match L.MakePositive(n) {
                Fault.Low => 0
                2 => 20
                p => p.Value
              };
            }
            """);

        var errors = SemanticAnalyzer.Analyze([lib, app]).Diagnostics
            .Where(d => d.Severity == CompilerSeverity.Error)
            .ToList();
        Assert.Empty(errors);

        var assembly = CompileAndLoad([lib, app], ["Lib.trulic", "App.trulic"], "handling-emitting-imported");
        RunAllVerifyEntries(assembly);
    }

    [Fact]
    public void HandlingMatch_OverItInVerifyRow_OfRejectingAndEmittingFunction_CompilesAndRuns()
    {
        var source = $$"""
            module HandleEmit.Rows

            {{SharedDeclarations}}

            pure CheckedBoth(n: Integer): Integer
              rejects MathError
              verify "handles it in verify rows" {
                (2) == 4 emits [Ping.Pinged { N: 2 }]
                (-1) rejects MathError.Bad("negative")
                (2) == match it(2) {
                  Bad(_) => 0
                  v => v
                } emits [Ping.Pinged { N: 2 }]
                (match it(-1) {
                  Bad(_) => 0
                  v => v
                }) == 0 emits [Ping.Pinged { N: 0 }]
              }
            {
              emit Ping.Pinged { N: n };
              if (n < 0) {
                reject MathError.Bad("negative");
              }
              return n * 2;
            }
            """;

        var module = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == CompilerSeverity.Error)
            .ToList();
        Assert.Empty(errors);

        var assembly = CompileAndLoad([module], ["Rows.trulic"], "handling-emitting-verify-it");
        var count = RunAllVerifyEntries(assembly);
        Assert.True(count >= 6);
    }

    [Fact]
    public void HandlingMatch_OverRejectingAndEmittingCall_StaysRefusedInLambdaAndCheckAndBareVerifyRow()
    {
        var lambdaSource = $$"""
            module HandleEmit.Refused

            {{SharedDeclarations}}

            pure InLambda(items: List<Integer>): List<Integer>
              verify "x" { ([1]) == [2] }
            {
              return items.map(n => match Both(n) {
                Bad(_) => 0
                v => v
              });
            }
            """;
        var lambdaErrors = SemanticAnalyzer.Analyze([TrulicParser.Parse(lambdaSource)]).Diagnostics
            .Where(d => d.Severity == CompilerSeverity.Error)
            .ToList();
        var lambdaRefusal = Assert.Single(lambdaErrors);
        Assert.Equal(DiagnosticCodes.EffectfulCallInConditionalPosition, lambdaRefusal.Code);
        Assert.Contains("'Both' (which emits)", lambdaRefusal.Message, StringComparison.Ordinal);

        var checkSource = $$"""
            module HandleEmit.RefusedCheck

            {{SharedDeclarations}}

            pure InCheck(n: Integer): Integer
              rejects OuterError
              check (match Both(n) {
                Bad(_) => 0
                v => v
              }) >= 0 rejects OuterError.Failed
              verify "x" { (1) == 1 }
            {
              return n;
            }
            """;
        var checkErrors = SemanticAnalyzer.Analyze([TrulicParser.Parse(checkSource)]).Diagnostics
            .Where(d => d.Severity == CompilerSeverity.Error)
            .ToList();
        var checkRefusal = Assert.Single(checkErrors, d => d.Code == DiagnosticCodes.EffectfulCallInCheckClause);
        Assert.Contains("'Both' (which emits)", checkRefusal.Message, StringComparison.Ordinal);

        var bareRowSource = $$"""
            module HandleEmit.RefusedRow

            {{SharedDeclarations}}

            pure BareRow(n: Integer): Integer
              rejects MathError
              verify "bare it" {
                (2) == it(2)
              }
            {
              emit Ping.Pinged { N: n };
              if (n < 0) {
                reject MathError.Bad("negative");
              }
              return n * 2;
            }
            """;
        var bareRowErrors = SemanticAnalyzer.Analyze([TrulicParser.Parse(bareRowSource)]).Diagnostics
            .Where(d => d.Severity == CompilerSeverity.Error)
            .ToList();
        Assert.Contains(bareRowErrors, d => d.Code == DiagnosticCodes.EffectfulCallInCheckClause);
    }

    [Fact]
    public void HandlingMatch_OverRejectingAndEmittingCall_ClearsRejectionObligationInDocJson()
    {
        var source = $$"""
            module HandleEmit.Docs

            {{SharedDeclarations}}

            /// Recovers from Both while forwarding its intents.
            pure Host(n: Integer): Integer
              verify "handles" {
                (2) == 4 emits [Ping.Pinged { N: 2 }]
                (-1) == 0 emits []
              }
            {
              return match Both(n) {
                Bad(_) => 0
                v => v
              };
            }
            """;

        var module = TrulicParser.Parse(source);
        var result = SemanticAnalyzer.Analyze([module]);
        Assert.Empty(result.Diagnostics.Where(d => d.Severity == CompilerSeverity.Error));

        var inferredEmits = IntentInferrer.InferEmits(module);
        Assert.True(inferredEmits.ContainsKey("Host"));

        var system = DocSystemBuilder.Build([module]).System;
        var json = DocumentationJsonEmitter.Emit(system);
        using var doc = JsonDocument.Parse(json);
        var host = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")
            .EnumerateArray()
            .Single(f => f.GetProperty("name").GetString() == "Host");

        Assert.False(host.TryGetProperty("rejects", out _));
        var obligations = host.GetProperty("obligations");
        Assert.Equal(0, obligations.GetProperty("rejections").GetArrayLength());
        Assert.Equal(0, obligations.GetProperty("missing").GetArrayLength());

        var emits = host.GetProperty("verifications")[0]
            .GetProperty("assertions")[0]
            .GetProperty("expected")
            .GetProperty("emits")
            .EnumerateArray()
            .Select(e => e.GetString())
            .ToList();
        Assert.Equal(["Ping.Pinged { N: 2 }"], emits);
    }

    private static Assembly CompileAndLoad(
        IReadOnlyList<Ast.ModuleDecl> modules, IReadOnlyList<string> paths, string name)
    {
        var emitted = CodeGenPipeline.EmitProject(modules, paths, config: null).ToList();
        Assert.NotEmpty(emitted);
        var syntaxTrees = emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)).ToList();
        var compilation = CSharpCompilation.Create(
            "TrulicHandleEmit_" + Guid.NewGuid().ToString("N"),
            syntaxTrees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, name);
        peStream.Seek(0, SeekOrigin.Begin);
        return Assembly.Load(peStream.ToArray());
    }

    private static int RunAllVerifyEntries(Assembly assembly)
    {
        var entries = EmittedManifest.EntriesIn(assembly);
        Assert.NotEmpty(entries);
        foreach (var entry in entries)
        {
            var ctx = new RecordingRunContext();
            entry.Run(ctx);
            Assert.True(
                ctx.Outcome == VerifyOutcome.Pass,
                $"Verify row '{entry.Name}' failed ({ctx.Outcome}): {ctx.Message ?? $"expected {ctx.Expected}, actual {ctx.Actual}"}");
        }
        return entries.Count;
    }
}
