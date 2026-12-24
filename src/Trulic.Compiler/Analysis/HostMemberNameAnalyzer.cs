using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

internal static class HostMemberNameAnalyzer
{
    public static IEnumerable<Diagnostic> Analyze(
        BoundModule hir, IReadOnlyCollection<string> governedUnions)
    {
        var moduleName = hir.Name;
        var functionsClass = EmittedTypeNames.FunctionsClass(moduleName);
        var injected = ExternContracts.InjectedErrors(hir.Analysis.BuiltOver);
        foreach (var declaration in hir.Declarations)
        {
            if (declaration is BoundFunctionDecl or BoundConstDecl
                && string.Equals(declaration.Name, functionsClass, StringComparison.Ordinal))
            {
                var member = declaration is BoundConstDecl ? "constant" : "function";
                yield return new Diagnostic(
                    DiagnosticCodes.HostMemberName,
                    $"the {member} `{declaration.Name}` emits as a member of the C# class `{functionsClass}`, which holds the "
                    + $"functions and constants of module `{moduleName}`, and a class cannot declare a member of its own name. "
                    + $"Rename the {member}.",
                    DiagnosticSeverity.Error,
                    declaration.Location);
                continue;
            }
            if (declaration is BoundConstDecl constant && ReservedMemberNames.HiddenObjectMembers.Contains(constant.Name))
            {
                yield return HidesObjectMember($"the constant `{constant.Name}`", constant.Name, "constant", constant.Location);
                continue;
            }
            if (declaration is BoundTagDecl tag)
            {
                foreach (var field in tag.Fields)
                    if (string.Equals(field.Name, EmittedTypeNames.ForTag(tag.Name), StringComparison.Ordinal))
                        yield return new Diagnostic(
                            DiagnosticCodes.HostMemberName,
                            $"tag `{tag.Name}` emits as the C# class `{field.Name}`, and a class cannot declare a member of its "
                            + "own name. Rename the field.",
                            DiagnosticSeverity.Error,
                            field.Location);
                    else if (ReservedMemberNames.HiddenObjectMembers.Contains(field.Name))
                        yield return HidesObjectMember(
                            $"the field `{field.Name}` of tag `{tag.Name}`", field.Name, "field", field.Location);
                continue;
            }
            if (declaration is BoundErrorDecl answered && UnexpectedRefusal(answered, moduleName, injected) is { } unexpected)
                yield return unexpected;
            if (declaration is BoundFunctionDecl function
                && FunctionSurface.EmitsParameterlessMethod(function)
                && ReservedMemberNames.ParameterlessObjectMethods.Contains(function.Name))
            {
                yield return HidesObjectMember(
                    $"the function `{function.Name}`", function.Name, "function", function.Location, byMethod: true);
                continue;
            }
            var (kind, name, form, reserved, fields) = declaration switch
            {
                BoundShapeDecl shape => ("shape", shape.Name, "record", ReservedMemberNames.RecordReservedNames(shape), (ImmutableArray<BoundField>?)shape.Fields),
                BoundEntityDecl entity => ("entity", entity.Name, "record", ReservedMemberNames.RecordReservedNames(entity), (ImmutableArray<BoundField>?)entity.Fields),
                BoundUnionDecl { TypeCases.Length: > 0 } union =>
                    ("union", union.Name, "struct, as a union with type cases,", ReservedMemberNames.TypeUnionReservedNames, null),
                BoundUnionDecl union => ("union", union.Name, "record", ReservedMemberNames.UnionReservedNames, null),
                BoundErrorDecl error => ("error", error.Name, "record", ReservedMemberNames.ErrorReservedNames, null),
                BoundEnumDecl @enum => ("enum", @enum.Name, "enum", ReservedMemberNames.EnumReservedNames, null),
                BoundTypeAliasDecl alias => ("type", alias.Name, "record struct", ReservedMemberNames.AliasReservedNames, null),
                _ => (null, null, null, null, (ImmutableArray<BoundField>?)null),
            };
            if (kind is null || name is null || reserved is null)
                continue;
            var nested = GeneratedByChecks(declaration, moduleName, hir.Analysis).ToList();
            var byBlock = GeneratedByTransitions(moduleName, declaration, governedUnions);
            var generic = declaration is BoundRecordDecl { TypeParameters.Length: > 0 };
            if (reserved.Contains(name) || byBlock.Contains(name))
                yield return new Diagnostic(
                    DiagnosticCodes.HostMemberName,
                    $"{kind} `{name}` emits as a C# {form} with a member `{name}` it declares or inherits, and inside "
                    + $"that type the member would hide the type's own name. Rename the {kind}.",
                    DiagnosticSeverity.Error,
                    declaration.Location);
            else if (nested.Contains(name))
                yield return new Diagnostic(
                    DiagnosticCodes.HostMemberName,
                    $"{kind} `{name}` emits as a C# {form} that declares the nested type `{name}` "
                    + (name == "CreateRejection"
                        ? "because its checks name more than one owner"
                        : "for the rejections its checks name inline")
                    + $", and a type cannot declare a member of its own name. Rename the {kind}.",
                    DiagnosticSeverity.Error,
                    declaration.Location);
            IReadOnlyCollection<string> declared = generic ? reserved : [.. reserved, .. nested];
            if (fields is { } fieldList)
            {
                foreach (var field in fieldList)
                {
                    if (string.Equals(field.Name, name, StringComparison.Ordinal))
                        yield return SelfNamedField(field.Name, field.Location, $"{kind} `{name}`");
                    else if (RecordFieldRefusal(
                                 field.Name, $"the field `{field.Name}` of {kind} `{name}`", "field", $"C# {form} it emits as",
                                 declared, field.Location) is { } refusal)
                        yield return refusal;
                }
            }
            var examples = declaration is BoundRecordDecl rec ? rec.Examples : ImmutableArray<BoundExample>.Empty;
            IReadOnlyCollection<string> beside = generic
                ? [.. nested, .. byBlock]
                : [.. declared, .. byBlock, .. (fields ?? ImmutableArray<BoundField>.Empty).Select(f => f.Name)];
            foreach (var example in examples)
            {
                if (example.Name == name || beside.Contains(example.Name)
                    || (!generic && example.Name == ReservedMemberNames.RecordForbiddenMember)
                    || ReservedMemberNames.HiddenObjectMembers.Contains(example.Name))
                    yield return new Diagnostic(
                        DiagnosticCodes.HostMemberName,
                        $"Trulic reserves the name `{example.Name}` on {kind} `{name}`. Rename the example.",
                        DiagnosticSeverity.Error,
                        example.Location);
            }
            var cases = declaration switch
            {
                BoundUnionDecl union => union.Variants,
                BoundErrorDecl error => error.Variants,
                _ => ImmutableArray<BoundVariant>.Empty,
            };
            var typeUnion = declaration is BoundUnionDecl { TypeCases.Length: > 0 };
            IReadOnlyCollection<string> holderMethods = declaration is BoundUnionDecl && !typeUnion
                ? [.. ReservedMemberNames.ParserMemberNames.Where(parser => !byBlock.Contains(parser))]
                : [];
            foreach (var @case in cases)
            {
                if (CaseNameRefusal(@case.Name, @case.Fields.Length > 0, $"the case `{@case.Name}` of {kind} `{name}`",
                        "case", $"{kind} `{name}`", inRecord: !typeUnion, holderMethods, @case.Location)
                    is { } caseRefusal)
                    yield return caseRefusal;
                foreach (var field in @case.Fields)
                {
                    if (string.Equals(field.Name, @case.Name, StringComparison.Ordinal))
                        yield return SelfNamedField(field.Name, field.Location, $"the case `{@case.Name}` of {kind} `{name}`");
                    else if (RecordFieldRefusal(
                                 field.Name, $"the field `{field.Name}` of the case `{@case.Name}` of {kind} `{name}`",
                                 "field", "C# record the case emits as", ReservedMemberNames.PositionalRecordMembers,
                                 field.Location) is { } refusal)
                        yield return refusal;
                }
            }
            var (typeParams, block) = TransitionsOf(declaration);
            if (block is null)
                continue;
            if (!block.GeneratesCommands(typeParams))
            {
                foreach (var entry in block.Entries.Where(entry =>
                             TransitionSurface.EmitsParameterlessMethod(entry, typeParams, block)
                             && ReservedMemberNames.ParameterlessObjectMethods.Contains(entry.Name)))
                    yield return HidesObjectMember(
                        $"the transition `{entry.Name}` of {kind} `{name}`", entry.Name, "transition", entry.Location,
                        byMethod: true);
                continue;
            }
            if (block.Decorating)
            {
                foreach (var lent in block.Lent)
                {
                    if (CaseNameRefusal(lent.Name, lent.BoundParameters.Length > 0, $"the transition `{lent.Name}` of {kind} `{name}`",
                            "transition", $"the `Command` union of {kind} `{name}`", inRecord: true, [], lent.Location)
                        is { } entryRefusal)
                        yield return entryRefusal;
                    foreach (var parameter in lent.BoundParameters)
                    {
                        var field = TransitionSurface.CommandField(lent.Name, parameter.Name);
                        if (RecordFieldRefusal(
                                field,
                                $"the parameter `{parameter.Name}` of transition `{lent.Name}`, the field `{field}` of its "
                                + "`Command` record,",
                                "parameter", "C# record", ReservedMemberNames.PositionalRecordMembers, parameter.Location)
                            is { } refusal)
                            yield return refusal;
                    }
                }
            }
            else
            {
                foreach (var entry in block.Entries)
                {
                    if (CaseNameRefusal(entry.Name, entry.Parameters.Length > 0, $"the transition `{entry.Name}` of {kind} `{name}`",
                            "transition", $"the `Command` union of {kind} `{name}`", inRecord: true, [], entry.Location)
                        is { } entryRefusal)
                        yield return entryRefusal;
                    foreach (var parameter in entry.Parameters)
                    {
                        var field = TransitionSurface.CommandField(entry, parameter);
                        if (RecordFieldRefusal(
                                field,
                                $"the parameter `{parameter.Name}` of transition `{entry.Name}`, the field `{field}` of its "
                                + "`Command` record,",
                                "parameter", "C# record", ReservedMemberNames.PositionalRecordMembers, parameter.Location)
                            is { } refusal)
                            yield return refusal;
                    }
                }
            }
        }
    }

