using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Compiler.CoreIr.Evaluation;

/// <summary>
/// A value of a declared type the evaluator builds. Built-in values are the runtime's own CLR values (<c>long</c>,
/// <c>decimal</c>, <see cref="Rational"/>, <c>string</c>, <see cref="Option{T}"/> of <c>object</c>, ...); a declared
/// type has no CLR type in the evaluator, so its value states the names its emitted C# type has and equals, orders
/// and renders as that type does (ADR-0049).
/// </summary>
internal abstract class EvaluatedObject : IEvaluatedValue, IComparable
{
    protected EvaluatedObject(string hostTypeName, string hostTypeFullName)
    {
        HostTypeName = hostTypeName;
        HostTypeFullName = hostTypeFullName;
    }

    public string HostTypeName { get; }

    public string HostTypeFullName { get; }

    public abstract int CompareTo(object? obj);

    /// <summary>The order of two values a field holds, as the emitted <c>CompareTo</c> takes it.</summary>
    internal static int CompareValues(object? left, object? right) => (left, right) switch
    {
        (OpaqueValue, _) or (_, OpaqueValue) => throw OpaqueValue.Read(),
        (Option<object?> { IsSome: true } a, Option<object?> { IsSome: true } b) => CompareValues(a.Value, b.Value),
        // The host comparer answers "equal" for one instance and reads no field.
        (EvaluatedObject a, EvaluatedObject b) => a.CompareTo(b),
        _ => TrulicOrdering.Compare(Compared(left), Compared(right)),
    };

    // A declared value compares its parts through this class. The runtime compares the parts of any other value itself.
    private static object? Compared(object? value) =>
        value is not (null or string or long or decimal or bool or EvaluatedObject) && OpaqueValue.Within(value) ? throw OpaqueValue.Read() : value;

    /// <summary>Whether two values are equal, as <see cref="TrulicEquality"/> decides it. A difference before an
    /// <see cref="OpaqueValue"/> decides the answer; else the comparison reads it.</summary>
    internal static bool ValuesEqual(object? left, object? right)
    {
        switch (left, right)
        {
            case (OpaqueValue, _) or (_, OpaqueValue):
                throw OpaqueValue.Read();
            case (Option<object?> a, Option<object?> b):
                return a.IsSome == b.IsSome && (a.IsNone || ValuesEqual(a.Value, b.Value));
            case (TrulicList<object?> a, TrulicList<object?> b):
                if (a.Length != b.Length) return false;
                for (var i = 0L; i < a.Length; i++)
                    if (!ValuesEqual(a[i], b[i])) return false;
                return true;
            case (KeyValuePair<object, object?> a, KeyValuePair<object, object?> b):
                return ValuesEqual(a.Key, b.Key) && ValuesEqual(a.Value, b.Value);
        }
        return TrulicEquality.AreEqual(Compared(left), Compared(right));
    }

    internal static int HashOf(object? value) => TrulicEquality.HashOf(value);

    internal static string? Describe(object? value) => TrulicRender.Describe(value);
}

/// <summary>A value of a shape or an entity: its fields in declaration order.</summary>
internal sealed class EvaluatedRecord : EvaluatedObject
{
    public EvaluatedRecord(
        string declaration, string name, string fullName, IReadOnlyList<string> fieldNames, object?[] values,
        IReadOnlyList<int>? identity = null, IReadOnlyList<bool>? hidden = null)
        : base(name, fullName)
    {
        _hidden = hidden;
        Declaration = declaration;
        FieldNames = fieldNames;
        Values = values;
        Identity = identity;
    }

    /// <summary>The fields that the record's text leaves out, or null for none.</summary>
    private readonly IReadOnlyList<bool>? _hidden;

    /// <summary>The indices of an entity's identity fields, which alone decide its equality and hash as the emitted
    /// entity's do; null for a value compared field by field.</summary>
    public IReadOnlyList<int>? Identity { get; }

    /// <summary>The declaration's identity, <c>Module.Name</c>.</summary>
    public string Declaration { get; }

    public IReadOnlyList<string> FieldNames { get; }

    public object?[] Values { get; }

    public object? Field(string name)
    {
        for (var i = 0; i < FieldNames.Count; i++)
            if (string.Equals(FieldNames[i], name, StringComparison.Ordinal))
                return Values[i];
        throw new CoreEvaluationRefusal($"the record {Declaration} has no field `{name}`");
    }

    public int IndexOf(string name)
    {
        for (var i = 0; i < FieldNames.Count; i++)
            if (string.Equals(FieldNames[i], name, StringComparison.Ordinal))
                return i;
        return -1;
    }

    public EvaluatedRecord With(object?[] values) => new(Declaration, HostTypeName, HostTypeFullName, FieldNames, values, Identity, _hidden);

