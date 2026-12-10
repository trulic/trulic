using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

/// <summary>The C# name of each local of a body of the core IR, as <see cref="CoreEmitContext.ForBody"/> gives it: a
/// <c>let</c> or a <c>match</c> or <c>table</c> binder whose name a reserved name, a kept local, or an earlier local of its
/// body already takes gets <c>&lt;name&gt;__&lt;id&gt;</c>; every other local keeps its source name.</summary>
internal static class CoreLocalNames
{
    private static IEnumerable<string> CapabilityNames(IEnumerable<string> capabilities) =>
        capabilities.SelectMany(capability => new[] { capability, CSharpSpelling.ToCamelCase(capability) });

    private static IEnumerable<CoreNode> Optional(CoreNode? node) => node is null ? [] : [node];

    /// <summary>The context of the checks and the body of <paramref name="function"/>.</summary>
    public static CoreEmitContext ForFunction(CoreEmitContext context, CoreFunction function) =>
        BodyOf(
            context, function.Locals, [.. FunctionRoots(function).SelectMany(CoreWalk.DescendantsAndSelf)],
            CapabilityNames(function.Capabilities));

    /// <summary>The context of one operation of a <c>transitions</c> block, or of the <c>init</c> it seeds, whose
    /// <paramref name="roots"/> declare <paramref name="locals"/>.</summary>
    public static CoreEmitContext ForOperation(
        CoreEmitContext context, ImmutableArray<CoreLocal> locals, IEnumerable<CoreNode> roots, IEnumerable<string> reserved) =>
        BodyOf(context, locals, [.. roots.SelectMany(CoreWalk.DescendantsAndSelf)], reserved);

    /// <summary>The names a body of <paramref name="machine"/> reserves: the state, the owner's type parameters and the
    /// block's capabilities.</summary>
    public static string[] MachineReserved(CoreStateMachine machine, IEnumerable<string> typeParameters) =>
        [Lowering.TransitionSurface.StateParameterName, .. typeParameters, .. CapabilityNames(machine.Capabilities)];

    private static IEnumerable<CoreNode> FunctionRoots(CoreFunction function) => [.. function.Checks, .. Optional(function.Body)];

    /// <summary>A body context for <paramref name="locals"/>, whose <paramref name="nodes"/> are every node of the body:
    /// a <c>let</c> or a decision binder takes a name no earlier local takes, and every other local keeps its own.</summary>
    private static CoreEmitContext BodyOf(
        CoreEmitContext context, ImmutableArray<CoreLocal> locals, IReadOnlyList<CoreNode> nodes, IEnumerable<string> reserved)
    {
        var decisionBinders = new HashSet<CoreLocal>(nodes.OfType<CoreDecision>()
            .SelectMany(decision => decision.Branches)
            .SelectMany(branch => branch.Bindings)
            .Select(binding => binding.Local));
        return context.ForBody(
            locals, reserved,
            keepsName: local => local.Kind != CoreLocalKind.Let && !decisionBinders.Contains(local));
    }
}
