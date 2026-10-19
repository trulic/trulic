using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Reading a method's own IL is how this project's convergence gates DERIVE
/// their axis from the subject rather than from a hand-written mirror. The
/// mechanics are shared here so a new gate inherits them instead of carrying a
/// fourth copy of the opcode table.
/// </summary>
internal static partial class IlProbe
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
    /// The <see cref="AstNode"/> subtypes reachable from one entry point,
    /// following the call, construction and delegate-creation edges that stay
    /// inside <paramref name="owner"/>.
    /// <para>
    /// REACHABILITY is what this buys over a scan of every method the type
    /// declares. That scan also counts a helper nothing calls, so a walk
    /// dropped from the entry point keeps its kinds inside the covered set and
    /// the gate reading them stays green while the site has stopped being
    /// visited.
    /// </para>
    /// <para>
    /// A lambda is reached by its own <c>ldftn</c>, never by its declaring
    /// type: Roslyn shares ONE <c>&lt;&gt;c</c> across every static lambda in a
    /// type, so admitting that type's method list would let any live lambda
    /// re-admit every dead one — and the reachability claim would be false in
    /// exactly the case it exists to catch.
    /// <see cref="OperandTypeGridTests.EverySiteTheSlotOwnerWalks_IsCoveredByAPosition"/>
    /// is the gate that reads this; dropping the slot owner's pattern walk
    /// turns it red.
    /// </para>
    /// </summary>
    public static HashSet<string> DispatchedAstTypeNamesFrom(MethodBase entry, Type owner)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var method in ReachableMethods([entry], [owner]))
            foreach (var type in DispatchedAstTypesOf(method))
                names.Add(type.Name);
        return names;
    }

    /// <summary>
    /// The methods reachable from <paramref name="entries"/> along the call,
    /// construction and delegate-creation edges that stay inside
    /// <paramref name="owners"/>, under the reachability rules
    /// <see cref="DispatchedAstTypeNamesFrom"/> states.
    /// </summary>
    public static IReadOnlyList<MethodBase> ReachableMethods(
        IEnumerable<MethodBase> entries, IEnumerable<Type> owners)
    {
        // A metadata token is unique within its module only.
        var inOwner = new Dictionary<(Module, int), MethodBase>();
        foreach (var owner in owners)
            foreach (var method in DeclaredMethodsDeep(owner))
                inOwner[MethodKey(method)] = method;

        var seen = new HashSet<(Module, int)>();
        var frontier = new Queue<MethodBase>();
        var reached = new List<MethodBase>();

        void Reach(MethodBase method)
        {
            if (!seen.Add(MethodKey(method))) return;
            frontier.Enqueue(method);
            // The one body no edge out of the owner reaches: an iterator's
            // switch is MOVED into a state machine the stub constructs rather
            // than calls. That type holds one method's body, so admitting it
            // from its constructor admits that method and nobody else.
            if (method is not ConstructorInfo || !IsStateMachine(method.DeclaringType)) return;
            foreach (var moved in DeclaredMethodsDeep(method.DeclaringType!))
                if (seen.Add(MethodKey(moved))) frontier.Enqueue(moved);
        }

        foreach (var entry in entries) Reach(entry);
        while (frontier.Count > 0)
        {
            var current = frontier.Dequeue();
            reached.Add(current);
            foreach (var callee in Callees(current))
                if (inOwner.TryGetValue(MethodKey(callee), out var target)) Reach(target);
        }
        return reached;
    }

    /// <summary>The identity of a method across modules.</summary>
    private static (Module, int) MethodKey(MethodBase method) => (method.Module, method.MetadataToken);

    /// <summary>
    /// The type one iterator's or async method's body was moved into. Unlike a
    /// lambda's shared <c>&lt;&gt;c</c>, a state machine belongs to exactly one
    /// method, which is what makes admitting its whole method list sound.
    /// </summary>
    private static bool IsStateMachine(Type? type) =>
        type is not null
        && type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false)
        && (typeof(IEnumerator).IsAssignableFrom(type)
            || typeof(IAsyncStateMachine).IsAssignableFrom(type));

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
    /// The types a method loads with <c>ldtoken</c> — what <c>typeof(T)</c>
    /// compiles to. Reading the operand answers WHICH type an assertion is
    /// about, where the method's name only answers that one was mentioned.
    /// </summary>
    public static HashSet<Type> LoadedTypeTokens(MethodBase method)
    {
        var types = new HashSet<Type>();

        byte[] il;
        try { il = method.GetMethodBody()?.GetILAsByteArray() ?? []; }
        catch (InvalidOperationException) { return types; }
        if (il.Length == 0) return types;

        var module = method.Module;
        var typeArgs = method.DeclaringType?.IsGenericType == true
            ? method.DeclaringType.GetGenericArguments() : null;
        var methodArgs = method.IsGenericMethodDefinition ? method.GetGenericArguments() : null;

        foreach (var (opcode, operand) in WalkIl(il))
        {
            if (opcode != OpCodes.Ldtoken) continue;
            try { types.Add(module.ResolveType(operand, typeArgs, methodArgs)); }
            catch (ArgumentException) { }
        }

        return types;
    }

    /// <summary>
    /// Every string a method loads with <c>ldstr</c>. What a reader NAMES is a
    /// fact about its IL; a table saying which names it reads is a claim about
    /// that fact, and this is the side that can contradict it.
    /// </summary>
    public static HashSet<string> LoadedStrings(MethodBase method)
    {
        var loaded = new HashSet<string>(StringComparer.Ordinal);

        byte[] il;
        try { il = method.GetMethodBody()?.GetILAsByteArray() ?? []; }
        catch (InvalidOperationException) { return loaded; }
        if (il.Length == 0) return loaded;

        foreach (var (opcode, operand) in WalkIl(il))
        {
            if (opcode != OpCodes.Ldstr) continue;
            try { loaded.Add(method.Module.ResolveString(operand)); }
            catch (ArgumentException) { }
        }

        return loaded;
    }

    /// <summary>
    /// The literal string handed to each call of a named method: for every
    /// <c>call</c> whose target carries <paramref name="callee"/>, the
    /// <c>ldstr</c> most recently loaded before it, paired with that name.
    /// </summary>
    /// <remarks>
    /// The literal must be the IMMEDIATELY preceding instruction, not merely the
    /// most recent one. A call whose key came from a field or a local then
    /// yields a null argument rather than whichever string happened to precede
    /// it — the difference between "this call names that key" and "some earlier
    /// line did". A caller that credits only non-null pairs and refuses the rest
    /// cannot be fooled by moving a key into a constant.
    /// </remarks>
    public static IEnumerable<(string Callee, string? Argument)> LiteralArgumentsToCalls(
        MethodBase method, Func<MethodBase, bool> callee)
    {
        byte[] il;
        try { il = method.GetMethodBody()?.GetILAsByteArray() ?? []; }
        catch (InvalidOperationException) { yield break; }
        if (il.Length == 0) yield break;

        var module = method.Module;
        var typeArgs = method.DeclaringType?.IsGenericType == true
            ? method.DeclaringType.GetGenericArguments() : null;
        var methodArgs = method.IsGenericMethodDefinition ? method.GetGenericArguments() : null;
        string? last = null;

        foreach (var (opcode, operand) in WalkIl(il))
        {
            if (opcode == OpCodes.Ldstr)
            {
                try { last = module.ResolveString(operand); }
                catch (ArgumentException) { last = null; }
                continue;
            }

            var precededByLiteral = last;
            last = null;

            if (opcode != OpCodes.Call && opcode != OpCodes.Callvirt) continue;

            MethodBase? target;
            try { target = module.ResolveMethod(operand, typeArgs, methodArgs); }
            catch (ArgumentException) { continue; }

            if (target is not null && callee(target))
            {
                yield return (target.Name, precededByLiteral);
            }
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
    /// One instruction: where it starts, what it is, its metadata token where it
    /// carries one, and its local or argument index where it names one.
    /// </summary>
    /// <remarks>
    /// The offset is what a portable PDB's sequence points are keyed by, so a
    /// gate that reports WHERE it found something needs it; the variable index
    /// is what makes a load followable to the store that filled it.
    /// </remarks>
    public readonly record struct Instruction(int Offset, OpCode Op, int Token, int Variable);

    /// <summary>
    /// Minimal but sound IL walk: each instruction's opcode and (for
    /// 4-byte-token instructions) its operand token, skipping every operand by
    /// the exact width the runtime's <see cref="OpCode"/> metadata reports so a
    /// token byte is never mistaken for an opcode.
    /// </summary>
    public static IEnumerable<(OpCode Op, int Token)> WalkIl(byte[] il)
    {
        foreach (var instruction in Instructions(il)) yield return (instruction.Op, instruction.Token);
    }

    /// <summary>The same walk, keeping each instruction's offset and variable index.</summary>
    public static IEnumerable<Instruction> Instructions(byte[] il)
    {
        var pos = 0;
        while (pos < il.Length)
        {
            var offset = pos;
            OpCode op;
            var first = il[pos++];
            op = first == 0xFE ? TwoByteOps[il[pos++]] : OneByteOps[first];

            var operandToken = 0;
            var variable = ShortFormVariable(op);
            var size = OperandSize(op.OperandType, il, pos);

            if (size == 4 && Emits4ByteToken(op.OperandType))
            {
                operandToken = BitConverter.ToInt32(il, pos);
            }
            else if (op.OperandType == OperandType.ShortInlineVar)
            {
                variable = il[pos];
            }
            else if (op.OperandType == OperandType.InlineVar)
            {
                variable = BitConverter.ToUInt16(il, pos);
            }

            pos += size;
            yield return new Instruction(offset, op, operandToken, variable);
        }
    }

    /// <summary>
    /// The index a numbered short form carries in its own name — <c>ldloc.2</c>
    /// names slot two — or -1 where the opcode names no variable.
    /// </summary>
    /// <remarks>
    /// Read off the name rather than tabulated, so the numbered forms of a
    /// family this does not know about are still answered.
    /// </remarks>
    private static int ShortFormVariable(OpCode op)
    {
        var name = op.Name ?? string.Empty;

        if (!name.StartsWith("ldloc.", StringComparison.Ordinal)
            && !name.StartsWith("stloc.", StringComparison.Ordinal)
            && !name.StartsWith("ldarg.", StringComparison.Ordinal)
            && !name.StartsWith("starg.", StringComparison.Ordinal)
            && !name.StartsWith("ldarga.", StringComparison.Ordinal)
            && !name.StartsWith("ldloca.", StringComparison.Ordinal))
        {
            return -1;
        }

        return int.TryParse(name[(name.LastIndexOf('.') + 1)..], out var index) ? index : -1;
    }

    /// <summary>
    /// An opcode's family: its name with the numbered or short-form suffix the
    /// CLR spells an encoding with removed, so <c>ldloc.0</c>, <c>ldloc.s</c>
    /// and <c>ldloc</c> are one answer rather than three rows in a table.
    /// </summary>
    public static string Family(OpCode op)
    {
        var name = op.Name ?? string.Empty;
        var dot = name.LastIndexOf('.');

        if (dot < 0) return name;

        var suffix = name[(dot + 1)..];

        return suffix == "s" || int.TryParse(suffix, out _) ? name[..dot] : name;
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