    /// <summary>An extern's wrapper answers an exception with the case <c>Unexpected</c> of the extern's error, built from
    /// the extern's name, the exception's type and its message.</summary>
    private static Diagnostic? UnexpectedRefusal(
        BoundErrorDecl error, string moduleName, HashSet<(string Module, string Name)> injected)
    {
        if (!ExternContracts.HasUnexpectedVariant(moduleName, error.Name, injected))
            return null;
        var added = ExternContracts.BuildUnexpectedVariant();
        var payload = string.Join(", ", added.Fields.Select(field => $"{field.Name}: {field.Type.Format()}"));
        if (string.Equals(error.Name, added.Name, StringComparison.Ordinal))
            return new Diagnostic(
                DiagnosticCodes.HostMemberName,
                $"an extern answers with the error `{error.Name}`, so the error holds a case `{added.Name}` for an exception "
                + "of the host, and a case cannot have the name of its error. Rename the error.",
                DiagnosticSeverity.Error,
                error.Location);
        if (error.Variants.FirstOrDefault(variant => string.Equals(variant.Name, added.Name, StringComparison.Ordinal)) is not { } declared
            || declared.Fields.Select(field => (field.Name, field.Type.Head)).SequenceEqual(
                added.Fields.Select(field => (field.Name, field.Type.Head))))
            return null;
        return new Diagnostic(
            DiagnosticCodes.HostMemberName,
            $"an extern answers with the error `{error.Name}`, and its wrapper builds the case `{added.Name}({payload})` from an "
            + $"exception of the host. Declare the case with those fields, or rename it.",
            DiagnosticSeverity.Error,
            declared.Location);
    }

