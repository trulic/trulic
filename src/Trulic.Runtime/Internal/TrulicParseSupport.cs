using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>Shared boundary-parser coercion and path helpers called by generated parsers.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class TrulicParseSupport
{
    public static string Combine(string path, string seg) =>
        path.Length == 0 ? seg : path + "." + seg;

    public static string Index(string path, int i) =>
        path + "[" + i.ToString(CultureInfo.InvariantCulture) + "]";

    public static string Key(string path, string key) =>
        path + "[\"" + key.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"]";

    public static ParseError Redact(ParseError e)
    {
        var path = e.Path;
        var mapKeyIndex = path.IndexOf("[\"", StringComparison.Ordinal);
        if (mapKeyIndex >= 0)
            path = path.Substring(0, mapKeyIndex);
        return new ParseError(path, e.Code);
    }

    public static IReadOnlyDictionary<string, string> MetaActual(object? raw) =>
        new Dictionary<string, string>
        {
            ["actual"] = raw switch
            {
                null => "null",
                JsonElement { ValueKind: JsonValueKind.String } json when !TryText(json, out _) => json.GetRawText(),
                _ => Convert.ToString(raw, CultureInfo.InvariantCulture) ?? "null",
            },
        };

    public static object? KeyValue(string key) =>
        Unwrap(Input.ReadKey(key, static (string text) =>
        {
            try
            {
                using (JsonDocument document = JsonDocument.Parse(text))
                    return document.RootElement.Clone();
            }
            catch (JsonException)
            {
                return text;
            }
        }));

    private static JsonElement ReadJson(object raw) =>
        Input.Retain<JsonElement>((JsonElement)raw,
            static (JsonElement value) => value.ValueKind == JsonValueKind.Undefined ? value : value.Clone());

    public static bool IsNull(object? raw) =>
        raw is null || (raw is JsonElement
            && ReadJson(raw).ValueKind is JsonValueKind.Null or JsonValueKind.Undefined);

    public static bool AsMap(object? raw, out IReadOnlyDictionary<string, object?> map)
    {
        if (raw is IReadOnlyDictionary<string, object?> ro) { map = ro; return true; }
        if (raw is IDictionary<string, object?> d)
        {
            var copy = new Dictionary<string, object?>();
            foreach (var kv in d) copy[kv.Key] = kv.Value;
            map = copy;
            return true;
        }
        if (raw is IDictionary ng)
        {
            var copy = new Dictionary<string, object?>();
            foreach (DictionaryEntry kv in ng)
                if (kv.Key is string sk) copy[sk] = kv.Value;
            map = copy;
            return true;
        }
        if (raw is JsonElement && ReadJson(raw) is { ValueKind: JsonValueKind.Object } jo)
        {
            var copy = new Dictionary<string, object?>();
            try
            {
                foreach (JsonProperty prop in jo.EnumerateObject()) copy[prop.Name] = Unwrap(prop.Value);
                map = copy;
                return true;
            }
            catch (InvalidOperationException)
            {
                // A name with half of a surrogate pair names no field.
            }
        }
        map = ImmutableDictionary<string, object?>.Empty;
        return false;
    }

    public static object? Unwrap(object? raw)
    {
        if (raw is TextValues texts) return texts.Text ?? raw;
        if (raw is not JsonElement) return raw;
        JsonElement je = ReadJson(raw);
        return je.ValueKind switch
        {
            JsonValueKind.String => TryText(je, out string text) ? text : je,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => je,
        };
    }

    /// <summary>Reads JSON text. It fails for half of a surrogate pair, such as <c>"\ud800"</c>.</summary>
    private static bool TryText(JsonElement json, out string text)
    {
        try
        {
            text = json.GetString()!;
            return true;
        }
        catch (InvalidOperationException)
        {
            text = "";
            return false;
        }
    }

    public static bool AsList(object? raw, out IReadOnlyList<object?> list)
    {
        if (raw is IReadOnlyList<object?> rl) { list = rl; return true; }
        if (raw is JsonElement)
        {
            JsonElement je = ReadJson(raw);
            if (je.ValueKind != JsonValueKind.Array) { list = Array.Empty<object?>(); return false; }
            var jl = new List<object?>();
            foreach (JsonElement el in je.EnumerateArray()) jl.Add(Unwrap(el));
            list = jl;
            return true;
        }
        if (raw is string || raw is IDictionary || raw is byte[]) { list = Array.Empty<object?>(); return false; }
        if (raw is IEnumerable e)
        {
            list = Input.Read<List<object?>>(e, static (object input) =>
            {
                var items = new List<object?>();
                foreach (object? item in (IEnumerable)input) items.Add(item);
                return items;
            });
            return true;
        }
        list = Array.Empty<object?>();
        return false;
    }

    public static bool TryString(object? raw, out string value)
    {
        if (Unwrap(raw) is string s && TrulicString.TryNfc(s, out string normalized)) { value = normalized; return true; }
        value = "";
        return false;
    }

    public static bool TryLong(object? raw, out long value)
    {
        raw = Unwrap(raw);
        switch (raw)
        {
            case long l: value = l; return true;
            case int i: value = i; return true;
            case short sh: value = sh; return true;
            case byte b: value = b; return true;
            case sbyte sb: value = sb; return true;
            case ushort us: value = us; return true;
            case uint ui: value = ui; return true;
            case ulong ul when ul <= long.MaxValue: value = (long)ul; return true;
            case decimal d when d >= long.MinValue && d <= long.MaxValue && decimal.Truncate(d) == d: value = (long)d; return true;
            case JsonElement number when number.ValueKind == JsonValueKind.Number:
                if (TryRational(number, out Rational rational))
                {
                    try { value = rational.ToIntegerExact(); return true; }
                    catch (InvalidOperationException) { }
                    catch (OverflowException) { }
                }
                break;
        }
        if (raw is string s && long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long p)) { value = p; return true; }
        value = 0;
        return false;
    }

    public static bool TryRational(object? raw, out Rational value) =>
        TrulicJson.TryRational(Unwrap(raw), out value);

    public static bool TryDecimal(object? raw, out decimal value) =>
        TrulicJson.TryDecimal(Unwrap(raw), out value);

    public static bool TryBool(object? raw, out bool value)
    {
        raw = Unwrap(raw);
        if (raw is TextValues { IsChecked: true }) { value = true; return true; }
        if (raw is bool b) { value = b; return true; }
        if (raw is string s && bool.TryParse(s, out bool p)) { value = p; return true; }
        value = false;
        return false;
    }

    public static bool TryDuration(object? raw, out TimeSpan value)
    {
        raw = Unwrap(raw);
        if (raw is TimeSpan t) { value = t; return true; }
        if (raw is string s) return TrulicDuration.TryParse(s, out value);
        value = default;
        return false;
    }

    public static bool TryGuid(object? raw, out Guid value)
    {
        raw = Unwrap(raw);
        if (raw is Guid g) { value = g; return true; }
        if (raw is string s && Guid.TryParse(s, out Guid p)) { value = p; return true; }
        value = default;
        return false;
    }

    public static bool TryDateTimeOffset(object? raw, out DateTimeOffset value, out string code) =>
        TrulicJson.TryInstant(Unwrap(raw), out value, out code);

    public static bool TryDateTime(object? raw, out DateTime value) =>
        TrulicJson.TryLocalDateTime(Unwrap(raw), out value);

    public static bool TryBytes(object? raw, out TrulicBytes value)
    {
        raw = Unwrap(raw);
        if (raw is TrulicBytes tb) { value = tb; return true; }
        if (raw is byte[] b) { value = TrulicBytes.From(b); return true; }
        if (raw is string s)
        {
            try { value = TrulicBytes.From(Convert.FromBase64String(s)); return true; }
            catch (FormatException) { }
        }
        value = TrulicBytes.Empty;
        return false;
    }
}
