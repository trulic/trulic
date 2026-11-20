# Module: Probe.Use

## Functions

<a id="/declarations/function/54616b65"></a>

### `pure Take`(pin: `String`): `Boolean`

**Rule:** `true`

**Verified behaviors:**

- **own** _[not run]_
  - `"x"` == true

<a id="/declarations/function/5375626a656374"></a>

### `pure Subject`(x: `Integer`): `Integer`

**Rejects:** [Fault](Probe.Use.md#/declarations/error/4661756c74)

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

<a id="/declarations/error/4661756c74"></a>

### `Fault`

- **`Take`(N: `Integer`)**

## Trust

No trust entries.