    private static Diagnostic? CaseNameRefusal(
        string caseName, bool hasFields, string subject, string noun, string holder, bool inRecord,
        IReadOnlyCollection<string> holderMethods, SourceLocation at)
    {
        // A member of a type union's struct is TypeUnionAnalyzer's refusal.
        if (!inRecord && ReservedMemberNames.WrapperMemberNames.Contains(caseName))
            return null;
        var declares = hasFields ? ReservedMemberNames.PositionalRecordMembers : ReservedMemberNames.RecordMembers;
        if (declares.Contains(caseName))
            return new Diagnostic(
                DiagnosticCodes.HostMemberName,
                $"{subject} emits as a C# record `{caseName}`, which declares a member `{caseName}` of its own, and a "
                + $"type cannot hold a member of its own name. Rename the {noun}.",
                DiagnosticSeverity.Error,
                at);
        if (inRecord && string.Equals(caseName, ReservedMemberNames.RecordForbiddenMember, StringComparison.Ordinal))
            return new Diagnostic(
                DiagnosticCodes.HostMemberName,
                $"{subject} is a member of the C# record {holder} emits as, and C# does not allow a member named "
                + $"`{caseName}` in a record. Rename the {noun}.",
                DiagnosticSeverity.Error,
                at);
        if (ReservedMemberNames.HiddenObjectMembers.Contains(caseName))
            return HidesObjectMember(subject, caseName, noun, at);
        if (!hasFields && holderMethods.Contains(caseName))
            return new Diagnostic(
                DiagnosticCodes.HostMemberName,
                $"{subject} has no payload, so it emits as a static member `{caseName}` of the C# record {holder} "
                + $"emits as, beside the method `{caseName}` that record declares. Rename the {noun}, or give it a payload.",
                DiagnosticSeverity.Error,
                at);
        return null;
    }

