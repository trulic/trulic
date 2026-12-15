using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.CodeAnalysis;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification.Internal;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Mutation;

internal interface IVariantExecutionStage
{
    ExecutionStage.RunFragment Run(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        MetadataReference[] references,
        Func<VerifyEntry, bool>? entryFilter,
        CancellationToken cancellationToken);
}

internal sealed class ExecutionStageAdapter : IVariantExecutionStage
{
    public ExecutionStage.RunFragment Run(
        IReadOnlyList<ParsedModule> modules,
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
        ParsedModule module, IReadOnlyList<ParsedModule> allModules, Trulic.Compiler.Syntax.SourceModule? source);
}

internal sealed class GeneratorVariantSource : IMutationVariantSource
{
    public IReadOnlyList<Trulic.Compiler.Analysis.Mutation.MutationVariant> VariantsOf(
        ParsedModule module, IReadOnlyList<ParsedModule> allModules, Trulic.Compiler.Syntax.SourceModule? source) =>
        Trulic.Compiler.Analysis.Mutation.MutationVariantGenerator.Generate(module, allModules, source);
}
