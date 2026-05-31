# Extern module: Standard.Encoding

_Implemented by: `Encoding.impl.cs`_

## Rationale

> Safe, explicit conversion between Bytes and String formats prevents
> encoding confusion bugs and "String as Bytes" anti-patterns.
> All conversions are pure and deterministic, implemented in
> Encoding.impl.cs and purity-checked at verify time (ADR-0005).

## Errors

### `EncodingError`

Errors that can occur during encoding/decoding operations.

- **`InvalidHexCharacter`(Position: Integer, Character: String)** — Invalid hexadecimal character encountered
- **`InvalidHexLength`(Length: Integer)** — Hexadecimal string has odd length (must be even)
- **`InvalidBase64Character`(Position: Integer, Character: String)** — Invalid Base64 character encountered
- **`InvalidUtf8Sequence`(Position: Integer)** — Invalid UTF-8 byte sequence

## Functions

### `public extern ToHex(data: Bytes): String`

Converts bytes to hexadecimal string (lowercase).
Used for checksums, binary data display, and debugging.

### `public extern FromHex(text: String): Result<Bytes, EncodingError>`

Converts hexadecimal string to bytes.
Accepts both lowercase and uppercase hex.
Returns error for invalid hex characters or odd-length strings.

### `public extern ToBase64(data: Bytes): String`

Converts bytes to Base64 string.
Uses standard Base64 alphabet with padding.

### `public extern FromBase64(text: String): Result<Bytes, EncodingError>`

Converts Base64 string to bytes.
Accepts standard Base64 with or without padding.
Returns error for invalid Base64 characters.

### `public extern ToUtf8(text: String): Bytes`

Converts string to UTF-8 bytes.
All valid Unicode strings can be encoded.

### `public extern FromUtf8(data: Bytes): Result<String, EncodingError>`

Converts UTF-8 bytes to string.
Returns error for invalid UTF-8 byte sequences.

