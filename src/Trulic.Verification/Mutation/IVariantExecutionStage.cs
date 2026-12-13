using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.CodeAnalysis;
using Trulic.Compiler.Ast;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification.Internal;

namespace Trulic.Verification.Mutation;

internal interface IVariantExecutionStage
{
    ExecutionStage.RunFragment Run(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        MetadataReference[] references,
        Func<VerifyEntry, bool>? entryFilter,
        CancellationToken cancellationToken);
}

internal sealed class ExecutionStageAdapter : IVariantExecutionStage
{
    public ExecutionStage.RunFragment Run(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        MetadataReference[] references,
        Func<VerifyEntry, bool>? entryFilter,
        CancellationToken cancellationToken) =>
        ExecutionStage.Run(modules, modulePaths, config, references, entryFilter, cancellationToken, recordCalls: false);
}

internal interface IMutationVariantSource
{
    IReadOnlyList<Trulic.Compiler.Analysis.Mutation.MutationVariant> VariantsOf(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules, Trulic.Compiler.Syntax.SourceModule? source);
}

internal sealed class GeneratorVariantSource : IMutationVariantSource
{
    public IReadOnlyList<Trulic.Compiler.Analysis.Mutation.MutationVariant> VariantsOf(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules, Trulic.Compiler.Syntax.SourceModule? source) =>
        Trulic.Compiler.Analysis.Mutation.MutationVariantGenerator.Generate(module, allModules, source);
}
