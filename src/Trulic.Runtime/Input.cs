using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Runtime.Internal;

namespace Trulic.Runtime;

/// <summary>
/// External boundary input for <typeparamref name="T"/> (#1761). Replaces <c>Draft&lt;T&gt;</c>
/// as the single representation for partial forms and full domain creation.
/// <para>
/// Inspect <see cref="Errors"/> (or <see cref="ToErrorMap"/>) to see failures on supplied fields
/// without producing a <typeparamref name="T"/>. Call <see cref="Parse"/> (or <c>T.Parse(input)</c>)
/// to run full domain creation and receive a <see cref="ParseResult{T}"/>.
/// </para>
/// </summary>
[JsonConverter(typeof(InputJsonConverterFactory))]
public sealed class Input<T>
{
    private readonly Func<ParseResult<T>> _parse;
    private readonly IReadOnlyList<ParseError> _errors;
    private readonly Func<Func<object?, string, bool, ParseResult<T>>, object, Delegate[]?, ParseResult<T>> _replayWith;

    internal Input(
        object? raw,
        IReadOnlyList<ParseError> errors,
        Func<ParseResult<T>> parse,
        Func<Func<object?, string, bool, ParseResult<T>>, object, Delegate[]?, ParseResult<T>> replayWith)
    {
        Raw = raw;
        _errors = errors;
        _parse = parse;
        _replayWith = replayWith;
    }

    /// <summary>The retained external input (for JSON, a cloned <see cref="JsonElement"/>).</summary>
    public object? Raw { get; }

    /// <summary>
    /// Validation errors for supplied fields only (omitted required fields and cross-field checks
    /// are deferred until <see cref="Parse"/>). Never null.
    /// </summary>
    public IReadOnlyList<ParseError> Errors => _errors;

    /// <summary>True when no supplied field has a validation error.</summary>
    public bool IsValid => _errors.Count == 0;

    /// <summary>Projects supplied-field <see cref="Errors"/> into a deterministic path-keyed map.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> ToErrorMap(Func<ParseError, string>? select = null)
    {
        select ??= static e => e.Message ?? e.Code;
        var groups = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var error in _errors)
        {
            if (!groups.TryGetValue(error.Path, out var list))
            {
                groups[error.Path] = list = new List<string>();
                order.Add(error.Path);
            }
            list.Add(select(error));
        }
        var result = new Dictionary<string, IReadOnlyList<string>>(order.Count, StringComparer.Ordinal);
        foreach (var key in order)
            result[key] = groups[key].AsReadOnly();
        return result;
    }

    /// <summary>Runs the full creation boundary parser and returns the domain value or accumulated errors.</summary>
    public ParseResult<T> Parse() => _parse();

    /// <summary>Replays <see cref="Raw"/> through a generated parser owned by <typeparamref name="T"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ParseResult<T> ParseWith(Func<object?, string, bool, ParseResult<T>> parse)
    {
        if (parse is null) throw new ArgumentNullException(nameof(parse));
        return _replayWith(parse, parse, null);
    }

    /// <summary>Replays <see cref="Raw"/> through a generated 1-arity parser owned by <typeparamref name="T"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ParseResult<T> ParseWith<T0>(
        Func<object?, string, bool, Func<object?, string, bool, ParseResult<T0>>, ParseResult<T>> parseAt,
        Func<object?, string, bool, ParseResult<T0>> p0)
    {
        if (parseAt is null) throw new ArgumentNullException(nameof(parseAt));
        if (p0 is null) throw new ArgumentNullException(nameof(p0));
        return _replayWith((o, p, d) => parseAt(o, p, d, p0), parseAt, [p0]);
    }

    /// <summary>Replays <see cref="Raw"/> through a generated 2-arity parser owned by <typeparamref name="T"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ParseResult<T> ParseWith<T0, T1>(
        Func<object?, string, bool, Func<object?, string, bool, ParseResult<T0>>, Func<object?, string, bool, ParseResult<T1>>, ParseResult<T>> parseAt,
        Func<object?, string, bool, ParseResult<T0>> p0,
        Func<object?, string, bool, ParseResult<T1>> p1)
    {
        if (parseAt is null) throw new ArgumentNullException(nameof(parseAt));
        if (p0 is null) throw new ArgumentNullException(nameof(p0));
        if (p1 is null) throw new ArgumentNullException(nameof(p1));
        return _replayWith((o, p, d) => parseAt(o, p, d, p0, p1), parseAt, [p0, p1]);
    }

    /// <summary>Replays <see cref="Raw"/> through a generated 3-arity parser owned by <typeparamref name="T"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ParseResult<T> ParseWith<T0, T1, T2>(
        Func<object?, string, bool, Func<object?, string, bool, ParseResult<T0>>, Func<object?, string, bool, ParseResult<T1>>, Func<object?, string, bool, ParseResult<T2>>, ParseResult<T>> parseAt,
        Func<object?, string, bool, ParseResult<T0>> p0,
        Func<object?, string, bool, ParseResult<T1>> p1,
        Func<object?, string, bool, ParseResult<T2>> p2)
    {
        if (parseAt is null) throw new ArgumentNullException(nameof(parseAt));
        if (p0 is null) throw new ArgumentNullException(nameof(p0));
        if (p1 is null) throw new ArgumentNullException(nameof(p1));
        if (p2 is null) throw new ArgumentNullException(nameof(p2));
        return _replayWith((o, p, d) => parseAt(o, p, d, p0, p1, p2), parseAt, [p0, p1, p2]);
    }

    /// <summary>Replays <see cref="Raw"/> through a generated arbitrary-arity parser owned by <typeparamref name="T"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ParseResult<T> ParseWithGeneric(params Delegate[] elementParsers)
    {
        if (elementParsers is null) throw new ArgumentNullException(nameof(elementParsers));
        var snapshot = (Delegate[])elementParsers.Clone();
        var (method, bound) = Input.BindGenericMethod<T>(snapshot);
        return _replayWith(bound, method, snapshot);
    }
}

