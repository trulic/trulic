using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Tests.E2E;

internal static partial class IlProbe
{
    /// <summary>
    /// The AST positions whose value reaches argument <paramref name="argument"/>
    /// of a sink method, read from the IL of every method reachable from
    /// <paramref name="entries"/> inside <paramref name="owners"/>. A position
    /// is <c>Type.Property</c>: the getter of an <see cref="AstNode"/> edge
    /// property (<see cref="IsAstNodeEdge"/>), named by the type that declares it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The analysis is a flow-insensitive value-origin walk. Each value carries
    /// the set of positions it was read from; a getter of an edge property starts
    /// a fresh set, and locals, arguments, fields, returns, array elements and
    /// collection adds carry sets across methods to a fixpoint. A call into a
    /// method outside <paramref name="owners"/> passes its arguments' origins to
    /// its result, except that a callback returning a value (a LINQ selector)
    /// supplies the result alone, and a result whose type cannot hold a node
    /// carries nothing.
    /// </para>
    /// <para>
    /// It over-approximates rather than under: a position that reaches the sink
    /// on any path is reported. A shape it cannot follow — <c>calli</c>, or a
    /// stack that disagrees at a join — throws, so the walk never answers by
    /// dropping a method.
    /// </para>
    /// </remarks>
    public static HashSet<string> AstPositionsReaching(
        IEnumerable<MethodBase> entries,
        IReadOnlyCollection<Type> owners,
        Func<MethodBase, bool> isSink,
        int argument = 0)
    {
        var methods = ReachableMethods(entries, owners);
        var flow = new ValueFlow(methods);
        flow.Solve();
        var reaching = new HashSet<string>(StringComparer.Ordinal);
        foreach (var method in methods)
            flow.Walk(method, (callee, args) =>
            {
                if (isSink(callee) && argument < args.Count)
                    reaching.UnionWith(args[argument].Where(o => !o.StartsWith(FnMarker, StringComparison.Ordinal)));
            });
        return reaching;
    }

    /// <summary>The name a value-flow walk gives one AST edge property.</summary>
    public static string PositionName(PropertyInfo property) =>
        $"{property.DeclaringType!.Name}.{property.Name}";

    private const string FnMarker = "fn:";

    private sealed class ValueFlow
    {
        private readonly Dictionary<(Module, int), MethodBase> _owned = [];
        private readonly Dictionary<string, HashSet<string>> _keys = new(StringComparer.Ordinal);

        public ValueFlow(IEnumerable<MethodBase> methods)
        {
            foreach (var method in methods) _owned[MethodKey(method)] = method;
        }

        public void Solve()
        {
            for (var pass = 0; pass < 64; pass++)
            {
                var before = _keys.Values.Sum(s => s.Count);
                foreach (var method in _owned.Values) Walk(method, static (_, _) => { });
                if (_keys.Values.Sum(s => s.Count) == before) return;
            }
            throw new InvalidOperationException("The value-flow walk did not reach a fixpoint in 64 passes.");
        }

        private HashSet<string> Key(string key)
        {
            if (!_keys.TryGetValue(key, out var set)) _keys[key] = set = new(StringComparer.Ordinal);
            return set;
        }

        private static string Id(MethodBase m) => $"{m.Module.ModuleVersionId}:{m.MetadataToken}";

        private HashSet<string> Arg(MethodBase m, int i) => Key($"A:{Id(m)}:{i}");
        private HashSet<string> Local(MethodBase m, int i) => Key($"L:{Id(m)}:{i}");
        private HashSet<string> Return(MethodBase m) => Key($"R:{Id(m)}");
        private HashSet<string> Field(FieldInfo f) => Key($"F:{f.Module.ModuleVersionId}:{f.MetadataToken}");

        private static HashSet<string> Fresh(IEnumerable<string>? from = null) =>
            from is null ? new(StringComparer.Ordinal) : new(from, StringComparer.Ordinal);

