using System.Collections;
using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Naming;
using Trulic.Runtime;
using Trulic.Runtime.Internal;
using Trulic.Runtime.Internal.Verification;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification.Smt;

/// <summary>Crosses the emitted signature independently of the evaluator's argument conversion.</summary>
internal static class EngineValues
{
    internal static object Argument(Type type, object sample)
    {
        if (sample is BigInteger integer) sample = (long)integer;
        if (type.IsInstanceOfType(sample)) return sample;
        if (sample is IReadOnlyList<object> list && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(TrulicList<>))
        {
            var element = type.GenericTypeArguments[0];
            var items = Array.CreateInstance(element, list.Count);
            for (var i = 0; i < list.Count; i++) items.SetValue(Argument(element, list[i]), i);
            return typeof(TrulicList).GetMethod(nameof(TrulicList.Of))!.MakeGenericMethod(element).Invoke(null, [items])!;
        }
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Static;
        if (sample is Option<object?> option && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Option<>))
        {
            var held = type.GenericTypeArguments[0];
            var name = option.IsSome ? nameof(Option.Some) : nameof(Option.None);
            return typeof(Option).GetMethod(name)!.MakeGenericMethod(held)
                .Invoke(null, option.IsSome ? [Argument(held, option.Value!)] : [])!;
        }
        if (sample is MapValue map && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(TrulicMap<,>))
        {
            var arguments = type.GenericTypeArguments;
            var pair = typeof(ValueTuple<,>).MakeGenericType(arguments);
            var entries = Array.CreateInstance(pair, map.Entries.Count);
            for (var i = 0; i < map.Entries.Count; i++)
                entries.SetValue(Activator.CreateInstance(pair, Argument(arguments[0], map.Entries[i].Key),
                    Argument(arguments[1], map.Entries[i].Value!)), i);
            return typeof(TrulicMap).GetMethod(nameof(TrulicMap.Of))!.MakeGenericMethod(arguments).Invoke(null, [entries])!;
        }
        if (WrapperOf(type) is { } wrapper)
            return wrapper.Invoke([Argument(wrapper.GetParameters()[0].ParameterType, sample)]);
        var constructor = type.GetConstructors() is [var single] ? single : null;
        if (sample is VariantValue variant)
        {
            if (type.IsEnum) return Enum.Parse(type, variant.Variant);
            if (type.GetField(variant.Variant, flags)?.GetValue(null) is { } member) return member;
            var factory = type.GetMethod(variant.Variant, flags) ?? type.GetMethod("__VerifyCase_" + variant.Variant, flags);
            var payload = variant.Payload ?? [];
            if (factory is not null) return Construct(factory, payload.Count, (_, i) => payload[i]);
            if (IsTypeUnion(type) && payload.Count == 1 && TypeCaseOf(type, variant.Variant) is { } @case)
                return @case.Invoke([Argument(@case.GetParameters()[0].ParameterType, payload[0])]);
        }
        if (sample is RecordValue record && record.TypeName == Name(type))
        {
            MethodBase? factory = (MethodBase?)constructor ?? type.GetMethod("__VerifyNew", flags) ?? type.GetMethod("__Checked", flags);
            if (factory is not null)
                return Construct(factory, record.Fields.Count, (name, _) => record.Fields.TryGetValue(name, out var item)
                    ? item : throw new CoreEvaluationRefusal("missing record field"));
        }
        throw new CoreEvaluationRefusal("unsupported emitted parameter");
    }

    /// <summary>The constructor of an emitted alias, which wraps one value.</summary>
    internal static ConstructorInfo? WrapperOf(Type type) => type.IsValueType && !IsTypeUnion(type)
        && type.GetConstructors() is [var only] && only.GetParameters() is [var held] && held.ParameterType != type ? only : null;

    // An emitted union with type cases is a struct that names its case. Each public constructor takes one type case.
    private static bool IsTypeUnion(Type type) => type.IsValueType && type.GetProperty("Case")?.PropertyType == typeof(string)
        && type.GetProperty("Value")?.PropertyType == typeof(object);

    private static ConstructorInfo? TypeCaseOf(Type type, string name) =>
        type.GetConstructors().FirstOrDefault(each => each.GetParameters().Length == 1
            && Equals(Read(each.Invoke([null]), "Case"), name));

    private static object Construct(MethodBase factory, int count, Func<string, int, object> field)
    {
        var parameters = factory.GetParameters();
        var token = parameters.Length > 0 && parameters[0].ParameterType == typeof(VerificationToken);
        var start = token ? 1 : 0;
        if (count != parameters.Length - start) throw new CoreEvaluationRefusal("unsupported constructor");
        var args = new object[parameters.Length];
        if (token) args[0] = VerificationContext.RequireToken();
        for (var i = start; i < parameters.Length; i++)
            args[i] = Argument(parameters[i].ParameterType, field(parameters[i].Name!, i - start));
        return factory is ConstructorInfo ctor ? ctor.Invoke(args) : factory.Invoke(null, args)!;
    }

    private static readonly ConditionalWeakTable<Type, string> DeclarationNameCache = new();
    private static readonly ConditionalWeakTable<Type, ConcurrentDictionary<string, Func<object, object?>?>> PropertyGetterCache = new();

    private static string Name(Type type) => type.IsGenericType ? type.Name.Split('`')[0] : type.Name;

    private static string Declaration(Type type) =>
        DeclarationNameCache.GetValue(type, static t =>
            t.DeclaringType is { } outer ? Declaration(outer) + "+" + Name(t)
                : t.Namespace is { } ns ? ns + "." + Name(t) : Name(t));

    // The evaluator erases generic arguments. Empty containers give no element from which to recover them.
    internal static bool Matches(BoundType type, Type emitted, ModuleAnalysis analysis, TrulicProjectConfig? config)
    {
        if (type.TypeArguments.Count != emitted.GenericTypeArguments.Length) return false;
        var definition = emitted.IsGenericType ? emitted.GetGenericTypeDefinition() : emitted;
        var same = type.Identity switch
        {
            BoundTypeIdentity.Declared declared => Declaration(definition) ==
                EmitNamespaceResolver.Resolve(declared.ModuleName, false, config) + "." +
                (analysis.DeclarationOf(type)?.Kind == TypeDeclarationKind.Trait
                    ? EmittedTypeNames.ForTrait(declared.Name) : declared.Name),
            BoundTypeIdentity.BuiltIn builtin => builtin.Name switch
            {
                "List" => definition == typeof(TrulicList<>),
                "Set" => definition == typeof(TrulicSet<>),
                "Map" => definition == typeof(TrulicMap<,>),
                "Option" => definition == typeof(Option<>),
                "Result" => definition == typeof(Result<,>),
                MapEntry.TypeName => definition == typeof(KeyValuePair<,>),
                "ExternFault" => definition == typeof(ExternFault),
                _ => HostTypeMapping.MapType(builtin.Name) switch
                {
                    "long" => definition == typeof(long),
                    "bool" => definition == typeof(bool),
                    "decimal" => definition == typeof(decimal),
                    "string" => definition == typeof(string),
                    var name => name == "global::" + definition.FullName,
                },
            },
            _ => throw new CoreEvaluationRefusal("unsupported generic argument"),
        };
        return same && type.TypeArguments.Zip(emitted.GenericTypeArguments).All(pair => Matches(pair.First, pair.Second, analysis, config));
    }

    internal static object? Read(object value, string name)
    {
        var type = value.GetType();
        var getters = PropertyGetterCache.GetValue(type, static _ => new(StringComparer.Ordinal));
        var getter = getters.GetOrAdd(name, static (propertyName, owner) =>
        {
            var prop = owner.GetProperty(propertyName);
            if (prop is null) return null;
            var param = Expression.Parameter(typeof(object), "v");
            var access = Expression.Property(Expression.Convert(param, owner), prop);
            var body = access.Type == typeof(object) ? (Expression)access : Expression.Convert(access, typeof(object));
            return Expression.Lambda<Func<object, object?>>(body, param).Compile();
        }, type);
        if (getter is null)
            throw new CoreEvaluationRefusal("unsupported emitted value");
        return getter(value);
    }

    // Entity equality can ignore fields. Rendered numbers can lose scale, and a call can return a nested result.
    internal static bool Equal(object? evaluated, object? emitted)
    {
        if (evaluated is null || emitted is null) return evaluated is null && emitted is null;
        if (evaluated is long lv) return emitted is long rv && lv == rv;
        if (evaluated is bool bv) return emitted is bool rbv && bv == rbv;
        if (evaluated is string sv) return emitted is string rsv && string.Equals(sv, rsv, StringComparison.Ordinal);
        if (evaluated is decimal number)
        {
            if (emitted is not decimal other) return false;
            Span<int> ba = stackalloc int[4];
            Span<int> bb = stackalloc int[4];
            decimal.GetBits(number, ba);
            decimal.GetBits(other, bb);
            return ba[0] == bb[0] && ba[1] == bb[1] && ba[2] == bb[2] && ba[3] == bb[3];
        }
        if (emitted is Exception && evaluated is not Exception) return false;
        var generic = emitted.GetType().IsGenericType ? emitted.GetType().GetGenericTypeDefinition() : null;
        switch (evaluated)
        {
            case Result<object?, object?> result:
                return generic == typeof(Result<,>) && Equals(Read(emitted, "IsOk"), result.IsOk) && (result.IsOk
                    ? Equal(result.Value, Read(emitted, "Value")) : Equal(result.Error, Read(emitted, "Error")));
            case EvaluatedTransitionRejection transition:
                return Equals(Read(emitted, "IsNotAllowed"), transition.IsNotAllowed)
                    && (transition.IsNotAllowed
                        ? Equal(transition.State, Read(emitted, "State")) && Equals(transition.Command, Read(emitted, "Command"))
                        : Equal(transition.RejectedError, Read(emitted, "RejectedError")));
            case DomainOutcome<object?> outcome:
                return generic == typeof(DomainOutcome<>) && Equal(outcome.Result, Read(emitted, "Result"))
                    && Read(emitted, "Intents") is IEnumerable events && Sequence(outcome.Intents, events.Cast<object?>());
            case Option<object?> option:
                return generic == typeof(Option<>) && Equals(Read(emitted, "IsSome"), option.IsSome)
                    && (!option.IsSome || Equal(option.Value, Read(emitted, "Value")));
            case EvaluatedRejectionUnion rejection:
                return emitted is IRejectionUnion union && Equal(rejection.Kind, union.Kind);
            case EvaluatedTypeUnion unionValue:
                return unionValue.HostTypeFullName == Declaration(emitted.GetType())
                    && Equals(unionValue.CaseTag, Read(emitted, "Case")) && Equal(unionValue.Value, Read(emitted, "Value"));
            case EvaluatedAlias alias:
                return alias.HostTypeFullName == Declaration(emitted.GetType()) && Equal(alias.Value, Read(emitted, "Value"));
            case EvaluatedRecord record:
                return record.HostTypeFullName == Declaration(emitted.GetType())
                    && record.FieldNames.Select((name, i) => Equal(record.Values[i], Read(emitted, name))).All(same => same);
            case EvaluatedEnum member:
                return emitted is Enum e && member.HostTypeFullName == Declaration(e.GetType())
                    && e.ToString() == member.Member && Convert.ToInt64(e, System.Globalization.CultureInfo.InvariantCulture) == member.Value;
            case EvaluatedCase variant:
                return emitted is IDeclaredVariant otherCase && variant.HostTypeFullName == Declaration(emitted.GetType())
                    && variant.FieldNames.SequenceEqual(otherCase.Payload.Select(pair => pair.Key))
                    && Sequence(variant.Values, otherCase.Payload.Select(pair => pair.Value));
            case EvaluatedInlineRejection inline:
                return inline.HostTypeFullName == Declaration(emitted.GetType());
            case AliasValidationException aliasFailure:
                return emitted is AliasValidationException otherAlias && aliasFailure.Error == otherAlias.Error
                    && aliasFailure.CheckLabel == otherAlias.CheckLabel && aliasFailure.RejectionKind == otherAlias.RejectionKind
                    && Equal(aliasFailure.Rejection, otherAlias.Rejection);
            case RecordValidationException recordFailure:
                return emitted is RecordValidationException otherRecord && recordFailure.Error == otherRecord.Error
                    && recordFailure.CheckLabel == otherRecord.CheckLabel && recordFailure.RejectionKind == otherRecord.RejectionKind
                    && Equal(recordFailure.Rejection, otherRecord.Rejection);
            case LandingRejectionException landing:
                return emitted is LandingRejectionException otherLanding && Equal(landing.Kind, otherLanding.Kind);
            case Exception fault:
                return emitted is Exception otherFault && (DefectOf(fault) is { } kind
                    ? DefectOf(otherFault) == kind : DefectOf(otherFault) is null && fault.GetType() == otherFault.GetType());
            case DateTimeOffset instant:
                return emitted is DateTimeOffset otherInstant && instant.EqualsExact(otherInstant);
            case string or long or bool or Rational or Guid or DateTime or TimeSpan or CalendarDuration
                or DateOnly or TimeOnly or TrulicBytes or Zone or Collation:
            case not null when CoreInterpreter.BuiltInCaseOf(evaluated) is not null:
                return evaluated.Equals(emitted);
            case KeyValuePair<object, object?> entry:
                return generic == typeof(KeyValuePair<,>) && Equal(entry.Key, Read(emitted, "Key"))
                    && Equal(entry.Value, Read(emitted, "Value"));
            case IEnumerable items:
                return emitted is IEnumerable others && items.GetType().IsGenericType
                    && items.GetType().GetGenericTypeDefinition() == generic
                    && Sequence(items.Cast<object?>(), others.Cast<object?>());
            default:
                throw new CoreEvaluationRefusal("unsupported comparison value");
        }
    }

    private static bool Sequence(IEnumerable<object?> evaluated, IEnumerable<object?> emitted)
    {
        using var right = emitted.GetEnumerator();
        foreach (var item in evaluated)
            if (!right.MoveNext() || !Equal(item, right.Current)) return false;
        return !right.MoveNext();
    }
}
