using System;
using System.Collections.Generic;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis.Binding;

internal sealed class MemberTypeScope(
    IReadOnlyDictionary<string, ParsedModule>? moduleLookup,
    string? consumingModule)
{
    private ImportBindings? _bindings;
    private bool _derived;

    public ImportBindings? Bindings
    {
        get
        {
            if (_derived)
                return _bindings;
            _derived = true;
            if (moduleLookup is not null && consumingModule is not null
                && moduleLookup.TryGetValue(consumingModule, out var consumer))
            {
                _bindings = ImportBindings.For(consumer, moduleLookup);
            }
            return _bindings;
        }
    }

    public bool MemberTypeMeansTheSame(string ownerTypeName, string typeName)
    {
        if (moduleLookup is null || consumingModule is null
            || !moduleLookup.TryGetValue(consumingModule, out var consumer))
        {
            // No module set: there is no second scope to disagree with.
            return true;
        }

        var dot = ownerTypeName?.LastIndexOf('.') ?? -1;
        if (dot > 0)
        {
            var prefix = ownerTypeName!.Substring(0, dot);
            var member = ownerTypeName.Substring(dot + 1);
            return Bindings?.Bind(prefix, member) is { } qualifiedOwner
                   && moduleLookup.TryGetValue(qualifiedOwner, out var owningModule)
                   && Agree(owningModule, consumer, typeName);
        }

        var declaringOwner = VariantDomains.TypeDeclaringModule(
            consumer, ownerTypeName!, moduleLookup);
        return declaringOwner is not null ? Agree(declaringOwner, consumer, typeName)
            : SymbolTable.IsBuiltInTypeName(ownerTypeName!, includeErrorTypes: true)
              && !VariantDomains.BindsTypeName(consumer, ownerTypeName!, moduleLookup);
    }

    private bool Agree(ParsedModule declaringOwner, ParsedModule consumer, string typeName) =>
        VariantDomains.SameTypeOwner(declaringOwner, consumer, typeName, moduleLookup!);
}
