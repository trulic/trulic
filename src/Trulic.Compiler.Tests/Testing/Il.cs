using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace Trulic.Compiler.Tests;

/// <summary>
/// Reading a compiled method's own decisions out of its IL.
/// <para>
/// Two gates ask the shipped assembly what it does rather than what a list says
/// it does — <see cref="Analysis.BindingWalkConvergenceTests"/> over the binder
/// traversals and the emitters' AST edges, and
/// <see cref="Analysis.CoLoweredKindConvergenceTests"/> over the node kinds an
/// emitter case merges. Both need the same three things: a sound instruction
/// walk, the methods a type declares including the compiler-generated ones, and
/// the outermost type a method belongs to. They live here once, so a fix to the
/// walk reaches both.
/// </para>
/// </summary>
internal static class Il
{
    /// <summary>
    /// One decoded instruction. <paramref name="Next"/> is the offset the
    /// instruction after it starts at, <paramref name="BranchTarget"/> is the
    /// offset a branch goes to, or -1 for an instruction that does not branch,
    /// and <paramref name="SwitchTargets"/> holds a jump table's case offsets.
    /// </summary>
    internal sealed record Instruction(
        int Offset, OpCode Op, int Next, int Token, int BranchTarget,
        IReadOnlyList<int> SwitchTargets);

    /// <summary>
    /// Every instruction of <paramref name="il"/>. Each instruction's operand is
    /// skipped by the exact width the runtime's <see cref="OpCode"/> metadata
    /// reports, so an operand byte is never read as an opcode.
    /// </summary>
    public static IEnumerable<Instruction> Walk(byte[] il)
    {
        var pos = 0;
        while (pos < il.Length)
        {
            var offset = pos;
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

            var size = OperandSize(op.OperandType, il, pos);
            var token = 0;
            var branchTarget = -1;
            IReadOnlyList<int> switchTargets = [];
            if (size == 4 && Emits4ByteToken(op.OperandType)) token = BitConverter.ToInt32(il, pos);
            if (op.OperandType == OperandType.ShortInlineBrTarget) branchTarget = pos + 1 + (sbyte)il[pos];
            if (op.OperandType == OperandType.InlineBrTarget) branchTarget = pos + 4 + BitConverter.ToInt32(il, pos);
            if (op.OperandType == OperandType.InlineSwitch)
            {
                // A jump table's cases are offsets RELATIVE to the instruction
                // after the whole table, so the end has to be computed before
                // any of them can be read.
                var count = BitConverter.ToInt32(il, pos);
                var afterTable = pos + size;
                var targets = new int[count];
                for (var i = 0; i < count; i++)
                    targets[i] = afterTable + BitConverter.ToInt32(il, pos + 4 + (4 * i));
                switchTargets = targets;
            }
            pos += size;
            yield return new Instruction(offset, op, pos, token, branchTarget, switchTargets);
        }
    }

    /// <summary>The method's IL, or an empty array when it has no body.</summary>
    public static byte[] BodyOf(MethodBase method)
    {
        try { return method.GetMethodBody()?.GetILAsByteArray() ?? []; }
        catch (InvalidOperationException) { return []; }
    }

    /// <summary>
    /// Every method a type declares, including the compiler-generated nested
    /// types that hold iterator state machines and lambda display classes — the
    /// switch of an <c>IEnumerable&lt;T&gt;</c> method and the body of a
    /// <c>Select(a =&gt; …)</c> both live there, not in the stub.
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

    public static Type OutermostDeclaringType(MethodBase method)
    {
        var type = method.DeclaringType
            ?? throw new InvalidOperationException($"{method.Name} has no declaring type.");
        while (type.DeclaringType is not null) type = type.DeclaringType;
        return type;
    }

    /// <summary>The type arguments a token in this method's body resolves against.</summary>
    public static (Type[]? TypeArgs, Type[]? MethodArgs) ResolutionContext(MethodBase method) =>
        (method.DeclaringType?.IsGenericType == true ? method.DeclaringType.GetGenericArguments() : null,
         method.IsGenericMethodDefinition ? method.GetGenericArguments() : null);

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

    /// <summary>
    /// The blocks of a method, with each type test's guarded region.
    /// <para>
    /// A C# type switch and an <c>is T t</c> both compile to
    /// <c>isinst T</c> followed by a conditional branch. The region where the
    /// test HOLDS is not a span of offsets — an arm's own sub-cases and its
    /// <c>when</c> clauses branch away and back — so the region is taken as the
    /// blocks the true successor DOMINATES: the blocks no path reaches without
    /// passing the test.
    /// </para>
    /// </summary>
    internal sealed class ControlFlow
    {
        private readonly List<int> _starts;
        private readonly List<List<int>> _domChildren;

        private ControlFlow(List<int> starts, List<List<int>> domChildren)
        {
            _starts = starts;
            _domChildren = domChildren;
        }

        public int BlockCount => _starts.Count;

