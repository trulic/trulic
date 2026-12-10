using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;

namespace Trulic.Compiler.CodeGen;

public static class ManifestEmitter
{
    /// <summary>How a row's predicate roots its subject's members at <see cref="SubjectVar"/>.
    /// <see cref="ArmBinders"/> gives the names the arm or row at an index of a <c>match</c> or <c>table</c> binds, which
    /// shadow a sibling function of the same name.</summary>
    internal readonly record struct PredicateRewrite(
        string SubjectVar,
        ISet<string> LocalFunctions,
        string FunctionsClass,
        Analysis.Binding.SubjectMemberBindings SubjectBindings,
        Func<AstNode, int, IEnumerable<string>> ArmBinders);

    public static IEnumerable<(string HintName, string SourceText)> Emit(ModuleDecl module) =>
        Emit(Analysis.TransitionDecoration.Expand([module])[0], Array.Empty<ModuleDecl>(), sourceFile: string.Empty);

    public static IEnumerable<(string HintName, string SourceText)> Emit(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl> importedModules,
        string sourceFile = "",
        TrulicProjectConfig? config = null,
        IReadOnlyDictionary<string, ulong>? precomputedTargetHashes = null,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits = null) =>
        Emit(module, importedModules, sourceFile, config, precomputedTargetHashes, calleeEmits, prepared: null);

    internal static IEnumerable<(string HintName, string SourceText)> Emit(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl> importedModules,
        string sourceFile,
        TrulicProjectConfig? config,
        IReadOnlyDictionary<string, ulong>? precomputedTargetHashes,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits,
        CSharpEmitter.PreparedModule? prepared) =>
        new ManifestEmitSession().Emit(
            module, importedModules, sourceFile, config, precomputedTargetHashes, calleeEmits, prepared);

    internal static TypeRef? CapabilityTypeRef(string capability) =>
        ManifestEmitSession.CapabilityTypeRef(capability);

    internal static AstNode RootSubjectMembers(AstNode node, PredicateRewrite ctx) =>
        ManifestEmitSession.RootSubjectMembers(node, ctx);
}
