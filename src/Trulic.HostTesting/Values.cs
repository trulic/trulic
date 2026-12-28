using System.Collections;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.HostTesting;

/// <param name="Path">The part that differs, empty for the whole value.</param>
/// <param name="Rule">The text of the rule's value, or null where a tag redacts it.</param>
internal sealed record Difference(string Path, string? Rule, string? Host);

/// <summary>Reads generated values by their fields. Their own equality is not enough: two entities with one identity are
/// equal although their other fields differ.</summary>
internal static class Values
{
    private const string Nothing = "nothing";

    /// <summary>The parts in which two values differ, in the order of the fields.</summary>
    /// <exception cref="GapException">A part has a type that this check cannot compare.</exception>
    public static IReadOnlyList<Difference> Compare(object? rule, object? host, string path = "")
    {
        var differences = new List<Difference>();
        Compare(rule, host, path, differences);
        return differences;
    }

    private static void Compare(object? rule, object? host, string path, List<Difference> differences)
    {
        if (rule is null || host is null)
        {
            if (rule is not null || host is not null)
                differences.Add(Differ(path, rule, host));
            return;
        }

        var (ruleCase, hostCase) = (TypeCaseOf(rule), TypeCaseOf(host));
        if (ruleCase is not null || hostCase is not null)
        {
            if (ruleCase is { } left && hostCase is { } right && left.Case != right.Case)
                differences.Add(Differ(path, rule, host));
            else
                Compare(ruleCase is { } r ? r.Value : rule, hostCase is { } h ? h.Value : host, path, differences);
            return;
        }

        var type = rule.GetType();
        if (type != host.GetType())
        {
            differences.Add(Differ(path, rule, host));
            return;
        }

        var definition = type.IsGenericType ? type.GetGenericTypeDefinition() : null;
        if (definition == typeof(Option<>))
            CompareOptions(rule, host, path, differences);
        else if (definition == typeof(Result<,>))
            CompareResults(rule, host, path, differences);
        else if (definition == typeof(TrulicList<>))
            CompareLists([.. (IEnumerable)rule], [.. (IEnumerable)host], path, differences);
        else if (definition == typeof(TrulicMap<,>))
            CompareMaps(EntriesOf(rule), EntriesOf(host), path, differences);
        else if (IsAlias(type))
            CompareAliases(rule, host, path, differences);
        else if (type is { IsEnum: false } && (IsGenerated(type) || IsRejection(type)))
            CompareFields(rule, host, path, differences);
        else if (!IsSimple(type))
            throw new GapException($"{(path.Length == 0 ? "A value" : $"'{path}'")} has the type {type}, which the check cannot compare.");
        else if (!rule.Equals(host))
            differences.Add(Differ(path, rule, host));
    }

    private static void CompareOptions(object rule, object host, string path, List<Difference> differences)
    {
        var (some, other) = (OptionValue(rule), OptionValue(host));
        if (some is null || other is null)
        {
            if (some is not null || other is not null)
                differences.Add(Differ(path, rule, host));
            return;
        }
        Compare(some, other, path, differences);

        static object? OptionValue(object option) =>
            (bool)Read(option, nameof(Option<>.IsSome))! ? Read(option, nameof(Option<>.Value)) : null;
    }

    private static void CompareResults(object rule, object host, string path, List<Difference> differences)
    {
        var arm = ArmOf(rule);
        if (arm != ArmOf(host))
            differences.Add(Differ(path, rule, host));
        else if (arm is not null)
            Compare(Read(rule, arm), Read(host, arm), path, differences);

        // A default result has no arm.
        static string? ArmOf(object result) =>
            (bool)Read(result, nameof(Result<,>.IsOk))! ? nameof(Result<,>.Value)
            : (bool)Read(result, nameof(Result<,>.IsError))! ? nameof(Result<,>.Error)
            : null;
    }

    private static void CompareLists(object?[] rule, object?[] host, string path, List<Difference> differences)
    {
        for (var i = 0; i < Math.Min(rule.Length, host.Length); i++)
            Compare(rule[i], host[i], $"{path}[{i}]", differences);
        for (var i = host.Length; i < rule.Length; i++)
            differences.Add(Differ($"{path}[{i}]", rule[i], null));
        for (var i = rule.Length; i < host.Length; i++)
            differences.Add(Differ($"{path}[{i}]", null, host[i]));
    }

