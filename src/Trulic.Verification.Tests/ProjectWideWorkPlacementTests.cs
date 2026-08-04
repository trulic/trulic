using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Trulic.Compiler.Analysis;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Project-wide work must not be written where per-item work goes (#602 review
/// round 22).
/// <para>
/// <c>TraceCoverageChecker.Check</c>'s one <c>Select</c> has now produced two
/// defects of exactly this kind: round 9's <c>allModules: modules</c> read the
/// pre-dedupe list, and round 21's <c>BuildCalleeEmits(canonical)</c> ran a
/// whole-project inference once per module — measured at 90 ms versus 8 ms for a
/// 32-module project. Both are the same mistake, because a lambda makes
/// per-item and per-project work look identical at the call site, and both were
/// found by a reviewer rather than by anything in the suite.
/// </para>
/// <para>
/// So the property is derived rather than trusted: the build-once helpers are
/// enumerated from <see cref="UfcsRewriter"/> itself, and no compiler-generated
/// closure in any orchestrator may call one. A closure body is exactly "code
/// that runs per item", so a call to a whole-project builder inside one is the
/// defect by construction — no judgement, and no third instance.
/// </para>
/// </summary>
public class ProjectWideWorkPlacementTests
{
    /// <summary>
    /// The helpers whose contract is "call once per project, pass the result
    /// in". Read off <see cref="UfcsRewriter"/> rather than listed, so a new
    /// build-once helper is covered the moment it exists: a public static method
    /// named <c>Build*</c> taking the whole module set.
    /// </summary>
    private static List<MethodInfo> BuildOnceHelpers() =>
        typeof(UfcsRewriter)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name.StartsWith("Build", StringComparison.Ordinal))
            .Where(m => m.GetParameters().Length == 1
                && m.GetParameters()[0].ParameterType.IsGenericType)
            .OrderBy(m => m.Name, StringComparer.Ordinal)
            .ToList();

    [Fact]
    public void TheBuildOnceHelpers_AreTheOnesWeThinkTheyAre()
    {
        // Non-vacuity: if the derivation ever finds nothing, the gate below
        // passes over an empty set instead of failing.
        Assert.Equal(
            new[] { "BuildCalleeEmits", "BuildModuleLookup" },
            BuildOnceHelpers().Select(m => m.Name).ToArray());
    }

    [Fact]
    public void NoClosureCallsAWholeProjectBuilder()
    {
        var helpers = BuildOnceHelpers().Select(m => m.MetadataToken).ToHashSet();
        Assert.NotEmpty(helpers);

        var offenders = new List<string>();
        foreach (var assembly in new[] { typeof(UfcsRewriter).Assembly, typeof(TraceCoverageChecker).Assembly })
        {
            foreach (var type in assembly.GetTypes())
            {
                // Compiler-generated closures: `<>c` (no captures) and
                // `<>c__DisplayClass…` (captures). Their methods are lambda
                // bodies, i.e. code that runs once per item.
                if (!type.Name.StartsWith("<>c", StringComparison.Ordinal)) continue;

                foreach (var method in type.GetMethods(
                    BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    if (!Calls(method, helpers)) continue;
                    var owner = type.DeclaringType?.Name ?? type.Name;
                    offenders.Add($"{assembly.GetName().Name}: {owner}.{type.Name}.{method.Name}");
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "A lambda calls a whole-project builder, so it runs once per item instead of once per "
            + "project. Hoist the call above the loop and pass the instance in — this is the third "
            + "time this shape has been written in one method (#602 review rounds 9, 21, 22):\n  "
            + string.Join("\n  ", offenders.OrderBy(o => o, StringComparer.Ordinal)));
    }

    private static bool Calls(MethodBase method, HashSet<int> targets)
    {
        byte[] il;
        try { il = method.GetMethodBody()?.GetILAsByteArray() ?? []; }
        catch (InvalidOperationException) { return false; }

        var module = method.Module;
        foreach (var (op, token) in WalkIl(il))
        {
            if (op != OpCodes.Call && op != OpCodes.Callvirt) continue;
            MethodBase? target;
            try { target = module.ResolveMethod(token); }
            catch (ArgumentException) { continue; }
            if (target is not null && targets.Contains(target.MetadataToken)) return true;
        }
        return false;
    }

    private static IEnumerable<(OpCode Op, int Token)> WalkIl(byte[] il)
    {
        var pos = 0;
        while (pos < il.Length)
        {
            var first = il[pos++];
            var op = first == 0xFE ? TwoByteOps[il[pos++]] : OneByteOps[first];
            var token = 0;
            var size = OperandSize(op.OperandType, il, pos);
            if (size == 4 && Emits4ByteToken(op.OperandType))
                token = BitConverter.ToInt32(il, pos);
            pos += size;
            yield return (op, token);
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
            if (((value & 0xFF00) == 0xFE00) != twoByte) continue;
            map[(byte)(value & 0xFF)] = op;
        }
        return map;
    }
}