        public void Walk(MethodBase method, Action<MethodBase, IReadOnlyList<HashSet<string>>> onCall)
        {
            var body = method.GetMethodBody();
            var il = body?.GetILAsByteArray();
            if (body is null || il is null || il.Length == 0) return;

            var module = method.Module;
            var typeArgs = method.DeclaringType?.IsGenericType == true
                ? method.DeclaringType.GetGenericArguments() : null;
            var methodArgs = method.IsGenericMethodDefinition ? method.GetGenericArguments() : null;
            var instructions = Instructions(il).ToList();

            var handlerStack = new Dictionary<int, int>();
            foreach (var clause in body.ExceptionHandlingClauses)
            {
                handlerStack[clause.HandlerOffset] =
                    clause.Flags is ExceptionHandlingClauseOptions.Clause
                        or ExceptionHandlingClauseOptions.Filter ? 1 : 0;
                if (clause.Flags == ExceptionHandlingClauseOptions.Filter)
                    handlerStack[clause.FilterOffset] = 1;
            }

            // Every branch target, read ahead of the walk: a backward branch
            // reaches code the linear pass meets before the branch (a loop
            // body laid out after its `br` to the check), so an unreachable
            // instruction resumes the walk only where some branch lands.
            var targets = new HashSet<int>();
            for (var index = 0; index < instructions.Count; index++)
            {
                var ins = instructions[index];
                var next = index + 1 < instructions.Count ? instructions[index + 1].Offset : il.Length;
                if (ins.Op == OpCodes.Switch)
                    targets.UnionWith(SwitchTargets(il, ins, ins.Op, next));
                else if (ins.Op.FlowControl is FlowControl.Branch or FlowControl.Cond_Branch)
                    targets.Add(BranchTarget(il, ins, ins.Op, next));
            }

            var pending = new Dictionary<int, List<HashSet<string>>>();
            var stack = new List<HashSet<string>>();
            var reachable = true;

            HashSet<string> Pop()
            {
                if (stack.Count == 0)
                    throw new InvalidOperationException($"Stack underflow walking {method.DeclaringType?.Name}.{method.Name}.");
                var top = stack[^1];
                stack.RemoveAt(stack.Count - 1);
                return top;
            }

            List<HashSet<string>> PopN(int n)
            {
                var popped = new List<HashSet<string>>(n);
                for (var i = 0; i < n; i++) popped.Add(Pop());
                popped.Reverse();
                return popped;
            }

            void Record(int target)
            {
                var snapshot = stack.ToList();
                if (!pending.TryGetValue(target, out var existing))
                {
                    pending[target] = snapshot;
                    return;
                }
                pending[target] = Merge(existing, snapshot, method);
            }

            for (var index = 0; index < instructions.Count; index++)
            {
                var ins = instructions[index];
                var next = index + 1 < instructions.Count ? instructions[index + 1].Offset : il.Length;

                if (handlerStack.TryGetValue(ins.Offset, out var depth))
                {
                    stack = Enumerable.Range(0, depth).Select(_ => Fresh()).ToList();
                    reachable = true;
                }
                if (pending.TryGetValue(ins.Offset, out var joined))
                {
                    stack = reachable ? Merge(stack, joined, method) : joined.ToList();
                    reachable = true;
                }
                // Code after an unconditional branch, a `ret` or a `throw` is
                // reached only where a branch lands or a handler starts; an
                // origin read anywhere else would count as coverage it is not.
                // A target a forward branch recorded joined above with its
                // stack; one only a backward branch reaches starts empty.
                if (!reachable)
                {
                    if (!targets.Contains(ins.Offset))
                        continue;
                    stack = [];
                    reachable = true;
                }

                var op = ins.Op;
                var family = Family(op);

                switch (op.FlowControl)
                {
                    case FlowControl.Branch:
                        // `leave` empties the stack and continues at its target.
                        if (op == OpCodes.Leave || op == OpCodes.Leave_S) stack.Clear();
                        Record(BranchTarget(il, ins, op, next));
                        reachable = false;
                        continue;
                    case FlowControl.Cond_Branch when op == OpCodes.Switch:
                        Pop();
                        foreach (var target in SwitchTargets(il, ins, op, next)) Record(target);
                        continue;
                    case FlowControl.Cond_Branch:
                        PopN(PopCount(op));
                        Record(BranchTarget(il, ins, op, next));
                        continue;
                    case FlowControl.Throw:
                        stack.Clear();
                        reachable = false;
                        continue;
                }

                switch (family)
                {
                    case "ldarg" or "ldarga":
                        stack.Add(Arg(method, ins.Variable));
                        continue;
                    case "starg":
                        Arg(method, ins.Variable).UnionWith(Pop());
                        continue;
                    case "ldloc" or "ldloca":
                        stack.Add(Local(method, ins.Variable));
                        continue;
                    case "stloc":
                        Local(method, ins.Variable).UnionWith(Pop());
                        continue;
                    case "dup":
                        stack.Add(stack[^1]);
                        continue;
                    case "ret":
                        if (method is MethodInfo { ReturnType: var rt } && rt != typeof(void))
                            Return(method).UnionWith(Pop());
                        stack.Clear();
                        reachable = false;
                        continue;
                    case "endfinally" or "endfilter":
                        stack.Clear();
                        reachable = false;
                        continue;
                }

                if (op == OpCodes.Ldfld || op == OpCodes.Ldflda || op == OpCodes.Ldsfld || op == OpCodes.Ldsflda)
                {
                    if (op == OpCodes.Ldfld || op == OpCodes.Ldflda) Pop();
                    var field = module.ResolveField(ins.Token, typeArgs, methodArgs)!;
                    stack.Add(CanCarry(field.FieldType) ? Field(field) : Fresh());
                    continue;
                }
                if (op == OpCodes.Stfld || op == OpCodes.Stsfld)
                {
                    var value = Pop();
                    if (op == OpCodes.Stfld) Pop();
                    Field(module.ResolveField(ins.Token, typeArgs, methodArgs)!).UnionWith(value);
                    continue;
                }
                if (family.StartsWith("ldelem", StringComparison.Ordinal))
                {
                    Pop();
                    stack.Add(Fresh(Pop()));
                    continue;
                }
                if (family.StartsWith("stelem", StringComparison.Ordinal))
                {
                    var value = Pop();
                    Pop();
                    Pop().UnionWith(value);
                    continue;
                }
                if (op == OpCodes.Stobj || family.StartsWith("stind", StringComparison.Ordinal))
                {
                    var value = Pop();
                    Pop().UnionWith(value);
                    continue;
                }
                if (op == OpCodes.Isinst || op == OpCodes.Castclass || op == OpCodes.Box
                    || op == OpCodes.Unbox_Any || op == OpCodes.Unbox || op == OpCodes.Ldobj
                    || family.StartsWith("ldind", StringComparison.Ordinal))
                {
                    stack.Add(Fresh(Pop()));
                    continue;
                }
                if (op == OpCodes.Ldftn || op == OpCodes.Ldvirtftn)
                {
                    if (op == OpCodes.Ldvirtftn) Pop();
                    var target = module.ResolveMethod(ins.Token, typeArgs, methodArgs)!;
                    var pointer = Fresh();
                    if (_owned.TryGetValue(MethodKey(target), out var owned))
                    {
                        pointer.UnionWith(Return(owned));
                        pointer.Add(FnMarker + Id(owned));
                    }
                    stack.Add(pointer);
                    continue;
                }
                if (op == OpCodes.Newarr)
                {
                    Pop();
                    stack.Add(Fresh());
                    continue;
                }
                if (op == OpCodes.Calli)
                    throw new NotSupportedException($"calli in {method.DeclaringType?.Name}.{method.Name} is not followed.");
                if (op == OpCodes.Call || op == OpCodes.Callvirt || op == OpCodes.Newobj)
                {
                    Call(module.ResolveMethod(ins.Token, typeArgs, methodArgs)!, op == OpCodes.Newobj, stack, PopN, onCall);
                    continue;
                }

                PopN(PopCount(op));
                for (var i = 0; i < PushCount(op); i++) stack.Add(Fresh());
            }
        }

