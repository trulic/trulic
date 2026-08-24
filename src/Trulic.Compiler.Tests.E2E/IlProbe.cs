using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Reading a method's own IL is how this project's convergence gates DERIVE
/// their axis from the subject rather than from a hand-written mirror. The
/// mechanics are shared here so a new gate inherits them instead of carrying a
/// fourth copy of the opcode table.
/// </summary>
internal static class IlProbe
{
    /// <summary>
    /// The <c>MoveNext</c> of an iterator's compiler-generated state machine —
    /// where an <c>IEnumerable&lt;T&gt;</c> method's switch actually lives; the
    /// stub method body holds only the construction.
    /// </summary>
    public static MethodInfo IteratorMoveNext(Type declaring, string iteratorName)
    {
        foreach (var nested in declaring.GetNestedTypes(BindingFlags.NonPublic))
        {
            if (!nested.Name.Contains($"<{iteratorName}>", StringComparison.Ordinal)) continue;
            var moveNext = nested.GetMethod(
                "MoveNext", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            if (moveNext is not null) return moveNext;
        }
        throw new InvalidOperationException(
            $"State machine for iterator {declaring.Name}.{iteratorName} not found.");
    }

    /// <summary>
    /// The <see cref="AstNode"/> subtypes a method type-tests, read from its
    /// <c>isinst</c> / <c>castclass</c> operands. A superset of a switch's case
    /// types: incidental <c>is</c> checks in case bodies are included too.
    /// </summary>
    public static HashSet<Type> DispatchedAstTypes(MethodInfo method)
    {
        var body = method.GetMethodBody()
            ?? throw new InvalidOperationException($"{method.Name} has no method body.");
        var il = body.GetILAsByteArray() ?? Array.Empty<byte>();
        var module = method.Module;
        var typeArgs = method.DeclaringType?.GetGenericArguments();
        var methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : null;

        var types = new HashSet<Type>();
        foreach (var (opcode, operand) in WalkIl(il))
        {
            if (opcode != OpCodes.Isinst && opcode != OpCodes.Castclass) continue;
            var resolved = module.ResolveType(operand, typeArgs, methodArgs);
            if (typeof(AstNode).IsAssignableFrom(resolved)) types.Add(resolved);
        }
        return types;
    }

    /// <summary>
    /// The <see cref="AstNode"/> subtypes every method a type declares
    /// dispatches on, including the compiler-generated nested types that hold
    /// iterator state machines and lambda display classes. A gate that reads
    /// <c>GetMethods(DeclaredOnly)</c> instead misses a dispatch written inside
    /// a lambda — <c>NumericNarrowingAnalyzer</c>'s pattern-site walk selects
    /// its sites with <c>static n =&gt; n is MatchExpr or TableExpr</c>, whose
    /// body lives in a display class rather than in the walk.
    /// </summary>
    public static HashSet<string> DispatchedAstTypeNamesDeep(Type owner)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var method in DeclaredMethodsDeep(owner))
            foreach (var type in DispatchedAstTypesOf(method))
                names.Add(type.Name);
        return names;
    }

    /// <summary>
    /// The <see cref="AstNode"/> subtypes reachable from one entry point,
    /// following calls that stay inside <paramref name="owner"/>. A gate that
    /// reads the entry's own IL alone reports a kind as uncovered when it is
    /// dispatched inside a helper, and reports a decline as stale when a
    /// neutral refactor moves a <c>case</c> into one.
    /// </summary>
    public static HashSet<string> DispatchedAstTypeNamesFrom(MethodBase entry, Type owner)
    {
        var inOwner = new Dictionary<int, MethodBase>();
        foreach (var method in DeclaredMethodsDeep(owner))
            inOwner[method.MetadataToken] = method;

        var seen = new HashSet<int>();
        var frontier = new Queue<MethodBase>();

        void Reach(MethodBase method)
        {
            if (!seen.Add(method.MetadataToken)) return;
            frontier.Enqueue(method);
            // An iterator's switch and a lambda's body live in a
            // compiler-generated nested type that nothing in the owner CALLS,
            // so reaching the type reaches all of its methods.
            if (method.DeclaringType?.IsNested != true) return;
            foreach (var sibling in DeclaredMethodsDeep(method.DeclaringType))
                if (seen.Add(sibling.MetadataToken)) frontier.Enqueue(sibling);
        }

        Reach(entry);
        var names = new HashSet<string>(StringComparer.Ordinal);
        while (frontier.Count > 0)
        {
            var current = frontier.Dequeue();
            foreach (var type in DispatchedAstTypesOf(current))
                names.Add(type.Name);
            foreach (var callee in Callees(current))
                if (inOwner.TryGetValue(callee.MetadataToken, out var target)) Reach(target);
        }
        return names;
    }

    private static HashSet<Type> DispatchedAstTypesOf(MethodBase method)
    {
        if (method is not MethodInfo info) return [];
        try { return DispatchedAstTypes(info); }
        catch (InvalidOperationException) { return []; }
    }

    /// <summary>
    /// Every method a method calls, restricted to the compiler assembly — the
    /// edge set a call-graph gate walks.
    /// </summary>
    public static IEnumerable<MethodBase> Callees(MethodBase method)
    {
        byte[] il;
        try { il = method.GetMethodBody()?.GetILAsByteArray() ?? []; }
        catch (InvalidOperationException) { yield break; }
        if (il.Length == 0) yield break;

        var module = method.Module;
        var typeArgs = method.DeclaringType?.IsGenericType == true
            ? method.DeclaringType.GetGenericArguments() : null;
        var methodArgs = method.IsGenericMethodDefinition ? method.GetGenericArguments() : null;

        foreach (var (opcode, operand) in WalkIl(il))
        {
            if (opcode != OpCodes.Call && opcode != OpCodes.Callvirt && opcode != OpCodes.Newobj
                && opcode != OpCodes.Ldftn && opcode != OpCodes.Ldvirtftn)
            {
                continue;
            }
            MethodBase? target;
            try { target = module.ResolveMethod(operand, typeArgs, methodArgs); }
            catch (ArgumentException) { continue; }
            if (target is not null) yield return target;
        }
    }

    /// <summary>
    /// Every method declared by a type, including the compiler-generated nested
    /// types that hold iterator state machines and lambda display classes.
    /// </summary>
    public static IEnumerable<MethodBase> DeclaredMethodsDeep(Type type)
    {
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        foreach (var m in type.GetMethods(All)) yield return m;
        foreach (var c in type.GetConstructors(All)) yield return c;
        foreach (var nested in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            foreach (var m in DeclaredMethodsDeep(nested))
                yield return m;
    }

    /// <summary>
    /// A node can host nested code iff one of its properties is an
    /// <see cref="AstNode"/> or a collection of them.
    /// </summary>
    public static bool HasAstNodeChild(Type type)
    {
        foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.GetIndexParameters().Length != 0) continue;
            if (IsAstNodeEdge(prop.PropertyType)) return true;
        }
        return false;
    }

    public static bool IsAstNodeEdge(Type t)
    {
        if (typeof(AstNode).IsAssignableFrom(t)) return true;
        var element = EnumerableElement(t);
        return element is not null && typeof(AstNode).IsAssignableFrom(element);
    }

    public static Type? EnumerableElement(Type t)
    {
        if (t == typeof(string)) return null;
        foreach (var i in new[] { t }.Concat(t.GetInterfaces()))
            if (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                return i.GetGenericArguments()[0];
        return null;
    }

    /// <summary>
    /// Minimal but sound IL walk: each instruction's opcode and (for
    /// 4-byte-token instructions) its operand token, skipping every operand by
    /// the exact width the runtime's <see cref="OpCode"/> metadata reports so a
    /// token byte is never mistaken for an opcode.
    /// </summary>
    public static IEnumerable<(OpCode Op, int Token)> WalkIl(byte[] il)
    {
        var pos = 0;
        while (pos < il.Length)
        {
            OpCode op;
            var first = il[pos++];
            op = first == 0xFE ? TwoByteOps[il[pos++]] : OneByteOps[first];

            var operandToken = 0;
            var size = OperandSize(op.OperandType, il, pos);
            if (size == 4 && Emits4ByteToken(op.OperandType))
                operandToken = BitConverter.ToInt32(il, pos);
            pos += size;
            yield return (op, operandToken);
        }
    }

    private static bool Emits4ByteToken(OperandType t) => t is
        OperandType.InlineType or OperandType.InlineField or OperandType.InlineMethod
        or OperandType.InlineTok or OperandType.InlineString or OperandType.InlineSig;

    private static int OperandSize(OperandType type, byte[] il, int pos) => type switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineBrTarget or OperandType.InlineField or OperandType.InlineI
            or OperandType.InlineMethod or OperandType.InlineSig or OperandType.InlineString
            or OperandType.InlineTok or OperandType.InlineType or OperandType.ShortInlineR => 4,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, pos)),
        _ => throw new NotSupportedException($"Unhandled operand type {type}."),
    };

    private static readonly Dictionary<byte, OpCode> OneByteOps = BuildOpcodeMap(twoByte: false);
    private static readonly Dictionary<byte, OpCode> TwoByteOps = BuildOpcodeMap(twoByte: true);

    private static Dictionary<byte, OpCode> BuildOpcodeMap(bool twoByte)
    {
        var map = new Dictionary<byte, OpCode>();
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not OpCode op) continue;
            var value = (ushort)op.Value;
            var isPrefixed = (value & 0xFF00) == 0xFE00;
            if (isPrefixed != twoByte) continue;
            map[(byte)(value & 0xFF)] = op;
        }
        return map;
    }
}
