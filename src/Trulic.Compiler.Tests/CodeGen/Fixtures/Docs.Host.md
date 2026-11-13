# Extern module: Docs.Host

_Implemented by: `Host.impl.cs`_

## Functions

### `extern Internal(n: Integer): Integer`

_(internal — not host-callable)_

**Trusted because:** host primitive

**Rejects:** `ExternFault`

### `public extern Public(n: Integer): Integer`

**Trusted because:** host API

**Rejects:** `ExternFault`

**Verified behaviors:**

- **host vector** _[not run]_
  - `1` == 1

## Trust

No trust entries.
