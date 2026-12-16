using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

/// <summary>The state of emitting one module of the core IR, and of one body within it: the module, the writer, the C#
/// name of each local of the body, the branch sites it allocates, and the landing frame it writes into. A body context
/// comes from <see cref="ForBody"/> and a landing frame from <see cref="WithLandingFrame"/>; each returns a new context
/// and leaves this one as it was.</summary>
internal sealed class CoreEmitContext
{
    private readonly ImmutableDictionary<int, string> _names;

    private CoreEmitContext(
        CoreModule module, IndentedCodeWriter writer, EmitContext? names, ImmutableDictionary<int, string> locals,
        BranchIds? branches, LandingFrame? landing)
    {
        Module = module;
        Writer = writer;
        Names = names;
        _names = locals;
        Branches = branches;
        Landing = landing;
    }

    public CoreEmitContext(CoreModule module, IndentedCodeWriter writer, EmitContext? names = null)
        : this(module, writer, names, ImmutableDictionary<int, string>.Empty, branches: null, landing: null)
    {
    }

    public CoreModule Module { get; }

    public IndentedCodeWriter Writer { get; }

    /// <summary>The traits and tags of the module set, which type spellings read.</summary>
    public EmitContext? Names { get; }

    /// <summary>The branch sites of the current body, or null outside a body.</summary>
    public BranchIds? Branches { get; }

    /// <summary>The frame a landing that rejects through the caller returns from, or null outside one.</summary>
    public LandingFrame? Landing { get; }

    /// <summary>A context for one body that declares <paramref name="locals"/>. A name of <paramref name="reserved"/> is
    /// one the body's frame declares outside its locals, such as a capability parameter. Each local for which
    /// <paramref name="keepsName"/> holds takes its source name, escaped, even when another local takes it too: the
    /// emitter declares it in a scope of its own. Every other local takes its source name unless a reserved name, a
    /// local that keeps its name or an earlier local took it, and else that name suffixed with its id; a synthetic local
    /// takes a name suffixed with its id.</summary>
    public CoreEmitContext ForBody(
        ImmutableArray<CoreLocal> locals, IEnumerable<string>? reserved = null, Func<CoreLocal, bool>? keepsName = null)
    {
        var taken = new HashSet<string>(reserved ?? [], StringComparer.Ordinal);
        var names = ImmutableDictionary.CreateBuilder<int, string>();
        foreach (var local in locals)
        {
            if (keepsName?.Invoke(local) != true)
                continue;
            taken.Add(local.SourceName);
            names[local.Id] = CSharpSpelling.EscapeCSharpIdentifier(local.SourceName);
        }
        foreach (var local in locals)
        {
            if (names.ContainsKey(local.Id))
                continue;
            var raw = local.Kind is CoreLocalKind.Scrutinee or CoreLocalKind.Temporary
                ? $"__{local.SourceName}{local.Id}"
                : local.SourceName;
            if (!taken.Add(raw))
            {
                var stem = $"{raw}__{local.Id}";
                raw = stem;
                for (var n = 2; !taken.Add(raw); n++)
                    raw = $"{stem}_{n}";
            }
            names[local.Id] = CSharpSpelling.EscapeCSharpIdentifier(raw);
        }
        return new CoreEmitContext(Module, Writer, Names, names.ToImmutable(), new BranchIds(), landing: null);
    }

    /// <summary>A context for the block body of a lambda in this body: the same locals and branch sites, written by
    /// <paramref name="writer"/>, with no landing frame, as a landing in a lambda throws.</summary>
    public CoreEmitContext ForLambdaBlock(IndentedCodeWriter writer) =>
        new(Module, writer, Names, _names, Branches, landing: null);

    /// <summary>A context whose landings reject through <paramref name="frame"/>.</summary>
    public CoreEmitContext WithLandingFrame(LandingFrame frame) =>
        new(Module, Writer, Names, _names, Branches, frame);

    /// <summary>The C# name of <paramref name="local"/> in the current body.</summary>
    public string NameOf(CoreLocal local) =>
        _names.TryGetValue(local.Id, out var name)
            ? name
            : throw new InvalidOperationException($"{local} is not a local of the body being emitted");

    /// <summary>Writes <paramref name="body"/> inside the frame that turns a landing's rejection into the function's
    /// error result, when <paramref name="needsCatch"/> holds; otherwise writes the body alone.</summary>
    public void WriteLandingCatch(bool needsCatch, Action<CoreEmitContext> body)
    {
        if (!needsCatch || Landing is not { } frame)
        {
            body(this);
            return;
        }
        using (Writer.Block("try"))
            body(this);
        using (Writer.Block($"catch ({EmittedTypeNames.LandingRejectionException} __landing)"))
            Writer.WriteLine($"return {frame.Leave(frame.Rejection("__landing.Kind"))};");
    }

    /// <summary>The ids of the branch sites one body allocates, in emission order.</summary>
    internal sealed class BranchIds
    {
        private int _next;

        public int Count => _next;

        public int Next() => _next++;
    }
}

/// <summary>Where a landing's rejection goes: the function's result type, its error type, whether that error is a
/// union of channels, and how a return leaves the frame.</summary>
internal sealed record LandingFrame(string OkType, string ErrorType, bool ErrorIsUnion, Func<string, string>? Leaves = null)
{
    /// <summary>The error result for the rejection kind <paramref name="kind"/>.</summary>
    public string Rejection(string kind) =>
        $"{EmittedTypeNames.Result}.Error<{OkType}, {ErrorType}>({(ErrorIsUnion ? $"{ErrorType}.From({kind})" : $"({ErrorType}){kind}")})";

    public string Leave(string value) => Leaves is null ? value : Leaves(value);
}