        private void Call(
            MethodBase callee,
            bool construct,
            List<HashSet<string>> stack,
            Func<int, List<HashSet<string>>> popN,
            Action<MethodBase, IReadOnlyList<HashSet<string>>> onCall)
        {
            var parameters = callee.GetParameters();
            var hasThis = !callee.IsStatic && !construct;
            var args = popN(parameters.Length + (hasThis ? 1 : 0));
            onCall(callee, args);
            var returns = construct || callee is MethodInfo { ReturnType: var rt } && rt != typeof(void);
            var resultType = construct ? callee.DeclaringType : (callee as MethodInfo)?.ReturnType;

            if (AstEdgeOf(callee) is { } edge)
            {
                stack.Add(Fresh([PositionName(edge)]));
                return;
            }

            if (_owned.TryGetValue(MethodKey(callee), out var owned))
            {
                var offset = construct ? 1 : 0;
                for (var i = 0; i < args.Count; i++) Arg(owned, i + offset).UnionWith(args[i]);
                if (!returns) return;
                if (construct && IsStateMachine(callee.DeclaringType))
                {
                    var current = callee.DeclaringType!.GetField(
                        "<>2__current", BindingFlags.NonPublic | BindingFlags.Instance);
                    stack.Add(current is null ? Fresh() : Field(current));
                }
                else
                {
                    stack.Add(construct ? Fresh() : Return(owned));
                }
                return;
            }

            // A delegate is its target and its function pointer, which carries
            // the function's results and the marker naming it.
            if (construct && typeof(Delegate).IsAssignableFrom(callee.DeclaringType))
            {
                stack.Add(Fresh(args.SelectMany(a => a)));
                return;
            }

            // A delegate's Invoke hands its arguments to the function in order.
            // A callback handed to any other method outside the owners receives
            // the other arguments' values: `Select(xs, x => …)` reads `x` from `xs`.
            var invoke = hasThis && callee.Name == "Invoke"
                && typeof(Delegate).IsAssignableFrom(callee.DeclaringType);
            var markers = args.SelectMany(a => a).Where(o => o.StartsWith(FnMarker, StringComparison.Ordinal)).ToList();
            if (markers.Count > 0)
            {
                var others = args.Where(a => !a.Any(o => o.StartsWith(FnMarker, StringComparison.Ordinal)))
                    .SelectMany(a => a).ToList();
                foreach (var marker in markers)
                {
                    var target = _owned.Values.FirstOrDefault(m => FnMarker + Id(m) == marker);
                    if (target is null) continue;
                    var first = target.IsStatic ? 0 : 1;
                    var count = target.GetParameters().Length;
                    for (var i = 0; i < count; i++)
                    {
                        // A closure over a local function can carry leading
                        // parameters of its own; Invoke's arguments fill the last ones.
                        var supplied = invoke ? args.Count - count + i : -1;
                        Arg(target, i + first).UnionWith(
                            !invoke ? others
                            : supplied >= 1 && supplied < args.Count ? args[supplied]
                            : []);
                    }
                }
            }

            // A collection's own method writes its arguments into it.
            if (hasThis && args.Count > 1 && callee.DeclaringType is { } declaring
                && declaring != typeof(string) && typeof(IEnumerable).IsAssignableFrom(declaring))
            {
                foreach (var arg in args.Skip(1)) args[0].UnionWith(arg);
            }

            if (!returns) return;
            if (!CanCarry(resultType))
            {
                stack.Add(Fresh());
                return;
            }

            var all = new List<(Type Type, HashSet<string> Value)>();
            if (hasThis) all.Add((callee.DeclaringType!, args[0]));
            for (var i = 0; i < parameters.Length; i++)
                all.Add((parameters[i].ParameterType, args[i + (hasThis ? 1 : 0)]));

            var selectors = all.Where(a => IsSelector(a.Type)).ToList();
            var sources = selectors.Count > 0 ? selectors : all.Where(a => CanCarry(a.Type)).ToList();
            stack.Add(Fresh(sources.SelectMany(a => a.Value)));
        }

