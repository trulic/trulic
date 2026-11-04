using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// The run-time guard of a shape or an entity that has checks (§3.6). It is
/// fail-fast: the first check the fields fail decides, and its rejection is
/// what the caller sees.
/// <list type="bullet">
/// <item>The positional constructor validates: a field initializer runs the
/// guard over the constructor's arguments and throws
/// <c>RecordValidationException</c> carrying the typed rejection. Every
/// construction runs it: a Trulic record literal, an example, a host
/// <c>new</c> and System.Text.Json.</item>
/// <item><c>Create</c> returns the record, or the rejection of the first check
/// it fails.</item>
/// <item>A host C# <c>with</c> runs the copy constructor and no check; Trulic's
/// own <c>with</c> re-runs every check through <c>__Rechecked</c>.</item>
/// <item><c>ParseDraft</c> builds a draft through <c>__Unguarded</c>: a draft
/// may hold a value the checks refuse, which is what it is for.</item>
/// </list>
/// The accumulating <c>Parse</c> is unchanged, and the old accumulating
/// <c>Validate()</c> is gone.
/// </summary>
internal static class RecordGuardEmitter
{
    /// <summary>Emits the guard, <c>Create</c> and the helpers into the record
    /// body. Nothing for a record without checks.</summary>
    /// <param name="type">The record's C# type, with its type parameters.</param>
    /// <param name="createError">The C# type <c>Create</c> rejects with, as the
    /// record body spells it.</param>
    public static void Emit(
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

        CheckOwnerEmitter.Emit(sb, name, fields, checks);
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
                : $"\"{CommonEmitter.EscapeStringLiteral(failure.Message)}\"";
            var label = failure.Label is null
                ? "null"
                : $"\"{CommonEmitter.EscapeStringLiteral(failure.Label)}\"";
            var said = failure.Message is null
                ? string.Empty
                : ": " + CommonEmitter.EscapeStringLiteral(failure.Message);
            var rejection = TypeEmitter.NamedRejectionOf(check) is null
                ? "null"
                : TypeEmitter.RejectionValueOf(check, name);
            sb.AppendLine($"        if (!({CheckOwnerEmitter.Condition(check, clause, fields)}))");
            sb.AppendLine($"            throw new {EmittedTypeNames.RecordValidationException}(");
            sb.AppendLine($"                new {EmittedTypeNames.ValidationError}(\"{name}\", \"{CommonEmitter.EscapeStringLiteral(failure.Code)}\", {message}),");
            sb.AppendLine($"                \"{CommonEmitter.EscapeStringLiteral(failure.RejectionKind)}\", {label}, null,");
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
            sb.AppendLine($"        if (!({CheckOwnerEmitter.Condition(check, clause, fields)}))");
            sb.AppendLine($"            return {EmittedTypeNames.Result}.Error<{type}, {createError}>({TypeEmitter.AsCreateError(createError, CreateValueOf(check, name))});");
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
        // A record built in a function whose clause carries a rejection its
        // checks name lands there (#751): the guard's failure with such a
        // rejection leaves the function as its error. The arguments, and a
        // `with`'s fields, are evaluated before the guard runs, so a callee's
        // throw is never converted.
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
        sb.AppendLine("    /// <summary>Builds without the guard: a draft may hold a value the checks refuse.</summary>");
        sb.AppendLine("    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
        sb.AppendLine($"    public static {type} __Unguarded(global::System.Func<{type}> build)");
        sb.AppendLine("    {");
        sb.AppendLine("        __unguarded++;");
        sb.AppendLine("        try { return build(); }");
        sb.AppendLine("        finally { __unguarded--; }");
        sb.AppendLine("    }");
    }

    /// <summary>The value <c>Create</c> returns for a failed check: the
    /// rejection it names, its text, or, for a form whose owner nothing
    /// declares, the check's message (the form's own spelling without one).</summary>
    private static string CreateValueOf(CheckClause check, string name)
    {
        if (TypeEmitter.NamedRejectionOf(check) is not null)
            return TypeEmitter.RejectionValueOf(check, name);
        if (RejectionForms.Resolve(check.RejectsExpr) is not { } undeclared)
            return ExpressionEmitter.Emit(check.RejectsExpr);
        var text = AliasRejectionKinds.MessageOf(check) ?? $"{undeclared.Owner}.{undeclared.Variant}";
        return $"\"{CommonEmitter.EscapeStringLiteral(text)}\"";
    }

    /// <summary>
    /// The C# type <c>Create</c> rejects with, spelled in the record body,
    /// and the members (the <c>CreateRejection</c> union, when the checks name
    /// several owners) to emit beside the record's own rejections.
    /// </summary>
    public static (string CreateError, string Members) CreateErrorOf(
        string name, IReadOnlyList<CheckClause> checks, bool generic)
    {
        var members = new StringBuilder();
        var error = TypeEmitter.EmitCreateRejection(members, name, checks);
        // A generic record's own rejections live on its non-generic
        // companion, so the record body names them through it.
        if (generic && error is "Rejection" or "CreateRejection")
            error = $"{name}.{error}";
        return (error, members.ToString());
    }
}