    private static void CompareMaps(
        List<(object Key, object? Value)> rule, List<(object Key, object? Value)> host, string path, List<Difference> differences)
    {
        foreach (var (key, value) in rule)
            Compare(value, host.Find(entry => entry.Key.Equals(key)).Value, $"{path}[{Text(key)}]", differences);
        foreach (var (key, value) in host.Where(entry => !rule.Exists(other => other.Key.Equals(entry.Key))))
            differences.Add(Differ($"{path}[{Text(key)}]", null, value));
    }

    private static List<(object Key, object? Value)> EntriesOf(object map) =>
        [.. ((IEnumerable)map).Cast<object>().Select(entry => (Read(entry, "Key")!, Read(entry, "Value")))];

    // The text of an alias can redact its value, so the difference shows the aliases.
    private static void CompareAliases(object rule, object host, string path, List<Difference> differences)
    {
        if (Compare(Read(rule, "Value"), Read(host, "Value"), path).Count > 0)
            differences.Add(Differ(path, rule, host));
    }

    private static void CompareFields(object rule, object host, string path, List<Difference> differences)
    {
        foreach (var field in FieldsOf(rule.GetType()))
        {
            var at = path.Length == 0 ? field : $"{path}.{field}";
            if (Redacts(rule, field))
            {
                if (Compare(Read(rule, field), Read(host, field), at).Count > 0)
                    differences.Add(new Difference(at, null, null));
            }
            else
            {
                Compare(Read(rule, field), Read(host, field), at, differences);
            }
        }
    }

    /// <summary>The value at <paramref name="path"/>, and whether a tag redacts it.</summary>
    public static (object? Value, bool Redacted) At(object? value, ImmutableArray<string> path)
    {
        var redacted = false;
        foreach (var field in path)
        {
            if (value is null) return (null, redacted);
            redacted |= Redacts(value, field);
            value = Read(value, field);
        }
        return (value, redacted);
    }

    /// <summary>A generated type hides a tagged field from its own text, whichever tag of the field or of the type hides
    /// it. A match in the text of another field only hides more.</summary>
    public static bool Redacts(object owner, string field) =>
        owner.ToString()?.Contains($"{field} = {TrulicRender.Redacted}", StringComparison.Ordinal) == true;

    private static Difference Differ(string path, object? rule, object? host)
    {
        var (left, right) = (Text(rule), Text(host));
        // The same text for two values means that the text hides what differs.
        return left == right ? new Difference(path, null, null) : new Difference(path, left, right);
    }

    /// <summary>The fields of a generated record or of one case of a union, in order; none for another type.</summary>
    public static IReadOnlyList<string> FieldsOf(Type type)
    {
        const BindingFlags declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        if (type.IsValueType || !(IsGenerated(type) || IsRejection(type)))
            return [];
        return type.GetMethods(declared).FirstOrDefault(method => method.Name == "Deconstruct") is { } deconstruct
            ? [.. deconstruct.GetParameters().Select(parameter => parameter.Name!)]
            : [];
    }

    private static object? Read(object owner, string property) => PropertyOf(owner.GetType(), property)!.GetValue(owner);