    public override bool Equals(object? obj)
    {
        if (obj is not EvaluatedRecord other || !string.Equals(Declaration, other.Declaration, StringComparison.Ordinal))
            return false;
        // No shortcut for one instance: an opaque field must reach ValuesEqual.
        if (Identity is { } identity)
        {
            foreach (var i in identity)
                if (!ValuesEqual(Values[i], other.Values[i]))
                    return false;
            return true;
        }
        for (var i = 0; i < Values.Length; i++)
            if (!ValuesEqual(Values[i], other.Values[i]))
                return false;
        return true;
    }

    public override int GetHashCode()
    {
        var hash = 17;
        if (Identity is { } identity)
        {
            foreach (var i in identity)
                hash = unchecked((hash * 31) + HashOf(Values[i]));
            return hash;
        }
        foreach (var value in Values)
            hash = unchecked((hash * 31) + HashOf(value));
        return hash;
    }

    public override int CompareTo(object? obj)
    {
        if (obj is not EvaluatedRecord other)
            return 1;
        for (var i = 0; i < Values.Length; i++)
        {
            var comparison = CompareValues(Values[i], other.Values[i]);
            if (comparison != 0)
                return comparison;
        }
        return 0;
    }

    /// <summary>As a C# record renders itself: <c>Name { A = 1, B = x }</c>.</summary>
    public override string ToString() => RecordForm(HostTypeName, FieldNames, Values, _hidden);

    internal static string RecordForm(string name, IReadOnlyList<string> fieldNames, object?[] values, IReadOnlyList<bool>? hidden)
    {
        var builder = new StringBuilder(name).Append(" { ");
        for (var i = 0; i < fieldNames.Count; i++)
        {
            if (i > 0)
                builder.Append(", ");
            builder.Append(fieldNames[i]).Append(" = ").Append(TrulicRender.DescribeNested(hidden?[i] == true ? TrulicRender.Redacted : values[i]));
        }
        if (fieldNames.Count > 0)
            builder.Append(' ');
        return builder.Append('}').ToString();
    }
}

/// <summary>A case of a union or of an error: its payload in declaration order.</summary>
internal class EvaluatedCase : EvaluatedObject, IFormattable
{
    private readonly IReadOnlyList<bool>? _hidden;

    public EvaluatedCase(
        string owner, string caseName, int rank, string fullName, IReadOnlyList<string> fieldNames, object?[] values,
        IReadOnlyList<bool>? hidden = null)
        : base(caseName, fullName)
    {
        _hidden = hidden;
        Owner = owner;
        Rank = rank;
        FieldNames = fieldNames;
        Values = values;
    }

    /// <summary>The union's or error's identity, <c>Module.Name</c>.</summary>
    public string Owner { get; }

    public string CaseName => HostTypeName;

    /// <summary>The position of the case in its declaration, which orders cases.</summary>
    public int Rank { get; }

    public IReadOnlyList<string> FieldNames { get; }

    public object?[] Values { get; }

    public object? Field(string name)
    {
        for (var i = 0; i < FieldNames.Count; i++)
            if (string.Equals(FieldNames[i], name, StringComparison.Ordinal))
                return Values[i];
        throw new CoreEvaluationRefusal($"the case {Owner}.{CaseName} has no field `{name}`");
    }

    public override bool Equals(object? obj)
    {
        if (obj is not EvaluatedCase other || !string.Equals(Owner, other.Owner, StringComparison.Ordinal)
            || !string.Equals(CaseName, other.CaseName, StringComparison.Ordinal))
            return false;
        for (var i = 0; i < Values.Length; i++)
            if (!ValuesEqual(Values[i], other.Values[i]))
                return false;
        return true;
    }

    public override int GetHashCode()
    {
        var hash = StringComparer.Ordinal.GetHashCode(CaseName);
        foreach (var value in Values)
            hash = unchecked((hash * 31) + HashOf(value));
        return hash;
    }

    public override int CompareTo(object? obj)
    {
        if (obj is not EvaluatedCase other)
            return 1;
        if (Rank != other.Rank)
            return Rank < other.Rank ? -1 : 1;
        for (var i = 0; i < Values.Length && i < other.Values.Length; i++)
        {
            var comparison = CompareValues(Values[i], other.Values[i]);
            if (comparison != 0)
                return comparison;
        }
        return 0;
    }

    /// <summary>As a C# record renders itself, which a direct <c>ToString</c> of the emitted case gives.</summary>
    public override string ToString() => EvaluatedRecord.RecordForm(CaseName, FieldNames, Values, _hidden);

