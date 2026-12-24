using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Lowering;

/// <summary>Compile-time classification of <c>default(T)</c> for a constrained alias struct (#1760, #1560).</summary>
internal enum AliasDefaultClassification
{
    /// <summary>Every check along the alias chain accepts the default value (or the chain has no checks).</summary>
    Valid = 0,

    /// <summary>The default value is null or fails a check along the alias chain.</summary>
    Invalid = 1,

    /// <summary>The compiler could not decide whether the default value satisfies the alias checks.</summary>
    Unknown = 2,
}

/// <summary>Classifies the C# <c>default</c> value of a constrained alias without a solver, and answers the layout and
/// redaction facts <see cref="CodeGen.TypeEmitter"/> needs for #1577 and #1760.</summary>
internal static class AliasDefaultClassifier
{
    private static readonly ConditionalWeakTable<ModuleAnalysis, Dictionary<string, AliasDefaultClassification>> Cache = new();
    private static readonly ConditionalWeakTable<ModuleAnalysis, Lazy<CoreProgram>> FullPrograms = new();

    /// <summary>Classifies <c>default</c> for <paramref name="decl"/> in <paramref name="analysis"/>.</summary>
    internal static AliasDefaultClassification Classify(
        BoundTypeAliasDecl decl,
        ModuleAnalysis analysis,
        BoundModule? declaring = null)
    {
        var table = Cache.GetValue(analysis, static _ => new Dictionary<string, AliasDefaultClassification>(StringComparer.Ordinal));
        lock (table)
        {
            if (table.TryGetValue(decl.Name, out var cached))
                return cached;
        }

        var computed = Compute(decl, analysis, declaring, new HashSet<string>(StringComparer.Ordinal));
        lock (table)
            table[decl.Name] = computed;
        return computed;
    }

    /// <summary>True when any hop along <paramref name="type"/>'s alias chain declares a <c>check</c>.</summary>
    internal static bool ChainHasChecks(BoundType type, ModuleAnalysis analysis)
    {
        if (analysis.ResolveBaseType(type) is not { AliasHops: > 0 } resolved)
            return false;
        for (var i = 0; i < resolved.AliasHops; i++)
            if (analysis.DeclarationOf(resolved.AliasPath[i]) is { Kind: TypeDeclarationKind.Alias, HasChecks: true })
                return true;
        return false;
    }

    /// <summary>True when <paramref name="type"/> maps to a C# reference type (so <c>default</c> is <c>null</c>).</summary>
    internal static bool IsReferenceType(BoundType type, ModuleAnalysis analysis)
    {
        switch (type.Identity)
        {
            case BoundTypeIdentity.BuiltIn { Name: var name }:
                return string.Equals(name, "String", StringComparison.Ordinal);
            case BoundTypeIdentity.TypeParameter:
                return false;
            case BoundTypeIdentity.Case:
                return true;
            case BoundTypeIdentity.Declared:
                if (analysis.DeclarationOf(type) is not { } decl)
                    return false;
                return decl.Kind switch
                {
                    TypeDeclarationKind.Alias => false, // aliases are readonly record structs
                    TypeDeclarationKind.Enum => false,
                    TypeDeclarationKind.Union => decl.TypeCaseCount == 0, // type unions are structs; named unions are classes/records
                    TypeDeclarationKind.Shape or TypeDeclarationKind.Entity or TypeDeclarationKind.Error or TypeDeclarationKind.Trait => true,
                    _ => false,
                };
            default:
                return false;
        }
    }

    /// <summary>True when the alias's immediate C# base type is a reference type.</summary>
    internal static bool HasReferenceBase(BoundTypeAliasDecl decl, ModuleAnalysis analysis) =>
        decl.Base.Type is { } baseType && IsReferenceType(baseType, analysis);

    /// <summary>True when the alias's immediate base is another alias whose default is not proven valid.</summary>
    internal static bool ImmediateBaseNeedsGuard(BoundTypeAliasDecl decl, ModuleAnalysis analysis)
    {
        if (decl.Base.Type is not { Identity: BoundTypeIdentity.Declared } baseType)
            return false;
        if (analysis.DeclarationOf(baseType) is not { Kind: TypeDeclarationKind.Alias } baseDecl)
            return false;
        var baseAnalysis = analysis.InModule(baseDecl.Module);
        var boundBase = HirBinder.BindOver(baseDecl.Module, baseAnalysis)
            .DeclarationsOf<BoundTypeAliasDecl>()
            .FirstOrDefault(a => string.Equals(a.Name, baseDecl.Name, StringComparison.Ordinal));
        if (boundBase is null)
            return false;
        return Classify(boundBase, baseAnalysis) != AliasDefaultClassification.Valid;
    }