    /// <summary>The property that <paramref name="type"/> or its nearest base type declares.</summary>
    private static PropertyInfo? PropertyOf(Type? type, string name) => type is null ? null
        : type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly) ?? PropertyOf(type.BaseType, name);

    /// <summary>A type of .NET or of the runtime that holds no other value. The equality of any other type can read less
    /// than the whole value, for example only the identity of an entity in a C# record.</summary>
    private static bool IsSimple(Type type) =>
        type.IsEnum
        || type is { IsGenericType: false, Namespace: "System" or "System.Numerics" or "Trulic.Runtime" }
        && typeof(IEquatable<>).MakeGenericType(type).IsAssignableFrom(type);

    private static bool IsGenerated(Type? type) =>
        type is not null && (type.IsDefined(typeof(TrulicGeneratedAttribute), inherit: false) || IsGenerated(type.DeclaringType));

    private static bool IsAlias(Type type) =>
        type is { IsValueType: true, IsEnum: false } && IsGenerated(type) && !IsTypeUnion(type);

    private static bool IsRejection(Type type) =>
        type is { IsGenericType: true, DeclaringType: { } union } && union == typeof(TransitionRejection<,>);

    /// <summary>A union with a type for a case generates one type that holds the value.</summary>
    private static bool IsTypeUnion(Type type) =>
        IsGenerated(type)
        && type.GetProperty("Case")?.PropertyType == typeof(string)
        && type.GetProperty("Value")?.PropertyType == typeof(object)
        && type.GetMethod("Deconstruct") is null;

    private static (string Case, object? Value)? TypeCaseOf(object value) =>
        IsTypeUnion(value.GetType()) ? ((string)Read(value, "Case")!, Read(value, "Value")) : null;

    public static bool HasCases(Type type) =>
        type.IsEnum || type.GetNestedType("Variants") is not null || IsTypeUnion(type);

    public static string CaseOf(object value) =>
        value is Enum ? value.ToString()! : TypeCaseOf(value)?.Case ?? value.GetType().Name;

    /// <summary>The author's error in a rejection, or the rejection itself when the block has no arrow for the step.</summary>
    /// <param name="hidesState">Whether a tag of the record redacts the state that such a rejection holds.</param>
    public static object ErrorOf(object rejection, bool hidesState)
    {
        while (true)
        {
            if (rejection is IRejectionUnion union)
                rejection = union.Kind;
            else if (IsRejection(rejection.GetType()) && rejection.GetType().Name == nameof(TransitionRejection<,>.Rejected))
                rejection = Read(rejection, nameof(TransitionRejection<,>.Rejected.Error))!;
            else if (hidesState && IsRejection(rejection.GetType()))
                return new NotAllowed(
                    Read(rejection, nameof(TransitionRejection<,>.NotAllowed.State)), (string)Read(rejection, nameof(TransitionRejection<,>.NotAllowed.Command))!);
            else
                return rejection;
        }
    }

    /// <summary>A rejection that hides its state as a generated record hides a tagged field.</summary>
    [TrulicGenerated]
    private sealed record NotAllowed(object? State, string Command)
    {
        public override string ToString() => $"{nameof(NotAllowed)} {{ {nameof(State)} = {TrulicRender.Redacted}, {nameof(Command)} = {Command} }}";
    }

    public static string NameOf(Type type) => type.Name.Split('`')[0];

    public static string Text(object? value) => TrulicRender.DescribeNested(value) ?? Nothing;

    /// <summary>A step as Trulic writes the call: <c>Pay(20)</c>.</summary>
    public static string StepText(object step)
    {
        if (step is ITuple tuple)
            return $"({string.Join(", ", Enumerable.Range(0, tuple.Length).Select(i => tuple[i] is { } item ? StepText(item) : Nothing))})";
        if (TypeCaseOf(step) is { Value: { } value })
            return StepText(value);
        var type = step.GetType();
        if (step is IDeclaredVariant || !IsRecord(type))
            return Text(step);
        var fields = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .FirstOrDefault(method => method.Name == "Deconstruct")?.GetParameters().Select(parameter => parameter.Name!).ToArray() ?? [];
        if (fields.Any(field => PropertyOf(type, field) is null))
            return Text(step);
        var values = fields.Select(field =>
            Redacts(step, field) ? TrulicRender.Redacted.ToString()! : Read(step, field) is { } held ? StepText(held) : Nothing).ToArray();
        return fields.Length switch
        {
            0 => NameOf(type),
            1 => $"{NameOf(type)}({values[0]})",
            _ => $"{NameOf(type)} {{ {string.Join(", ", fields.Zip(values, (field, text) => $"{field}: {text}"))} }}",
        };
    }

    private static bool IsRecord(Type type) => !type.IsValueType && type.GetMethod("<Clone>$") is not null;
}

/// <summary>The check cannot tell whether the host agrees with the rule.</summary>
[SuppressMessage("Design", "CA1032", Justification = "Only the run throws and catches it.")]
[SuppressMessage("Design", "CA1064", Justification = "Only the run throws and catches it.")]
internal sealed class GapException(string message, Exception? innerException = null) : Exception(message, innerException);
