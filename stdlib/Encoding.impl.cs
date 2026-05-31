// Host implementation for the `Standard.Encoding` extern module (ADR-0005).
//
// Bound to Encoding.trulic via its `impl "Encoding.impl.cs"` clause. Every body
// is a pure, deterministic conversion: no ambient input, no side effects. The
// verify pipeline compiles this file and purity-checks it (TRULIC3011).
//
// Invalid input is reported as an EncodingError via Result — never an escaping
// exception across the domain boundary. `ToLowerInvariant` / `UTF8Encoding` use
// fixed encodings, not the ambient culture, so the results are reproducible.

using System;
using System.Text;
using Trulic.Runtime;

namespace Standard.Encoding;

public static partial class EncodingFunctions
{
    public static partial string ToHex(byte[] data) =>
        Convert.ToHexString(data).ToLowerInvariant();

    public static partial Result<byte[], EncodingError> FromHex(string text)
    {
        if (text.Length % 2 != 0)
            return Result.Error<byte[], EncodingError>(EncodingError.InvalidHexLength(text.Length));
        // Locate the actual offending character so the error payload's Position
        // and Character match the contract (not a fixed 0 + whole string).
        for (int i = 0; i < text.Length; i++)
        {
            if (!IsHexDigit(text[i]))
                return Result.Error<byte[], EncodingError>(
                    EncodingError.InvalidHexCharacter(i, text[i].ToString()));
        }
        return Result.Ok<byte[], EncodingError>(Convert.FromHexString(text));
    }

    private static bool IsHexDigit(char c) =>
        (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    public static partial string ToBase64(byte[] data) => Convert.ToBase64String(data);

    public static partial Result<byte[], EncodingError> FromBase64(string text)
    {
        // The contract accepts Base64 "with or without padding", but
        // Convert.FromBase64String requires length to be a multiple of four —
        // restore the missing '=' padding first. A length ≡ 1 (mod 4) is not a
        // valid Base64 length and cannot be padded.
        var padded = (text.Length % 4) switch
        {
            2 => text + "==",
            3 => text + "=",
            _ => text,
        };
        if (padded.Length % 4 != 0)
            return Result.Error<byte[], EncodingError>(EncodingError.InvalidBase64Character(text.Length, text));
        try
        {
            return Result.Ok<byte[], EncodingError>(Convert.FromBase64String(padded));
        }
        catch (FormatException)
        {
            return Result.Error<byte[], EncodingError>(EncodingError.InvalidBase64Character(0, text));
        }
    }

    // Fully qualified: the enclosing namespace `Standard.Encoding` shadows the
    // unqualified `Encoding` type name.
    public static partial byte[] ToUtf8(string text) => System.Text.Encoding.UTF8.GetBytes(text);

    public static partial Result<string, EncodingError> FromUtf8(byte[] data)
    {
        try
        {
            var strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            return Result.Ok<string, EncodingError>(strict.GetString(data));
        }
        catch (DecoderFallbackException)
        {
            return Result.Error<string, EncodingError>(EncodingError.InvalidUtf8Sequence(0));
        }
    }
}
