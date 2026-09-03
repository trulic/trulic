using System.Reflection;
using System.Reflection.Emit;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// Reads a method's IL. A gate that asks a question of the CODE, rather than of
/// a hand-written list, needs the call graph the compiler actually emitted.
/// </summary>
internal static class MethodIl
{
    /// <summary>
    /// The methods <paramref name="method"/> calls, resolved against its own
    /// module. A call the module cannot resolve is skipped rather than thrown
    /// on: a generic instantiation over a foreign type carries no token this
    /// module can read.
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

        foreach (var (opcode, operand) in Walk(il))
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
    /// The string literals <paramref name="method"/> writes — its <c>ldstr</c>
    /// operands, resolved against its own module. A gate over EMITTED TEXT
    /// reads these: an emitter writes C# as literals in its own body, and an
    /// interpolation splits into one literal per constant run.
    /// </summary>
    public static IEnumerable<string> Strings(MethodBase method)
    {
        byte[] il;
        try { il = method.GetMethodBody()?.GetILAsByteArray() ?? []; }
        catch (InvalidOperationException) { yield break; }
        if (il.Length == 0) yield break;

        foreach (var (opcode, operand) in Walk(il))
        {
            if (opcode != OpCodes.Ldstr) continue;
            string? text;
            try { text = method.Module.ResolveString(operand); }
            catch (ArgumentException) { continue; }
            if (text is not null) yield return text;
        }
    }

    /// <summary>
    /// The fields <paramref name="method"/> reads, in IL order. A value a
    /// method takes from a static field is not a call, so a gate that reads
    /// only the call edges cannot see it — <c>ImmutableSortedDictionary.Empty</c>
    /// is a field, and it carries the host's default comparer.
    /// </summary>
    public static IEnumerable<(FieldInfo Field, int Order)> FieldsRead(MethodBase method)
    {
        byte[] il;
        try { il = method.GetMethodBody()?.GetILAsByteArray() ?? []; }
        catch (InvalidOperationException) { yield break; }
        if (il.Length == 0) yield break;

        var module = method.Module;
        var typeArgs = method.DeclaringType?.IsGenericType == true
            ? method.DeclaringType.GetGenericArguments() : null;
        var methodArgs = method.IsGenericMethodDefinition ? method.GetGenericArguments() : null;

        var order = 0;
        foreach (var (opcode, operand) in Walk(il))
        {
            if (opcode != OpCodes.Ldsfld && opcode != OpCodes.Ldfld)
            {
                if (opcode == OpCodes.Call || opcode == OpCodes.Callvirt || opcode == OpCodes.Newobj)
                    order++;
                continue;
            }
            FieldInfo? field;
            try { field = module.ResolveField(operand, typeArgs, methodArgs); }
            catch (ArgumentException) { continue; }
            if (field is not null) yield return (field, order);
        }
    }

    /// <summary>
    /// Every method a type declares, including the compiler-generated nested
    /// types that hold iterator state machines and lambda display classes — the
    /// body of a <c>Select(a =&gt; …)</c> lives there, not in the stub.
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

    /// <summary>The name a nested compiler-generated method belongs to: the
    /// outermost declaring type's method is what a reader names, not
    /// <c>&lt;Foo&gt;b__12_0</c>.</summary>
    public static Type OutermostDeclaringType(MethodBase method)
    {
        var type = method.DeclaringType
            ?? throw new InvalidOperationException($"{method.Name} has no declaring type.");
        while (type.DeclaringType is not null) type = type.DeclaringType;
        return type;
    }

    // Minimal but sound IL walk: yields each instruction's opcode and (for
    // 4-byte-token instructions) its operand token, skipping every
    // instruction's operand by the exact width the runtime's OpCode metadata
    // reports so a token byte is never mistaken for an opcode.
    private static IEnumerable<(OpCode Op, int Token)> Walk(byte[] il)
    {
        var pos = 0;
        while (pos < il.Length)
        {
            OpCode op;
            var first = il[pos++];
            if (first == 0xFE)
            {
                var second = il[pos++];
                op = TwoByteOps[second];
            }
            else
            {
                op = OneByteOps[first];
            }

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
