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
        try
        {
            return Result.Ok<byte[], EncodingError>(Convert.FromHexString(text));
        }
        catch (FormatException)
        {
            return Result.Error<byte[], EncodingError>(EncodingError.InvalidHexCharacter(0, text));
        }
    }

    public static partial string ToBase64(byte[] data) => Convert.ToBase64String(data);

    public static partial Result<byte[], EncodingError> FromBase64(string text)
    {
        try
        {
            return Result.Ok<byte[], EncodingError>(Convert.FromBase64String(text));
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
