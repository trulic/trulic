# Module: Probe.Use

## Functions

### `pure Take(pin: String): Boolean`

**Rule:** `true`

**Verified behaviors:**

- **own** _[not run]_
  - `"x"` == true

### `pure Subject(x: Integer): Integer`

**Rejects:** `Fault`

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (x > 0) {
        return 1;
    }
    reject Fault.Take(9137);
}
```

</details>

**Verified behaviors:**

- **row** _[not run]_
  - `0` rejects Take(9137) — inferred: `Take(9137): Fault`
  - `1` == 1

## Errors

### `Fault`

- **`Take`(N: Integer)**

## Trust

No trust entries.