    /// <summary>When <paramref name="decl"/>'s immediate base (or an unchecked alias chain beneath it)
    /// terminates at a reference type before reaching any guarded alias hop, returns the <c>.Value</c>
    /// suffix needed to reach that reference base (e.g. <c>""</c> for <c>String</c>, <c>".Value"</c> for
    /// unchecked <c>type Text: String</c>), else <c>null</c>.</summary>
    internal static string? UncheckedNullBaseSuffix(BoundTypeAliasDecl decl, ModuleAnalysis analysis)
    {
        var cur = decl.Base.Type;
        var suffix = "";
        var hops = 0;
        while (cur is not null && hops++ < 64)
        {
            if (IsReferenceType(cur, analysis))
                return suffix;
            if (cur.Identity is BoundTypeIdentity.Declared
                && analysis.DeclarationOf(cur) is { Kind: TypeDeclarationKind.Alias } baseDecl
                && !ChainHasChecks(cur, analysis)
                && analysis.AliasBaseOf(baseDecl) is { } nextBase)
            {
                suffix += ".Value";
                cur = nextBase;
                continue;
            }
            break;
        }
        return null;
    }

    /// <summary>When <paramref name="decl"/>'s base (walking through unchecked alias hops) is a struct
    /// whose C# default or raw value can be structurally invalid (a type-union struct with null payload,
    /// or an enum value outside its declared members), returns a boolean C# predicate expression over
    /// <paramref name="valueExpr"/> that is true when the value is structurally invalid.</summary>
    internal static string? StructuralInvalidCondition(
        BoundTypeAliasDecl decl,
        ModuleAnalysis analysis,
        CodeGen.CodeGenSession session,
        string valueExpr)
    {
        var cur = decl.Base.Type;
        var suffix = "";
        var hops = 0;
        while (cur is not null && hops++ < 64)
        {
            if (cur.Identity is BoundTypeIdentity.Declared && analysis.DeclarationOf(cur) is { } baseDecl)
            {
                if (baseDecl.Kind == TypeDeclarationKind.Alias)
                {
                    if (!ChainHasChecks(cur, analysis) && analysis.AliasBaseOf(baseDecl) is { } nextBase)
                    {
                        suffix += ".Value";
                        cur = nextBase;
                        continue;
                    }
                    return null;
                }
                if (baseDecl.Kind == TypeDeclarationKind.Union && baseDecl.TypeCaseCount > 0)
                    return $"{valueExpr}{suffix}.Value is null";
                if (baseDecl.Kind == TypeDeclarationKind.Enum
                    && baseDecl.Declaration is Syntax.Views.EnumDeclarationSyntax enumSyntax)
                {
                    var enumType = session.Expressions.Spell(cur);
                    var members = enumSyntax.Members
                        .Select(m => m.Name)
                        .Where(n => !string.IsNullOrEmpty(n))
                        .Select(n => $"{enumType}.{Naming.CSharpSpelling.EscapeCSharpIdentifier(n!)}")
                        .ToList();
                    if (members.Count == 0)
                        return "true";
                    return $"!({valueExpr}{suffix} is {string.Join(" or ", members)})";
                }
            }
            break;
        }
        return null;
    }

    /// <summary>True when <paramref name="type"/> or a value it can hold carries one of <paramref name="redactingTags"/>:
    /// a type argument, the base of an alias, a field, a payload or a type case. The emitted C# and the evaluator both
    /// ask it, so an alias hides the same values in both. <paramref name="bind"/> gives the typed IR of a module, for a
    /// caller that holds it.</summary>
    internal static bool CarriesRedactedValue(
        BoundType type,
        ModuleAnalysis analysis,
        IReadOnlyCollection<string> redactingTags,
        Func<ParsedModule, BoundModule?>? bind = null)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        return Carries(type, analysis);

        bool Tagged(IEnumerable<BoundTag> tags) => tags.Any(tag => redactingTags.Contains(tag.Name));

