# Extern module: Standard.Security

[Source file](../../stdlib/Security.trulic)

_Project: `stdlib`_

_Implemented by: `Security.impl.cs`_

**Imports:** [Standard.Digests](Standard.Digests.md)

## Rationale

> Security operations require deterministic, pure implementations for
> data integrity, password handling, and legacy system interoperability.
> All randomness (salts, nonces) must be provided by the caller to
> maintain purity and testability. Each extern is bound to a pure-BCL
> implementation in Security.impl.cs and purity-checked at verify time
> (ADR-0005). Every public extern carries known-answer `verify` vectors
> (NIST/FIPS/RFC) that execute against the bundled implementation.
> A hash and a tag have a FIXED length, so each one returns the alias
> Standard.Digests states it in; inputs stay Bytes.

## Scenarios

- NIST known-answer vectors · `Sha256` · verified
- NIST known-answer vectors · `Sha512` · verified
- RFC 4231 test case 1 · `HmacSha256` · verified
- RFC 4231 test case 1 · `HmacSha512` · verified
- PBKDF2-HMAC, 100k iterations (floor boundary) · `Pbkdf2` · verified
- parameter floors reject · `Pbkdf2` · verified
- PBKDF2-HMAC, 100k iterations (floor boundary) · `Pbkdf2Bytes` · verified
- parameter floors reject · `Pbkdf2Bytes` · verified
- matching hash accepts, mismatching hash rejects · `VerifyPbkdf2Bytes` · verified
- canonical check value (0xCBF43926) · `Crc32` · verified
- RFC 1321 known-answer vectors · `Md5` · verified
- known-answer vectors · `Sha1` · verified

**Evidence in this build** · source `3812ced1e10c`

