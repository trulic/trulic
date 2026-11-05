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
/// entity or inline case, passed check and failed C#; so did a shape's or an
/// entity's field named after a member of its record, and a case's payload
/// field named after a member its case's record declares or inherits from
/// <c>object</c> (<see cref="UnionEmitter.ReservedCaseFieldNames"/>). Each kind's table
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
    /// <param name="module">The module whose declarations are read.</param>
    /// <param name="governedUnions">The key (<see cref="TransitionOwnership.Key"/>)
    /// of every union a shape's or an entity's block governs, across the
    /// compilation: such a union with no payload is a status column.</param>
    public static IEnumerable<Diagnostic> Analyze(ModuleDecl module, IReadOnlyCollection<string> governedUnions)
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
                yield return new Diagnostic(
                    DiagnosticCodes.HostMemberName,
                    $"{kind} `{name}` emits as a C# {form} with a member `{name}` it declares or inherits, and inside "
                    + $"that type the member would hide the type's own name. Rename the {kind}.",
                    DiagnosticSeverity.Error,
                    declaration.Location);
            foreach (var field in fields ?? [])
            {
                if (string.Equals(field.Name, name, StringComparison.Ordinal))
                    yield return SelfNamedField(field, $"{kind} `{name}`");
                // A field is a member of the record too, so it may not take a
                // name the record declares or inherits (review N2: a field
                // `Create` beside a check). The table holds `Create` for a
                // record without a check, so a check added later cannot break
                // the field.
                else if (reserved.Contains(field.Name))
                    yield return new Diagnostic(
                        DiagnosticCodes.HostMemberName,
                        $"the field `{field.Name}` of {kind} `{name}` has the name of a member `{field.Name}` the C# "
                        + $"{form} it emits as declares or inherits, and a type cannot hold both. Rename the field.",
                        DiagnosticSeverity.Error,
                        field.Location);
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
                    else if (UnionEmitter.ReservedCaseFieldNames.Contains(field.Name))
                        yield return new Diagnostic(
                            DiagnosticCodes.HostMemberName,
                            $"the field `{field.Name}` of the case `{@case.Name}` of {kind} `{name}` has the name of a "
                            + $"member `{field.Name}` the C# record the case emits as declares or inherits, and a type "
                            + "cannot hold both. Rename the field.",
                            DiagnosticSeverity.Error,
                            field.Location);
                }
        }
    }

    /// <summary>The members a declaration's <c>transitions</c> block, or a
    /// block that governs it, adds to the type it emits as.</summary>
    private static List<string> GeneratedByTransitions(
        ModuleDecl module, AstNode declaration, IReadOnlyCollection<string> governedUnions)
    {
        var (typeParams, block) = declaration switch
        {
            ShapeDecl shape => (shape.TypeParams, shape.Transitions),
            EntityDecl entity => (entity.TypeParams, entity.Transitions),
            UnionDecl union => (union.TypeParams, union.Transitions),
            _ => ((IReadOnlyList<string>)[], null),
        };
        var generated = new List<string>();
        if (block is not null && TransitionOwnership.GeneratesCommands(block, typeParams))
            generated.AddRange(TransitionEmitter.ReservedCommandNames);
        if (declaration is UnionDecl status
            && TransitionOwnership.IsStatusColumn(status, governedUnions.Contains(TransitionOwnership.Key(module, status))))
            generated.AddRange(UnionEmitter.ReservedStatusColumnNames);
        return generated;
    }

    private static Diagnostic SelfNamedField(FieldDecl field, string owner) =>
        new(
            DiagnosticCodes.HostMemberName,
            $"the field `{field.Name}` of {owner} has its owner's name, and on the host a member may not share "
            + "its type's name. Rename the field.",
            DiagnosticSeverity.Error,
            field.Location);
}
