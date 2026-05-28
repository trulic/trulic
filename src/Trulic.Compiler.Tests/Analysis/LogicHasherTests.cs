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
    public void ComputeTargetHashes_IncludesShapesEntitiesProjections()
    {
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
            }
            union Tick {
              Bump(By: Integer)
            }
            projection Counter handles Tick {
              init {
                Count: 0,
              }
              when Bump(evt) {
                return state with { Count: state.Count + evt.By };
              }
            }
            """);

        var hashes = LogicHasher.ComputeTargetHashes(modules);

        Assert.True(hashes.ContainsKey("Test.H.Point"));
        Assert.True(hashes.ContainsKey("Test.H.Account"));
        Assert.True(hashes.ContainsKey("Test.H.Counter"));
        Assert.NotEqual(hashes["Test.H.Point"], hashes["Test.H.Account"]);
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
    public void CapabilityDefaultsFingerprint_IsStableAndNonZero()
    {
        Assert.NotEqual(0UL, LogicHasher.CapabilityDefaultsFingerprint());
        Assert.Equal(
            LogicHasher.CapabilityDefaultsFingerprint(),
            LogicHasher.CapabilityDefaultsFingerprint());
    }
}
