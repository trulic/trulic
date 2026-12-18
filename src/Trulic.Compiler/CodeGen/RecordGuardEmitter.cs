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
        IReadOnlyList<BoundField> hostFields,
        string type,
        string createError,
        Func<BoundCheck, string?>? rejectionIdentity,
        bool governed = false,
        string? initTargetField = null,
        string? initStateExpr = null)
    {
        if (owner.Checks.Count == 0)
            return;

        var name = owner.Name;
        owner.WriteMembers(writer);
        var parameters = string.Join(", ", owner.Parameters.Select(f => $"{f.Type} {CSharpSpelling.EscapeCSharpIdentifier(f.Name)}"));
        var arguments = string.Join(", ", owner.Parameters.Select(f => CSharpSpelling.EscapeCSharpIdentifier(f.Name)));
        var own = string.Join(", ", owner.Parameters.Select(f => $"this.{f.Name}"));

        void CheckInputs()
        {
            foreach (var field in hostFields)
            {
                var argument = CSharpSpelling.EscapeCSharpIdentifier(field.Name);
                session.Expressions.WriteHostCheck(writer, field.Type.Type, argument, $"nameof({argument})");
            }
        }

        writer.WriteLine();
        using (writer.Block($"private static bool __Guard({parameters})"))
        {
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
        var accepts = "global::System.Func<object, bool> __accepts";
        var landed = $"catch ({EmittedTypeNames.RecordValidationException} __failed) when (__failed.Rejection is {{ }} __kind && __accepts(__kind))";
        var rethrow = $"throw new {EmittedTypeNames.LandingRejectionException}(__kind, __failed);";

        if (!governed)
        {
            writer.WriteLine("/// <summary>The record, or the rejection of the first check its fields fail.</summary>");
            using (writer.Block($"public static {result} Create({parameters})"))
            {
                CheckInputs();
                foreach (var check in owner.Checks)
                {
                    writer.WriteRenderedLine($"if (!({owner.Condition(check)}))");
                    using (writer.Indent())
                        writer.WriteRenderedLine($"return {EmittedTypeNames.Result}.Error<{type}, {createError}>({TypeEmitter.AsCreateError(createError, CreateValueOf(session, owner, check, name))});");
                }
                writer.WriteLine($"return {EmittedTypeNames.Result}.Ok<{type}, {createError}>(new {type}({arguments}));");
            }
            writer.WriteLine();

            var withParams = string.Join(", ", owner.Parameters.Select(f =>
                $"{EmittedTypeNames.FieldUpdate}<{f.Type}> {CSharpSpelling.EscapeCSharpIdentifier(f.Name)} = default"));
            var appliedArgs = string.Join(", ", owner.Parameters.Select(f =>
                $"{CSharpSpelling.EscapeCSharpIdentifier(f.Name)}.ApplyOr(this.{f.Name})"));
            writer.WriteLine("/// <summary>Returns a copy with the specified fields updated after all checks pass once (#1764).</summary>");
            writer.WriteLine($"public {result} With({withParams}) => Create({appliedArgs});");
            writer.WriteLine();

            writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
            using (writer.Block($"public static {type} __Checked({parameters})"))
            {
                writer.WriteLine($"__Guard({arguments});");
                writer.WriteLine($"return new {type}({arguments});");
            }
            writer.WriteLine();

            writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
            writer.WriteLine($"public {type} __WithChecked({withParams}) => __Checked({appliedArgs});");
            writer.WriteLine();

            var withLandedParams = withParams.Length == 0 ? accepts : $"{accepts}, {withParams}";
            var landArgs = arguments.Length == 0 ? "__accepts" : $"{appliedArgs}, __accepts";
            writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
            writer.WriteLine($"public {type} __WithLanded({withLandedParams}) => __Land({landArgs});");
            writer.WriteLine();

            writer.WriteLine("/// <summary>Builds the record where a function's clause carries a rejection its checks name.</summary>");
            writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
            using (writer.Block($"public static {type} __Land({(parameters.Length == 0 ? accepts : $"{parameters}, {accepts}")})"))
            {
                writer.WriteLine($"try {{ __Guard({arguments}); return new {type}({arguments}); }}");
                writer.WriteLine(landed);
                writer.WriteLine($"{{ {rethrow} }}");
            }
            writer.WriteLine();
        }
        else if (initTargetField is not null && initStateExpr is not null)
        {
            var nonTarget = owner.Parameters.Where(f => !string.Equals(f.Name, initTargetField, StringComparison.Ordinal)).ToList();
            var nonTargetParams = string.Join(", ", nonTarget.Select(f => $"{f.Type} {CSharpSpelling.EscapeCSharpIdentifier(f.Name)}"));
            var allArgsWithInit = string.Join(", ", owner.Parameters.Select(f =>
                string.Equals(f.Name, initTargetField, StringComparison.Ordinal)
                    ? initStateExpr
                    : CSharpSpelling.EscapeCSharpIdentifier(f.Name)));

            writer.WriteLine("/// <summary>Creates a new value in its declared initial state, or returns the first check rejection (#1765).</summary>");
            using (writer.Block($"public static {result} Create({nonTargetParams})"))
            {
                var targetParam = owner.Parameters.First(f => string.Equals(f.Name, initTargetField, StringComparison.Ordinal));
                writer.WriteLine($"{targetParam.Type} {CSharpSpelling.EscapeCSharpIdentifier(initTargetField)} = {initStateExpr};");
                CheckInputs();
                foreach (var check in owner.Checks)
                {
                    writer.WriteRenderedLine($"if (!({owner.Condition(check)}))");
                    using (writer.Indent())
                        writer.WriteRenderedLine($"return {EmittedTypeNames.Result}.Error<{type}, {createError}>({TypeEmitter.AsCreateError(createError, CreateValueOf(session, owner, check, name))});");
                }
                writer.WriteLine($"return {EmittedTypeNames.Result}.Ok<{type}, {createError}>(new {type}({arguments}));");
            }
            writer.WriteLine();

            writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
            using (writer.Block($"public static {type} __CreateInitialChecked({nonTargetParams})"))
            {
                writer.WriteLine($"__Guard({allArgsWithInit});");
                writer.WriteLine($"return new {type}({allArgsWithInit});");
            }
            writer.WriteLine();

            writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
            using (writer.Block($"public static {type} __LandInitial({(nonTargetParams.Length == 0 ? accepts : $"{nonTargetParams}, {accepts}")})"))
            {
                writer.WriteLine($"try {{ __Guard({allArgsWithInit}); return new {type}({allArgsWithInit}); }}");
                writer.WriteLine(landed);
                writer.WriteLine($"{{ {rethrow} }}");
            }
            writer.WriteLine();
        }

        writer.WriteLine("/// <summary>This value, after every check has run over it again.</summary>");
        writer.WriteLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
        using (writer.Block($"public {type} __Rechecked()"))
        {
            writer.WriteLine($"__Guard({own});");
            writer.WriteLine("return this;");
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
