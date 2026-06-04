using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// The single canonical code-generation orchestration consumed by every
/// path that turns parsed <c>.trulic</c> modules into C# source:
/// <c>Trulic.SourceGenerator.TrulicGenerator</c> (build-time
/// <see cref="Microsoft.CodeAnalysis.IIncrementalGenerator"/>) and the
/// <c>compile verify</c> CLI / LSP path (<c>VerificationPipeline.EmitAll</c>).
/// </summary>
/// <remarks>
/// Both paths must produce <b>byte-identical</b> output for the same input
/// and consumer configuration (issue #234). The only way to guarantee that is
/// for them to share one orchestration: precompute the module lookup and
/// event-union set once, then emit domain types and the verification manifest
/// for every module in one fixed order. A second implementation of this loop
/// is a drift hazard — route new callers through here instead.
/// <para>
/// <see cref="Trulic.Compiler.Tests.E2E.CodegenPathParityTests"/> pins the
/// invariant by running the real source generator and the CLI emit path over a
/// shared corpus and asserting identical <c>(HintName, SourceText)</c> maps.
/// </para>
/// </remarks>
public static class CodeGenPipeline
{
    /// <summary>
    /// Emit C# for a whole project — domain types (<see cref="CSharpEmitter"/>)
    /// plus the verification manifest (<see cref="ManifestEmitter"/>) — for
    /// every module in <paramref name="modules"/>, in a single canonical order.
    /// </summary>
    /// <param name="modules">
    /// The parsed, semantically-analysed modules in the compilation. The full
    /// set is needed so cross-module concerns (UFCS lowering, imported event
    /// unions, namespace resolution) see every module.
    /// </param>
    /// <param name="modulePaths">
    /// The originating <c>.trulic</c> file path for each module, positionally
    /// aligned with <paramref name="modules"/>. Stamped onto every
    /// <c>VerifyEntry.SourceFile</c> by the manifest emitter, so callers that
    /// want identical output must supply identical path strings.
    /// </param>
    /// <param name="config">
    /// Project configuration (<c>trulic.json</c>) carried into emission — today
    /// the <c>namespace_prefix</c> (#306, ADR-0006) folded into emit namespaces.
    /// </param>
    /// <returns>
    /// <c>(HintName, SourceText)</c> pairs ready to feed into
    /// <c>context.AddSource</c> or an in-memory Roslyn compilation. Hint names
    /// are unique across the whole project.
    /// </returns>
    public static IEnumerable<(string HintName, string SourceText)> EmitProject(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config = null)
    {
        // Precompute the cross-module lookup and event-union set once so the
        // per-module Emit calls don't rebuild them (avoids O(N²) cost).
        var moduleLookup = CSharpEmitter.BuildModuleLookup(modules);
        var eventUnionNames = CSharpEmitter.BuildEventUnionNames(modules);

        for (int i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            var sourceFile = modulePaths[i];

            foreach (var emit in CSharpEmitter.Emit(module, modules, moduleLookup, eventUnionNames, config))
                yield return emit;

            // The manifest is keyed on the module namespace, so one per module
            // never collides; passing the source path stamps every VerifyEntry.
            foreach (var emit in ManifestEmitter.Emit(module, modules, sourceFile, config))
                yield return emit;
        }
    }
}