    /// <summary>As the runtime renders a declared variant (§3.1.2): its name, one field in parentheses, or two or
    /// more by name in braces.</summary>
    public string ToString(string? format, IFormatProvider? formatProvider)
    {
        if (Values.Length == 0)
            return CaseName;
        if (Values.Length == 1)
            return $"{CaseName}({TrulicRender.DescribeNested(Shown(0)) ?? string.Empty})";
        var fields = new string[Values.Length];
        for (var i = 0; i < Values.Length; i++)
            fields[i] = $"{FieldNames[i]}: {TrulicRender.DescribeNested(Shown(i)) ?? string.Empty}";
        return $"{CaseName} {{ {string.Join(", ", fields)} }}";
    }

    private object? Shown(int index) => _hidden?[index] == true ? TrulicRender.Redacted : Values[index];
}

/// <summary>A case of a union the project emits as a domain event.</summary>
internal sealed class EvaluatedEventCase(
    string owner, string caseName, int rank, string fullName, IReadOnlyList<string> fieldNames, object?[] values, IReadOnlyList<bool>? hidden)
    : EvaluatedCase(owner, caseName, rank, fullName, fieldNames, values, hidden), IDomainEvent;

/// <summary>A value of a type alias: the value of its base it holds.</summary>
internal class EvaluatedAlias : EvaluatedObject
{
    public EvaluatedAlias(string declaration, string name, string fullName, object? value)
        : base(name, fullName)
    {
        Declaration = declaration;
        Value = value;
    }

    public string Declaration { get; }

    public object? Value { get; }

    public override bool Equals(object? obj) =>
        obj is EvaluatedAlias other && string.Equals(Declaration, other.Declaration, StringComparison.Ordinal)
        && ValuesEqual(Value, other.Value);

    public override int GetHashCode() => HashOf(Value);

    public override int CompareTo(object? obj) => obj is EvaluatedAlias other ? CompareValues(Value, other.Value) : 1;

    public override string ToString() => Describe(Value) ?? string.Empty;
}

/// <summary>A value of an alias whose chain ends at <c>String</c>, which a payload renders quoted.</summary>
internal sealed class EvaluatedStringAlias(string declaration, string name, string fullName, object? value)
    : EvaluatedAlias(declaration, name, fullName, value), IStringAlias
{
    public string Text
    {
        get
        {
            object? held = Value;
            while (held is EvaluatedAlias alias)
                held = alias.Value;
            return (string)held!;
        }
    }
}

/// <summary>A value of an alias that holds a value with a redacting tag, whose text names only the alias.</summary>
internal sealed class EvaluatedRedactedAlias(string declaration, string name, string fullName, object? value)
    : EvaluatedAlias(declaration, name, fullName, value)
{
    public override string ToString() => $"<redacted {HostTypeName}>";
}

/// <summary>A value of a union with type cases: the case it holds and the value of that case.</summary>
internal sealed class EvaluatedTypeUnion : EvaluatedObject
{
    public EvaluatedTypeUnion(
        string declaration, string name, string fullName, int caseIndex, string caseTag, object? value, BoundType? caseType = null)
        : base(name, fullName)
    {
        Declaration = declaration;
        CaseType = caseType;
        CaseIndex = caseIndex;
        CaseTag = caseTag;
        Value = value;
    }

    public string Declaration { get; }

    public int CaseIndex { get; }

    /// <summary>The type of the type case held, or null for a named case. The value of a container does not hold its
    /// element types, so a type test reads them here.</summary>
    public BoundType? CaseType { get; }

    public string CaseTag { get; }

    public object? Value { get; }

    public override bool Equals(object? obj) =>
        obj is EvaluatedTypeUnion other && string.Equals(Declaration, other.Declaration, StringComparison.Ordinal)
        && CaseIndex == other.CaseIndex && ValuesEqual(Value, other.Value);

    public override int GetHashCode() => unchecked((CaseIndex * 31) + HashOf(Value));

    public override int CompareTo(object? obj)
    {
        if (obj is not EvaluatedTypeUnion other)
            return 1;
        if (CaseIndex != other.CaseIndex)
            return CaseIndex < other.CaseIndex ? -1 : 1;
        return CompareValues(Value, other.Value);
    }

    public override string ToString() => TrulicRender.DescribeNested(Value) ?? string.Empty;
}

/// <summary>A member of an enum.</summary>
internal sealed class EvaluatedEnum : EvaluatedObject, IFormattable
{
    public EvaluatedEnum(string declaration, string name, string fullName, string member, long value, string text)
        : base(name, fullName)
    {
        Declaration = declaration;
        Member = member;
        Value = value;
        Text = text;
    }

    public string Declaration { get; }

    public string Member { get; }

    /// <summary>The member's <c>.Text</c>: its declared alias, else its name.</summary>
    public string Text { get; }

    public long Value { get; }

    public override bool Equals(object? obj) =>
        obj is EvaluatedEnum other && string.Equals(Declaration, other.Declaration, StringComparison.Ordinal) && Value == other.Value;

    public override int GetHashCode() => Value.GetHashCode();

