using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

public partial class CoLoweredKindConvergenceTests
{
    /// <summary>Proves direct location reads and single-argument static wrappers.
    /// Every other node use, unresolved body and recursive wrapper stays a candidate.</summary>
    private static bool UsesOnlyLocation(MethodBase method, HashSet<(Module, int)> visiting)
    {
        if (method.GetParameters().Any(p => p.ParameterType.IsByRef
                && typeof(AstNode).IsAssignableFrom(p.ParameterType.GetElementType())))
            return false;
        var key = (method.Module, method.MetadataToken);
        if (!visiting.Add(key)) return false;
        try
        {
            var arguments = method.GetParameters()
                .Where(p => typeof(AstNode).IsAssignableFrom(p.ParameterType))
                .Select(p => p.Position + (method.IsStatic ? 0 : 1)).ToHashSet();
            if (arguments.Count == 0) return false;
            var bytes = Il.BodyOf(method);
            if (bytes.Length == 0) return false;
            var instructions = Il.Walk(bytes).Where(i => i.Op != OpCodes.Nop).ToArray();
            var used = new HashSet<int>();
            var (typeArgs, methodArgs) = Il.ResolutionContext(method);
            for (var i = 0; i < instructions.Length; i++)
            {
                var instruction = instructions[i];
                var argument = ArgumentIndex(instruction, bytes);
                if (!arguments.Contains(argument)) continue;
                if (instruction.Op.Name?.StartsWith("ldarg", StringComparison.Ordinal) != true
                    || instruction.Op == OpCodes.Ldarga || instruction.Op == OpCodes.Ldarga_S
                    || i + 1 == instructions.Length)
                    return false;
                used.Add(argument);
                var next = instructions[i + 1];
                if (next.Op != OpCodes.Call && next.Op != OpCodes.Callvirt) return false;
                MethodBase? callee;
                try { callee = method.Module.ResolveMethod(next.Token, typeArgs, methodArgs); }
                catch (ArgumentException) { return false; }
                if (callee == typeof(AstNode).GetProperty(nameof(AstNode.Location))!.GetMethod) continue;
                if (callee is not { IsStatic: true } || callee.Module != method.Module
                    || callee.GetParameters().Length != 1 || !UsesOnlyLocation(callee, visiting))
                    return false;
            }
            return used.SetEquals(arguments);
        }
        finally { visiting.Remove(key); }
    }

    private static int ArgumentIndex(Il.Instruction instruction, byte[] bytes)
    {
        var op = instruction.Op;
        if (op == OpCodes.Ldarg_0) return 0;
        if (op == OpCodes.Ldarg_1) return 1;
        if (op == OpCodes.Ldarg_2) return 2;
        if (op == OpCodes.Ldarg_3) return 3;
        if (op == OpCodes.Ldarg_S || op == OpCodes.Ldarga_S || op == OpCodes.Starg_S)
            return bytes[instruction.Offset + op.Size];
        if (op == OpCodes.Ldarg || op == OpCodes.Ldarga || op == OpCodes.Starg)
            return BitConverter.ToUInt16(bytes, instruction.Offset + op.Size);
        return -1;
    }

    [Theory]
    [InlineData(nameof(LocationOnly), false)]
    [InlineData(nameof(LocationWrapper), false)]
    [InlineData(nameof(TwoLocations), false)]
    [InlineData(nameof(LateLocationArgument), false)]
    [InlineData(nameof(InstanceLocation), false)]
    [InlineData(nameof(LocationWithCaption), false)]
    [InlineData(nameof(PayloadOnly), true)]
    [InlineData(nameof(LocationAndPayload), true)]
    [InlineData(nameof(ForwardPayload), true)]
    [InlineData(nameof(ReturnNode), true)]
    [InlineData(nameof(StoreNode), true)]
    [InlineData(nameof(DelegateNode), true)]
    [InlineData(nameof(OpaqueNode), true)]
    [InlineData(nameof(UnusedNode), true)]
    [InlineData(nameof(RecursiveNode), true)]
    [InlineData(nameof(GenericRecursiveNode), true)]
    [InlineData(nameof(ReplaceNode), true)]
    [InlineData(nameof(AddressNode), true)]
    [InlineData(nameof(UnclassifiedWrapper), true)]
    [InlineData(nameof(LocationAndRefPayload), true)]
    [InlineData(nameof(LocationAndInPayload), true)]
    [InlineData(nameof(LocationAndOutPayload), true)]
    [InlineData(nameof(RefSubtypeAndLocation), true)]
    [InlineData(nameof(LocationAndInSubtype), true)]
    [InlineData(nameof(OutSubtypeAndLocation), true)]
    [InlineData(nameof(LocationAndRefGeneric), true)]
    [InlineData(nameof(LocationAndRefLocation), true)]
    public void Witnesses_ExcludeOnlyProvenLocationUse(string name, bool witness)
    {
        var method = typeof(CoLoweredKindConvergenceTests).GetMethod(name,
            BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance)!;
        Assert.Equal(witness ? nameof(CoLoweredKindConvergenceTests) + "." + name : null, HelperName(method));
    }