- **Build:** passed
- **Examples:** 23 passed ([Sha256](Standard.Security.md#/declarations/function/536861323536) 2, [Sha512](Standard.Security.md#/declarations/function/536861353132) 2, [HmacSha256](Standard.Security.md#/declarations/function/486d6163536861323536) 1, [HmacSha512](Standard.Security.md#/declarations/function/486d6163536861353132) 1, [Pbkdf2](Standard.Security.md#/declarations/function/50626b646632) 5, [Pbkdf2Bytes](Standard.Security.md#/declarations/function/50626b6466324279746573) 5, [VerifyPbkdf2Bytes](Standard.Security.md#/declarations/function/56657269667950626b6466324279746573) 2, [Crc32](Standard.Security.md#/declarations/function/4372633332) 1, [Md5](Standard.Security.md#/declarations/function/4d6435) 2, [Sha1](Standard.Security.md#/declarations/function/53686131) 2)
- **Claims about all inputs:** none
- **Outcomes:** no branch outcomes to cover
- **Would we notice a change?** [10 changes](Standard.Security.md#/evidence) · 10 detected
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/536861323536"></a>

### `public extern Sha256`(data: `Bytes`): [Sha256Digest](Standard.Digests.md#/declarations/alias/536861323536446967657374)

Computes SHA-256 hash of the input data.
Used for data integrity, checksums, and PII masking.

**Trusted because:** System.Security.Cryptography.SHA256.HashData is deterministic and returns 32 bytes

**Rejects:** `ExternFault`

**Verified behaviors:**

- **NIST known-answer vectors** _[verified]_ — listed examples checked
  - <a id="/functions/Sha256/verify/1/row/1"></a>`Bytes.Empty` == Bytes.FromHex("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855") _[verified]_ — execution unknown
  - <a id="/functions/Sha256/verify/1/row/2"></a>`Bytes.FromString("abc")` == Bytes.FromHex("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad") _[verified]_ — execution unknown

<a id="/declarations/function/536861353132"></a>

### `public extern Sha512`(data: `Bytes`): [Sha512Digest](Standard.Digests.md#/declarations/alias/536861353132446967657374)

Computes SHA-512 hash of the input data.
Used for enhanced security requirements.

**Trusted because:** System.Security.Cryptography.SHA512.HashData is deterministic and returns 64 bytes

**Rejects:** `ExternFault`

**Verified behaviors:**

- **NIST known-answer vectors** _[verified]_ — listed examples checked
  - <a id="/functions/Sha512/verify/1/row/1"></a>`Bytes.Empty` == Bytes.FromHex("cf83e1357eefb8bdf1542850d66d8007d620e4050b5715dc83f4a921d36ce9ce47d0d13c5d85f2b0ff8318d2877eec2f63b931bd47417a81a538327af927da3e") _[verified]_ — execution unknown
  - <a id="/functions/Sha512/verify/1/row/2"></a>`Bytes.FromString("abc")` == Bytes.FromHex("ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f") _[verified]_ — execution unknown

<a id="/declarations/function/486d6163536861323536"></a>

### `public extern HmacSha256`(key: `Bytes`, data: `Bytes`): [HmacSha256Tag](Standard.Digests.md#/declarations/alias/486d6163536861323536546167)

Computes HMAC-SHA256 using the provided key and data.
Used for message authentication and API key generation.

**Trusted because:** System.Security.Cryptography.HMACSHA256.HashData is deterministic and returns 32 bytes for any key length

**Rejects:** `ExternFault`

**Verified behaviors:**

- **RFC 4231 test case 1** _[verified]_ — listed examples checked
  - <a id="/functions/HmacSha256/verify/1/row/1"></a>`(key: Bytes.FromHex("0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b"), data: Bytes.FromString("Hi There"))` == Bytes.FromHex("b0344c61d8db38535ca8afceaf0bf12b881dc200c9833da726e9376c2e32cff7") _[verified]_ — execution unknown

<a id="/declarations/function/486d6163536861353132"></a>

### `public extern HmacSha512`(key: `Bytes`, data: `Bytes`): [HmacSha512Tag](Standard.Digests.md#/declarations/alias/486d6163536861353132546167)

Computes HMAC-SHA512 using the provided key and data.
Used for enhanced message authentication.

**Trusted because:** System.Security.Cryptography.HMACSHA512.HashData is deterministic and returns 64 bytes for any key length

**Rejects:** `ExternFault`

**Verified behaviors:**

- **RFC 4231 test case 1** _[verified]_ — listed examples checked
  - <a id="/functions/HmacSha512/verify/1/row/1"></a>`(key: Bytes.FromHex("0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b"), data: Bytes.FromString("Hi There"))` == Bytes.FromHex("87aa7cdea5ef619d4ff0b4241a1d6cb02379f4e2ce4ec2787ad0b30545e17cdedaa833b7d6b8a702038b274eaea3f4e4be9d914eeb61f1702e696c203a126854") _[verified]_ — execution unknown

<a id="/declarations/function/50626b646632"></a>

### `public extern Pbkdf2`(password: `String`, salt: `Bytes`, iterations: `Integer`, hashAlgorithm: [HashAlgorithm](Standard.Security.md#/declarations/union/48617368416c676f726974686d)): Result\<String, [SecurityError](Standard.Security.md#/declarations/error/53656375726974794572726f72)\>

Derives a password hash using PBKDF2 (FIPS-compliant).
Returns the derived key as a Base64 string.
Enforced floors: salt >= 8 bytes (16 recommended) and
iterations >= 100_000 — a *minimum* against silently-broken
derivations, not a recommendation; prefer current OWASP guidance
(600k for SHA256, 210k for SHA512 as of 2023).

**Trusted because:** Rfc2898DeriveBytes.Pbkdf2 is deterministic for its inputs, and the checks above it keep the salt and iteration floors

**Rejects:** [SecurityError](Standard.Security.md#/declarations/error/53656375726974794572726f72)

**Preconditions:**

- `salt.Length >= 8` rejects `SecurityError.WeakSalt { ActualLength: salt.Length, MinimumLength: 8 }`
- `iterations >= 100000` rejects `SecurityError.WeakIterations { Actual: iterations, Minimum: 100000 }`

**Verified behaviors:**

- **PBKDF2-HMAC, 100k iterations (floor boundary)** _[verified]_ — listed examples checked
  - <a id="/functions/Pbkdf2/verify/1/row/1"></a>`("password", Bytes.FromString("saltsalt"), 100000, HashAlgorithm.SHA256)` == "Dq/FSAE9aDFLhneTCYV8JA1eJS7pdgr51O28euBcxUc=" _[verified]_ — execution unknown
  - <a id="/functions/Pbkdf2/verify/1/row/2"></a>`("password", Bytes.FromString("saltsalt"), 100000, HashAlgorithm.SHA512)` == "yl9A+WYl/cdMJk4k+cR0duy2+ZSMyis0deswmxZS3+rk9Ecyq2xm8D+bQC3D7yI7xjK0wPjLVr+oqCeyKE9Gpw==" _[verified]_ — execution unknown
- **parameter floors reject** _[verified]_ — listed examples checked
  - <a id="/functions/Pbkdf2/verify/2/row/1"></a>`("password", Bytes.FromString("salt"), 100000, HashAlgorithm.SHA256)` rejects SecurityError.WeakSalt { ActualLength: 4, MinimumLength: 8 } _[verified]_ — execution unknown
    - checks `rejection` (member), `rejection.ActualLength`, `rejection.MinimumLength`
  - <a id="/functions/Pbkdf2/verify/2/row/2"></a>`("password", Bytes.FromString("saltsalt"), 99999, HashAlgorithm.SHA256)` rejects SecurityError.WeakIterations { Actual: 99999, Minimum: 100000 } _[verified]_ — execution unknown
    - checks `rejection` (member), `rejection.Actual`, `rejection.Minimum`
  - <a id="/functions/Pbkdf2/verify/2/row/3"></a>`("password", Bytes.FromString("salt"), 99999, HashAlgorithm.SHA256)` rejects SecurityError.WeakSalt { ActualLength: 4, MinimumLength: 8 } _[verified]_ — execution unknown
    - checks `rejection` (member), `rejection.ActualLength`, `rejection.MinimumLength`

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 5 changes · 5 caught by examples

- `check salt.Length >= 8; check iterations >= 100000 -> check iterations >= 100000; check salt.Length >= 8` (occurrence 1) caught by `Standard.Security.Pbkdf2` ["parameter floors reject", row 3](Standard.Security.md#/functions/Pbkdf2/verify/2/row/3)
- `salt.Length >= 8 -> true` (occurrence 1) caught by `Standard.Security.Pbkdf2` ["parameter floors reject", row 1](Standard.Security.md#/functions/Pbkdf2/verify/2/row/1), `Standard.Security.Pbkdf2` ["parameter floors reject", row 3](Standard.Security.md#/functions/Pbkdf2/verify/2/row/3)
- `>= -> >` (occurrence 1) caught by `Standard.Security.Pbkdf2` ["PBKDF2-HMAC, 100k iterations (floor boundary)", row 1](Standard.Security.md#/functions/Pbkdf2/verify/1/row/1), `Standard.Security.Pbkdf2` ["PBKDF2-HMAC, 100k iterations (floor boundary)", row 2](Standard.Security.md#/functions/Pbkdf2/verify/1/row/2), `Standard.Security.Pbkdf2` ["parameter floors reject", row 2](Standard.Security.md#/functions/Pbkdf2/verify/2/row/2)
- `iterations >= 100000 -> true` (occurrence 1) caught by `Standard.Security.Pbkdf2` ["parameter floors reject", row 2](Standard.Security.md#/functions/Pbkdf2/verify/2/row/2)
- `>= -> >` (occurrence 2) caught by `Standard.Security.Pbkdf2` ["PBKDF2-HMAC, 100k iterations (floor boundary)", row 1](Standard.Security.md#/functions/Pbkdf2/verify/1/row/1), `Standard.Security.Pbkdf2` ["PBKDF2-HMAC, 100k iterations (floor boundary)", row 2](Standard.Security.md#/functions/Pbkdf2/verify/1/row/2)

<a id="/declarations/function/50626b6466324279746573"></a>

### `public extern Pbkdf2Bytes`(password: `String`, salt: `Bytes`, iterations: `Integer`, hashAlgorithm: [HashAlgorithm](Standard.Security.md#/declarations/union/48617368416c676f726974686d)): Result\<Bytes, [SecurityError](Standard.Security.md#/declarations/error/53656375726974794572726f72)\>

Derives a password hash using PBKDF2 returning raw bytes.
For applications that need the raw hash bytes for custom encoding.
Same parameter floors as Pbkdf2: salt >= 8 bytes, iterations >= 100_000.

**Trusted because:** Rfc2898DeriveBytes.Pbkdf2 is deterministic for its inputs, and the checks above it keep the salt and iteration floors

**Rejects:** [SecurityError](Standard.Security.md#/declarations/error/53656375726974794572726f72)

**Preconditions:**

- `salt.Length >= 8` rejects `SecurityError.WeakSalt { ActualLength: salt.Length, MinimumLength: 8 }`
- `iterations >= 100000` rejects `SecurityError.WeakIterations { Actual: iterations, Minimum: 100000 }`

**Verified behaviors:**

- **PBKDF2-HMAC, 100k iterations (floor boundary)** _[verified]_ — listed examples checked
  - <a id="/functions/Pbkdf2Bytes/verify/1/row/1"></a>`("password", Bytes.FromString("saltsalt"), 100000, HashAlgorithm.SHA256)` == Bytes.FromHex("0eafc548013d68314b86779309857c240d5e252ee9760af9d4edbc7ae05cc547") _[verified]_ — execution unknown
  - <a id="/functions/Pbkdf2Bytes/verify/1/row/2"></a>`("password", Bytes.FromString("saltsalt"), 100000, HashAlgorithm.SHA512)` == Bytes.FromHex("ca5f40f96625fdc74c264e24f9c47476ecb6f9948cca2b3475eb309b1652dfeae4f44732ab6c66f03f9b402dc3ef223bc632b4c0f8cb56bfa8a827b2284f46a7") _[verified]_ — execution unknown
- **parameter floors reject** _[verified]_ — listed examples checked
  - <a id="/functions/Pbkdf2Bytes/verify/2/row/1"></a>`("password", Bytes.FromString("salt"), 100000, HashAlgorithm.SHA256)` rejects SecurityError.WeakSalt { ActualLength: 4, MinimumLength: 8 } _[verified]_ — execution unknown
    - checks `rejection` (member), `rejection.ActualLength`, `rejection.MinimumLength`
  - <a id="/functions/Pbkdf2Bytes/verify/2/row/2"></a>`("password", Bytes.FromString("saltsalt"), 99999, HashAlgorithm.SHA256)` rejects SecurityError.WeakIterations { Actual: 99999, Minimum: 100000 } _[verified]_ — execution unknown
    - checks `rejection` (member), `rejection.Actual`, `rejection.Minimum`
  - <a id="/functions/Pbkdf2Bytes/verify/2/row/3"></a>`("password", Bytes.FromString("salt"), 99999, HashAlgorithm.SHA256)` rejects SecurityError.WeakSalt { ActualLength: 4, MinimumLength: 8 } _[verified]_ — execution unknown
    - checks `rejection` (member), `rejection.ActualLength`, `rejection.MinimumLength`

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 5 changes · 5 caught by examples

- `check salt.Length >= 8; check iterations >= 100000 -> check iterations >= 100000; check salt.Length >= 8` (occurrence 1) caught by `Standard.Security.Pbkdf2Bytes` ["parameter floors reject", row 3](Standard.Security.md#/functions/Pbkdf2Bytes/verify/2/row/3)
- `salt.Length >= 8 -> true` (occurrence 1) caught by `Standard.Security.Pbkdf2Bytes` ["parameter floors reject", row 1](Standard.Security.md#/functions/Pbkdf2Bytes/verify/2/row/1), `Standard.Security.Pbkdf2Bytes` ["parameter floors reject", row 3](Standard.Security.md#/functions/Pbkdf2Bytes/verify/2/row/3)
- `>= -> >` (occurrence 1) caught by `Standard.Security.Pbkdf2Bytes` ["PBKDF2-HMAC, 100k iterations (floor boundary)", row 1](Standard.Security.md#/functions/Pbkdf2Bytes/verify/1/row/1), `Standard.Security.Pbkdf2Bytes` ["PBKDF2-HMAC, 100k iterations (floor boundary)", row 2](Standard.Security.md#/functions/Pbkdf2Bytes/verify/1/row/2), `Standard.Security.Pbkdf2Bytes` ["parameter floors reject", row 2](Standard.Security.md#/functions/Pbkdf2Bytes/verify/2/row/2)
- `iterations >= 100000 -> true` (occurrence 1) caught by `Standard.Security.Pbkdf2Bytes` ["parameter floors reject", row 2](Standard.Security.md#/functions/Pbkdf2Bytes/verify/2/row/2)
- `>= -> >` (occurrence 2) caught by `Standard.Security.Pbkdf2Bytes` ["PBKDF2-HMAC, 100k iterations (floor boundary)", row 1](Standard.Security.md#/functions/Pbkdf2Bytes/verify/1/row/1), `Standard.Security.Pbkdf2Bytes` ["PBKDF2-HMAC, 100k iterations (floor boundary)", row 2](Standard.Security.md#/functions/Pbkdf2Bytes/verify/1/row/2)

<a id="/declarations/function/56657269667950626b6466324279746573"></a>

### `public extern VerifyPbkdf2Bytes`(storedHash: `Bytes`, password: `String`, salt: `Bytes`, iterations: `Integer`, hashAlgorithm: [HashAlgorithm](Standard.Security.md#/declarations/union/48617368416c676f726974686d)): `Boolean`

Verifies a PBKDF2-derived key against stored bytes in constant time.
Deliberately floor-free: stored hashes derived under legacy parameters
must remain verifiable; the floors apply where new hashes are created.

**Trusted because:** it derives with Rfc2898DeriveBytes.Pbkdf2 and compares with CryptographicOperations.FixedTimeEquals

**Rejects:** `ExternFault`

**Verified behaviors:**

- **matching hash accepts, mismatching hash rejects** _[verified]_ — listed examples checked
  - `(storedHash: Bytes.FromHex("0eafc548013d68314b86779309857c240d5e252ee9760af9d4edbc7ae05cc547"), password: "password", salt: Bytes.FromString("saltsalt"), iterations: 100000, hashAlgorithm: HashAlgorithm.SHA256)` == true _[verified]_ — execution unknown
  - `(storedHash: Bytes.FromHex("0000000000000000000000000000000000000000000000000000000000000000"), password: "password", salt: Bytes.FromString("saltsalt"), iterations: 100000, hashAlgorithm: HashAlgorithm.SHA256)` == false _[verified]_ — execution unknown

<a id="/declarations/function/4372633332"></a>

### `public extern Crc32`(data: `Bytes`): `Integer`

Computes CRC32 checksum for data integrity checks.
Not cryptographically secure - use for error detection only.

**Trusted because:** a table-driven CRC-32 (IEEE 802.3, reflected) that returns a value from 0 to 4294967295

**Rejects:** `ExternFault`

**Verified behaviors:**

- **canonical check value (0xCBF43926)** _[verified]_ — listed examples checked
  - `Bytes.FromString("123456789")` == 3421780262 _[verified]_ — execution unknown

<a id="/declarations/function/4d6435"></a>

### `public extern Md5`(data: `Bytes`): [Md5Digest](Standard.Digests.md#/declarations/alias/4d6435446967657374)

Computes MD5 hash (INSECURE - legacy systems only).
DO NOT use for new systems. Retained only for legacy integration.

**Trusted because:** System.Security.Cryptography.MD5.HashData is deterministic and returns 16 bytes; kept for legacy interop only

**Rejects:** `ExternFault`

**Verified behaviors:**

- **RFC 1321 known-answer vectors** _[verified]_ — listed examples checked
  - <a id="/functions/Md5/verify/1/row/1"></a>`Bytes.Empty` == Bytes.FromHex("d41d8cd98f00b204e9800998ecf8427e") _[verified]_ — execution unknown
  - <a id="/functions/Md5/verify/1/row/2"></a>`Bytes.FromString("abc")` == Bytes.FromHex("900150983cd24fb0d6963f7d28e17f72") _[verified]_ — execution unknown

<a id="/declarations/function/53686131"></a>

### `public extern Sha1`(data: `Bytes`): [Sha1Digest](Standard.Digests.md#/declarations/alias/53686131446967657374)

Computes SHA-1 hash (INSECURE - legacy systems only).
DO NOT use for new systems. Retained only for legacy integration.

**Trusted because:** System.Security.Cryptography.SHA1.HashData is deterministic and returns 20 bytes; kept for legacy interop only

**Rejects:** `ExternFault`

**Verified behaviors:**

- **known-answer vectors** _[verified]_ — listed examples checked
  - <a id="/functions/Sha1/verify/1/row/1"></a>`Bytes.Empty` == Bytes.FromHex("da39a3ee5e6b4b0d3255bfef95601890afd80709") _[verified]_ — execution unknown
  - <a id="/functions/Sha1/verify/1/row/2"></a>`Bytes.FromString("abc")` == Bytes.FromHex("a9993e364706816aba3e25717850c26c9cd0d89d") _[verified]_ — execution unknown

## Unions

<a id="/declarations/union/48617368416c676f726974686d"></a>

### `HashAlgorithm`

Hash algorithm for password derivation functions.

- **`SHA256`**
- **`SHA512`**

## Errors

<a id="/declarations/error/53656375726974794572726f72"></a>

### `SecurityError`

Domain rejections for the key-derivation functions: parameter floors
that prevent silently-broken derivations (#436).

- **`WeakSalt`(ActualLength: `Integer`, MinimumLength: `Integer`)**
- **`WeakIterations`(Actual: `Integer`, Minimum: `Integer`)**
- **`Unexpected`(Extern: `String`, ExceptionType: `String`, Detail: `String`)** _(injected)_

<a id="/evidence"></a>

## Module evidence

**Evidence:** no branch outcomes to cover · CC 2

**Mutation:** 10 changes · 10 caught by examples

## Trust

No trust entries.