        private static bool IsSelector(Type type) =>
            typeof(Delegate).IsAssignableFrom(type)
            && type.GetMethod("Invoke") is { ReturnType: var rt }
            && rt != typeof(void) && rt != typeof(bool) && CanCarry(rt);
    }

    /// <summary>The AST edge property a method is the getter of, or null.</summary>
    private static PropertyInfo? AstEdgeOf(MethodBase method)
    {
        if (method is not MethodInfo { IsSpecialName: true } getter
            || !getter.Name.StartsWith("get_", StringComparison.Ordinal)
            || getter.GetParameters().Length != 0
            || getter.DeclaringType is not { } declaring
            || !typeof(AstNode).IsAssignableFrom(declaring))
        {
            return null;
        }
        const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        var property = declaring.GetProperties(Declared)
            .FirstOrDefault(p => p.GetMethod?.MetadataToken == getter.MetadataToken);
        return property is not null && IsAstNodeEdge(property.PropertyType) ? property : null;
    }

    /// <summary>Whether a value of this static type can hold, or lead to, an AST node.</summary>
    private static bool CanCarry(Type? type) => CanCarry(type, 0);

    private static bool CanCarry(Type? type, int depth)
    {
        if (type is null || depth > 4) return true;
        if (type.IsByRef || type.IsArray) return CanCarry(type.GetElementType(), depth + 1);
        if (type.IsPointer || type.IsPrimitive || type.IsEnum || type == typeof(string)
            || type == typeof(decimal) || type == typeof(Type))
        {
            return false;
        }
        if (type.IsGenericParameter || type == typeof(object)
            || typeof(AstNode).IsAssignableFrom(type) || typeof(Delegate).IsAssignableFrom(type))
        {
            return true;
        }
        if (type.IsGenericType) return type.GetGenericArguments().Any(a => CanCarry(a, depth + 1));
        if (type.Namespace?.StartsWith("System", StringComparison.Ordinal) == true)
            return typeof(IEnumerable).IsAssignableFrom(type);
        if (type.IsInterface || type.IsAbstract) return true;
        for (var current = type; current is not null && current != typeof(object); current = current.BaseType)
        {
            const BindingFlags Fields = BindingFlags.Public | BindingFlags.NonPublic
                | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            if (current.GetFields(Fields).Any(f => CanCarry(f.FieldType, depth + 1))) return true;
        }
        return false;
    }