    public override int CompareTo(object? obj) => obj is EvaluatedEnum other ? Value.CompareTo(other.Value) : 1;

    public override string ToString() => Member;

    public string ToString(string? format, IFormatProvider? formatProvider) => Member;
}

/// <summary>A rejection an alias's or a record's check names inline, such as <c>rejects TooLong</c>.</summary>
internal sealed class EvaluatedInlineRejection : EvaluatedObject
{
    public EvaluatedInlineRejection(string owner, string variant, int rank, string fullName, string? message)
        : base(variant, fullName)
    {
        Owner = owner;
        Rank = rank;
        Message = message;
    }

    public string Owner { get; }

    public string Variant => HostTypeName;

    public int Rank { get; }

    public string? Message { get; }

    public override bool Equals(object? obj) =>
        obj is EvaluatedInlineRejection other && string.Equals(Owner, other.Owner, StringComparison.Ordinal)
        && string.Equals(Variant, other.Variant, StringComparison.Ordinal);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Variant);

    public override int CompareTo(object? obj) =>
        obj is EvaluatedInlineRejection other ? Rank.CompareTo(other.Rank) : 1;

    public override string ToString() => Variant;
}

/// <summary>The rejection of a function that rejects through more than one owner: the kind it wraps.</summary>
internal sealed class EvaluatedRejectionUnion : EvaluatedObject, IRejectionUnion
{
    public EvaluatedRejectionUnion(string union, string group, string fullName, object kind)
        : base(group, fullName)
    {
        Union = union;
        Kind = kind;
    }

    public string Union { get; }

    public object Kind { get; }

    public override bool Equals(object? obj) =>
        obj is EvaluatedRejectionUnion other && string.Equals(Union, other.Union, StringComparison.Ordinal)
        && string.Equals(HostTypeName, other.HostTypeName, StringComparison.Ordinal) && ValuesEqual(Kind, other.Kind);

    public override int GetHashCode() => HashOf(Kind);

    public override int CompareTo(object? obj) => obj is EvaluatedRejectionUnion other ? CompareValues(Kind, other.Kind) : 1;

    /// <summary>As the emitted variant record renders itself: a sealed record over a base whose <c>ToString</c> is not
    /// sealed writes its own, with the kind under both of its names.</summary>
    public override string ToString() => $"{HostTypeName} {{ Kind = {Kind.ToString()}, Value = {Kind.ToString()} }}";
}

/// <summary>A function value: a lambda closed over the frame that made it, or a named function.</summary>
internal sealed class EvaluatedFunction
{
    public EvaluatedFunction(Func<object?[], object?> invoke) => Invoke = invoke;

    public Func<object?[], object?> Invoke { get; }

    public override string ToString() => "<function>";
}

/// <summary>The rejection a transition returns, as the runtime's <c>TransitionRejection&lt;TState, TError&gt;</c>
/// renders and names it: <c>NotAllowed</c> with the state and the transition, or <c>Rejected</c> with the author's
/// error. Its full name states the type arguments the emitted type has, without the assemblies they load from.</summary>
internal sealed class EvaluatedTransitionRejection : EvaluatedObject
{
    private EvaluatedTransitionRejection(string name, string stateType, string errorType, object? state, string? command, object? error)
        : base(name, $"Trulic.Runtime.TransitionRejection`2+{name}[[{stateType}],[{errorType}]]")
    {
        State = state;
        Command = command;
        Error = error;
    }

    public static EvaluatedTransitionRejection NotAllowed(string stateType, string errorType, object? state, string command) =>
        new("NotAllowed", stateType, errorType, state, command, null);

    public static EvaluatedTransitionRejection Rejected(string stateType, string errorType, object? error) =>
        new("Rejected", stateType, errorType, null, null, error);

    public bool IsNotAllowed => Command is not null;

    public object? State { get; }

    public string? Command { get; }

    private object? Error { get; }

    /// <summary>The author's rejection, or null when the transition was not allowed.</summary>
    public object? RejectedError => IsNotAllowed ? null : Error;

    public override string ToString() =>
        IsNotAllowed
            ? $"NotAllowed({HostTypeNames.NameOf(State)}, {Command})"
            : InvariantFormat.FormatValue(Error, null, CultureInfo.InvariantCulture);

    public override bool Equals(object? obj) =>
        obj is EvaluatedTransitionRejection other
        && string.Equals(HostTypeFullName, other.HostTypeFullName, StringComparison.Ordinal)
        && string.Equals(Command, other.Command, StringComparison.Ordinal)
        && ValuesEqual(State, other.State)
        && ValuesEqual(Error, other.Error);

    public override int GetHashCode() => HashOf(IsNotAllowed ? State : Error);

    public override int CompareTo(object? obj) => obj is EvaluatedTransitionRejection other ? CompareValues(ToString(), other.ToString()) : 1;
}
