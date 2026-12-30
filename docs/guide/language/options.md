# Optional values: how do I tell a missing name from a request to clear it?

A profile edit can leave a name alone, clear it or supply a replacement.
One `Option<String>` says whether a name exists. An outer `Option` says
whether the customer edited it.

```trulic emit
module Shop.Profiles

pure PreferredName(change: Option<Option<String>>, current: String): String {
    return match change {
        None => current
        Some(None) => ""
        Some(Some(name)) => name
    }

    verify "keep, clear or replace" {
        (None, "Ada") == "Ada"
        (Some(None), "Ada") == ""
        (Some(Some("Jo")), "Ada") == "Jo"
    }
}

pure HasName(name: Option<String>): Boolean {
    return name != None && name.Length > 0

    verify "blank differs from a name" {
        (None) == false
        (Some("")) == false
        (Some("A")) == true
    }
}
```

## Read one layer at a time

| Input | Meaning | Result for Ada |
|---|---|---|
| `None` | No edit | `"Ada"` |
| `Some(None)` | Remove the name | `""` |
| `Some(Some("Jo"))` | Set a name | `"Jo"` |

The shop displays an empty string after removal. The edit still distinguishes
removal from an explicit replacement with empty text. Use a single option
when absence has only one meaning, as in `trulic guide collections`.

## Read the value safely

In `HasName`, `&&` evaluates its right side only when `name != None`.
There, `name.Length` reads the string inside the option. You can also write
`name.Value.Length`. A blank string is present and has length zero.

Replace the whole condition with `name.Value.Length > 0`. Run `trulic compile`.
The compiler reports `TRULIC2186` because `None` could reach the read.
Restore the guard. An early `if (name == None) { return false }` also
makes the later read safe.

A guard protects only the value it tests. In a `match`, use `Some(name)`
to give the inner value its own name. Where an option is expected, the
guarded value still passes as an option.

## Compare optional values

`None` comes before any `Some` in a comparison. Two present dates compare
by date. If no deadline means “last” in your policy, handle that case first.

The two options need the same ordered payload type. You can compare two
`Option<Date>` values with `<`, but an option cannot serve as a `sort` key
or a map key. Use concrete rows to check the missing and present cases.
