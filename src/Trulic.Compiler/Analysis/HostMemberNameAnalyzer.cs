using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

internal static class HostMemberNameAnalyzer
{
    public static IEnumerable<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyCollection<string> governedUnions, Func<CheckClause, (RejectionForm Form, string Owner)?> named)
    {
        foreach (var declaration in module.Declarations)
        {
            if (declaration is FunctionDecl { IsCheckOwnerProjection: false } function
                && FunctionEmitter.EmitsParameterlessMethod(function)
                && CommonEmitter.ParameterlessObjectMethods.Contains(function.Name))
            {
                yield return HidesObjectMember(
                    $"the function `{function.Name}`", function.Name, "function", function.Location, byMethod: true);
                continue;
            }
            var (kind, name, form, reserved, fields) = declaration switch
            {
                ShapeDecl shape => ("shape", shape.Name, "record", ShapeEmitter.ReservedNames, shape.Fields),
                EntityDecl entity => ("entity", entity.Name, "record", EntityEmitter.ReservedNames, entity.Fields),
                UnionDecl { TypeCases.Count: > 0 } union =>
                    ("union", union.Name, "struct, as a union with type cases,", UnionEmitter.ReservedTypeUnionNames, null),
                UnionDecl union => ("union", union.Name, "record", UnionEmitter.ReservedUnionNames, null),
                ErrorDecl error => ("error", error.Name, "record", UnionEmitter.ReservedErrorNames, null),
                EnumDecl @enum => ("enum", @enum.Name, "enum", EnumEmitter.ReservedNames, null),
                TypeAliasDecl alias => ("type", alias.Name, "record struct", TypeEmitter.ReservedNames, null),
                _ => (null, null, null, null, (IReadOnlyList<FieldDecl>?)null),
            };
            if (kind is null || name is null || reserved is null)
                continue;
            var nested = GeneratedByChecks(declaration, module.Name, named).ToList();
            var byBlock = GeneratedByTransitions(module, declaration, governedUnions);
            var generic = declaration switch
            {
                ShapeDecl shape => shape.TypeParams.Count > 0,
                EntityDecl entity => entity.TypeParams.Count > 0,
                _ => false,
            };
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
            foreach (var field in fields ?? [])
            {
                if (string.Equals(field.Name, name, StringComparison.Ordinal))
                    yield return SelfNamedField(field, $"{kind} `{name}`");
                else if (RecordFieldRefusal(
                             field.Name, $"the field `{field.Name}` of {kind} `{name}`", "field", $"C# {form} it emits as",
                             declared, field.Location) is { } refusal)
                    yield return refusal;
            }
            var examples = declaration switch
            {
                ShapeDecl shape => shape.Examples,
                EntityDecl entity => entity.Examples,
                _ => (IReadOnlyList<ExampleBlock>)[],
            };
            IReadOnlyCollection<string> beside = generic
                ? [.. nested, .. byBlock]
                : [.. declared, .. byBlock, .. (fields ?? []).Select(f => f.Name)];
            foreach (var example in examples)
            {
                if (string.Equals(example.Name, name, StringComparison.Ordinal))
                    yield return new Diagnostic(
                        DiagnosticCodes.HostMemberName,
                        $"the example `{example.Name}` of {kind} `{name}` has its owner's name, and on the host a member "
                        + "may not share its type's name. Rename the example.",
                        DiagnosticSeverity.Error,
                        example.Location);
                else if (RecordFieldRefusal(
                             example.Name, $"the example `{example.Name}` of {kind} `{name}`", "example",
                             generic ? "class that holds its examples" : $"C# {form} it emits as",
                             beside, example.Location, reserveObjectMembers: false, inRecord: !generic) is { } refusal)
                    yield return refusal;
                else if (CommonEmitter.HiddenObjectMembers.Contains(example.Name))
                    yield return HidesObjectMember(
                        $"the example `{example.Name}` of {kind} `{name}`", example.Name, "example", example.Location);
            }
            var cases = declaration switch
            {
                UnionDecl union => union.Variants,
                ErrorDecl error => error.Variants,
                _ => (IReadOnlyList<UnionVariant>)[],
            };
            var typeUnion = declaration is UnionDecl { TypeCases.Count: > 0 };
            IReadOnlyCollection<string> holderMethods = declaration is UnionDecl && !typeUnion
                ? [.. UnionEmitter.ParserMemberNames.Where(parser => !byBlock.Contains(parser))]
                : [];
            foreach (var @case in cases)
            {
                if (CaseNameRefusal(@case.Name, @case.Fields.Count > 0, $"the case `{@case.Name}` of {kind} `{name}`",
                        "case", $"{kind} `{name}`", inRecord: !typeUnion, holderMethods, @case.Location)
                    is { } caseRefusal)
                    yield return caseRefusal;
                foreach (var field in @case.Fields)
                {
                    if (string.Equals(field.Name, @case.Name, StringComparison.Ordinal))
                        yield return SelfNamedField(field, $"the case `{@case.Name}` of {kind} `{name}`");
                    else if (RecordFieldRefusal(
                                 field.Name, $"the field `{field.Name}` of the case `{@case.Name}` of {kind} `{name}`",
                                 "field", "C# record the case emits as", CommonEmitter.PositionalRecordMembers,
                                 field.Location) is { } refusal)
                        yield return refusal;
                }
            }
            var (typeParams, block) = TransitionsOf(declaration);
            if (block is null)
                continue;
            if (!TransitionOwnership.GeneratesCommands(block, typeParams))
            {
                foreach (var entry in block.Entries.Where(entry =>
                             TransitionEmitter.EmitsParameterlessMethod(entry, typeParams, block)
                             && CommonEmitter.ParameterlessObjectMethods.Contains(entry.Name)))
                    yield return HidesObjectMember(
                        $"the transition `{entry.Name}` of {kind} `{name}`", entry.Name, "transition", entry.Location,
                        byMethod: true);
                continue;
            }
            foreach (var entry in block.Entries)
            {
                if (CaseNameRefusal(entry.Name, entry.Params.Count > 0, $"the transition `{entry.Name}` of {kind} `{name}`",
                        "transition", $"the `Command` union of {kind} `{name}`", inRecord: true, [], entry.Location)
                    is { } entryRefusal)
                    yield return entryRefusal;
                foreach (var parameter in entry.Params)
                {
                    var field = TransitionEmitter.CommandField(entry, parameter);
                    if (RecordFieldRefusal(
                            field,
                            $"the parameter `{parameter.Name}` of transition `{entry.Name}`, the field `{field}` of its "
                            + "`Command` record,",
                            "parameter", "C# record", CommonEmitter.PositionalRecordMembers, parameter.Location)
                        is { } refusal)
                        yield return refusal;
                }
            }
        }
    }

    private static Diagnostic? CaseNameRefusal(
        string caseName, bool hasFields, string subject, string noun, string holder, bool inRecord,
        IReadOnlyCollection<string> holderMethods, SourceLocation at)
    {
        // A member of a type union's struct is TypeUnionAnalyzer's refusal.
        if (!inRecord && UnionEmitter.WrapperMemberNames.Contains(caseName))
            return null;
        var declares = hasFields ? CommonEmitter.PositionalRecordMembers : CommonEmitter.RecordMembers;
        if (declares.Contains(caseName))
            return new Diagnostic(
                DiagnosticCodes.HostMemberName,
                $"{subject} emits as a C# record `{caseName}`, which declares a member `{caseName}` of its own, and a "
                + $"type cannot hold a member of its own name. Rename the {noun}.",
                DiagnosticSeverity.Error,
                at);
        if (inRecord && string.Equals(caseName, CommonEmitter.RecordForbiddenMember, StringComparison.Ordinal))
            return new Diagnostic(
                DiagnosticCodes.HostMemberName,
                $"{subject} is a member of the C# record {holder} emits as, and C# does not allow a member named "
                + $"`{caseName}` in a record. Rename the {noun}.",
                DiagnosticSeverity.Error,
                at);
        if (CommonEmitter.HiddenObjectMembers.Contains(caseName))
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
        SourceLocation at, bool reserveObjectMembers = true, bool inRecord = true)
    {
        if (declared.Contains(field))
            return new Diagnostic(
                DiagnosticCodes.HostMemberName,
                $"{subject} has the name of a member `{field}` the {record} declares, and a type cannot hold "
                + $"both. Rename the {noun}.",
                DiagnosticSeverity.Error,
                at);
        if (inRecord && string.Equals(field, CommonEmitter.RecordForbiddenMember, StringComparison.Ordinal))
            return new Diagnostic(
                DiagnosticCodes.HostMemberName,
                $"{subject} has the name `{field}`, and C# does not allow a member of that name in the {record}. "
                + $"Rename the {noun}.",
                DiagnosticSeverity.Error,
                at);
        if (reserveObjectMembers && CommonEmitter.ReservedObjectMembers.Contains(field))
            return new Diagnostic(
                DiagnosticCodes.HostMemberName,
                $"{subject} has the name `{field}`, a member the {record} inherits from `object`, and the field's "
                + $"positional parameter would bind to that member, which C# refuses. Rename the {noun}.",
                DiagnosticSeverity.Error,
                at);
        return null;
    }

    private static (IReadOnlyList<string> TypeParams, TransitionsBlock? Block) TransitionsOf(AstNode declaration) =>
        declaration switch
        {
            ShapeDecl shape => (shape.TypeParams, shape.Transitions),
            EntityDecl entity => (entity.TypeParams, entity.Transitions),
            UnionDecl union => (union.TypeParams, union.Transitions),
            _ => ([], null),
        };

    private static IEnumerable<string> GeneratedByChecks(
        AstNode declaration, string module, Func<CheckClause, (RejectionForm Form, string Owner)?> named) =>
        declaration switch
        {
            TypeAliasDecl alias => TypeEmitter.GeneratedTypeNames(
                alias.Name, RejectionForms.OwnerKey(module, alias.Name), alias.Checks, named),
            ShapeDecl shape => TypeEmitter.GeneratedTypeNames(
                shape.Name, RejectionForms.OwnerKey(module, shape.Name), shape.Checks, named),
            EntityDecl entity => TypeEmitter.GeneratedTypeNames(
                entity.Name, RejectionForms.OwnerKey(module, entity.Name), entity.Checks, named),
            _ => [],
        };

    private static List<string> GeneratedByTransitions(
        ModuleDecl module, AstNode declaration, IReadOnlyCollection<string> governedUnions)
    {
        var (typeParams, block) = TransitionsOf(declaration);
        var generated = new List<string>();
        if (block is not null && TransitionOwnership.GeneratesCommands(block, typeParams))
            generated.AddRange(TransitionEmitter.ReservedCommandNames);
        if (declaration is UnionDecl status
            && TransitionOwnership.IsStatusColumn(status, governedUnions.Contains(TransitionOwnership.Key(module, status))))
            generated.AddRange(UnionEmitter.ReservedStatusColumnNames);
        return generated;
    }

    private static Diagnostic HidesObjectMember(
        string subject, string name, string noun, SourceLocation at, bool byMethod = false) =>
        new(
            DiagnosticCodes.HostMemberName,
            $"{subject} emits a member `{name}` that hides the member `{name}` `object` gives the class around it "
            + $"({CommonEmitter.HidingWarning(name, byMethod)}), so host code that calls `{name}` there would reach "
            + $"the Trulic member. Rename the {noun}.",
            DiagnosticSeverity.Error,
            at);

    private static Diagnostic SelfNamedField(FieldDecl field, string owner) =>
        new(
            DiagnosticCodes.HostMemberName,
            $"the field `{field.Name}` of {owner} has its owner's name, and on the host a member may not share "
            + "its type's name. Rename the field.",
            DiagnosticSeverity.Error,
            field.Location);
}
