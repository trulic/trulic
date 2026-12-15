using System;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Runtime.Internal;

namespace Trulic.Runtime;

/// <summary>
/// Explicit restoration adapter for loading previously persisted domain state (#1766).
/// <para>
/// Ordinary <c>T.Parse</c>, <see cref="Input{T}"/>, and <see cref="JsonSerializer"/> follow creation rules
/// (requiring the declared <c>init</c> state and refusing types without <c>init</c>). A repository or storage
/// adapter creates a <see cref="DomainRestorer"/> to restore any declared state that passes current value checks
/// without relying on ambient or thread-local state.
/// </para>
/// </summary>
public sealed class DomainRestorer
{
    private static readonly ConcurrentDictionary<Type, Func<object?, RestorationToken, object>> Restorers = new();

    private readonly RestorationToken _token = new();

    /// <summary>
    /// Restores a complete persisted value of <typeparamref name="T"/> from raw boundary data
    /// (such as a dictionary or <see cref="JsonElement"/>), running all current checks while accepting
    /// any declared state even without an <c>init</c> entry or reachability from <c>init</c>.
    /// </summary>
    public ParseResult<T> Restore<T>(object? raw)
    {
        var invoker = Restorers.GetOrAdd(typeof(T), static type => BuildRestorer(type));
        return (ParseResult<T>)invoker(raw, _token);
    }

    /// <summary>
    /// Returns a read-only <see cref="JsonSerializerOptions"/> copy bound to this restorer.
    /// Deserializing domain values with these options applies restoration recursively across the full graph
    /// while leaving ordinary <see cref="JsonSerializerOptions"/> instances on creation rules.
    /// An <see cref="Input{T}"/> deserialized with either options instance still uses creation on <see cref="Input{T}.Parse"/>.
    /// </summary>
    public JsonSerializerOptions CreateJsonOptions(JsonSerializerOptions? baseOptions = null)
    {
        var copy = baseOptions is null
            ? new JsonSerializerOptions()
            : new JsonSerializerOptions(baseOptions);
        // Prevent System.Text.Json from substituting its shared JsonSerializerOptions.Default cache
        // (which would drop the per-options RestorationToken identity during Converter.Read).
        copy.Converters.Add(RestorationMarkerConverter.Instance);
        copy.MakeReadOnly(populateMissingResolver: true);
        TrulicJson.RegisterRestorationOptions(copy, _token);
        return copy;
    }

    private sealed class RestorationMarkerConverter : JsonConverterFactory
    {
        internal static readonly RestorationMarkerConverter Instance = new();
        public override bool CanConvert(Type typeToConvert) => false;
        public override JsonConverter? CreateConverter(Type typeToConvert, JsonSerializerOptions options) => null;
    }

    private static Func<object?, RestorationToken, object> BuildRestorer(Type type)
    {
        var target = type.IsEnum
            ? type.Assembly.GetType(type.FullName + "Boundary", throwOnError: false)
            : type;
        if (target is null)
            throw new NotSupportedException($"Type '{type.FullName}' does not expose a Trulic restoration boundary.");

        if (!type.IsGenericType)
        {
            var restoreMethod = target.GetMethod(
                "__Restore",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                binder: null,
                types: [typeof(object), typeof(RestorationToken)],
                modifiers: null);
            if (restoreMethod is not null)
            {
                return (raw, token) => InvokeStatic(restoreMethod, [raw, token]);
            }

            var parseMethod = target.GetMethod(
                "Parse",
                BindingFlags.Public | BindingFlags.Static,
                binder: null,
                types: [typeof(object)],
                modifiers: null);
            if (parseMethod is not null)
            {
                return (raw, _) => InvokeStatic(parseMethod, [raw]);
            }

            throw new NotSupportedException($"Type '{type.FullName}' does not expose a Trulic restoration boundary.");
        }

        var typeArgs = type.GetGenericArguments();
        var paramTypes = new Type[2 + typeArgs.Length];
        paramTypes[0] = typeof(object);
        paramTypes[1] = typeof(RestorationToken);
        var argDelegates = new object[typeArgs.Length];
        for (var i = 0; i < typeArgs.Length; i++)
        {
            paramTypes[i + 2] = typeof(Func<,,,>).MakeGenericType(
                typeof(object), typeof(string), typeof(bool), typeof(ParseResult<>).MakeGenericType(typeArgs[i]));
            argDelegates[i] = Input.ElementParserForRestore(typeArgs[i]);
        }

        var genericRestore = target.GetMethod(
            "__Restore",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
            binder: null,
            types: paramTypes,
            modifiers: null);
        if (genericRestore is null)
            throw new NotSupportedException($"Type '{type.FullName}' does not expose a compatible generic restoration boundary.");

        return (raw, token) =>
        {
            var args = new object?[2 + argDelegates.Length];
            args[0] = raw;
            args[1] = token;
            for (var i = 0; i < argDelegates.Length; i++)
                args[i + 2] = ((Func<RestorationToken, Delegate>)argDelegates[i])(token);
            return InvokeStatic(genericRestore, args);
        };
    }

    private static object InvokeStatic(MethodInfo method, object?[] args)
    {
        try
        {
            return method.Invoke(null, args)!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            throw ex.InnerException;
        }
    }
}
