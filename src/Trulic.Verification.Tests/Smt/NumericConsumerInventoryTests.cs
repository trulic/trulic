using System.Reflection;
using System.Reflection.Emit;
using Microsoft.Z3;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

public class NumericConsumerInventoryTests
{
    [Fact]
    public void EverySolverCallSite_IsRegistered()
    {
        var targets = new HashSet<Type> { typeof(BoundedSolver), typeof(BoundedOptimize), typeof(Solver), typeof(Optimize) };
        var calls = typeof(ModuleVcGenerator).Assembly.GetTypes()
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Cast<MethodBase>().Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)))
            .SelectMany(method => Calls(method).Where(target => (target.Name == "Check" && target.DeclaringType is { } owner && targets.Contains(owner)
                    || target.DeclaringType == typeof(SmtExprEncoder) && target.Name is "CheckWitness" or "EnsureDefined"
                    || target.DeclaringType?.FullName == "Trulic.Verification.Smt.DecisionTableGenerator+Encoding" && target.Name == "CheckWitness"
                    || target.DeclaringType?.FullName == "Trulic.Verification.Smt.LandingProofGenerator+RootProof" && target.Name == "EnsureGuardsDefined"))
                .Select(_ => method.DeclaringType!.FullName + "." + method.Name))
            .GroupBy(name => name).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var expected = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["Trulic.Verification.Smt.CheckSatisfiabilityGenerator.DischargeExistential"] = 2,
            ["Trulic.Verification.Smt.DecisionTableGenerator.ColumnBoundedness"] = 1,
            ["Trulic.Verification.Smt.DecisionTableGenerator.DischargeCoverage"] = 2,
            ["Trulic.Verification.Smt.DecisionTableGenerator.DischargeReachability"] = 1,
            ["Trulic.Verification.Smt.LandingProofGenerator+RootProof.FailsOnEveryPath"] = 2,
            ["Trulic.Verification.Smt.LandingProofGenerator+RootProof.Holds"] = 1,
            ["Trulic.Verification.Smt.LandingProofGenerator+RootProof.ProveArrowCheck"] = 3,
            ["Trulic.Verification.Smt.LandingProofGenerator+RootProof.ProveAt"] = 2,
            ["Trulic.Verification.Smt.SmtEncoder.DischargeInternal"] = 1,
            ["Trulic.Verification.Smt.SmtEncoder.DomainInput"] = 1,
            ["Trulic.Verification.Smt.LandingProofGenerator+RootProof.ProveSeed"] = 2,
            ["Trulic.Verification.Smt.MatchExhaustivenessGenerator.DischargeMatch"] = 1,
            ["Trulic.Verification.Smt.LandingProofGenerator+RootProof.EnsureGuardsDefined"] = 1,
            ["Trulic.Verification.Smt.OutcomeReachability.Ask"] = 1,
            ["Trulic.Verification.Smt.RejectionProducibility.IsSat"] = 1,
            ["Trulic.Verification.Smt.SmtExprEncoder.CheckWitness"] = 2,
            ["Trulic.Verification.Smt.DecisionTableGenerator+Encoding.CheckWitness"] = 1,
            ["Trulic.Verification.Smt.SmtExprEncoder.EnsureDefined"] = 1,
            ["Trulic.Verification.Smt.SmtEncoder.CheckOverflowSlice"] = 1,
            ["Trulic.Verification.Smt.SmtWorkerProtocol.ExecuteOptimize"] = 1,
            ["Trulic.Verification.Smt.SmtWorkerProtocol.ExecuteSolver"] = 1,
            ["Trulic.Verification.Smt.TransitionChainGenerator.Discharge"] = 1,
            ["Trulic.Verification.Smt.UnsatCoreAnalyzer.Analyze"] = 2,
            ["Trulic.Verification.Smt.UnsatCoreAnalyzer.Core"] = 1,
        };
        Assert.True(expected.OrderBy(pair => pair.Key).SequenceEqual(calls.OrderBy(pair => pair.Key)),
            string.Join("\n", calls.OrderBy(pair => pair.Key).Select(pair => pair.Key + " = " + pair.Value)));
        Assert.Equal(33, calls.Values.Sum());
        foreach (var pair in expected) Assert.Equal(pair.Value, calls[pair.Key]);
    }

    private static readonly Dictionary<short, OpCode> Codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.FieldType == typeof(OpCode)).Select(field => (OpCode)field.GetValue(null)!).ToDictionary(code => code.Value);

    private static IEnumerable<MethodBase> Calls(MethodBase method)
    {
        if (method.GetMethodBody()?.GetILAsByteArray() is not { } bytes) yield break;
        for (var offset = 0; offset < bytes.Length;)
        {
            var first = bytes[offset++];
            var code = Codes[first == 0xfe ? (short)(0xfe00 | bytes[offset++]) : first];
            if (code.OperandType == OperandType.InlineMethod)
                yield return method.Module.ResolveMethod(BitConverter.ToInt32(bytes, offset), method.DeclaringType?.GetGenericArguments(), method.IsGenericMethod ? method.GetGenericArguments() : null)!;
            offset += code.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(bytes, offset),
                OperandType.InlineBrTarget or OperandType.InlineField or OperandType.InlineI or OperandType.InlineMethod or OperandType.InlineSig or OperandType.InlineString or OperandType.InlineTok or OperandType.InlineType or OperandType.ShortInlineR => 4,
                _ => throw new InvalidOperationException("Unrecognized IL operand: " + code.OperandType),
            };
        }
    }
}