    private static List<HashSet<string>> Merge(
        List<HashSet<string>> left, List<HashSet<string>> right, MethodBase method)
    {
        if (left.Count != right.Count)
            throw new InvalidOperationException(
                $"Stack depths {left.Count} and {right.Count} disagree at a join in "
                + $"{method.DeclaringType?.Name}.{method.Name}.");
        return left.Zip(right, (a, b) =>
            ReferenceEquals(a, b) ? a : new HashSet<string>(a.Concat(b), StringComparer.Ordinal)).ToList();
    }

    private static int BranchTarget(byte[] il, Instruction ins, OpCode op, int next) =>
        op.OperandType == OperandType.ShortInlineBrTarget
            ? next + (sbyte)il[ins.Offset + op.Size]
            : next + BitConverter.ToInt32(il, ins.Offset + op.Size);

    private static IEnumerable<int> SwitchTargets(byte[] il, Instruction ins, OpCode op, int next)
    {
        var at = ins.Offset + op.Size;
        var count = BitConverter.ToInt32(il, at);
        for (var i = 0; i < count; i++) yield return next + BitConverter.ToInt32(il, at + 4 + (4 * i));
    }

    private static int PopCount(OpCode op) => op.StackBehaviourPop switch
    {
        StackBehaviour.Pop0 => 0,
        StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => 1,
        StackBehaviour.Pop1_pop1 or StackBehaviour.Popi_pop1 or StackBehaviour.Popi_popi
            or StackBehaviour.Popi_popi8 or StackBehaviour.Popi_popr4 or StackBehaviour.Popi_popr8
            or StackBehaviour.Popref_pop1 or StackBehaviour.Popref_popi => 2,
        StackBehaviour.Popi_popi_popi or StackBehaviour.Popref_popi_popi
            or StackBehaviour.Popref_popi_popi8 or StackBehaviour.Popref_popi_popr4
            or StackBehaviour.Popref_popi_popr8 or StackBehaviour.Popref_popi_popref
            or StackBehaviour.Popref_popi_pop1 => 3,
        _ => throw new NotSupportedException($"No fixed pop count for {op.Name}."),
    };

    private static int PushCount(OpCode op) => op.StackBehaviourPush switch
    {
        StackBehaviour.Push0 => 0,
        StackBehaviour.Push1 or StackBehaviour.Pushi or StackBehaviour.Pushi8 or StackBehaviour.Pushr4
            or StackBehaviour.Pushr8 or StackBehaviour.Pushref => 1,
        StackBehaviour.Push1_push1 => 2,
        _ => throw new NotSupportedException($"No fixed push count for {op.Name}."),
    };
}
