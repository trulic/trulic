using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes the members that guard a shape or an entity with checks: the validating constructor, <c>Create</c>,
/// the re-check that <c>with</c> runs, and the landings a function's clause takes a rejection from. Each check comes from
/// the record's core IR through its <see cref="CheckOwnerEmitter"/>.</summary>
internal static class RecordGuardEmitter
{
    public static void Write(
        CodeGenSession session,
        IndentedCodeWriter writer,
        CheckOwnerEmitter owner,
        string type,
        string createError,
        Func<BoundCheck, string?>? rejectionIdentity)
    {
        if (owner.Checks.Count == 0)
            return;

        var name = owner.Name;
        owner.WriteMembers(writer);
        var parameters = string.Join(", ", owner.Parameters.Select(f => $"{f.Type} {f.Name}"));
        var arguments = string.Join(", ", owner.Parameters.Select(f => f.Name));
        var own = string.Join(", ", owner.Parameters.Select(f => $"this.{f.Name}"));

        writer.WriteLine();
        writer.WriteLine("// The validating constructor (§3.6): the first check the arguments fail throws.");
        writer.WriteLine($"private readonly bool __guarded = __Guard({arguments});");
        writer.WriteLine();
        writer.WriteLine("[global::System.ThreadStatic] private static int __unguarded;");
        writer.WriteLine();
        using (writer.Block($"private static bool __Guard({parameters})"))
        {
            writer.WriteLine("if (__unguarded > 0) return true;");
            foreach (var check in owner.Checks)
            {
                var failure = check.Declared.Failure(
                    name, subjectType: null, allowInference: true, rejectionIdentity is null ? null : _ => rejectionIdentity(check.Declared));
                var message = failure.Message is null
                    ? "null"
                    : $"\"{CSharpSpelling.EscapeStringLiteral(failure.Message)}\"";
                var label = failure.Label is null
                    ? "null"
                    : $"\"{CSharpSpelling.EscapeStringLiteral(failure.Label)}\"";
                var said = failure.Message is null
                    ? string.Empty
                    : ": " + CSharpSpelling.EscapeStringLiteral(failure.Message);
                var rejection = TypeEmitter.NamedRejectionOf(session, check.Declared) is null
                    ? "null"
                    : TypeEmitter.RejectionValueOf(session, owner, check, name);
                writer.WriteRenderedLine($"if (!({owner.Condition(check)}))");
                using (writer.Indent())
                {
                    writer.WriteLine($"throw new {EmittedTypeNames.RecordValidationException}(");
                    using (writer.Indent())
                    {
                        writer.WriteLine($"new {EmittedTypeNames.ValidationError}(\"{name}\", \"{CSharpSpelling.EscapeStringLiteral(failure.Code)}\", {message}),");
                        writer.WriteLine($"\"{CSharpSpelling.EscapeStringLiteral(failure.RejectionKind)}\", {label}, null,");
                        writer.WriteLine($"\"Not a valid {name}{said}\",");
                        writer.WriteRenderedLine($"rejection: {rejection});");
                    }
                }
            }
            writer.WriteLine("return true;");
        }
        writer.WriteLine();

        var result = $"{EmittedTypeNames.Result}<{type}, {createError}>";
        writer.WriteLine("/// <summary>The record, or the rejection of the first check its fields fail.</summary>");
        using (writer.Block($"public static {result} Create({parameters})"))
        {
            foreach (var check in owner.Checks)
            {
                writer.WriteRenderedLine($"if (!({owner.Condition(check)}))");
                using (writer.Indent())
                    writer.WriteRenderedLine($"return {EmittedTypeNames.Result}.Error<{type}, {createError}>({TypeEmitter.AsCreateError(createError, CreateValueOf(session, owner, check, name))});");
            }
            writer.WriteLine("__unguarded++;");
            writer.WriteLine($"try {{ return {EmittedTypeNames.Result}.Ok<{type}, {createError}>(new {type}({arguments})); }}");
            writer.WriteLine("finally { __unguarded--; }");
        }
        writer.WriteLine();

        writer.WriteLine("/// <summary>This value, after every check has run over it again: Trulic's");
        writer.WriteLine("/// <c>with</c> re-runs them (§3.6), and the first that fails throws.</summary>");
        writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
        using (writer.Block($"public {type} __Rechecked()"))
        {
            writer.WriteLine($"__Guard({own});");
            writer.WriteLine("return this;");
        }
        writer.WriteLine();
        var accepts = "global::System.Func<object, bool> __accepts";
        var landed = $"catch ({EmittedTypeNames.RecordValidationException} __failed) when (__failed.Rejection is {{ }} __kind && __accepts(__kind))";
        var rethrow = $"throw new {EmittedTypeNames.LandingRejectionException}(__kind, __failed);";
        writer.WriteLine("/// <summary>Builds the record where a function's clause carries a rejection its checks name.</summary>");
        writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
        using (writer.Block($"public static {type} __Land({(parameters.Length == 0 ? accepts : $"{parameters}, {accepts}")})"))
        {
            writer.WriteLine($"try {{ return new {type}({arguments}); }}");
            writer.WriteLine(landed);
            writer.WriteLine($"{{ {rethrow} }}");
        }
        writer.WriteLine();
        writer.WriteLine("/// <summary>This value after every check, where a function's clause carries a rejection they name.</summary>");
        writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
        using (writer.Block($"public {type} __Landed({accepts})"))
        {
            writer.WriteLine($"try {{ __Guard({own}); return this; }}");
            writer.WriteLine(landed);
            writer.WriteLine($"{{ {rethrow} }}");
        }
        writer.WriteLine();
        using (writer.Block($"private static {type} __Unguarded(global::System.Func<{type}> build)"))
        {
            writer.WriteLine("__unguarded++;");
            writer.WriteLine("try { return build(); }");
            writer.WriteLine("finally { __unguarded--; }");
        }
    }

    private static string CreateValueOf(CodeGenSession session, CheckOwnerEmitter owner, OwnedCheck owned, string name)
    {
        var check = owned.Declared;
        if (TypeEmitter.NamedRejectionOf(session, check) is not null)
            return TypeEmitter.RejectionValueOf(session, owner, owned, name);
        if (check.RejectionForm is not { } undeclared)
            return owner.Rejection(owned);
        var text = check.Message ?? $"{undeclared.Owner}.{undeclared.Variant}";
        return $"\"{CSharpSpelling.EscapeStringLiteral(text)}\"";
    }

    public static (string CreateError, string Members) CreateErrorOf(
        CodeGenSession session, string name, IReadOnlyList<BoundCheck> checks, bool generic)
    {
        var members = new IndentedCodeWriter(level: 1);
        var error = TypeEmitter.WriteCreateRejection(session, members, name, checks);
        if (generic && error is "Rejection" or "CreateRejection")
            error = $"{name}.{error}";
        return (error, members.ToString());
    }
}
