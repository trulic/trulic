using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

internal static class RecordGuardEmitter
{
    public static void Emit(
        CodeGenSession session,
        StringBuilder sb,
        string name,
        string type,
        IReadOnlyList<(string Name, string Type)> fields,
        IReadOnlyList<CheckClause> checks,
        string createError,
        TypeRef? declaredType,
        Func<AstNode, string?>? rejectionIdentity)
    {
        if (checks.Count == 0)
            return;

        CheckOwnerEmitter.Emit(session, sb, name, fields, checks);
        var parameters = string.Join(", ", fields.Select(f => $"{f.Type} {f.Name}"));
        var arguments = string.Join(", ", fields.Select(f => f.Name));
        var own = string.Join(", ", fields.Select(f => $"this.{f.Name}"));

        sb.AppendLine();
        sb.AppendLine("    // The validating constructor (§3.6): the first check the arguments fail throws.");
        sb.AppendLine($"    private readonly bool __guarded = __Guard({arguments});");
        sb.AppendLine();
        sb.AppendLine("    [global::System.ThreadStatic] private static int __unguarded;");
        sb.AppendLine();
        sb.AppendLine($"    private static bool __Guard({parameters})");
        sb.AppendLine("    {");
        sb.AppendLine("        if (__unguarded > 0) return true;");
        for (var clause = 0; clause < checks.Count; clause++)
        {
            var check = checks[clause];
            var failure = CheckFailureDescriptor.Of(check, name, declaredType, allowInference: true, rejectionIdentity);
            var message = failure.Message is null
                ? "null"
                : $"\"{CSharpSpelling.EscapeStringLiteral(failure.Message)}\"";
            var label = failure.Label is null
                ? "null"
                : $"\"{CSharpSpelling.EscapeStringLiteral(failure.Label)}\"";
            var said = failure.Message is null
                ? string.Empty
                : ": " + CSharpSpelling.EscapeStringLiteral(failure.Message);
            var rejection = TypeEmitter.NamedRejectionOf(session, check) is null
                ? "null"
                : TypeEmitter.RejectionValueOf(session, check, name);
            sb.AppendLine($"        if (!({CheckOwnerEmitter.Condition(session, check, clause, fields)}))");
            sb.AppendLine($"            throw new {EmittedTypeNames.RecordValidationException}(");
            sb.AppendLine($"                new {EmittedTypeNames.ValidationError}(\"{name}\", \"{CSharpSpelling.EscapeStringLiteral(failure.Code)}\", {message}),");
            sb.AppendLine($"                \"{CSharpSpelling.EscapeStringLiteral(failure.RejectionKind)}\", {label}, null,");
            sb.AppendLine($"                \"Not a valid {name}{said}\",");
            sb.AppendLine($"                rejection: {rejection});");
        }
        sb.AppendLine("        return true;");
        sb.AppendLine("    }");
        sb.AppendLine();

        var result = $"{EmittedTypeNames.Result}<{type}, {createError}>";
        sb.AppendLine($"    /// <summary>The record, or the rejection of the first check its fields fail.</summary>");
        sb.AppendLine($"    public static {result} Create({parameters})");
        sb.AppendLine("    {");
        for (var clause = 0; clause < checks.Count; clause++)
        {
            var check = checks[clause];
            sb.AppendLine($"        if (!({CheckOwnerEmitter.Condition(session, check, clause, fields)}))");
            sb.AppendLine($"            return {EmittedTypeNames.Result}.Error<{type}, {createError}>({TypeEmitter.AsCreateError(createError, CreateValueOf(session, check, name))});");
        }
        sb.AppendLine("        __unguarded++;");
        sb.AppendLine($"        try {{ return {EmittedTypeNames.Result}.Ok<{type}, {createError}>(new {type}({arguments})); }}");
        sb.AppendLine("        finally { __unguarded--; }");
        sb.AppendLine("    }");
        sb.AppendLine();

        sb.AppendLine("    /// <summary>This value, after every check has run over it again: Trulic's");
        sb.AppendLine("    /// <c>with</c> re-runs them (§3.6), and the first that fails throws.</summary>");
        sb.AppendLine("    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
        sb.AppendLine($"    public {type} __Rechecked()");
        sb.AppendLine("    {");
        sb.AppendLine($"        __Guard({own});");
        sb.AppendLine("        return this;");
        sb.AppendLine("    }");
        sb.AppendLine();
        var accepts = $"global::System.Func<object, bool> __accepts";
        var landed = $"catch ({EmittedTypeNames.RecordValidationException} __failed) when (__failed.Rejection is {{ }} __kind && __accepts(__kind))";
        var rethrow = $"throw new {EmittedTypeNames.LandingRejectionException}(__kind, __failed);";
        sb.AppendLine("    /// <summary>Builds the record where a function's clause carries a rejection its checks name.</summary>");
        sb.AppendLine("    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
        sb.AppendLine($"    public static {type} __Land({(parameters.Length == 0 ? accepts : $"{parameters}, {accepts}")})");
        sb.AppendLine("    {");
        sb.AppendLine($"        try {{ return new {type}({arguments}); }}");
        sb.AppendLine($"        {landed}");
        sb.AppendLine($"        {{ {rethrow} }}");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    /// <summary>This value after every check, where a function's clause carries a rejection they name.</summary>");
        sb.AppendLine("    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
        sb.AppendLine($"    public {type} __Landed({accepts})");
        sb.AppendLine("    {");
        sb.AppendLine($"        try {{ __Guard({own}); return this; }}");
        sb.AppendLine($"        {landed}");
        sb.AppendLine($"        {{ {rethrow} }}");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine($"    private static {type} __Unguarded(global::System.Func<{type}> build)");
        sb.AppendLine("    {");
        sb.AppendLine("        __unguarded++;");
        sb.AppendLine("        try { return build(); }");
        sb.AppendLine("        finally { __unguarded--; }");
        sb.AppendLine("    }");
    }

    private static string CreateValueOf(CodeGenSession session, CheckClause check, string name)
    {
        if (TypeEmitter.NamedRejectionOf(session, check) is not null)
            return TypeEmitter.RejectionValueOf(session, check, name);
        if (RejectionForms.Resolve(check.RejectsExpr) is not { } undeclared)
            return session.Expressions.Emit(check.RejectsExpr);
        var text = AliasRejectionKinds.MessageOf(check) ?? $"{undeclared.Owner}.{undeclared.Variant}";
        return $"\"{CSharpSpelling.EscapeStringLiteral(text)}\"";
    }

    public static (string CreateError, string Members) CreateErrorOf(
        CodeGenSession session, string name, IReadOnlyList<CheckClause> checks, bool generic)
    {
        var members = new StringBuilder();
        var error = TypeEmitter.EmitCreateRejection(session, members, name, checks);
        if (generic && error is "Rejection" or "CreateRejection")
            error = $"{name}.{error}";
        return (error, members.ToString());
    }
}
