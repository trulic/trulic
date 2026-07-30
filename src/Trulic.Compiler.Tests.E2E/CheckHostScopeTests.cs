using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Enumerates every emit path that HOSTS a <c>check</c> condition, crossed
/// with every plain-named local those generated methods declare (#625 review
/// round 3). A <c>check</c> is inlined into more than one generated method —
/// a refined alias's into <c>Create</c>, <c>Validate</c> AND the boundary
/// parser's <c>ParseAt</c>; a shape/entity's into the instance
/// <c>Validate</c> AND <c>ParseAt</c> — so an arm binder must dodge the UNION
/// of their locals or the emitted C# fails with CS0136.
/// <para>
/// Two review rounds each found one missed member of this cross-product (the
/// shape/entity <c>errors</c>, then the alias parser's), so the set is pinned
/// as a matrix rather than as one example: a new hosting path or a new
/// generated local shows up as a missing row here, and every cell must both
/// analyse cleanly AND compile.
/// </para>
/// </summary>
public class CheckHostScopeTests
{
    /// <summary>
    /// The plain-named locals the check-hosting methods declare, mirroring
    /// <c>MatchBindingShadowRenamer.GeneratedCheckLocals</c>. <c>__</c>-prefixed
    /// generated names are unreachable by a Trulic identifier and excluded by
    /// construction.
    /// </summary>
    public static TheoryData<string> GeneratedLocals()
    {
        var data = new TheoryData<string>();
        foreach (var name in new[] { "errors", "input", "path", "draft", "map", "value" })
            data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(GeneratedLocals))]
    public void AliasCheck_BinderNamedLikeAGeneratedLocal_Compiles(string local)
    {
        // Hosts: TypeEmitter Create(value) + Validate(value), and
        // ParserEmitter.EmitAlias ParseAt(input, path, draft) { var errors; ... value }.
        AssertClean($$"""
            module Test.HostAlias
            union Tier {
              Gold(Points: Integer)
              Basic
            }
            type Score: Tier
              check match value {
                Gold({{local}}) => {{local}} >= 0
                _ => true
              } rejects "bad tier"
            """);
    }

    [Theory]
    [MemberData(nameof(GeneratedLocals))]
    public void ShapeCheck_BinderNamedLikeAGeneratedLocal_Compiles(string local)
    {
        // Hosts: ShapeEmitter Validate() { var errors; ... }, and
        // ParserEmitter.EmitShapeLike ParseAt(input, path, draft) { var errors; map; per-field locals }.
        AssertClean($$"""
            module Test.HostShape
            union Tier {
              Gold(Points: Integer)
              Basic
            }
            shape Card {
              Level: Tier
              check match Level {
                Gold({{local}}) => {{local}} >= 0
                _ => true
              } rejects "bad tier"
            }
            """);
    }

    [Theory]
    [MemberData(nameof(GeneratedLocals))]
    public void EntityCheck_BinderNamedLikeAGeneratedLocal_Compiles(string local)
    {
        AssertClean($$"""
            module Test.HostEntity
            union Tier {
              Gold(Points: Integer)
              Basic
            }
            entity Account {
              Id: String
              Level: Tier
              check match Level {
                Gold({{local}}) => {{local}} >= 0
                _ => true
              } rejects "bad tier"
            }
            """);
    }

    [Fact]
    public void ShapeCheck_BinderNamedLikeAField_Compiles()
    {
        // The parser's ParseAt declares one local PER FIELD NAME, so a binder
        // sharing a field's name collides there even though fields are
        // properties in Validate().
        AssertClean("""
            module Test.HostShapeField
            union Tier {
              Gold(Points: Integer)
              Basic
            }
            shape Card {
              Level: Tier
              Owner: String
              check match Level {
                Gold(Owner) => Owner >= 0
                _ => true
              } rejects "bad tier"
            }
            """);
    }

    [Fact]
    public void FunctionCheck_BinderCollidingWithBodyLet_Compiles()
    {
        // Host: FunctionEmitter — the guards share the method block with the
        // body, so the body's `let` names are part of the claim.
        AssertClean("""
            module Test.HostFunction
            union Tier {
              Gold(Points: Integer)
              Basic
            }
            pure Rank(t: Tier): Integer
              verify "rank" {
                (Tier.Basic) == 5
              }
              check match t {
                Gold(r) => r > 0
                _ => true
              } rejects "bad tier"
            {
              let r = 5;
              return r;
            }
            """);
    }

    [Fact]
    public void TransitionArrowCheck_BinderCollidingWithAnEntryParam_Compiles()
    {
        // Host: TransitionEmitter — the entry method declares `self`, the
        // entry params, and the capability params.
        AssertClean("""
            module Test.HostTransition
            union Tier {
              Gold(Points: Integer)
              Basic
            }
            union DoorState {
              Open
              Shut
            }
            error DoorError {
              Blocked
            }
            shape Door {
              Status: DoorState
              Level: Tier
              example Opened {
                Status: DoorState.Open
                Level: Tier.Basic
              }

              transitions on Status {
                verify "close" {
                  Close(Door.Opened, 1) is { Status: DoorState.Shut }
                }

                Close(limit: Integer) {
                  Open => Shut
                    check match Level {
                      Gold(limit) => limit >= 0
                      _ => true
                    } rejects DoorError.Blocked
                }
              }
            }
            """);
    }

    private static void AssertClean(string source)
    {
        var module = TrulicParser.Parse(source);
        var analysisErrors = Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Fixture failed analysis:\n" + string.Join("\n", analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        var trees = emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)).ToList();
        var compilation = CSharpCompilation.Create(
            "CheckHostScope_" + Guid.NewGuid().ToString("N"),
            trees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted,
            "A check-hosting scope emitted C# that does not compile");
    }
}
