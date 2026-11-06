using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses a name the host type a declaration emits as cannot carry
/// (TRULIC2169, #1241). A C# member may not share its enclosing type's name
/// (CS0542), and a member a type inherits from <c>object</c> hides the type
/// where the generated code names it (CS0119), so a declaration named after
/// a member of the type it emits as, or a field named after its own shape,
/// entity or inline case, passed check and failed C#; so did a field of a
/// positional record (a shape's, an entity's, a case's, or a transition
/// parameter in its <c>Command</c> record) named after a member its record
/// declares (<see cref="CommonEmitter.PositionalRecordMembers"/>). A member of
/// <c>object</c> is reserved for such a field
/// (<see cref="CommonEmitter.ReservedObjectMembers"/>). Each kind's table
/// sits beside its emitter, and <c>HostMemberNameTests</c> compiles every name in it against
/// that emitter's output, so a member the emitter adds is a test failure
/// until its table holds it. A <c>transitions</c> block adds members of its
/// own (#744): the nested <c>Command</c> union where the block generates one
/// (<see cref="TransitionEmitter.ReservedCommandNames"/>), and a status
/// column's <c>Name</c> and <c>Parse</c>
/// (<see cref="UnionEmitter.ReservedStatusColumnNames"/>), so those names are
/// held only by a declaration that generates them.
/// </summary>
internal static class HostMemberNameAnalyzer
{
    /// <summary>The rule a refusal applies, as data, so a reader tells two
    /// refusals apart without reading their messages.</summary>
    internal enum Rule
    {
        /// <summary>A declaration named after a member of its own type.</summary>
        DeclarationName,

        /// <summary>A field named after its own shape, entity or case.</summary>
        SelfNamedField,

        /// <summary>A field named after a member its record declares.</summary>
        DeclaredMember,

        /// <summary>A field named after a reserved member of <c>object</c>.</summary>
        ReservedMember,
    }

    /// <summary>One TRULIC2169 refusal and the rule it applies.</summary>
    internal sealed record Refusal(Rule Rule, Diagnostic Diagnostic);

    /// <param name="module">The module whose declarations are read.</param>
    /// <param name="governedUnions">The key (<see cref="TransitionOwnership.Key"/>)
    /// of every union a shape's or an entity's block governs, across the
    /// compilation: such a union with no payload is a status column.</param>
    public static IEnumerable<Diagnostic> Analyze(ModuleDecl module, IReadOnlyCollection<string> governedUnions) =>
        Refusals(module, governedUnions).Select(refusal => refusal.Diagnostic);

    /// <summary>The refusals <see cref="Analyze"/> reports, each with its rule.</summary>
    internal static IEnumerable<Refusal> Refusals(ModuleDecl module, IReadOnlyCollection<string> governedUnions)
    {
        foreach (var declaration in module.Declarations)
        {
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
            if (reserved.Contains(name) || GeneratedByTransitions(module, declaration, governedUnions).Contains(name))
                yield return new Refusal(Rule.DeclarationName, new Diagnostic(
                    DiagnosticCodes.HostMemberName,
                    $"{kind} `{name}` emits as a C# {form} with a member `{name}` it declares or inherits, and inside "
                    + $"that type the member would hide the type's own name. Rename the {kind}.",
                    DiagnosticSeverity.Error,
                    declaration.Location));
            foreach (var field in fields ?? [])
            {
                if (string.Equals(field.Name, name, StringComparison.Ordinal))
                    yield return SelfNamedField(field, $"{kind} `{name}`");
                // A field is a member of the record too, so it may not take a
                // name the record declares (review N2: a field `Create` beside
                // a check). The table holds `Create` for a record without a
                // check, so a check added later cannot break the field.
                else if (RecordFieldRefusal(
                             field.Name, $"the field `{field.Name}` of {kind} `{name}`", "field", $"C# {form} it emits as",
                             reserved, field.Location) is { } refusal)
                    yield return refusal;
            }
            // An inline case emits as a record of its own, whose payload
            // fields are its members.
            var cases = declaration switch
            {
                UnionDecl union => union.Variants,
                ErrorDecl error => error.Variants,
                _ => (IReadOnlyList<UnionVariant>)[],
            };
            foreach (var @case in cases)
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
            // A transition's parameter is a field of its `Command` record.
            var (typeParams, block) = TransitionsOf(declaration);
            if (block is null || !TransitionOwnership.GeneratesCommands(block, typeParams))
                continue;
            foreach (var entry in block.Entries)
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

    /// <summary>
    /// The refusal of a field of a positional record (TRULIC2169): a name the
    /// record declares cannot sit beside it, and a member of <c>object</c>
    /// (<see cref="CommonEmitter.ReservedObjectMembers"/>) is reserved. Null
    /// for any other name.
    /// </summary>
    private static Refusal? RecordFieldRefusal(
        string field, string subject, string noun, string record, IReadOnlyCollection<string> declared,
        SourceLocation at)
    {
        if (declared.Contains(field))
            return new Refusal(Rule.DeclaredMember, new Diagnostic(
                DiagnosticCodes.HostMemberName,
                $"{subject} has the name of a member `{field}` the {record} declares, and a type cannot hold "
                + $"both. Rename the {noun}.",
                DiagnosticSeverity.Error,
                at));
        if (CommonEmitter.ReservedObjectMembers.Contains(field))
            return new Refusal(Rule.ReservedMember, new Diagnostic(
                DiagnosticCodes.HostMemberName,
                $"{subject} has the name `{field}`, which is reserved: the {record} inherits `{field}` from "
                + $"`object`, and a field of that name would hide it from the host's code. Rename the {noun}.",
                DiagnosticSeverity.Error,
                at));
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

    /// <summary>The members a declaration's <c>transitions</c> block, or a
    /// block that governs it, adds to the type it emits as.</summary>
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

    private static Refusal SelfNamedField(FieldDecl field, string owner) =>
        new(Rule.SelfNamedField, new Diagnostic(
            DiagnosticCodes.HostMemberName,
            $"the field `{field.Name}` of {owner} has its owner's name, and on the host a member may not share "
            + "its type's name. Rename the field.",
            DiagnosticSeverity.Error,
            field.Location));
}
