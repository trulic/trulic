using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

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
    private static List<ParsedModule> Parse(params string[] sources) =>
        sources.Select(TrulicParser.Parse).ToList();

    private static FunctionDeclarationSyntax Function(ParsedModule module, string name) =>
        module.Declarations.OfType<FunctionDeclarationSyntax>().Single(f => f.Name == name);

    private static BoundFunctionDecl BoundFunction(ParsedModule module, string name) =>
        HirBinder.Bind([module])[0].DeclarationsOf<BoundFunctionDecl>().Single(f => f.Name == name);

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
                  return Hash(d)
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

    // ----- HirNodeHash / SyntaxNodeHash normalization -----

    [Fact]
    public void HirNodeHash_And_SyntaxNodeHash_NullNode_Throw()
    {
        Assert.Throws<System.ArgumentNullException>(() => LogicHasher.HirNodeHash(null!));
        Assert.Throws<System.ArgumentNullException>(() => LogicHasher.HirStructureHash(null!));
        Assert.Throws<System.ArgumentNullException>(() => LogicHasher.SyntaxNodeHash(null!));
    }

    [Fact]
    public void HirNodeHash_And_SyntaxNodeHash_IgnoreFormattingAndComments()
    {
        var compactModule = Parse("""
            module Test.H
            pure Add(a: Integer, b: Integer): Integer { return a + b }
            """)[0];

        var spacedModule = Parse("""
            module Test.H

            // a leading comment that carries no logic
            pure Add(a:    Integer,   b: Integer):    Integer {
                return a   +   b
            }
            """)[0];

        var compact = BoundFunction(compactModule, "Add");
        var spaced = BoundFunction(spacedModule, "Add");
        Assert.Equal(LogicHasher.HirNodeHash(compact), LogicHasher.HirNodeHash(spaced));
        Assert.Equal(LogicHasher.HirStructureHash(compact), LogicHasher.HirStructureHash(spaced));
        Assert.Equal(LogicHasher.SyntaxNodeHash(compactModule.SyntaxTree!.Root), LogicHasher.SyntaxNodeHash(spacedModule.SyntaxTree!.Root));
        Assert.Equal(LogicHasher.SyntaxNormalForm(compactModule.SyntaxTree!.Root), LogicHasher.SyntaxNormalForm(spacedModule.SyntaxTree!.Root));
    }

    [Fact]
    public void HirNodeHash_And_SyntaxNodeHash_DifferentBody_DifferentHash()
    {
        var addModule = Parse("""
            module Test.H
            pure F(a: Integer, b: Integer): Integer { return a + b }
            """)[0];
        var subModule = Parse("""
            module Test.H
            pure F(a: Integer, b: Integer): Integer { return a - b }
            """)[0];

        var add = BoundFunction(addModule, "F");
        var sub = BoundFunction(subModule, "F");
        Assert.NotEqual(LogicHasher.HirNodeHash(add), LogicHasher.HirNodeHash(sub));
        Assert.NotEqual(LogicHasher.HirStructureHash(add), LogicHasher.HirStructureHash(sub));
        Assert.NotEqual(LogicHasher.SyntaxNodeHash(addModule.SyntaxTree!.Root), LogicHasher.SyntaxNodeHash(subModule.SyntaxTree!.Root));
    }

    [Fact]
    public void HirNodeHash_EditingVerifyBlock_DoesNotChangeFunctionLogicHash()
    {
        var oneRow = BoundFunction(Parse("""
            module Test.H
            pure Double(x: Integer): Integer
            {
              return x + x

              verify "doubles" { (2) == 4 }
            }
            """)[0], "Double");

        var twoRows = BoundFunction(Parse("""
            module Test.H
            pure Double(x: Integer): Integer
            {
              return x + x

              verify "doubles" { (2) == 4 }
              verify "more" { (3) == 6 }
            }
            """)[0], "Double");

        // Verify blocks are specifications, not logic: editing them must not
        // perturb the function's Logic Hash (else proof caches over-invalidate).
        Assert.Equal(LogicHasher.HirNodeHash(oneRow), LogicHasher.HirNodeHash(twoRows));
        Assert.Equal(LogicHasher.HirStructureHash(oneRow), LogicHasher.HirStructureHash(twoRows));
    }

    [Fact]
    public void HirStructureHash_MatchesBetweenUnboundAndTypedHir()
    {
        var module = Parse("""
            module Test.H

            enum Color { Red, Blue }

            shape Box { Size: Integer }

            pure Grow(b: Box): Integer { return b.Size + 1 }

            pure Evaluate(b: Box, c: Color): Decimal {
              let next = b.Grow()
              return match c {
                Color.Red => next + 1.5
                Color.Blue => 0.0
              }
            }
            """)[0];

        var syntaxFn = Function(module, "Evaluate");
        var unboundBody = StructuralHir.Block(syntaxFn.Body!);
        var boundFn = BoundFunction(module, "Evaluate");

        Assert.Equal(LogicHasher.HirStructureFormOf(unboundBody), LogicHasher.HirStructureFormOf(boundFn.Body!));
        Assert.Equal(LogicHasher.HirStructureHash(unboundBody), LogicHasher.HirStructureHash(boundFn.Body!));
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
            pure Add(a: Integer, b: Integer): Integer { return a + b }
            """);

        var hashes = LogicHasher.ComputeTargetHashes(modules);

        Assert.True(hashes.ContainsKey("Test.H.Add"));
        Assert.NotEqual(0UL, hashes["Test.H.Add"]);
    }

    [Theory]
    [InlineData("Add(x, x)")]
    [InlineData("x.Add(x)")]
    [InlineData("Lib.Add(x, x)")]
    public void ComputeTargetHashes_ChangingCallee_ChangesCallerTransitiveHash(string call)
    {
        IReadOnlyDictionary<string, ulong> Hashes(string op) => LogicHasher.ComputeTargetHashes(Parse($$"""
            module Test.Lib
            pure Add(a: Integer, b: Integer): Integer { return a {{op}} b; }
            """, $$"""
            module Test.H
            import Test.Lib
            pure Double(x: Integer): Integer { return {{call}} }
            """));

        // Double's body is byte-for-byte identical, but its callee Add changed,
        // so the transitive hash must differ.
        Assert.NotEqual(Hashes("+")["Test.H.Double"], Hashes("-")["Test.H.Double"]);
    }

    /// <summary>A module constant joins the fold of each function that reads it (#1674): editing the limit a
    /// constant derives from changes the reader's hash through every spelling, and leaves a non-reader alone.</summary>
    [Theory]
    [InlineData("ApprovalLimit")]
    [InlineData("L.ApprovalLimit")]
    [InlineData("Test.Lib.ApprovalLimit")]
    [InlineData("Range.High")]
    public void ComputeTargetHashes_EditingAConstantsSource_ChangesReaderHash(string read)
    {
        IReadOnlyDictionary<string, ulong> Hashes(int limit) => LogicHasher.ComputeTargetHashes(Parse($$"""
            module Test.Lib
            shape Band {
              High: Integer
            }
            const BaseLimit: Integer = {{limit}}
            const ApprovalLimit: Integer = BaseLimit * 2
            const Range: Band = Band { High: ApprovalLimit }
            """, $$"""
            module Test.H
            import Test.Lib as L { ApprovalLimit, Range }
            pure NeedsApproval(total: Integer): Boolean { return total > {{read}} }
            pure Unrelated(total: Integer): Boolean { return total > 20 }
            """));

        var (before, after) = (Hashes(10), Hashes(11));

        Assert.NotEqual(before["Test.H.NeedsApproval"], after["Test.H.NeedsApproval"]);
        Assert.Equal(before["Test.H.Unrelated"], after["Test.H.Unrelated"]);
    }

    [Fact]
    public void ComputeTargetHashes_UnrelatedFunction_HashUnaffectedByCalleeEdit()
    {
        var before = LogicHasher.ComputeTargetHashes(Parse("""
            module Test.H
            pure Add(a: Integer, b: Integer): Integer { return a + b }
            pure Negate(x: Integer): Integer { return 0 - x }
            """));

        var after = LogicHasher.ComputeTargetHashes(Parse("""
            module Test.H
            pure Add(a: Integer, b: Integer): Integer { return a - b }
            pure Negate(x: Integer): Integer { return 0 - x }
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
            "module P\npure Call(): Integer { return 1 }",
            "module E\npure Call(): Integer { return 2 }",
            "module H\nimport P\npure Helper(): Integer { return Call() }"));

        var after = LogicHasher.ComputeTargetHashes(Parse(
            "module P\npure Call(): Integer { return 1 }",
            "module E\npure Call(): Integer { return 2 }",
            "module H\nimport E\npure Helper(): Integer { return Call() }"));

        Assert.NotEqual(before["H.Helper"], after["H.Helper"]);
    }

    [Fact]
    public void ComputeTargetHashes_ImportSetStable_AcrossReorder()
    {
        // Reordering imports is not a logic change — the fingerprint is sorted,
        // so the dependent hash is unchanged when the same imports appear in a
        // different order.
        var a = LogicHasher.ComputeTargetHashes(Parse(
            "module P\npure PFn(): Integer { return 1 }",
            "module Q\npure QFn(): Integer { return 2 }",
            "module H\nimport P\nimport Q\npure Helper(): Integer { return PFn() + QFn() }"));

        var b = LogicHasher.ComputeTargetHashes(Parse(
            "module P\npure PFn(): Integer { return 1 }",
            "module Q\npure QFn(): Integer { return 2 }",
            "module H\nimport Q\nimport P\npure Helper(): Integer { return PFn() + QFn() }"));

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
            pure ReadBalance(a: Account): Integer { return a.Balance }
            """));

        var after = LogicHasher.ComputeTargetHashes(Parse("""
            module Test.H
            entity Account {
              Id: Uuid
              Balance: Integer
              check Balance > 0 rejects AccountError
            }
            error AccountError { Negative }
            pure ReadBalance(a: Account): Integer { return a.Balance }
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
                  return p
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
            pure Stamp(x: Integer): Integer { return x }
            """))["Test.H.Stamp"];

        var contextual = LogicHasher.ComputeTargetHashes(Parse("""
            module Test.H
            contextual Stamp(x: Integer): Integer using [Seed] { return x }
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

                Tick {
                  Bump evt: _ => with { Count: Count + evt.By }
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

                Tick {
                  Bump evt: _ => with { Count: Count {{op}} evt.By }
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
              return label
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
            pure A(n: Integer): Integer { return B(n) }
            pure B(n: Integer): Integer { return A(n) }
            """));
        Assert.Equal(hashes["M.A"], hashes["M.B"]);
    }

    [Fact]
    public void ComputeTargetHashes_DeepChain_PropagatesEditAlongClosure()
    {
        static string Chain(string leaf) => $$"""
            module M
            pure A(n: Integer): Integer { return B(n) }
            pure B(n: Integer): Integer { return C(n) }
            pure C(n: Integer): Integer { return {{leaf}} }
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
            pure A(n: Integer): Integer { return B(n) + C(n) }
            pure B(n: Integer): Integer { return D(n) + {{bExtra}} }
            pure C(n: Integer): Integer { return D(n) }
            pure D(n: Integer): Integer { return n }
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
            pure F(n: Integer): Integer { return G(n) }
            pure G(n: Integer): Integer { return n }
            """;
        const string m2 = """
            module M2
            pure H(n: Integer): Integer { return F(n) }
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
          return 10
        }

        pure Grade(n: Integer): Integer
        {
          if (n < 10) {
            return 0
          }
          return 1

          verify "graded" {
            (5) == 0
            (20) == 1
          }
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
            .Replace("return 10", "return 11", StringComparison.Ordinal));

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
              return 1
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
        {
          return n * n

          verify "graded" {
            (Sample.One.N) == 1
          }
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
            {
              return n + n

              verify "graded" {
                (0) == 0
              }
            }
            """;
        var before = GradeHashes(source);
        var after = GradeHashes(source.Replace("(0) == 0", "(1) == 2", StringComparison.Ordinal));

        Assert.NotEqual(before.Specified, after.Specified);
    }

    // ----- The logic form over typed HIR (#1649) -----

    private const string Written = """
        module Probe.Hash

        rationale {
          Fixture for the logic hash.
        }

        /// Why a step failed.
        error StepError {
          TooLarge
          GaveUp
        }

        /// A positive amount.
        type Amount: Integer
          check "positive" value > 0 rejects StepError.TooLarge
            because "an amount is positive"
          verify "bounds" {
            (1) == 1
            (0) rejects StepError.TooLarge
          }

        /// A line of an order.
        shape Line {
          /// How many.
          Qty: Amount
          Note: String

          example One {
            Qty: 1
            Note: "one"
          }
        }

        union Stage {
          Open
          Retrying
          Closed

          transitions {
            init Open

            Fail(attempts: Integer) {
              Open => Retrying when attempts < 3
              otherwise rejects StepError.GaveUp
            }
            Close: Retrying => Closed

            never ever Closed => Open because "a closed stage stays closed"

            verify "fails" {
              Fail(Open, 1) == Retrying
              Fail(Open, 3) rejects StepError.GaveUp
              Close(Retrying) == Closed
            }
          }
        }

        /// The size band of a quantity.
        pure Band(qty: Integer): Integer
        {
          if (qty < 5) {
            return 0
          } else if (qty < 10) {
            return 1
          }
          return 2

          verify "bands" {
            (1) == 0
            (5) == 1
            (50) == 2
          }
        }

        pure Total(line: Line): Integer {
          let made = Line { Qty: line.Qty, Note: "made" }
          return Band(made.Qty)
        }
        """;

    // The same logic as Written: other spacing, comments, doc comments, `because` text, rationale text and a trailing
    // comma.
    private const string Relaid = """
        module Probe.Hash
        rationale {
          Another account of the same fixture.
        }
        /// The reasons a step fails.
        error StepError { TooLarge
            GaveUp }
        type Amount: Integer
            check "positive" value   >   0 rejects StepError.TooLarge
                because "no amount is zero or less"
            verify "bounds" { (1) == 1
                (0) rejects StepError.TooLarge }
        shape Line {
          Qty: Amount // a count
          Note: String
          example One { Qty: 1
            Note: "one" }
        }
        /// Where a step is.
        union Stage {
          Open
          Retrying
          Closed
          transitions {
            init Open
            Fail(attempts: Integer) {
              Open => Retrying when attempts<3
              otherwise rejects StepError.GaveUp
            }
            Close: Retrying => Closed
            never ever Closed => Open because "closed for good"
            verify "fails" {
              Fail(Open, 1) == Retrying
              Fail(Open, 3) rejects StepError.GaveUp
              Close(Retrying) == Closed
            }
          }
        }
        pure Band(qty: Integer): Integer
        {
          if (qty < 5) { return 0 } else if (qty < 10) { return 1 }
          return 2

          verify "bands" { (1) == 0
            (5) == 1
            (50) == 2 }
        }
        /// The band of a line.
        pure Total(line: Line): Integer {
          let made = Line { Qty: line.Qty, Note: "made", }
          return Band(made.Qty)
        }
        """;

    private static readonly string[] HashedDeclarations =
        ["Probe.Hash.StepError", "Probe.Hash.Amount", "Probe.Hash.Line", "Probe.Hash.Stage", "Probe.Hash.Band", "Probe.Hash.Total"];

    private sealed record FixtureHashes(
        IReadOnlyDictionary<string, ulong> Target, IReadOnlyDictionary<string, ulong> Specified, IReadOnlyDictionary<string, ulong> Rows);

    private static FixtureHashes HashesOf(string source)
    {
        var modules = Parse(source);
        return new(LogicHasher.ComputeTargetHashes(modules), LogicHasher.ComputeSpecifiedHashes(modules),
            LogicHasher.ComputeRowHashes(modules));
    }

    private static string Edit(string source, string from, string to)
    {
        // A checkout may end the fixture's lines with \r\n; the edits are written with \n.
        source = source.ReplaceLineEndings("\n");
        Assert.Equal(1, source.Split(from).Length - 1);
        return source.Replace(from, to, StringComparison.Ordinal);
    }

    [Fact]
    public void ALayoutEdit_MovesNoHash()
    {
        var written = HashesOf(Written);
        var relaid = HashesOf(Relaid);

        Assert.Equal(HashedDeclarations.Order(StringComparer.Ordinal), written.Target.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(written.Target, relaid.Target);
        Assert.Equal(written.Specified, relaid.Specified);
        Assert.Equal(written.Rows, relaid.Rows);
        var writtenModule = Parse(Written)[0];
        var relaidModule = Parse(Relaid)[0];
        var boundWritten = HirBinder.Bind([writtenModule])[0];
        var boundRelaid = HirBinder.Bind([relaidModule])[0];
        Assert.Equal(LogicHasher.HirModuleHash(boundWritten), LogicHasher.HirModuleHash(boundRelaid));
        for (var i = 0; i < boundWritten.Declarations.Length; i++)
        {
            Assert.Equal(
                LogicHasher.HirFormOf(boundWritten.Declarations[i]),
                LogicHasher.HirFormOf(boundRelaid.Declarations[i]));
            Assert.Equal(
                LogicHasher.HirStructureFormOf(boundWritten.Declarations[i]),
                LogicHasher.HirStructureFormOf(boundRelaid.Declarations[i]));
        }
    }

    [Theory]
    [InlineData("value > 0", "value >= 0", "Probe.Hash.Amount", "Probe.Hash.Line,Probe.Hash.Total")]
    [InlineData("attempts < 3", "attempts < 4", "Probe.Hash.Stage", "")]
    [InlineData("return 1\n", "return 3\n", "Probe.Hash.Band", "Probe.Hash.Total")]
    [InlineData("Note: \"made\"", "Note: \"built\"", "Probe.Hash.Total", "")]
    [InlineData("TooLarge\n  GaveUp", "TooLarge\n  GaveUp\n  Lost", "Probe.Hash.StepError", "Probe.Hash.Amount,Probe.Hash.Line,Probe.Hash.Stage,Probe.Hash.Total")]
    public void ALogicEdit_MovesTheHashOfItsDeclarationAndItsDependents(string from, string to, string edited, string dependents)
    {
        var written = HashesOf(Written);
        var changed = HashesOf(Edit(Written, from, to));

        var moved = new HashSet<string>(dependents.Split(',', StringSplitOptions.RemoveEmptyEntries)) { edited };
        foreach (var declaration in HashedDeclarations)
        {
            Assert.Equal(moved.Contains(declaration), written.Target[declaration] != changed.Target[declaration]);
            Assert.Equal(moved.Contains(declaration), written.Specified[declaration] != changed.Specified[declaration]);
        }
    }

    // A specified hash folds the specified hashes of what its declaration refers to, and a row hash those of the rows that
    // judge it, so a row moves the specified hash of each declaration that reaches the row's owner and the row hash of
    // each declaration the row's owner reaches.
    [Theory]
    [InlineData("(1) == 1", "(2) == 2", "Probe.Hash.Amount,Probe.Hash.Line,Probe.Hash.Total", "Probe.Hash.Amount,Probe.Hash.StepError")]
    [InlineData("Note: \"one\"", "Note: \"uno\"", "Probe.Hash.Line,Probe.Hash.Total", "Probe.Hash.Line,Probe.Hash.Amount,Probe.Hash.StepError")]
    [InlineData("Fail(Open, 1) == Retrying", "Fail(Open, 2) == Retrying", "Probe.Hash.Stage", "Probe.Hash.Stage,Probe.Hash.StepError")]
    [InlineData("(50) == 2", "(70) == 2", "Probe.Hash.Band,Probe.Hash.Total", "Probe.Hash.Band")]
    public void ASpecificationEdit_MovesNoTargetHash_AndTheSpecifiedAndRowHashesItReaches(
        string from, string to, string specified, string rows)
    {
        var written = HashesOf(Written);
        var changed = HashesOf(Edit(Written, from, to));

        Assert.Equal(written.Target, changed.Target);
        var specifiedMoves = specified.Split(',').ToHashSet();
        var rowMoves = rows.Split(',').ToHashSet();
        foreach (var declaration in HashedDeclarations)
        {
            Assert.Equal(specifiedMoves.Contains(declaration), written.Specified[declaration] != changed.Specified[declaration]);
            Assert.Equal(rowMoves.Contains(declaration), written.Rows[declaration] != changed.Rows[declaration]);
        }
    }

    [Fact]
    public void AnArmThatNamesAnotherOwner_MovesTheHash()
    {
        const string source = """
            module Probe.Owner

            type Inner: Integer
              check value > 0 rejects Bad

            type Outer: Integer
              check value < 10 rejects Bad

            pure ParseOuter(x: Integer): Integer {
              return match Outer(x) {
                Outer.Bad => 2
                ok => ok
              }
            }
            """;
        var written = LogicHasher.ComputeTargetHashes(Parse(source));
        var renamed = LogicHasher.ComputeTargetHashes(Parse(source.Replace("Outer.Bad =>", "Inner.Bad =>")));

        Assert.NotEqual(written["Probe.Owner.ParseOuter"], renamed["Probe.Owner.ParseOuter"]);
    }

    [Theory]
    [InlineData("type T: Integer\n  check value > 0 rejects Bad", "A.T(x)")]
    [InlineData("shape T {\n  X: Integer\n  check X > 0 rejects Bad\n}", "A.T { X: x }")]
    public void AnArmThatNamesTheOwnerThroughAnotherImport_MovesTheHash(string owner, string subject)
    {
        var app = $$"""
            module Probe.App

            import Probe.First as A { T }
            import Probe.Second as B { Dummy }

            pure Handle(x: Integer): Integer {
              return match {{subject}} {
                A.T.Bad => 10
                ok => 0
              }
            }
            """.ReplaceLineEndings("\n");
        var first = "module Probe.First\n\n" + owner + "\n";
        var second = "module Probe.Second\n\n" + owner + "\n\nshape Dummy {\n  X: Integer\n}\n";

        var written = LogicHasher.ComputeTargetHashes(Parse(first, second, app));
        var renamed = LogicHasher.ComputeTargetHashes(Parse(first, second, app.Replace("A.T.Bad =>", "B.T.Bad =>")));

        Assert.NotEqual(written["Probe.App.Handle"], renamed["Probe.App.Handle"]);
    }

    [Fact]
    public void EveryTypedNodeKind_HasALogicForm()
    {
        // A node built without its fields stops the form on its first field, and a kind with no case stops it at once.
        var module = Parse(Written)[0];
        var analysis = ModuleAnalysis.Build(module, [module]);
        var kinds = typeof(Trulic.Compiler.Hir.BoundNode).Assembly.GetTypes();
        string? Unformed(Trulic.Compiler.Hir.BoundNode node, string kind)
        {
            try
            {
                LogicHasher.HirFormOf(node, analysis);
            }
            catch (LogicHasher.UnformedNodeException)
            {
                return kind;
            }
            catch (Exception)
            {
            }
            return null;
        }
        T Empty<T>(Type kind) => (T)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(kind);
        var syntaxRoot = module.SyntaxTree.Root;
        var none = new Trulic.Compiler.Hir.BoundNone(syntaxRoot, null);

        var nodeKinds = kinds.Where(kind => !kind.IsAbstract && kind.IsAssignableTo(typeof(Trulic.Compiler.Hir.BoundNode))).ToList();
        var symbolKinds = kinds.Where(kind => !kind.IsAbstract && kind.IsAssignableTo(typeof(Trulic.Compiler.Hir.BoundSymbol))).ToList();
        var conversionKinds = kinds
            .Where(kind => !kind.IsAbstract && kind.IsAssignableTo(typeof(Trulic.Compiler.Hir.BoundConversionKind))).ToList();
        var typeKinds = kinds.Where(kind => !kind.IsAbstract && kind.IsAssignableTo(typeof(BoundTypeIdentity))).ToList();
        var unformed = nodeKinds.Select(kind => Unformed(Empty<Trulic.Compiler.Hir.BoundNode>(kind), kind.Name))
            .Concat(symbolKinds.Select(kind => Unformed(
                new Trulic.Compiler.Hir.BoundIt(syntaxRoot, null, Empty<Trulic.Compiler.Hir.BoundSymbol>(kind)), kind.Name)))
            .Concat(conversionKinds.Select(kind => Unformed(
                new Trulic.Compiler.Hir.BoundConversion(syntaxRoot, null, none, Empty<Trulic.Compiler.Hir.BoundConversionKind>(kind)), kind.Name)))
            .Concat(typeKinds.Select(kind => Unformed(
                new Trulic.Compiler.Hir.BoundNone(syntaxRoot, BoundType.Of(WrittenType.Simple("T"), Empty<BoundTypeIdentity>(kind), [])),
                kind.Name)))
            .OfType<string>()
            .ToList();

        Assert.True(nodeKinds.Count > 80, $"{nodeKinds.Count} node kinds");
        Assert.True(symbolKinds.Count > 10, $"{symbolKinds.Count} symbol kinds");
        Assert.True(conversionKinds.Count > 5, $"{conversionKinds.Count} conversion kinds");
        Assert.True(typeKinds.Count > 3, $"{typeKinds.Count} type identity kinds");
        Assert.Empty(unformed);
    }

    [Fact]
    public void EveryBoundNodeKind_HasAStructuralForm()
    {
        var kinds = typeof(BoundNode).Assembly.GetTypes()
            .Where(kind => !kind.IsAbstract && kind.IsAssignableTo(typeof(BoundNode)))
            .ToList();
        var unformed = new List<string>();
        foreach (var kind in kinds)
        {
            try
            {
                LogicHasher.HirStructureFormOf((BoundNode)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(kind));
            }
            catch (LogicHasher.UnformedNodeException)
            {
                unformed.Add(kind.Name);
            }
            catch (Exception)
            {
            }
        }

        Assert.True(kinds.Count > 80, $"{kinds.Count} bound node kinds");
        Assert.Empty(unformed);
    }
}
