using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

/// <summary>The C# name of each <c>let</c> and each <c>match</c> or <c>table</c> binder of a module, which
/// <see cref="CoreEmitContext.ForBody"/> gives from the core IR, keyed by where the source declares and reads it. A
/// <c>let</c> or binder whose name a reserved name, a kept local, or an earlier local of its body already takes gets
/// <c>&lt;name&gt;__&lt;id&gt;</c>; every other local keeps its source name.</summary>
internal sealed class CoreLocalNames
{
    /// <summary>The names a parse method declares around the record and alias checks it runs inline.</summary>
    private static readonly string[] CheckFrameLocals = ["errors", "input", "path", "draft", "map", "value"];

    private readonly Dictionary<(SourceLocation At, string Name), string> _renamed;

    private CoreLocalNames(Dictionary<(SourceLocation, string), string> renamed) => _renamed = renamed;

    public static CoreLocalNames Empty { get; } = new([]);

    /// <summary>The C# name of the local <paramref name="name"/> declared or read at <paramref name="at"/>.</summary>
    public string NameOf(SourceLocation at, string name) =>
        TryRenamed(at, name, out var renamed) ? renamed : CSharpSpelling.EscapeCSharpIdentifier(name);

    /// <summary>Whether the local <paramref name="name"/> at <paramref name="at"/> takes a name other than its own.</summary>
    public bool TryRenamed(SourceLocation at, string name, out string renamed) =>
        _renamed.TryGetValue((at, name), out renamed!);

    public static CoreLocalNames Of(CoreModule module)
    {
        var renamed = new Dictionary<(SourceLocation, string), string>();
        var context = new CoreEmitContext(module, new IndentedCodeWriter());
        foreach (var declaration in module.Declarations)
        {
            switch (declaration)
            {
                case CoreFunction function:
                    Name(context, renamed, function.Locals, FunctionRoots(function), CapabilityNames(function.Capabilities));
                    break;
                case CoreTypeAlias alias:
                    Name(context, renamed, alias.Locals, alias.Checks, CheckFrameLocals);
                    break;
                case CoreRecordDecl record:
                    Name(context, renamed, record.Locals, record.Checks,
                        [.. CheckFrameLocals, .. record.Fields.Select(field => field.Name)]);
                    NameMachine(context, renamed, record.Transitions, record.TypeParameters);
                    break;
                case CoreUnion union:
                    NameMachine(context, renamed, union.Transitions, union.TypeParameters);
                    break;
                case CoreProjection projection:
                    Name(context, renamed, projection.Locals, [projection.Init, .. projection.Handlers], []);
                    break;
            }
        }
        return new CoreLocalNames(renamed);
    }

    private static void NameMachine(
        CoreEmitContext context, Dictionary<(SourceLocation, string), string> renamed, CoreStateMachine? machine,
        ImmutableArray<string> typeParameters)
    {
        if (machine is null)
            return;
        string[] reserved = [Lowering.TransitionSurface.StateParameterName, .. typeParameters, .. CapabilityNames(machine.Capabilities)];
        if (machine.Init is { } init)
            Name(context, renamed, init.Locals, [init], reserved);
        foreach (var operation in machine.Operations)
            Name(context, renamed, operation.Locals, [operation], reserved);
        foreach (var dispatch in machine.Facts)
        {
            foreach (var variantHandlers in dispatch.Handlers.GroupBy(handler => handler.Operation.Name, StringComparer.Ordinal))
            {
                // The case a fact variant emits hoists the whole fact bindings of every handler of the variant into one block.
                var variantReserved = reserved
                    .Concat(["event"])
                    .Concat(variantHandlers.SelectMany(handler => handler.Bindings).Select(binding => binding.Local.SourceName))
                    .ToArray();
                foreach (var handler in variantHandlers)
                    Name(context, renamed, handler.Operation.Locals, [handler], variantReserved);
            }
        }
    }

    private static IEnumerable<string> CapabilityNames(IEnumerable<string> capabilities) =>
        capabilities.SelectMany(capability => new[] { capability, CSharpSpelling.ToCamelCase(capability) });

    private static IEnumerable<CoreNode> Optional(CoreNode? node) => node is null ? [] : [node];

    /// <summary>The context of the checks and the body of <paramref name="function"/>, which names their locals as
    /// <see cref="Of"/> records them.</summary>
    public static CoreEmitContext ForFunction(CoreEmitContext context, CoreFunction function) =>
        BodyOf(
            context, function.Locals, [.. FunctionRoots(function).SelectMany(CoreWalk.DescendantsAndSelf)],
            CapabilityNames(function.Capabilities));

    /// <summary>The context of one operation of a <c>transitions</c> block, or of the <c>init</c> it seeds, whose
    /// <paramref name="roots"/> declare <paramref name="locals"/>, named as <see cref="Of"/> records them.</summary>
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

    /// <summary>Names the locals one body declares and records each that takes a name other than its own, at its
    /// declaration and at each read.</summary>
    private static void Name(
        CoreEmitContext context, Dictionary<(SourceLocation, string), string> renamed, ImmutableArray<CoreLocal> locals,
        IEnumerable<CoreNode> roots, IEnumerable<string> reserved)
    {
        var nodes = roots.SelectMany(CoreWalk.DescendantsAndSelf).ToList();
        var body = BodyOf(context, locals, nodes, reserved);

        void Record(SourceLocation? at, CoreLocal local, string name)
        {
            if (at is { Line: > 0 } location && !renamed.ContainsKey((location, local.SourceName)))
                renamed[(location, local.SourceName)] = name;
        }

        var moved = new Dictionary<CoreLocal, string>();
        foreach (var local in locals)
        {
            var name = body.NameOf(local);
            if (local.Kind is CoreLocalKind.Scrutinee or CoreLocalKind.Temporary
                || string.Equals(name, CSharpSpelling.EscapeCSharpIdentifier(local.SourceName), StringComparison.Ordinal))
                continue;
            moved[local] = name;
            Record(local.Declared, local, name);
        }
        if (moved.Count == 0)
            return;
        foreach (var read in nodes.OfType<CoreLocalRef>())
            if (moved.TryGetValue(read.Local, out var name))
                Record(read.Origin.Location, read.Local, name);
    }
}