/// <summary>Factory and retention helpers for <see cref="Input{T}"/> (#1761).</summary>
public static class Input
{
    [ThreadStatic] private static InputReads? _current;
    [ThreadStatic] private static bool _inSystemFactory;
    [ThreadStatic] private static int _draftDepth;

    private static readonly ConcurrentDictionary<Type, Func<object?, object>> Factories = new();
    private static readonly ConcurrentDictionary<Type, Delegate> ElementParsers = new();
    private static readonly ConcurrentDictionary<Type, MethodInfo> GenericParseAtMethods = new();
    private static readonly Type? DateOnlyType = typeof(DateTime).Assembly.GetType("System.DateOnly");
    private static readonly Type? TimeOnlyType = typeof(DateTime).Assembly.GetType("System.TimeOnly");

    internal static bool IsInsideDraftParse => _draftDepth > 0;

    /// <summary>Creates an <see cref="Input{T}"/> for a generated Trulic domain type <typeparamref name="T"/>.</summary>
    public static Input<T> From<T>(object? raw)
    {
        var factory = Factories.GetOrAdd(typeof(T), static type => BuildFactory(type));
        var previous = _inSystemFactory;
        _inSystemFactory = true;
        try
        {
            return (Input<T>)factory(raw);
        }
        finally
        {
            _inSystemFactory = previous;
        }
    }

    /// <summary>Creates an <see cref="Input{T}"/> from raw data and its generated boundary parser delegate.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Input<T> Create<T>(object? raw, Func<object?, string, bool, ParseResult<T>> parse)
    {
        if (parse is null) throw new ArgumentNullException(nameof(parse));
        return CreateCore(raw, parse, parse, null);
    }