        /// <summary>The block holding <paramref name="offset"/>, or -1.</summary>
        public int BlockAt(int offset)
        {
            var lo = 0;
            var hi = _starts.Count - 1;
            var found = -1;
            while (lo <= hi)
            {
                var mid = (lo + hi) / 2;
                if (_starts[mid] <= offset) { found = mid; lo = mid + 1; }
                else hi = mid - 1;
            }
            return found;
        }

        /// <summary>Every block <paramref name="block"/> dominates, itself included.</summary>
        public IEnumerable<int> DominatedBy(int block)
        {
            if (block < 0 || block >= _domChildren.Count) yield break;
            var stack = new Stack<int>();
            stack.Push(block);
            while (stack.Count > 0)
            {
                var b = stack.Pop();
                yield return b;
                foreach (var child in _domChildren[b]) stack.Push(child);
            }
        }

        public static ControlFlow Of(IReadOnlyList<Instruction> instructions)
        {
            var last = instructions[^1].Next;
            var leaders = new SortedSet<int> { instructions[0].Offset };
            foreach (var ins in instructions)
            {
                if (ins.BranchTarget >= 0) { leaders.Add(ins.BranchTarget); leaders.Add(ins.Next); }
                else if (ins.Op.FlowControl is FlowControl.Return or FlowControl.Throw) leaders.Add(ins.Next);
                else if (ins.SwitchTargets.Count > 0)
                {
                    leaders.Add(ins.Next);
                    foreach (var target in ins.SwitchTargets) leaders.Add(target);
                }
            }
            var starts = leaders.Where(o => o < last).ToList();
            var flow = new ControlFlow(starts, [.. starts.Select(_ => new List<int>())]);

            var succs = starts.Select(_ => new List<int>()).ToList();
            var lastOfBlock = new Instruction?[starts.Count];
            foreach (var ins in instructions)
            {
                var b = flow.BlockAt(ins.Offset);
                if (b >= 0) lastOfBlock[b] = ins;
            }
            for (var b = 0; b < starts.Count; b++)
            {
                if (lastOfBlock[b] is not { } tail) continue;
                if (tail.Op.FlowControl is FlowControl.Return or FlowControl.Throw) continue;
                if (tail.BranchTarget >= 0)
                {
                    var target = flow.BlockAt(tail.BranchTarget);
                    if (target >= 0) succs[b].Add(target);
                    if (tail.Op.FlowControl == FlowControl.Cond_Branch)
                    {
                        var fallthrough = flow.BlockAt(tail.Next);
                        if (fallthrough >= 0 && tail.Next < last) succs[b].Add(fallthrough);
                    }
                    continue;
                }
                if (tail.SwitchTargets.Count > 0)
                {
                    foreach (var target in tail.SwitchTargets)
                    {
                        var arm = flow.BlockAt(target);
                        if (arm >= 0) succs[b].Add(arm);
                    }
                }
                if (tail.Next >= last) continue;
                var next = flow.BlockAt(tail.Next);
                if (next >= 0) succs[b].Add(next);
            }

            var idom = Dominators(succs);
            for (var b = 1; b < starts.Count; b++)
                if (idom[b] >= 0 && idom[b] != b) flow._domChildren[idom[b]].Add(b);
            return flow;
        }

        // Cooper/Harvey/Kennedy: iterate over reverse postorder until the
        // immediate-dominator assignment stops moving.
        private static int[] Dominators(List<List<int>> succs)
        {
            var n = succs.Count;
            var preds = succs.Select(_ => new List<int>()).ToList();
            for (var b = 0; b < n; b++)
                foreach (var s in succs[b])
                    preds[s].Add(b);

            var order = new List<int>();
            var seen = new bool[n];
            var stack = new Stack<(int Block, int Next)>();
            stack.Push((0, 0));
            seen[0] = true;
            while (stack.Count > 0)
            {
                var (block, next) = stack.Pop();
                if (next < succs[block].Count)
                {
                    stack.Push((block, next + 1));
                    var s = succs[block][next];
                    if (!seen[s]) { seen[s] = true; stack.Push((s, 0)); }
                }
                else
                {
                    order.Add(block);
                }
            }
            order.Reverse();

            var rpo = new int[n];
            Array.Fill(rpo, -1);
            for (var i = 0; i < order.Count; i++) rpo[order[i]] = i;

            var idom = new int[n];
            Array.Fill(idom, -1);
            idom[0] = 0;

            int Intersect(int a, int b)
            {
                while (a != b)
                {
                    while (rpo[a] > rpo[b]) a = idom[a];
                    while (rpo[b] > rpo[a]) b = idom[b];
                }
                return a;
            }

            var moved = true;
            while (moved)
            {
                moved = false;
                foreach (var b in order)
                {
                    if (b == 0) continue;
                    var candidate = -1;
                    foreach (var p in preds[b])
                    {
                        if (rpo[p] < 0 || idom[p] < 0) continue;
                        candidate = candidate < 0 ? p : Intersect(p, candidate);
                    }
                    if (candidate >= 0 && idom[b] != candidate) { idom[b] = candidate; moved = true; }
                }
            }
            return idom;
        }
    }
}
