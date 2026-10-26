using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="LogicHasher"/> — the single Logic Hash primitive
/// (#207). Covers the hand-rolled xxHash64 (against the canonical empty
/// vector and across input lengths), AST normalization stability, and the
/// transitive per-function fold including the capability-defaults
/// fingerprint.
/// </summary>
public class LogicHasherTests
{
    private static List<ModuleDecl> Parse(params string[] sources) =>
        sources.Select(TrulicParser.Parse).ToList();

    private static FunctionDecl Function(ModuleDecl module, string name) =>
        module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == name);

    // ----- extern justification (#1046) -----

    [Fact]
    public void AnExternsBecauseText_MovesNoHash_OfItOrOfItsCallers()
    {
        static IReadOnlyDictionary<string, ulong> Hashes(string because) =>
            LogicHasher.ComputeTargetHashes(Parse(
                $$"""
                extern module Lib.Crypto impl "Crypto.impl.cs"
                public extern Hash(data: Bytes): Bytes{{because}}
                """,
                """
                module App.Core
                import Lib.Crypto
                pure Digest(d: Bytes): Bytes
                {
                  return Hash(d);
                }
                """));

        var without = Hashes("");
        Assert.Equal(without, Hashes("\n  because \"the BCL digest is deterministic\""));
        Assert.Equal(without, Hashes("\n  because \"another reason\""));
    }

    // ----- xxHash64 -----

    [Fact]
    public void XxHash64_EmptyInput_MatchesCanonicalVector()
    {
        // The canonical xxHash64 of the empty input with seed 0.
        Assert.Equal(0xEF46DB3751D8E999UL, LogicHasher.XxHash64(System.Array.Empty<byte>()));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(12)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(35)]
    [InlineData(40)]
    public void XxHash64_IsDeterministic_AcrossLengths(int length)
    {
        var data = new byte[length];
        for (int i = 0; i < length; i++) data[i] = (byte)(i * 7 + 1);

        Assert.Equal(LogicHasher.XxHash64(data), LogicHasher.XxHash64(data));
    }

    [Fact]
    public void XxHash64_DifferentInputs_DifferentHashes()
    {
        var a = Encoding.UTF8.GetBytes("alpha");
        var b = Encoding.UTF8.GetBytes("beta");
        Assert.NotEqual(LogicHasher.XxHash64(a), LogicHasher.XxHash64(b));
    }

    [Fact]
    public void XxHash64_SeedChangesResult()
    {
        var data = Encoding.UTF8.GetBytes("payload");
        Assert.NotEqual(LogicHasher.XxHash64(data, 0UL), LogicHasher.XxHash64(data, 1UL));
    }

    [Fact]
    public void XxHash64_NullData_Throws()
    {
        Assert.Throws<System.ArgumentNullException>(() => LogicHasher.XxHash64(null!));
        Assert.Throws<System.ArgumentNullException>(() => LogicHasher.XxHash64(null!, 5UL));
    }

    // ----- Combine -----

    [Fact]
    public void Combine_IsOrderSensitive_AndDeterministic()
    {
        Assert.Equal(LogicHasher.Combine(3, 7), LogicHasher.Combine(3, 7));
        Assert.NotEqual(LogicHasher.Combine(3, 7), LogicHasher.Combine(7, 3));
    }

    // ----- NodeHash / normalization -----

    [Fact]
    public void NodeHash_NullNode_Throws()
    {
        Assert.Throws<System.ArgumentNullException>(() => LogicHasher.NodeHash(null!));
    }

    [Fact]
    public void NodeHash_IgnoresFormattingAndComments()
    {
        var compact = Function(Parse("""
            module Test.H
            pure Add(a: Integer, b: Integer): Integer { return a + b; }
            """)[0], "Add");

        var spaced = Function(Parse("""
            module Test.H

            // a leading comment that carries no logic
            pure Add(a:    Integer,   b: Integer):    Integer {
                return a   +   b;
            }
            """)[0], "Add");

        Assert.Equal(LogicHasher.NodeHash(compact), LogicHasher.NodeHash(spaced));
    }

    [Fact]
    public void NodeHash_DifferentBody_DifferentHash()
    {
        var add = Function(Parse("""
            module Test.H
            pure F(a: Integer, b: Integer): Integer { return a + b; }
            """)[0], "F");
        var sub = Function(Parse("""
            module Test.H
            pure F(a: Integer, b: Integer): Integer { return a - b; }
            """)[0], "F");

        Assert.NotEqual(LogicHasher.NodeHash(add), LogicHasher.NodeHash(sub));
    }

    [Fact]
    public void NodeHash_EditingVerifyBlock_DoesNotChangeFunctionLogicHash()
    {
        var oneRow = Function(Parse("""
            module Test.H
            pure Double(x: Integer): Integer
            verify "doubles" { (2) == 4 }
            {
              return x + x;
            }
            """)[0], "Double");

        var twoRows = Function(Parse("""
            module Test.H
            pure Double(x: Integer): Integer
            verify "doubles" { (2) == 4 }
            verify "more" { (3) == 6 }
            {
              return x + x;
            }
            """)[0], "Double");

        // Verify blocks are specifications, not logic: editing them must not
        // perturb the function's Logic Hash (else proof caches over-invalidate).
        Assert.Equal(LogicHasher.NodeHash(oneRow), LogicHasher.NodeHash(twoRows));
    }

    // ----- ComputeTargetHashes -----

    [Fact]
    public void ComputeTargetHashes_NullModules_Throws()
    {
        Assert.Throws<System.ArgumentNullException>(() => LogicHasher.ComputeTargetHashes(null!));
    }

    [Fact]
    public void ComputeTargetHashes_KeysFunctionsByQualifiedName()
    {
        var modules = Parse("""
            module Test.H
            pure Add(a: Integer, b: Integer): Integer { return a + b; }
            """);

        var hashes = LogicHasher.ComputeTargetHashes(modules);

        Assert.True(hashes.ContainsKey("Test.H.Add"));
        Assert.NotEqual(0UL, hashes["Test.H.Add"]);
    }

    [Fact]
    public void ComputeTargetHashes_ChangingCallee_ChangesCallerTransitiveHash()
    {
        var before = LogicHasher.ComputeTargetHashes(Parse("""
            module Test.H
            pure Add(a: Integer, b: Integer): Integer { return a + b; }
            pure Double(x: Integer): Integer { return Add(x, x); }
            """));

        var after = LogicHasher.ComputeTargetHashes(Parse("""
            module Test.H
            pure Add(a: Integer, b: Integer): Integer { return a - b; }
            pure Double(x: Integer): Integer { return Add(x, x); }
            """));

        // Double's body is byte-for-byte identical, but its callee Add changed,
        // so the transitive hash must differ.
        Assert.NotEqual(before["Test.H.Double"], after["Test.H.Double"]);
    }

    [Fact]
    public void ComputeTargetHashes_UnrelatedFunction_HashUnaffectedByCalleeEdit()
    {
        var before = LogicHasher.ComputeTargetHashes(Parse("""
            module Test.H
            pure Add(a: Integer, b: Integer): Integer { return a + b; }
            pure Negate(x: Integer): Integer { return 0 - x; }
            """));

        var after = LogicHasher.ComputeTargetHashes(Parse("""
            module Test.H
            pure Add(a: Integer, b: Integer): Integer { return a - b; }
            pure Negate(x: Integer): Integer { return 0 - x; }
            """));

        // Negate does not call Add; its hash is stable across Add's edit.
        Assert.Equal(before["Test.H.Negate"], after["Test.H.Negate"]);
    }

    [Fact]
    public void ComputeTargetHashes_FlippingImportBinding_ChangesDependentHash()
    {
        // #392: the closure is built from simple-name tokens, so flipping which
        // module a name resolves to — without touching any body — must still
        // invalidate the cache. `Call` exists in both P and E; Helper's body is
        // byte-identical across both trees, only its import changes.
        var before = LogicHasher.ComputeTargetHashes(Parse(
            "module P\npure Call(): Integer { return 1; }",
            "module E\npure Call(): Integer { return 2; }",
            "module H\nimport P\npure Helper(): Integer { return Call(); }"));

        var after = LogicHasher.ComputeTargetHashes(Parse(
            "module P\npure Call(): Integer { return 1; }",
            "module E\npure Call(): Integer { return 2; }",
            "module H\nimport E\npure Helper(): Integer { return Call(); }"));

        Assert.NotEqual(before["H.Helper"], after["H.Helper"]);
    }

    [Fact]
    public void ComputeTargetHashes_ImportSetStable_AcrossReorder()
    {
        // Reordering imports is not a logic change — the fingerprint is sorted,
        // so the dependent hash is unchanged when the same imports appear in a
        // different order.
        var a = LogicHasher.ComputeTargetHashes(Parse(
            "module P\npure PFn(): Integer { return 1; }",
            "module Q\npure QFn(): Integer { return 2; }",
            "module H\nimport P\nimport Q\npure Helper(): Integer { return PFn() + QFn(); }"));

        var b = LogicHasher.ComputeTargetHashes(Parse(
            "module P\npure PFn(): Integer { return 1; }",
            "module Q\npure QFn(): Integer { return 2; }",
            "module H\nimport Q\nimport P\npure Helper(): Integer { return PFn() + QFn(); }"));

        Assert.Equal(a["H.Helper"], b["H.Helper"]);
    }

    [Fact]
    public void ComputeTargetHashes_ChangingReferencedType_ChangesFunctionHash()
    {
        // A function whose parameter type is an entity must re-discharge when
        // that entity's checks change — even though the function body is
        // byte-identical. This is the type-dependency the name-reference
        // closure exists to capture.
        var before = LogicHasher.ComputeTargetHashes(Parse("""
            module Test.H
            entity Account {
              Id: Uuid
              Balance: Integer
              check Balance >= 0 rejects AccountError
            }
            error AccountError { Negative }
            pure ReadBalance(a: Account): Integer { return a.Balance; }
            """));

        var after = LogicHasher.ComputeTargetHashes(Parse("""
            module Test.H
            entity Account {
              Id: Uuid
              Balance: Integer
              check Balance > 0 rejects AccountError
            }
            error AccountError { Negative }
            pure ReadBalance(a: Account): Integer { return a.Balance; }
            """));

        Assert.NotEqual(before["Test.H.ReadBalance"], after["Test.H.ReadBalance"]);
    }

    [Fact]
    public void ComputeTargetHashes_FoldsSameNamedKindsAndInvalidatesTheirDependents()
    {
        static IReadOnlyDictionary<string, ulong> Hashes(string check, string body) =>
            LogicHasher.ComputeTargetHashes(Parse($$"""
                module Test.KindCollision

                type Pick: Integer
                  check {{check}} rejects BadPick

                pure Pick(n: Integer): Integer {
                  {{body}}
                }

                pure Use(p: Pick): Integer {
                  return p;
                }
                """));

        var original = Hashes("value >= 0", "return n;");
        var aliasEdited = Hashes("value > 0", "return n;");
        var functionEdited = Hashes("value >= 0", "return n + 0;");

        Assert.NotEqual(original["Test.KindCollision.Pick"], aliasEdited["Test.KindCollision.Pick"]);
        Assert.NotEqual(original["Test.KindCollision.Use"], aliasEdited["Test.KindCollision.Use"]);
        Assert.NotEqual(original["Test.KindCollision.Pick"], functionEdited["Test.KindCollision.Pick"]);
        Assert.NotEqual(original["Test.KindCollision.Use"], functionEdited["Test.KindCollision.Use"]);
    }

    [Fact]
    public void BuildReferenceGraph_SameFqnEdgesRequireANestedReference()
    {
        static HashSet<string> PickEdges(string parameter, string body)
        {
            var modules = Parse($$"""
                module Test.KindCollisionRefs

                type Pick: Integer
                  check value >= 0 rejects BadPick

                pure Pick({{parameter}}): Integer {
                  {{body}}
                }
                """);
            var (_, refs) = LogicHasher.BuildReferenceGraph(modules);
            return refs["Test.KindCollisionRefs.Pick"];
        }

        Assert.Empty(PickEdges("n: Integer", "return n;"));
        Assert.Equal(
            ["Test.KindCollisionRefs.Pick"],
            PickEdges("p: Pick", "return p;").OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(
            ["Test.KindCollisionRefs.Pick"],
            PickEdges("n: Integer", "let p: Pick = n; return p;")
                .OrderBy(x => x, StringComparer.Ordinal));
    }

    [Fact]
    public void ComputeTargetHashes_ContextualFunction_FoldsCapabilityFingerprint()
    {
        // Two otherwise-identical signatures: one pure, one contextual. The
        // contextual one folds the capability-defaults fingerprint, so the
        // hashes differ.
        var pure = LogicHasher.ComputeTargetHashes(Parse("""
            module Test.H
            pure Stamp(x: Integer): Integer { return x; }
            """))["Test.H.Stamp"];

        var contextual = LogicHasher.ComputeTargetHashes(Parse("""
            module Test.H
            contextual Stamp(x: Integer): Integer using [Seed] { return x; }
            """))["Test.H.Stamp"];

        Assert.NotEqual(pure, contextual);
    }

    [Fact]
    public void ComputeTargetHashes_IncludesShapesEntitiesReadModels()
    {
        // Re-expressed from a projection (#744, D5): the read model is its
        // shape, so its hash is the shape's.
        var modules = Parse("""
            module Test.H
            shape Point {
              X: Integer
              Y: Integer
            }
            entity Account {
              Id: Uuid
              Balance: Integer
            }
            shape Counter {
              Count: Integer

              transitions {
                init { Count: 0 }

                handles Tick {
                  Bump(evt): _ => with { Count: Count + evt.By }
                }
              }
            }
            union Tick {
              Bump(By: Integer)
            }
            """);

        var hashes = LogicHasher.ComputeTargetHashes(modules);

        Assert.True(hashes.ContainsKey("Test.H.Point"));
        Assert.True(hashes.ContainsKey("Test.H.Account"));
        Assert.True(hashes.ContainsKey("Test.H.Counter"));
        Assert.NotEqual(hashes["Test.H.Point"], hashes["Test.H.Account"]);
    }

    [Fact]
    public void ComputeTargetHashes_AFactsEdit_MovesTheReadModelsHash()
    {
        // A fact is logic of its shape (#744): editing one must move the
        // shape's hash, or a cached verdict outlives the fold it judged.
        static ulong CounterHash(string op) => LogicHasher.ComputeTargetHashes(Parse($$"""
            module Test.H
            union Tick {
              Bump(By: Integer)
            }
            shape Counter {
              Count: Integer

              transitions {
                init { Count: 0 }

                handles Tick {
                  Bump(evt): _ => with { Count: Count {{op}} evt.By }
                }
              }
            }
            """))["Test.H.Counter"];

        Assert.NotEqual(CounterHash("+"), CounterHash("-"));
    }

    [Fact]
    public void ComputeTargetHashes_CoversTraitsAliasesAndUnnamedDecls()
    {
        // Exercises DeclName for traits / type aliases, and the unnamed-decl
        // fall-through for a top-level tag declaration.
        var hashes = LogicHasher.ComputeTargetHashes(Parse("""
            module Test.H
            tag PII propagates
            type Money: Decimal
            trait Billable {
              Total: Money
            }
            """));

        Assert.True(hashes.ContainsKey("Test.H.Money"));
        Assert.True(hashes.ContainsKey("Test.H.Billable"));
        // The tag declaration has no DeclName entry (returns null).
        Assert.False(hashes.ContainsKey("Test.H.PII"));
    }

    [Fact]
    public void ContextualFunction_Hash_IsPurelySourceDerived()
    {
        // ADR-0011: the Logic Hash does not fold capability defaults — a
        // contextual function's hash is derived from its source alone, so two
        // computations agree and equal-source functions hash identically
        // whether or not they declare capabilities in the same order.
        var source = """
            module Test.H
            contextual Stamp(label: String): String
              using [Moment]
            {
              return label;
            }
            """;
        var first = LogicHasher.ComputeTargetHashes(Parse(source));
        var second = LogicHasher.ComputeTargetHashes(Parse(source));
        Assert.Equal(first["Test.H.Stamp"], second["Test.H.Stamp"]);
    }

    // ----- Transitive closure over the SCC-condensed reference graph (#362).
    // The transitive hash is computed by condensing the reference graph into
    // strongly-connected components and folding each component's reachable
    // closure once. These pin the behaviors that condensation/topological
    // ordering must get right: cycles collapse, edits propagate along the
    // closure, unreachable declarations stay put, and the result is independent
    // of input order.

    [Fact]
    public void ComputeTargetHashes_MutuallyRecursiveFunctions_ShareTransitiveHash()
    {
        // A -> B and B -> A form one SCC, so both have the closure {A, B} and
        // must fold to the identical transitive hash.
        var hashes = LogicHasher.ComputeTargetHashes(Parse("""
            module M
            pure A(n: Integer): Integer { return B(n); }
            pure B(n: Integer): Integer { return A(n); }
            """));
        Assert.Equal(hashes["M.A"], hashes["M.B"]);
    }

    [Fact]
    public void ComputeTargetHashes_DeepChain_PropagatesEditAlongClosure()
    {
        static string Chain(string leaf) => $$"""
            module M
            pure A(n: Integer): Integer { return B(n); }
            pure B(n: Integer): Integer { return C(n); }
            pure C(n: Integer): Integer { return {{leaf}}; }
            """;
        var before = LogicHasher.ComputeTargetHashes(Parse(Chain("n")));
        var after = LogicHasher.ComputeTargetHashes(Parse(Chain("n + 1")));

        // Editing leaf C moves C and every declaration that transitively reaches it.
        Assert.NotEqual(before["M.A"], after["M.A"]);
        Assert.NotEqual(before["M.B"], after["M.B"]);
        Assert.NotEqual(before["M.C"], after["M.C"]);
    }

    [Fact]
    public void ComputeTargetHashes_Diamond_OnlyAncestorsOfEditMove()
    {
        // A -> {B, C}; B -> D; C -> D. Editing B's body must move B and its
        // ancestor A, but leave C and the shared sink D untouched.
        static string Diamond(string bExtra) => $$"""
            module M
            pure A(n: Integer): Integer { return B(n) + C(n); }
            pure B(n: Integer): Integer { return D(n) + {{bExtra}}; }
            pure C(n: Integer): Integer { return D(n); }
            pure D(n: Integer): Integer { return n; }
            """;
        var before = LogicHasher.ComputeTargetHashes(Parse(Diamond("0")));
        var after = LogicHasher.ComputeTargetHashes(Parse(Diamond("1")));

        Assert.NotEqual(before["M.A"], after["M.A"]);
        Assert.NotEqual(before["M.B"], after["M.B"]);
        Assert.Equal(before["M.C"], after["M.C"]);
        Assert.Equal(before["M.D"], after["M.D"]);
    }

    [Fact]
    public void ComputeTargetHashes_IsIndependentOfModuleInputOrder()
    {
        const string m1 = """
            module M1
            pure F(n: Integer): Integer { return G(n); }
            pure G(n: Integer): Integer { return n; }
            """;
        const string m2 = """
            module M2
            pure H(n: Integer): Integer { return F(n); }
            """;
        var forward = LogicHasher.ComputeTargetHashes(Parse(m1, m2));
        var reversed = LogicHasher.ComputeTargetHashes(Parse(m2, m1));

        Assert.Equal(forward["M1.F"], reversed["M1.F"]);
        Assert.Equal(forward["M1.G"], reversed["M1.G"]);
        Assert.Equal(forward["M2.H"], reversed["M2.H"]);
    }

    // ----- ComputeSpecifiedHashes (mutation outcome cache, ADR-0037) -----

    private const string Graded = """
        module Probe.Specified

        pure Threshold(): Integer {
          return 10;
        }

        pure Grade(n: Integer): Integer
          verify "graded" {
            (5) == 0
            (20) == 1
          }
        {
          if (n < 10) {
            return 0;
          }
          return 1;
        }
        """;

    private static (ulong Logic, ulong Specified) GradeHashes(string source)
    {
        var modules = Parse(source);
        return (LogicHasher.ComputeTargetHashes(modules)["Probe.Specified.Grade"],
            LogicHasher.ComputeSpecifiedHashes(modules)["Probe.Specified.Grade"]);
    }

    [Fact]
    public void SpecifiedHashes_MovesWithARowExpectation_WhereTheLogicHashDoesNot()
    {
        var before = GradeHashes(Graded);
        var after = GradeHashes(Graded.Replace("(20) == 1", "(20) == 0", StringComparison.Ordinal));

        Assert.Equal(before.Logic, after.Logic);
        Assert.NotEqual(before.Specified, after.Specified);
    }

    [Fact]
    public void SpecifiedHashes_MovesWithAHelperOnlyARowNames()
    {
        var before = GradeHashes(Graded);
        var withHelper = GradeHashes(Graded.Replace("(20) == 1", "(Threshold()) == 1", StringComparison.Ordinal));
        var helperEdited = GradeHashes(Graded
            .Replace("(20) == 1", "(Threshold()) == 1", StringComparison.Ordinal)
            .Replace("return 10;", "return 11;", StringComparison.Ordinal));

        Assert.Equal(before.Logic, withHelper.Logic);
        Assert.Equal(withHelper.Logic, helperEdited.Logic);
        Assert.NotEqual(withHelper.Specified, helperEdited.Specified);
    }

    [Fact]
    public void SpecifiedHashes_StaysWhenAnUnrelatedDeclarationChanges()
    {
        var before = GradeHashes(Graded);
        var after = GradeHashes(Graded + """

            pure Unrelated(): Integer {
              return 1;
            }
            """);

        Assert.Equal(before.Specified, after.Specified);
    }

    private const string Sized = """
        module Probe.Specified

        shape Sample {
          N: Integer

          example One {
            N: 1
          }
        }

        pure Grade(n: Integer): Integer
          verify "graded" {
            (Sample.One.N) == 1
          }
        {
          return n * n;
        }
        """;

    [Fact]
    public void SpecifiedHashes_MoveWithAnExampleARowReads()
    {
        var edited = Sized.Replace("N: 1", "N: 2", StringComparison.Ordinal);
        Assert.NotEqual(Sized, edited);
        var before = GradeHashes(Sized);
        var after = GradeHashes(edited);

        Assert.Equal(before.Logic, after.Logic);
        Assert.NotEqual(before.Specified, after.Specified);
    }

    [Fact]
    public void SpecifiedHashes_KeepAFunctionThatSharesItsNameWithAnAlias()
    {
        const string source = """
            module Probe.Specified

            type Grade: Integer

            pure Grade(n: Integer): Integer
              verify "graded" {
                (0) == 0
              }
            {
              return n + n;
            }
            """;
        var before = GradeHashes(source);
        var after = GradeHashes(source.Replace("(0) == 0", "(1) == 2", StringComparison.Ordinal));

        Assert.NotEqual(before.Specified, after.Specified);
    }
}