    /// <summary>Creates an <see cref="Input{T}"/> for a 1-arity generic type with shared parser identity.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Input<T> Create<T, T0>(
        object? raw,
        Func<object?, string, bool, Func<object?, string, bool, ParseResult<T0>>, ParseResult<T>> parseAt,
        Func<object?, string, bool, ParseResult<T0>> p0)
    {
        if (parseAt is null) throw new ArgumentNullException(nameof(parseAt));
        if (p0 is null) throw new ArgumentNullException(nameof(p0));
        return CreateCore(raw, (o, p, d) => parseAt(o, p, d, p0), parseAt, [p0]);
    }

    /// <summary>Creates an <see cref="Input{T}"/> for a 2-arity generic type with shared parser identity.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Input<T> Create<T, T0, T1>(
        object? raw,
        Func<object?, string, bool, Func<object?, string, bool, ParseResult<T0>>, Func<object?, string, bool, ParseResult<T1>>, ParseResult<T>> parseAt,
        Func<object?, string, bool, ParseResult<T0>> p0,
        Func<object?, string, bool, ParseResult<T1>> p1)
    {
        if (parseAt is null) throw new ArgumentNullException(nameof(parseAt));
        if (p0 is null) throw new ArgumentNullException(nameof(p0));
        if (p1 is null) throw new ArgumentNullException(nameof(p1));
        return CreateCore(raw, (o, p, d) => parseAt(o, p, d, p0, p1), parseAt, [p0, p1]);
    }

    /// <summary>Creates an <see cref="Input{T}"/> for a 3-arity generic type with shared parser identity.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Input<T> Create<T, T0, T1, T2>(
        object? raw,
        Func<object?, string, bool, Func<object?, string, bool, ParseResult<T0>>, Func<object?, string, bool, ParseResult<T1>>, Func<object?, string, bool, ParseResult<T2>>, ParseResult<T>> parseAt,
        Func<object?, string, bool, ParseResult<T0>> p0,
        Func<object?, string, bool, ParseResult<T1>> p1,
        Func<object?, string, bool, ParseResult<T2>> p2)
    {
        if (parseAt is null) throw new ArgumentNullException(nameof(parseAt));
        if (p0 is null) throw new ArgumentNullException(nameof(p0));
        if (p1 is null) throw new ArgumentNullException(nameof(p1));
        if (p2 is null) throw new ArgumentNullException(nameof(p2));
        return CreateCore(raw, (o, p, d) => parseAt(o, p, d, p0, p1, p2), parseAt, [p0, p1, p2]);
    }

    /// <summary>Creates an <see cref="Input{T}"/> for an arbitrary-arity generic type with shared parser identity.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Input<T> CreateForGeneric<T>(object? raw, params Delegate[] elementParsers)
    {
        if (elementParsers is null) throw new ArgumentNullException(nameof(elementParsers));
        var snapshot = (Delegate[])elementParsers.Clone();
        var (method, bound) = BindGenericMethod<T>(snapshot);
        return CreateCore(raw, bound, method, snapshot);
    }

    internal static (MethodInfo Method, Func<object?, string, bool, ParseResult<T>> Parse) BindGenericMethod<T>(Delegate[] elementParsers)
    {
        var method = GenericParseAtMethods.GetOrAdd(typeof(T), static type =>
        {
            var typeArgs = type.GetGenericArguments();
            var paramTypes = new Type[3 + typeArgs.Length];
            paramTypes[0] = typeof(object);
            paramTypes[1] = typeof(string);
            paramTypes[2] = typeof(bool);
            for (var i = 0; i < typeArgs.Length; i++)
                paramTypes[3 + i] = typeof(Func<,,,>).MakeGenericType(
                    typeof(object), typeof(string), typeof(bool), typeof(ParseResult<>).MakeGenericType(typeArgs[i]));
            return type.GetMethod("ParseAt", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static, null, paramTypes, null)
                ?? throw new NotSupportedException($"Type '{type.FullName}' does not expose a compatible ParseAt boundary method.");
        });

        var argsTemplate = new object?[3 + elementParsers.Length];
        Array.Copy(elementParsers, 0, argsTemplate, 3, elementParsers.Length);
        return (method, (o, p, d) =>
        {
            var args = (object?[])argsTemplate.Clone();
            args[0] = o;
            args[1] = p;
            args[2] = d;
            try
            {
                return (ParseResult<T>)method.Invoke(null, args)!;
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                throw ex.InnerException;
            }
        });
    }

    private static Input<T> CreateCore<T>(
        object? raw,
        Func<object?, string, bool, ParseResult<T>> parse,
        object parserIdentity,
        Delegate[]? elementIdentities)
    {
        var trustedReplay = _inSystemFactory;
        _inSystemFactory = false;
        var retainedRaw = raw is JsonElement je && je.ValueKind != JsonValueKind.Undefined
            ? (object)je.Clone()
            : raw;
        var outerRecording = _current is { IsRecording: true } active ? active : null;
        var reads = outerRecording ?? new InputReads();
        ParseResult<T> partial;
        _draftDepth++;
        try
        {
            partial = outerRecording is not null
                ? parse(retainedRaw, string.Empty, true)
                : Run(reads, retainedRaw, parse, draft: true);
        }
        finally
        {
            _draftDepth--;
        }
        var errors = partial.Errors;
        return new Input<T>(
            retainedRaw,
            errors,
            () => Run(reads.Replay(), retainedRaw, parse, draft: false),
            (generatedParse, reqIdentity, reqElements) => (trustedReplay || SameIdentity(parserIdentity, elementIdentities, reqIdentity, reqElements))
                ? Run(reads.Replay(), retainedRaw, generatedParse, draft: false)
                : generatedParse(retainedRaw, string.Empty, false));
    }

    private static bool SameIdentity(object expected, Delegate[]? expectedElements, object actual, Delegate[]? actualElements)
    {
        if (!Equals(expected, actual))
            return false;
        if (expectedElements is null || actualElements is null)
            return expectedElements is null && actualElements is null;
        if (expectedElements.Length != actualElements.Length)
            return false;
        for (var i = 0; i < expectedElements.Length; i++)
            if (!Equals(expectedElements[i], actualElements[i]))
                return false;
        return true;
    }

    /// <summary>Resolves the boundary element parser delegate for <typeparamref name="TArg"/> (supports partial and full modes).</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Func<object?, string, bool, ParseResult<TArg>> ElementParser<TArg>() =>
        (Func<object?, string, bool, ParseResult<TArg>>)ElementParsers.GetOrAdd(typeof(TArg), static type => BuildElementParser(type));

    private static readonly ConcurrentDictionary<Type, Func<RestorationToken, Delegate>> RestoreElementParsers = new();

    internal static Func<RestorationToken, Delegate> ElementParserForRestore(Type type) =>
        RestoreElementParsers.GetOrAdd(type, static t => BuildRestoreElementParser(t));

    private static Func<RestorationToken, Delegate> BuildRestoreElementParser(Type type)
    {
        if (Attribute.IsDefined(type, typeof(TrulicGeneratedAttribute), inherit: false))
        {
            if (!type.IsGenericType)
            {
                var restore = type.GetMethod(
                    "__Restore",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                    binder: null,
                    types: [typeof(object), typeof(RestorationToken)],
                    modifiers: null);
                if (restore is not null)
                {
                    var helper = typeof(Input).GetMethod(nameof(WrapRestoreDelegate), BindingFlags.NonPublic | BindingFlags.Static)!
                        .MakeGenericMethod(type);
                    return token => (Delegate)helper.Invoke(null, [restore, token])!;
                }
            }
            else
            {
                var typeArgs = type.GetGenericArguments();
                var paramTypes = new Type[2 + typeArgs.Length];
                paramTypes[0] = typeof(object);
                paramTypes[1] = typeof(RestorationToken);
                var childBuilders = new Func<RestorationToken, Delegate>[typeArgs.Length];
                for (var i = 0; i < typeArgs.Length; i++)
                {
                    paramTypes[i + 2] = typeof(Func<,,,>).MakeGenericType(
                        typeof(object), typeof(string), typeof(bool), typeof(ParseResult<>).MakeGenericType(typeArgs[i]));
                    childBuilders[i] = ElementParserForRestore(typeArgs[i]);
                }
                var genericRestore = type.GetMethod(
                    "__Restore",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                    binder: null,
                    types: paramTypes,
                    modifiers: null);
                if (genericRestore is not null)
                {
                    var helper = typeof(Input).GetMethod(nameof(WrapGenericRestoreDelegate), BindingFlags.NonPublic | BindingFlags.Static)!
                        .MakeGenericMethod(type);
                    return token =>
                    {
                        var childDelegates = new Delegate[childBuilders.Length];
                        for (var i = 0; i < childBuilders.Length; i++)
                            childDelegates[i] = childBuilders[i](token);
                        return (Delegate)helper.Invoke(null, [genericRestore, token, childDelegates])!;
                    };
                }
            }
        }

        if (type.IsGenericType)
        {
            var def = type.GetGenericTypeDefinition();
            var args = type.GetGenericArguments();
            if (def == typeof(Option<>))
            {
                var innerBuilder = ElementParserForRestore(args[0]);
                var m = typeof(Input).GetMethod(nameof(CreateOptionElementParser), BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(args[0]);
                return token => (Delegate)m.Invoke(null, [innerBuilder(token)])!;
            }
            if (def == typeof(TrulicList<>) || def == typeof(TrulicSet<>))
            {
                var innerBuilder = ElementParserForRestore(args[0]);
                var m = typeof(Input).GetMethod(def == typeof(TrulicSet<>)
                        ? nameof(CreateSetElementParser) : nameof(CreateListElementParser),
                    BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(args[0]);
                return token => (Delegate)m.Invoke(null, [innerBuilder(token)])!;
            }
            if (def == typeof(TrulicMap<,>) || def == typeof(KeyValuePair<,>))
            {
                var keyBuilder = ElementParserForRestore(args[0]);
                var valBuilder = ElementParserForRestore(args[1]);
                var m = typeof(Input).GetMethod(def == typeof(TrulicMap<,>)
                        ? nameof(CreateMapElementParser) : nameof(CreateEntryElementParser),
                    BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(args[0], args[1]);
                return token => (Delegate)m.Invoke(null, [keyBuilder(token), valBuilder(token)])!;
            }
        }

        var fallback = ElementParsers.GetOrAdd(type, static t => BuildElementParser(t));
        return _ => fallback;
    }

    private static Func<object?, string, bool, ParseResult<T>> WrapRestoreDelegate<T>(MethodInfo restoreMethod, RestorationToken token) =>
        (raw, path, _) =>
        {
            if (raw is T existing && !typeof(T).IsValueType)
            {
                EntryVerify.Value(existing);
                return ParseResult.Success(existing);
            }
            try
            {
                var result = (ParseResult<T>)restoreMethod.Invoke(null, [raw, token])!;
                return result.IsSuccess ? result : ParseResult.Failure<T>(TrulicJson.RebaseErrors(path, result.Errors));
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                throw ex.InnerException;
            }
        };

    private static Func<object?, string, bool, ParseResult<T>> WrapGenericRestoreDelegate<T>(MethodInfo restoreMethod, RestorationToken token, Delegate[] elementDelegates) =>
        (raw, path, _) =>
        {
            if (raw is T existing && !typeof(T).IsValueType)
            {
                EntryVerify.Value(existing);
                return ParseResult.Success(existing);
            }
            var invokeArgs = new object?[2 + elementDelegates.Length];
            invokeArgs[0] = raw;
            invokeArgs[1] = token;
            Array.Copy(elementDelegates, 0, invokeArgs, 2, elementDelegates.Length);
            try
            {
                var result = (ParseResult<T>)restoreMethod.Invoke(null, invokeArgs)!;
                return result.IsSuccess ? result : ParseResult.Failure<T>(TrulicJson.RebaseErrors(path, result.Errors));
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                throw ex.InnerException;
            }
        };

    /// <summary>Reads generated sequence input that may only be read once.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static T Read<T>(object input, Func<object, T> read) =>
        _current is { } reads ? reads.Read(input, read) : read(input);

    /// <summary>Retains a generated parser input value across boxing and full parsing.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static T Retain<T>(T input, Func<T, T> retain) where T : struct =>
        _current is { } reads ? reads.Retain(input, retain) : input;

    /// <summary>Reuses the decoded value of a structured map key during full parsing.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static object? ReadKey(string key, Func<string, object?> decode) =>
        _current is { } reads ? reads.ReadKey(key, decode) : decode(key);

    private static Input<T> CreateBuiltIn<T>(object? raw) => Create(raw, ElementParser<T>());

    private static Func<object?, object> BuildFactory(Type type)
    {
        var target = type.IsEnum
            ? type.Assembly.GetType(type.FullName + "Boundary", throwOnError: false)
            : type;
        if (target is null)
            throw new NotSupportedException($"Type '{type.FullName}' does not have a generated Trulic boundary parser.");

        if (!type.IsGenericType)
        {
            var method = target.GetMethod(
                "ParseInput",
                BindingFlags.Public | BindingFlags.Static,
                binder: null,
                types: [typeof(object)],
                modifiers: null);
            if (method is null)
                throw new NotSupportedException($"Type '{type.FullName}' does not expose a ParseInput(object?) boundary entry.");
            return (Func<object?, object>)Delegate.CreateDelegate(typeof(Func<object?, object>), method);
        }

        // A built-in collection has no entry of its own.
        if (type.Assembly == typeof(Input).Assembly)
        {
            var create = typeof(Input).GetMethod(nameof(CreateBuiltIn), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(type);
            return (Func<object?, object>)Delegate.CreateDelegate(typeof(Func<object?, object>), create);
        }

        var typeArgs = type.GetGenericArguments();
        var paramTypes = new Type[1 + typeArgs.Length];
        paramTypes[0] = typeof(object);
        var argDelegates = new object[typeArgs.Length];
        for (var i = 0; i < typeArgs.Length; i++)
        {
            paramTypes[i + 1] = typeof(Func<,,,>).MakeGenericType(
                typeof(object), typeof(string), typeof(bool), typeof(ParseResult<>).MakeGenericType(typeArgs[i]));
            argDelegates[i] = ElementParsers.GetOrAdd(typeArgs[i], static t => BuildElementParser(t));
        }

        var genericMethod = target.GetMethod(
            "ParseInput",
            BindingFlags.Public | BindingFlags.Static,
            binder: null,
            types: paramTypes,
            modifiers: null);
        if (genericMethod is null)
            throw new NotSupportedException($"Type '{type.FullName}' does not expose a compatible ParseInput boundary entry.");

        return raw =>
        {
            var invokeArgs = new object?[1 + argDelegates.Length];
            invokeArgs[0] = raw;
            Array.Copy(argDelegates, 0, invokeArgs, 1, argDelegates.Length);
            try
            {
                return genericMethod.Invoke(null, invokeArgs)!;
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                throw ex.InnerException;
            }
        };
    }

    private static Delegate BuildElementParser(Type type)
    {
        // 1. Generated Trulic types (shapes, entities, unions, aliases, enums — non-generic or closed generic).
        if (type.IsEnum)
        {
            var boundary = type.Assembly.GetType(type.FullName + "Boundary", throwOnError: false);
            var enumParseAt = boundary?.GetMethod(
                "ParseAt",
                BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static,
                binder: null,
                types: [typeof(object), typeof(string), typeof(bool)],
                modifiers: null);
            if (enumParseAt is not null)
            {
                var delType = typeof(Func<,,,>).MakeGenericType(
                    typeof(object), typeof(string), typeof(bool), typeof(ParseResult<>).MakeGenericType(type));
                return Delegate.CreateDelegate(delType, enumParseAt);
            }
        }

        if (Attribute.IsDefined(type, typeof(TrulicGeneratedAttribute), inherit: false))
        {
            if (!type.IsGenericType)
            {
                var parseAt = type.GetMethod(
                    "ParseAt",
                    BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static,
                    binder: null,
                    types: [typeof(object), typeof(string), typeof(bool)],
                    modifiers: null);
                if (parseAt is not null)
                {
                    var delType = typeof(Func<,,,>).MakeGenericType(
                        typeof(object), typeof(string), typeof(bool), typeof(ParseResult<>).MakeGenericType(type));
                    var direct = Delegate.CreateDelegate(delType, parseAt);
                    if (!type.IsValueType)
                    {
                        var helper = typeof(Input).GetMethod(nameof(WrapExistingChildParser), BindingFlags.NonPublic | BindingFlags.Static)!
                            .MakeGenericMethod(type);
                        return (Delegate)helper.Invoke(null, [direct])!;
                    }
                    return direct;
                }
            }
            else
            {
                var typeArgs = type.GetGenericArguments();
                var paramTypes = new Type[3 + typeArgs.Length];
                paramTypes[0] = typeof(object);
                paramTypes[1] = typeof(string);
                paramTypes[2] = typeof(bool);
                var innerDelegates = new object[typeArgs.Length];
                for (var i = 0; i < typeArgs.Length; i++)
                {
                    paramTypes[3 + i] = typeof(Func<,,,>).MakeGenericType(
                        typeof(object), typeof(string), typeof(bool), typeof(ParseResult<>).MakeGenericType(typeArgs[i]));
                    innerDelegates[i] = ElementParsers.GetOrAdd(typeArgs[i], static t => BuildElementParser(t));
                }
                var parseAt = type.GetMethod(
                    "ParseAt",
                    BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static,
                    binder: null,
                    types: paramTypes,
                    modifiers: null);
                if (parseAt is not null)
                {
                    var helper = typeof(Input).GetMethod(nameof(CreateGenericTrulicElementParser), BindingFlags.NonPublic | BindingFlags.Static)!
                        .MakeGenericMethod(type);
                    return (Delegate)helper.Invoke(null, [parseAt, innerDelegates])!;
                }
            }
        }

        // 2. Built-in Trulic containers.
        if (type.IsGenericType)
        {
            var def = type.GetGenericTypeDefinition();
            var args = type.GetGenericArguments();
            if (def == typeof(Option<>))
            {
                var inner = ElementParsers.GetOrAdd(args[0], static t => BuildElementParser(t));
                var helper = typeof(Input).GetMethod(nameof(CreateOptionElementParser), BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(args[0]);
                return (Delegate)helper.Invoke(null, [inner])!;
            }
            if (def == typeof(TrulicList<>) || def == typeof(TrulicSet<>))
            {
                var inner = ElementParsers.GetOrAdd(args[0], static t => BuildElementParser(t));
                var helper = typeof(Input).GetMethod(def == typeof(TrulicSet<>)
                        ? nameof(CreateSetElementParser) : nameof(CreateListElementParser),
                    BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(args[0]);
                return (Delegate)helper.Invoke(null, [inner])!;
            }
            if (def == typeof(TrulicMap<,>) || def == typeof(KeyValuePair<,>))
            {
                var keyParser = ElementParsers.GetOrAdd(args[0], static t => BuildElementParser(t));
                var valParser = ElementParsers.GetOrAdd(args[1], static t => BuildElementParser(t));
                var helper = typeof(Input).GetMethod(def == typeof(TrulicMap<,>)
                        ? nameof(CreateMapElementParser) : nameof(CreateEntryElementParser),
                    BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(args[0], args[1]);
                return (Delegate)helper.Invoke(null, [keyParser, valParser])!;
            }
        }

        // 3. Built-in Trulic scalars.
        if (type == typeof(long))
            return (Func<object?, string, bool, ParseResult<long>>)(static (raw, path, _) =>
                TrulicParseSupport.TryLong(raw, out var v) ? ParseResult.Success(v) : ParseResult.Failure<long>(new ParseError(path, "InvalidFormat", null, TrulicParseSupport.MetaActual(raw))));
        if (type == typeof(decimal))
            return (Func<object?, string, bool, ParseResult<decimal>>)(static (raw, path, _) =>
                TrulicParseSupport.TryDecimal(raw, out var v) ? ParseResult.Success(v) : ParseResult.Failure<decimal>(new ParseError(path, "InvalidFormat", null, TrulicParseSupport.MetaActual(raw))));
        if (type == typeof(string))
            return (Func<object?, string, bool, ParseResult<string>>)(static (raw, path, _) =>
                TrulicParseSupport.TryString(raw, out var v) ? ParseResult.Success(v) : ParseResult.Failure<string>(new ParseError(path, "InvalidFormat", null, TrulicParseSupport.MetaActual(raw))));
        if (type == typeof(bool))
            return (Func<object?, string, bool, ParseResult<bool>>)(static (raw, path, _) =>
                TrulicParseSupport.TryBool(raw, out var v) ? ParseResult.Success(v) : ParseResult.Failure<bool>(new ParseError(path, "InvalidFormat", null, TrulicParseSupport.MetaActual(raw))));
        if (type == typeof(Guid))
            return (Func<object?, string, bool, ParseResult<Guid>>)(static (raw, path, _) =>
                TrulicParseSupport.TryGuid(raw, out var v) ? ParseResult.Success(v) : ParseResult.Failure<Guid>(new ParseError(path, "InvalidFormat", null, TrulicParseSupport.MetaActual(raw))));
        if (type == typeof(Rational))
            return (Func<object?, string, bool, ParseResult<Rational>>)(static (raw, path, _) =>
                TrulicParseSupport.TryRational(raw, out var v) ? ParseResult.Success(v) : ParseResult.Failure<Rational>(new ParseError(path, "InvalidFormat", null, TrulicParseSupport.MetaActual(raw))));
        if (type == typeof(DateTimeOffset))
            return (Func<object?, string, bool, ParseResult<DateTimeOffset>>)(static (raw, path, _) =>
                TrulicParseSupport.TryDateTimeOffset(raw, out var v, out var code) ? ParseResult.Success(v) : ParseResult.Failure<DateTimeOffset>(new ParseError(path, code, null, TrulicParseSupport.MetaActual(raw))));
        if (type == typeof(DateTime))
            return (Func<object?, string, bool, ParseResult<DateTime>>)(static (raw, path, _) =>
                TrulicParseSupport.TryDateTime(raw, out var v) ? ParseResult.Success(v) : ParseResult.Failure<DateTime>(new ParseError(path, "InvalidFormat", null, TrulicParseSupport.MetaActual(raw))));
        if (type == typeof(TimeSpan))
            return (Func<object?, string, bool, ParseResult<TimeSpan>>)(static (raw, path, _) =>
                TrulicParseSupport.TryDuration(raw, out var v) ? ParseResult.Success(v) : ParseResult.Failure<TimeSpan>(new ParseError(path, "InvalidFormat", null, TrulicParseSupport.MetaActual(raw))));
        if (type == typeof(TrulicBytes))
            return (Func<object?, string, bool, ParseResult<TrulicBytes>>)(static (raw, path, _) =>
                TrulicParseSupport.TryBytes(raw, out var v) ? ParseResult.Success(v) : ParseResult.Failure<TrulicBytes>(new ParseError(path, "InvalidFormat", null, TrulicParseSupport.MetaActual(raw))));
        if (type == DateOnlyType || type == TimeOnlyType)
        {
            var helper = typeof(Input).GetMethod(nameof(CreateCivilTimeElementParser), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(type);
            return (Delegate)helper.Invoke(null, null)!;
        }

        // 4. Ordinary host DTO or other CLR type.
        var hostHelper = typeof(Input).GetMethod(nameof(CreateHostElementParser), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(type);
        return (Delegate)hostHelper.Invoke(null, null)!;
    }

    private static Func<object?, string, bool, ParseResult<T>> WrapExistingChildParser<T>(Func<object?, string, bool, ParseResult<T>> inner) =>
        (raw, path, draft) =>
        {
            if (raw is T existing)
            {
                EntryVerify.Value(existing);
                return ParseResult.Success(existing);
            }
            return inner(raw, path, draft);
        };

    private static Func<object?, string, bool, ParseResult<TValue>> CreateGenericTrulicElementParser<TValue>(
        MethodInfo parseAt,
        object[] innerDelegates) =>
        (raw, path, draft) =>
        {
            if (raw is TValue existing && !typeof(TValue).IsValueType)
            {
                EntryVerify.Value(existing);
                return ParseResult.Success(existing);
            }
            var invokeArgs = new object?[3 + innerDelegates.Length];
            invokeArgs[0] = raw;
            invokeArgs[1] = path;
            invokeArgs[2] = draft;
            Array.Copy(innerDelegates, 0, invokeArgs, 3, innerDelegates.Length);
            try
            {
                return (ParseResult<TValue>)parseAt.Invoke(null, invokeArgs)!;
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                throw ex.InnerException;
            }
        };

    private static Func<object?, string, bool, ParseResult<Option<TElem>>> CreateOptionElementParser<TElem>(
        Func<object?, string, bool, ParseResult<TElem>> inner) =>
        (raw, path, draft) =>
        {
            if (TrulicParseSupport.IsNull(raw))
                return ParseResult.Success(Option.None<TElem>());
            var parsed = inner(raw, path, draft);
            if (draft && parsed.Errors.Count == 0) return default;
            return parsed.IsSuccess
                ? ParseResult.Success(Option.Some(parsed.Value))
                : ParseResult.Failure<Option<TElem>>(parsed.Errors);
        };

    private static Func<object?, string, bool, ParseResult<TrulicSet<T>>> CreateSetElementParser<T>(
        Func<object?, string, bool, ParseResult<T>> inner) where T : notnull
    {
        var list = CreateListElementParser(inner);
        return (raw, path, draft) =>
        {
            var result = list(raw, path, draft);
            if (draft && result.Errors.Count == 0) return default;
            return result.IsSuccess
                ? ParseResult.Success(TrulicSet.From(result.Value))
                : ParseResult.Failure<TrulicSet<T>>(result.Errors);
        };
    }

    private static Func<object?, string, bool, ParseResult<TrulicList<TElem>>> CreateListElementParser<TElem>(
        Func<object?, string, bool, ParseResult<TElem>> inner) =>
        (raw, path, draft) =>
        {
            if (!TrulicParseSupport.AsList(raw, out var items))
                return ParseResult.Failure<TrulicList<TElem>>(new ParseError(path, "InvalidFormat"));
            var errors = new List<ParseError>();
            var acc = new List<TElem>(items.Count);
            for (var i = 0; i < items.Count; i++)
            {
                var elemPath = TrulicParseSupport.Index(path, i);
                if (TrulicParseSupport.IsNull(items[i]))
                {
                    if (TrulicJson.AllowsNullArgument<TElem>())
                    {
                        var r = inner(items[i], elemPath, draft);
                        if (r.IsSuccess) { if (!draft) acc.Add(r.Value); }
                        else errors.AddRange(r.Errors);
                    }
                    else
                    {
                        errors.Add(new ParseError(elemPath, "MissingRequired"));
                    }
                }
                else
                {
                    var r = inner(items[i], elemPath, draft);
                    if (r.IsSuccess) { if (!draft) acc.Add(r.Value); }
                    else errors.AddRange(r.Errors);
                }
            }
            return errors.Count == 0
                ? draft ? default : ParseResult.Success(TrulicList.Of(acc.ToArray()))
                : ParseResult.Failure<TrulicList<TElem>>(errors);
        };

    private static Func<object?, string, bool, ParseResult<KeyValuePair<TKey, TValue>>> CreateEntryElementParser<TKey, TValue>(
        Func<object?, string, bool, ParseResult<TKey>> keyParser,
        Func<object?, string, bool, ParseResult<TValue>> valueParser) =>
        (raw, path, draft) =>
        {
            if (!TrulicParseSupport.AsMap(raw, out var fields))
                return ParseResult.Failure<KeyValuePair<TKey, TValue>>(new ParseError(path, "InvalidFormat"));
            var errors = new List<ParseError>();
            var key = Field("Key", keyParser);
            var value = Field("Value", valueParser);
            if (errors.Count != 0) return ParseResult.Failure<KeyValuePair<TKey, TValue>>(errors);
            return draft ? default : ParseResult.Success(new KeyValuePair<TKey, TValue>(key.Value, value.Value));

            ParseResult<T> Field<T>(string name, Func<object?, string, bool, ParseResult<T>> parse)
            {
                var fieldPath = TrulicParseSupport.Combine(path, name);
                var present = fields.TryGetValue(name, out var item);
                if (draft && !present) return default;
                if (TrulicParseSupport.IsNull(item) && !TrulicJson.AllowsNullArgument<T>())
                {
                    errors.Add(new ParseError(fieldPath, "MissingRequired"));
                    return default;
                }
                var result = parse(item, fieldPath, draft);
                if (!result.IsSuccess) errors.AddRange(result.Errors);
                return result;
            }
        };

    private static Func<object?, string, bool, ParseResult<TrulicMap<TKey, TVal>>> CreateMapElementParser<TKey, TVal>(
        Func<object?, string, bool, ParseResult<TKey>> keyParser,
        Func<object?, string, bool, ParseResult<TVal>> valParser) where TKey : notnull =>
        (raw, path, draft) =>
        {
            if (!TrulicParseSupport.AsMap(raw, out var src))
                return ParseResult.Failure<TrulicMap<TKey, TVal>>(new ParseError(path, "InvalidFormat"));
            var errors = new List<ParseError>();
            var pairs = new List<KeyValuePair<TKey, TVal>>(src.Count);
            foreach (var k in src.Keys.OrderBy(static s => s, StringComparer.Ordinal))
            {
                var entryPath = TrulicParseSupport.Key(path, k);
                var kr = keyParser(k, entryPath, draft);
                if (!kr.IsSuccess) errors.AddRange(kr.Errors);
                var vRaw = src[k];
                ParseResult<TVal> vr;
                if (TrulicParseSupport.IsNull(vRaw))
                {
                    vr = TrulicJson.AllowsNullArgument<TVal>()
                        ? valParser(vRaw, entryPath, draft)
                        : ParseResult.Failure<TVal>(new ParseError(entryPath, "MissingRequired"));
                }
                else
                {
                    vr = valParser(vRaw, entryPath, draft);
                }
                if (!vr.IsSuccess) errors.AddRange(vr.Errors);
                if (kr.IsSuccess && vr.IsSuccess && !draft)
                    pairs.Add(new KeyValuePair<TKey, TVal>(kr.Value, vr.Value));
            }
            if (errors.Count > 0)
                return ParseResult.Failure<TrulicMap<TKey, TVal>>(errors);
            if (draft)
                return default;
            var map = TrulicMap.Empty<TKey, TVal>();
            foreach (var p in pairs)
                map = map.Set(p.Key, p.Value);
            return ParseResult.Success(map);
        };

    private static Func<object?, string, bool, ParseResult<TTime>> CreateCivilTimeElementParser<TTime>() where TTime : struct =>
        static (raw, path, _) =>
        {
            var unwrapped = TrulicParseSupport.Unwrap(raw);
            if (unwrapped is TTime already)
                return ParseResult.Success(already);
            if (unwrapped is string s && TrulicJson.TryCivilTime<TTime>(s, out var parsed))
                return ParseResult.Success(parsed);
            return ParseResult.Failure<TTime>(new ParseError(path, "InvalidFormat", null, TrulicParseSupport.MetaActual(raw)));
        };

    private static Func<object?, string, bool, ParseResult<THost>> CreateHostElementParser<THost>() =>
        static (raw, path, _) =>
        {
            if (raw is THost existing)
                return ParseResult.Success(existing);
            return TrulicJson.ReadArgument<THost>(raw, path, JsonSerializerOptions.Default, civilTime: false);
        };

    private static ParseResult<T> Run<T>(
        InputReads reads,
        object? input,
        Func<object?, string, bool, ParseResult<T>> parse,
        bool draft)
    {
        var previous = _current;
        _current = reads;
        try { return parse(input, string.Empty, draft); }
        finally { _current = previous; }
    }

    private sealed class InputReads(InputReads? recorded = null)
    {
        private readonly ConditionalWeakTable<object, List<object?>> _values = recorded?._values ?? new();
        private readonly ConditionalWeakTable<object, StrongBox<int>>? _positions = recorded is null ? null : new();
        private readonly List<(object Input, object Retained)> _retained = recorded?._retained ?? new();
        private Dictionary<string, object?>? _keys = recorded?._keys;
        private int _nextRetained;

        public bool IsRecording => _positions is null;

        public InputReads Replay() => new(this);

        public T Read<T>(object input, Func<object, T> read)
        {
            if (_positions is null)
            {
                var value = read(input);
                _values.GetOrCreateValue(input).Add(value);
                return value;
            }
            if (!_values.TryGetValue(input, out var recorded))
                return read(input);
            var index = _positions.GetOrCreateValue(input);
            if (index.Value >= recorded.Count)
                return read(input);
            return (T)recorded[index.Value++]!;
        }

        public T Retain<T>(T input, Func<T, T> retain) where T : struct
        {
            if (_positions is null)
            {
                var kept = retain(input);
                _retained.Add((input, kept));
                return kept;
            }
            if (_nextRetained < _retained.Count
                && EqualityComparer<object>.Default.Equals(_retained[_nextRetained].Input, input))
            {
                return (T)_retained[_nextRetained++].Retained;
            }
            return retain(input);
        }

        public object? ReadKey(string key, Func<string, object?> decode)
        {
            if (_keys is not null && _keys.TryGetValue(key, out var cached))
                return cached;
            var value = decode(key);
            if (_positions is null)
            {
                _keys ??= new Dictionary<string, object?>(StringComparer.Ordinal);
                _keys[key] = value;
            }
            return value;
        }
    }
}
