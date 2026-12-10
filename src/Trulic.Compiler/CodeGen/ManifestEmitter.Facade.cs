using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;

namespace Trulic.Compiler.CodeGen;

public static class ManifestEmitter
{
    public static IEnumerable<(string HintName, string SourceText)> Emit(ModuleDecl module) =>
        Emit(Analysis.TransitionDecoration.Expand([module])[0], Array.Empty<ModuleDecl>(), sourceFile: string.Empty);

    public static IEnumerable<(string HintName, string SourceText)> Emit(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl> importedModules,
        string sourceFile = "",
        TrulicProjectConfig? config = null,
        IReadOnlyDictionary<string, ulong>? precomputedTargetHashes = null) =>
        Emit(module, importedModules, sourceFile, config, precomputedTargetHashes, prepared: null);

    internal static IEnumerable<(string HintName, string SourceText)> Emit(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl> importedModules,
        string sourceFile,
        TrulicProjectConfig? config,
        IReadOnlyDictionary<string, ulong>? precomputedTargetHashes,
        CSharpEmitter.PreparedModule? prepared) =>
        new ManifestEmitSession().Emit(module, importedModules, sourceFile, config, precomputedTargetHashes, prepared);
}
