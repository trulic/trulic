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
/// entity or inline case, passed check and failed C#. Each kind's table
/// sits beside its emitter, and <c>HostMemberNameTests</c> compiles every name in it against
/// that emitter's output, so a member the emitter adds is a test failure
/// until its table holds it.
/// </summary>
internal static class HostMemberNameAnalyzer
{
    public static IEnumerable<Diagnostic> Analyze(ModuleDecl module)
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
            if (reserved.Contains(name))
                yield return new Diagnostic(
                    DiagnosticCodes.HostMemberName,
                    $"{kind} `{name}` emits as a C# {form} with a member `{name}` it declares or inherits, and inside "
                    + $"that type the member would hide the type's own name. Rename the {kind}.",
                    DiagnosticSeverity.Error,
                    declaration.Location);
            foreach (var field in fields ?? [])
                if (string.Equals(field.Name, name, StringComparison.Ordinal))
                    yield return SelfNamedField(field, $"{kind} `{name}`");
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
                    if (string.Equals(field.Name, @case.Name, StringComparison.Ordinal))
                        yield return SelfNamedField(field, $"the case `{@case.Name}` of {kind} `{name}`");
        }
    }

    private static Diagnostic SelfNamedField(FieldDecl field, string owner) =>
        new(
            DiagnosticCodes.HostMemberName,
            $"the field `{field.Name}` of {owner} has its owner's name, and on the host a member may not share "
            + "its type's name. Rename the field.",
            DiagnosticSeverity.Error,
            field.Location);
}