        bool Carries(BoundType held, ModuleAnalysis scope)
        {
            if (held.TypeArguments.Any(argument => Carries(argument, scope)))
                return true;
            if (held.Identity is not BoundTypeIdentity.Declared declared
                || !visited.Add($"{declared.ModuleName}.{declared.Name}<{string.Join(",", held.TypeArguments.Select(a => a.Name.Head))}>")
                || scope.DeclarationOf(held) is not { } decl)
                return false;
            if (decl.Kind == TypeDeclarationKind.Alias)
                return scope.AliasBaseOf(decl) is { } aliasBase && Carries(aliasBase, scope);

            var declaring = scope.InModule(decl.Module);
            var module = bind?.Invoke(decl.Module) ?? HirBinder.BindOver(decl.Module, declaring);
            switch (decl.Kind)
            {
                case TypeDeclarationKind.Shape or TypeDeclarationKind.Entity:
                    return module.Declaration<BoundRecordDecl>(decl.Name) is { } record
                        && (Tagged(record.Tags) || record.Fields.Any(field => Tagged(field.Tags)
                            || (scope.MemberTypeOf(held, field.Name) ?? field.Type.Type) is { } type && Carries(type, declaring)));
                case TypeDeclarationKind.Union:
                    var cases = scope.VariantInjectionScope();
                    return decl.TypeCaseNames.Any(name => scope.CaseTypeOf(held, name, cases) is { } type && Carries(type, declaring))
                        || module.Declaration<BoundUnionDecl>(decl.Name) is { } union && Payloads(union.Variants);
                case TypeDeclarationKind.Error:
                    return module.Declaration<BoundErrorDecl>(decl.Name) is { } error && Payloads(error.Variants);
                default:
                    return false;
            }

            bool Payloads(IEnumerable<BoundVariant> variants) => variants.Any(variant => variant.Fields.Any(field => Tagged(field.Tags)
                || (scope.CaseFieldTypeIn(decl, variant.Name, field.Name) is { } written ? scope.Instantiated(written, held) : field.Type.Type)
                    is { } type && Carries(type, declaring)));
        }
    }

    private static AliasDefaultClassification Compute(
        BoundTypeAliasDecl decl,
        ModuleAnalysis analysis,
        BoundModule? declaring,
        HashSet<string> visiting)
    {
        var key = $"{analysis.Module.Name}.{decl.Name}";
        if (!visiting.Add(key))
            return AliasDefaultClassification.Unknown;

        try
        {
            if (analysis.BindTypeNamed(decl.Name, decl.Location) is not { } aliasType
                || analysis.ResolveBaseType(aliasType) is not { AliasHops: > 0 } resolved)
                return AliasDefaultClassification.Unknown;

            // Unconstrained alias chains have no checks to violate.
            if (!ChainHasChecks(aliasType, analysis))
                return AliasDefaultClassification.Valid;

            var rootBase = resolved.Base;
            // Any reference-type root base has default == null, which #1577 always rejects before predicates.
            if (IsReferenceType(rootBase, analysis))
                return AliasDefaultClassification.Invalid;

            // Type-union and Result structs have uninitialized/invalid default representations.
            if (rootBase.Identity is BoundTypeIdentity.Declared && analysis.DeclarationOf(rootBase) is { Kind: TypeDeclarationKind.Union, TypeCaseCount: > 0 })
                return AliasDefaultClassification.Invalid;
            if (rootBase.Identity is BoundTypeIdentity.BuiltIn { Name: "Result" })
                return AliasDefaultClassification.Invalid;

            // Try to build the exact C# default value in Core-IR's value representation.
            if (!TryDefaultValue(rootBase, analysis, out var defaultValue, out var knownInvalid))
                return knownInvalid ? AliasDefaultClassification.Invalid : AliasDefaultClassification.Unknown;

            // Fast path: CoreJudge (declared-types-only CoreProgram, cached per ModuleAnalysis).
            var judge = CoreJudge.For(analysis);
            var evalOutcome = EvaluateWithJudge(judge, decl, defaultValue, declaring);
            if (evalOutcome != AliasDefaultClassification.Unknown)
                return evalOutcome;

            // Fallback: evaluate with pure module functions included (externs and budget overruns still refuse -> Unknown).
            return EvaluateWithFullProgram(decl, analysis, defaultValue);
        }
        finally
        {
            visiting.Remove(key);
        }
    }

    private static AliasDefaultClassification EvaluateWithJudge(
        CoreJudge judge, BoundTypeAliasDecl decl, object? defaultValue, BoundModule? declaring)
    {
        try
        {
            var judgement = judge.Alias(decl, defaultValue, declaring);
            if (judgement is null)
                return AliasDefaultClassification.Unknown;
            return judgement.Failed is null
                ? AliasDefaultClassification.Valid
                : AliasDefaultClassification.Invalid;
        }
        catch (Exception ex) when (IsDeterministicDefect(ex))
        {
            return AliasDefaultClassification.Invalid;
        }
    }

    private static AliasDefaultClassification EvaluateWithFullProgram(
        BoundTypeAliasDecl decl, ModuleAnalysis analysis, object? defaultValue)
    {
        try
        {
            var program = FullPrograms.GetValue(analysis, static anchor => new Lazy<CoreProgram>(() =>
            {
                var modules = new List<ParsedModule> { anchor.Module };
                foreach (var other in anchor.BuiltOver)
                    if (!ReferenceEquals(other, anchor.Module)
                        && !string.Equals(other.Name, anchor.Module.Name, StringComparison.Ordinal))
                        modules.Add(other);
                var bound = modules.Select(m => HirBinder.BindOver(m, anchor.InModule(m))).ToList();
                return CoreProgram.Build(bound);
            })).Value;

            var interpreter = new CoreInterpreter(program, new CoreEvaluationBudget(maxSteps: 10_000, maxCallDepth: 64), CoreBranchSites.None());
            var programModule = program.Module(analysis.Module.Name);
            if (programModule is null)
                return AliasDefaultClassification.Unknown;

            var aliasType = CoreJudge.TypeOf(decl, programModule.Core.Source);
            var at = new CoreLiteral(CoreOrigin.Of(decl), null, LiteralKind.Integer, "0");
            var failed = interpreter.FirstFailedAliasCheck(aliasType, defaultValue, programModule, at);
            return failed is null
                ? AliasDefaultClassification.Valid
                : AliasDefaultClassification.Invalid;
        }
        catch (CoreEvaluationRefusal)
        {
            return AliasDefaultClassification.Unknown;
        }
        catch (Exception ex) when (IsDeterministicDefect(ex))
        {
            return AliasDefaultClassification.Invalid;
        }
    }

    private static bool IsDeterministicDefect(Exception ex) =>
        ex is DivideByZeroException or OverflowException or IndexOutOfRangeException or ArgumentOutOfRangeException;

    private static bool TryDefaultValue(BoundType rootBase, ModuleAnalysis analysis, out object? value, out bool knownInvalid)
    {
        knownInvalid = false;
        value = null;
        switch (rootBase.Identity)
        {
            case BoundTypeIdentity.BuiltIn { Name: var name }:
                switch (name)
                {
                    case "Integer":
                        value = 0L;
                        return true;
                    case "Decimal":
                        value = 0m;
                        return true;
                    case "Rational":
                        value = default(Rational);
                        return true;
                    case "Boolean":
                        value = false;
                        return true;
                    case "Duration":
                        value = TimeSpan.Zero;
                        return true;
                    case "CalendarDuration":
                        value = default(CalendarDuration);
                        return true;
                    case "Uuid":
                        value = Guid.Empty;
                        return true;
                    case "Instant":
                        value = default(DateTimeOffset);
                        return true;
                    case "LocalDateTime":
                        value = default(DateTime);
                        return true;
                    case "Bytes":
                        value = TrulicBytes.Empty;
                        return true;
                    case "Option":
                        value = Option.None<object?>();
                        return true;
                    case "List":
                        value = TrulicList.Empty<object?>();
                        return true;
                    case "Map":
                        value = TrulicMap.Empty<object, object?>();
                        return true;
                    default:
                        // Date, Time, or other host-only value types -> Unknown (checked at runtime without solver).
                        return false;
                }
            case BoundTypeIdentity.Declared declared when analysis.DeclarationOf(rootBase) is { Kind: TypeDeclarationKind.Enum } enumDecl:
            {
                var boundModule = HirBinder.BindOver(enumDecl.Module, analysis.InModule(enumDecl.Module));
                var boundEnum = boundModule.DeclarationsOf<BoundEnumDecl>()
                    .FirstOrDefault(e => string.Equals(e.Name, enumDecl.Name, StringComparison.Ordinal));
                if (boundEnum is null)
                    return false;
                var zeroMember = boundEnum.Members.FirstOrDefault(m => m.Value == 0);
                if (zeroMember is null)
                {
                    // (Enum)0 does not match any declared enum member.
                    knownInvalid = true;
                    return false;
                }
                value = new EvaluatedEnum(
                    $"{declared.ModuleName}.{declared.Name}",
                    boundEnum.Name,
                    $"{declared.ModuleName}.{boundEnum.Name}",
                    zeroMember.Name,
                    zeroMember.Value,
                    zeroMember.Alias ?? zeroMember.Name);
                return true;
            }
            default:
                return false;
        }
    }
}