    private static Diagnostic? RecordFieldRefusal(
        string field, string subject, string noun, string record, IReadOnlyCollection<string> declared,
        SourceLocation at)
    {
        if (declared.Contains(field))
            return new Diagnostic(
                DiagnosticCodes.HostMemberName,
                $"{subject} has the name of a member `{field}` the {record} declares, and a type cannot hold "
                + $"both. Rename the {noun}.",
                DiagnosticSeverity.Error,
                at);
        if (string.Equals(field, ReservedMemberNames.RecordForbiddenMember, StringComparison.Ordinal))
            return new Diagnostic(
                DiagnosticCodes.HostMemberName,
                $"{subject} has the name `{field}`, and C# does not allow a member of that name in the {record}. "
                + $"Rename the {noun}.",
                DiagnosticSeverity.Error,
                at);
        if (ReservedMemberNames.ReservedObjectMembers.Contains(field))
            return new Diagnostic(
                DiagnosticCodes.HostMemberName,
                $"{subject} has the name `{field}`, a member the {record} inherits from `object`, and the field's "
                + $"positional parameter would bind to that member, which C# refuses. Rename the {noun}.",
                DiagnosticSeverity.Error,
                at);
        return null;
    }

    private static (ImmutableArray<string> TypeParams, BoundTransitions? Block) TransitionsOf(BoundDecl declaration) =>
        declaration switch
        {
            BoundRecordDecl record => (record.TypeParameters, record.Transitions),
            BoundUnionDecl union => (union.TypeParameters, union.Transitions),
            _ => (ImmutableArray<string>.Empty, null),
        };

    private static IEnumerable<string> GeneratedByChecks(
        BoundDecl declaration, string module, ModuleAnalysis analysis)
    {
        var (owner, checks) = declaration switch
        {
            BoundTypeAliasDecl alias => (alias.Name, alias.Checks),
            BoundRecordDecl record => (record.Name, record.Checks),
            _ => ((string?)null, ImmutableArray<BoundCheck>.Empty),
        };
        if (owner is null || checks.Length == 0)
            yield break;
        if (BoundChecks.InlineRejections(owner, checks) is not null)
        {
            yield return ReservedMemberNames.InlineRejectionType;
            yield return ReservedMemberNames.InlineVariantsHolder;
        }
        var ownKey = RejectionForms.OwnerKey(module, owner);
        if (AliasRejectionKinds.CreateRejectionOwners(ownKey, checks, check => check.DeclaredOwnerIn(analysis)) is { Owners.Count: > 1, Unnamed: false })
            yield return ReservedMemberNames.CreateRejectionName;
    }

    private static List<string> GeneratedByTransitions(
        string moduleName, BoundDecl declaration, IReadOnlyCollection<string> governedUnions)
    {
        var (typeParams, block) = TransitionsOf(declaration);
        var generated = new List<string>();
        if (block is not null && block.GeneratesCommands(typeParams))
            generated.AddRange(ReservedMemberNames.CommandReservedNames);
        if (declaration is BoundUnionDecl status
            && TransitionOwnership.IsStatusColumn(status, governedUnions.Contains($"{moduleName}.{status.Name}")))
            generated.AddRange(ReservedMemberNames.StatusColumnReservedNames);
        return generated;
    }

    private static Diagnostic HidesObjectMember(
        string subject, string name, string noun, SourceLocation at, bool byMethod = false) =>
        new(
            DiagnosticCodes.HostMemberName,
            $"{subject} emits a member `{name}` that hides the member `{name}` `object` gives the class around it "
            + $"({ReservedMemberNames.HidingWarning(name, byMethod)}), so host code that calls `{name}` there would reach "
            + $"the Trulic member. Rename the {noun}.",
            DiagnosticSeverity.Error,
            at);

    private static Diagnostic SelfNamedField(string fieldName, SourceLocation location, string owner) =>
        new(
            DiagnosticCodes.HostMemberName,
            $"the field `{fieldName}` of {owner} has its owner's name, and on the host a member may not share "
            + "its type's name. Rename the field.",
            DiagnosticSeverity.Error,
            location);
}
