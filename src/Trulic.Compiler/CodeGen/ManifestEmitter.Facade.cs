using System;
using System.Collections.Generic;
using Trulic.Compiler.Config;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CodeGen;

public static class ManifestEmitter
{
    public static IEnumerable<(string HintName, string SourceText)> Emit(ParsedModule module) =>
        Emit(module, Array.Empty<ParsedModule>(), sourceFile: string.Empty);

    public static IEnumerable<(string HintName, string SourceText)> Emit(
        ParsedModule module,
        IReadOnlyList<ParsedModule> importedModules,
        string sourceFile = "",
        TrulicProjectConfig? config = null,
        IReadOnlyDictionary<string, ulong>? precomputedTargetHashes = null) =>
        Emit(module, importedModules, sourceFile, config, precomputedTargetHashes, prepared: null);

    internal static IEnumerable<(string HintName, string SourceText)> Emit(
        ParsedModule module,
        IReadOnlyList<ParsedModule> importedModules,
        string sourceFile,
        TrulicProjectConfig? config,
        IReadOnlyDictionary<string, ulong>? precomputedTargetHashes,
        CSharpEmitter.PreparedModule? prepared) =>
        new ManifestEmitSession().Emit(module, importedModules, sourceFile, config, precomputedTargetHashes, prepared);
}