    [Theory]
    [InlineData("DocTaggedFields", "Placeholder")]
    [InlineData("ExpressionEmitter", "RecordMatchSite")]
    [InlineData("ExpressionEmitter", "RecordTableSite")]
    public void SourceLocationRecorders_AreUtilities(string owner, string name)
    {
        var method = CompilerAssembly.GetType(CodeGenNamespace + "." + owner)!
            .GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.Null(HelperName(method));
    }

    [Fact]
    public void EstablishedPayloadWitnesses_RemainInTheirExactClasses()
    {
        void HasWitness(string dispatch, string[] kinds, string witness)
        {
            var found = Assert.Single(Classes.Value, c => c.Dispatch == dispatch && c.Kinds.SequenceEqual(kinds));
            Assert.Contains(witness, found.Witnesses);
        }

        HasWitness("ExpressionEmitter.FallOff", ["ExprStatement", "MatchExpr"], "MatchArmSubsumption.LiveArms");
        HasWitness("ExpressionEmitter.Emit", ["MemberAccessExpr", "QualifiedIdentifierExpr"], "ExpressionEmitter.IntrinsicOperationOf");
        HasWitness("SiblingCallQualifier.Rewrite", ["MatchExpr", "TableExpr"], "ExpressionTypes.ArmBoundNames");
    }

    private static SourceLocation LocationOnly(AstNode node) => node.Location;
    private static SourceLocation LocationWrapper(AstNode node) => LocationOnly(node);
    private static int TwoLocations(AstNode first, AstNode second) => first.Location.Line + second.Location.Line;
    private static int LateLocationArgument(int a, int b, int c, int d, AstNode node) => a + b + c + d + node.Location.Line;
    private SourceLocation InstanceLocation(AstNode node) => node.Location;
    private static string LocationWithCaption(AstNode node, string caption) => caption + node.Location.Line;
    private static int PayloadOnly(AstNode node) => AstWalk.Children(node).Count();
    private static int LocationAndPayload(AstNode node) => node.Location.Line + PayloadOnly(node);
    private static int ForwardPayload(AstNode node) => PayloadOnly(node);
    private static AstNode ReturnNode(AstNode node) => node;
    private static AstNode? _storedWitnessNode;
    private static void StoreNode(AstNode node) => _storedWitnessNode = node;
    private static int DelegateNode(AstNode node, Func<AstNode, int> read) => read(node);
    private static int OpaqueNode(AstNode node, OpaqueWitness reader) => reader.Read(node);
    private static int UnusedNode(AstNode node) => 0;
    private static SourceLocation RecursiveNode(AstNode node) => RecursiveNode(node);
    private static SourceLocation GenericRecursiveNode<T>(AstNode node) => GenericRecursiveNode<T[]>(node);
    private static SourceLocation ReplaceNode(AstNode node)
    {
        node = _storedWitnessNode!;
        return node.Location;
    }
    private static SourceLocation AddressNode(AstNode node) => RefLocation(ref node);
    private static SourceLocation RefLocation(ref AstNode node) => node.Location;
    private static string UnclassifiedWrapper(AstNode node) => LocationWithCaption(node, "caption");

    private static string? LocationAndRefPayload(AstNode at, ref AstNode payload)
    {
        _ = at.Location;
        return payload.ToString();
    }

    private static string? LocationAndInPayload(AstNode at, in AstNode payload)
    {
        _ = at.Location;
        return payload.ToString();
    }

    private static string? LocationAndOutPayload(AstNode at, out AstNode payload)
    {
        _ = at.Location;
        payload = _storedWitnessNode!;
        return payload.ToString();
    }

    private static string RefSubtypeAndLocation(ref IdentifierExpr payload, AstNode at)
    {
        _ = at.Location;
        return payload.Name;
    }

    private static string LocationAndInSubtype(AstNode at, in IdentifierExpr payload)
    {
        _ = at.Location;
        return payload.Name;
    }

    private static string OutSubtypeAndLocation(out IdentifierExpr payload, AstNode at)
    {
        _ = at.Location;
        payload = (IdentifierExpr)_storedWitnessNode!;
        return payload.Name;
    }

    private static string? LocationAndRefGeneric<T>(AstNode at, ref T payload) where T : AstNode
    {
        _ = at.Location;
        return payload.ToString();
    }

    private static int LocationAndRefLocation(AstNode at, ref AstNode other) => at.Location.Line + other.Location.Line;

    private abstract class OpaqueWitness
    {
        public abstract int Read(AstNode node);
    }
}
