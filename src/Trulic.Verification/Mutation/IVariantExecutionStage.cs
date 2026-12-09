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

internal interface IVariantBatchStage
{
    IVariantBatch Prepare(
        MutationScope scope,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        MetadataReference[] references,
        IReadOnlyList<VariantBatchRequest> requests,
        System.Threading.Tasks.ParallelOptions parallelOptions,
        CancellationToken cancellationToken);
}

internal sealed record VariantBatchRequest(
    int Id,
    IReadOnlyList<ModuleDecl> AnalyzedModules,
    IReadOnlySet<(string TargetFunction, string EntryName)> Selected,
    string? MutatedModuleName = null);

internal interface IVariantBatch : IDisposable
{
    bool Contains(int id);

    ExecutionStage.RunFragment Run(int id, CancellationToken cancellationToken);
}

internal sealed class ExecutionStageAdapter : IVariantExecutionStage, IVariantBatchStage
{
    public IVariantBatch Prepare(
        MutationScope scope,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        MetadataReference[] references,
        IReadOnlyList<VariantBatchRequest> requests,
        System.Threading.Tasks.ParallelOptions parallelOptions,
        CancellationToken cancellationToken) =>
        MutationSchemaStage.Prepare(scope, config, references, requests, parallelOptions, cancellationToken);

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
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules);
}

internal sealed class GeneratorVariantSource : IMutationVariantSource
{
    public IReadOnlyList<Trulic.Compiler.Analysis.Mutation.MutationVariant> VariantsOf(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules) =>
        Trulic.Compiler.Analysis.Mutation.MutationVariantGenerator.Generate(module, allModules);
}
