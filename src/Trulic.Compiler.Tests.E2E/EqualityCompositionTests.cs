using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Ratification pins for #367 (Option A): the emitted equality composes —
/// every composite (shape, collection, generic envelope, union payload)
/// compares each field/element by that field's <em>declared</em> equality,
/// and an entity's declared equality is identity. These tests run the full
/// pipeline (parse → analyze → emit → Roslyn compile → execute) so the pins
/// hold for the real emitted records, not a hand-written mirror (the runtime
/// half of the dispatch chain is pinned in <c>RuntimeAbiTests</c>).
/// Documented in language-reference §3.6 / §3.7.5.
/// </summary>
public class EqualityCompositionTests
{
    private const string ModuleSource = """
        module Test.EqLattice

        entity Customer {
          Id: String
          Name: String
        }

        shape Order {
          Buyer: Customer
          Qty: Int32
        }

        union PayState {
          Draft
          Paid(By: Customer)
        }

        type Digest: Bytes
        type Fingerprint: Digest

        shape Attachment {
          Name: String
          Content: Bytes
        }

        shape Manifest {
          Head: Attachment
          Chain: Fingerprint
        }
        """;

    private static readonly Lazy<Assembly> LatticeAssembly = new(CompileModule);

    private static Assembly CompileModule()
    {
        var module = TrulicParser.Parse(ModuleSource);

        var analysis = SemanticAnalyzer.Analyze([module]);
        var analysisErrors = analysis.Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        if (analysisErrors.Count > 0)
        {
            throw new InvalidOperationException(
                "Semantic analysis reported errors:\n" + string.Join(
                    Environment.NewLine,
                    analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));
        }

        var emitted = CSharpEmitter.Emit(module).ToList();

        var compilation = CSharpCompilation.Create(
            "EqLatticeAssembly_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var emitResult = compilation.Emit(peStream);
        if (!emitResult.Success)
        {
            throw new InvalidOperationException(
                "Emitted code failed to compile:\n" + string.Join(
                    Environment.NewLine,
                    emitResult.Diagnostics
                        .Where(d => d.Severity == DiagnosticSeverity.Error)
                        .Select(d => $"  {d.Location}: {d.GetMessage()}")));
        }

        return Assembly.Load(peStream.ToArray());
    }

    private static Type GetLatticeType(string name)
    {
        var type = LatticeAssembly.Value.GetType(name);
        Assert.NotNull(type);
        return type!;
    }

    private static object NewCustomer(string id, string name) =>
        Activator.CreateInstance(GetLatticeType("Test.EqLattice.Customer"), id, name)!;

    private static object NewOrder(object buyer, int qty) =>
        Activator.CreateInstance(GetLatticeType("Test.EqLattice.Order"), buyer, qty)!;

    [Fact]
    public void EmittedEntity_Equality_IsIdentityBased_WithConsistentHash()
    {
        var alice = NewCustomer("c-1", "Alice");
        var bobSameId = NewCustomer("c-1", "Bob");
        var aliceOtherId = NewCustomer("c-2", "Alice");

        // Equal identity, differing non-identity field: equal, same hash.
        Assert.True(alice.Equals(bobSameId));
        Assert.True(bobSameId.Equals(alice));
        Assert.Equal(alice.GetHashCode(), bobSameId.GetHashCode());

        // Differing identity, matching non-identity field: not equal.
        Assert.False(alice.Equals(aliceOtherId));
        Assert.False(aliceOtherId.Equals(alice));
    }

    [Fact]
    public void EmittedShape_StructuralEquality_RecursesIntoEntityField_ByIdentity()
    {
        // The #367 Order/Customer case, as corrected in the issue thread:
        // the containing record's synthesized equality dispatches through
        // EqualityComparer<Customer>.Default to the entity's identity-only
        // Equals, so orders with same-identity-different-name buyers ARE
        // equal when the other fields match.
        var order1 = NewOrder(NewCustomer("c-1", "Alice"), qty: 3);
        var order2 = NewOrder(NewCustomer("c-1", "Bob"), qty: 3);

        Assert.True(order1.Equals(order2));
        Assert.Equal(order1.GetHashCode(), order2.GetHashCode());

        // Buyer identity differs: not equal, even with all else matching.
        Assert.False(order1.Equals(NewOrder(NewCustomer("c-2", "Alice"), qty: 3)));

        // Non-entity field differs: structural equality still sees it.
        Assert.False(order1.Equals(NewOrder(NewCustomer("c-1", "Alice"), qty: 4)));
    }

    [Fact]
    public void EmittedUnion_PayloadFreeVariant_InstancesAreEqual()
    {
        var draftType = GetLatticeType("Test.EqLattice.PayState+Variants+Draft");
        var draft1 = Activator.CreateInstance(draftType)!;
        var draft2 = Activator.CreateInstance(draftType)!;

        Assert.True(draft1.Equals(draft2));
        Assert.Equal(draft1.GetHashCode(), draft2.GetHashCode());
    }

    [Fact]
    public void EmittedUnion_PayloadVariant_ComparesByPayloadDeclaredEquality()
    {
        var paidType = GetLatticeType("Test.EqLattice.PayState+Variants+Paid");
        var draftType = GetLatticeType("Test.EqLattice.PayState+Variants+Draft");

        var paidByAlice = Activator.CreateInstance(paidType, NewCustomer("c-1", "Alice"))!;
        var paidByBobSameId = Activator.CreateInstance(paidType, NewCustomer("c-1", "Bob"))!;
        var paidByOtherId = Activator.CreateInstance(paidType, NewCustomer("c-2", "Alice"))!;
        var draft = Activator.CreateInstance(draftType)!;

        // Same variant, identity-equal entity payload: equal, same hash.
        Assert.True(paidByAlice.Equals(paidByBobSameId));
        Assert.Equal(paidByAlice.GetHashCode(), paidByBobSameId.GetHashCode());

        // Same variant, differing payload identity: not equal.
        Assert.False(paidByAlice.Equals(paidByOtherId));

        // Different variants are never equal.
        Assert.False(paidByAlice.Equals(draft));
        Assert.False(draft.Equals(paidByAlice));
    }

    [Fact]
    public void EmittedEntity_InTrulicList_ContainsByIdentity()
    {
        var customerType = GetLatticeType("Test.EqLattice.Customer");
        var listType = typeof(TrulicList<>).MakeGenericType(customerType);

        var empty = Activator.CreateInstance(listType)!;
        var add = listType.GetMethod("Add")!;
        var contains = listType.GetMethod("Contains")!;

        var list = add.Invoke(empty, [NewCustomer("c-1", "Alice")])!;

        Assert.True((bool)contains.Invoke(list, [NewCustomer("c-1", "Bob")])!);
        Assert.False((bool)contains.Invoke(list, [NewCustomer("c-2", "Alice")])!);
    }

    [Fact]
    public void EmittedEntity_InOption_EqualityDerivesFromIdentity()
    {
        var customerType = GetLatticeType("Test.EqLattice.Customer");
        var some = typeof(Option).GetMethod("Some")!.MakeGenericMethod(customerType);

        var someAlice = some.Invoke(null, [NewCustomer("c-1", "Alice")])!;
        var someBobSameId = some.Invoke(null, [NewCustomer("c-1", "Bob")])!;
        var someOtherId = some.Invoke(null, [NewCustomer("c-2", "Alice")])!;

        Assert.True(someAlice.Equals(someBobSameId));
        Assert.Equal(someAlice.GetHashCode(), someBobSameId.GetHashCode());
        Assert.False(someAlice.Equals(someOtherId));
    }

    private static object NewAttachment(string name, byte[] content) =>
        Activator.CreateInstance(GetLatticeType("Test.EqLattice.Attachment"), name, content)!;

    /// <summary>A <c>Fingerprint</c> wraps a <c>Digest</c>, which wraps the
    /// <c>byte[]</c> — the chain is the point, so it is built hop by hop.</summary>
    private static object NewFingerprint(byte[] value) =>
        Activator.CreateInstance(
            GetLatticeType("Test.EqLattice.Fingerprint"),
            Activator.CreateInstance(GetLatticeType("Test.EqLattice.Digest"), value)!)!;

    private static object NewManifest(object head, object chain) =>
        Activator.CreateInstance(GetLatticeType("Test.EqLattice.Manifest"), head, chain)!;

    [Fact]
    public void EmittedShape_WithABytesField_ComparesItByContent()
    {
        // `Bytes` lowers to byte[], whose default comparer is REFERENCE
        // equality, so the synthesized record equality reported two equal
        // domain values as unequal (#589).
        var one = NewAttachment("a.bin", [0x00, 0xff]);
        var otherArraySameContent = NewAttachment("a.bin", [0x00, 0xff]);

        Assert.True(one.Equals(otherArraySameContent));
        Assert.Equal(one.GetHashCode(), otherArraySameContent.GetHashCode());
        Assert.False(one.Equals(NewAttachment("a.bin", [0x00, 0xfe])));
        Assert.False(one.Equals(NewAttachment("b.bin", [0x00, 0xff])));
    }

    [Fact]
    public void EmittedAliasChainOverBytes_ComparesByContent_AtEveryDepth()
    {
        // An alias emits a record-struct wrapper, and a chain of them wraps a
        // wrapper. Depth is not a special case: each hop compares its one
        // member through the same route.
        var one = NewFingerprint([0x00, 0xff]);
        var same = NewFingerprint([0x00, 0xff]);

        Assert.True(one.Equals(same));
        Assert.Equal(one.GetHashCode(), same.GetHashCode());
        Assert.False(one.Equals(NewFingerprint([0x01])));
    }

    [Fact]
    public void EmittedShape_ComparesABytesNestedBelowItsTopLevel()
    {
        // The composition claim: a Bytes reaches equality through a shape field
        // and through an alias chain, neither of which the comparing record
        // knows about.
        var one = NewManifest(NewAttachment("a.bin", [0x00, 0xff]), NewFingerprint([0xaa]));
        var same = NewManifest(NewAttachment("a.bin", [0x00, 0xff]), NewFingerprint([0xaa]));

        Assert.True(one.Equals(same));
        Assert.Equal(one.GetHashCode(), same.GetHashCode());
        Assert.False(one.Equals(
            NewManifest(NewAttachment("a.bin", [0x00, 0xff]), NewFingerprint([0xbb]))));
        Assert.False(one.Equals(
            NewManifest(NewAttachment("a.bin", [0x00, 0xfe]), NewFingerprint([0xaa]))));
    }

    [Fact]
    public void EmittedAliasOverBytes_RendersItsContent()
    {
        // An alias emits a record struct with an explicit ToString, which wins
        // over the record's PrintMembers — so the wrapper rendered as its
        // underlying type name while the shape holding one rendered hex.
        var rendered = NewFingerprint([0x00, 0xff]).ToString()!;

        Assert.Contains("00ff", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("System.Byte[]", rendered, StringComparison.Ordinal);
    }

    [Fact]
    public void EmittedShape_WithABytesField_RendersItsContent()
    {
        // A comparison that can fail must render a failure a reader can act on.
        // byte[].ToString() is the type name, so two different byte strings
        // rendered identically and a failing row read as a contradiction.
        var rendered = NewAttachment("a.bin", [0x00, 0xff]).ToString()!;

        Assert.Contains("00ff", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("System.Byte[]", rendered, StringComparison.Ordinal);
    }
}
