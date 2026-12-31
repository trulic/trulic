# Data governance: which values can appear on a public badge?

A member gives the shop a name. The badge must say “Member” even when
the directory knows the name. Use a made-up name to test the rule.

```trulic emit
module Shop.Badges

tag Contact propagates blocks [Public]

tag Public

shape Badge {
    @Public
    Label: String
}

pure DisplayName(_name: @Contact String): @Public String {
    return "Member"

    verify "hide the name" { ("Ada") == "Member" }
}

pure MakeBadge(name: @Contact String): Badge {
    return Badge { Label: DisplayName(name) }

    verify "only the public label leaves the directory" { ("Ada") is { Label: "Member" } }
}
```

## Follow the value

`@Contact` marks each name parameter. The tag follows the value through
a local name, a text operation or a call that returns that data.
Removing spaces from a name still leaves a name.

`blocks [Public]` prohibits that data on any field, parameter or return
with `@Public`. Declare or import each destination tag. Write `propagates`
before `blocks`. A fixed label can depend on a choice between branches
without copying the name.

## Try two leaks

Run `trulic compile` after each edit. Undo each edit before the next one.

1. In `MakeBadge`, replace `DisplayName(name)` with `name.Trim`.
   Trulic rejects the write to `Badge.Label` (`TRULIC2235`). Even a second
   tag `@Contact` on that field cannot permit the write.
2. In `DisplayName`, replace `return "Member"` with `return _name.Trim`.
   Trulic rejects the return itself (`TRULIC2235`). Remove `blocks [Public]`
   and the return still fails. Its declared tags omit `@Contact` (`TRULIC2046`).

Outside the prohibited destinations, a field without `@Contact` gives a
warning (`TRULIC2023`). Give the field that tag if it may hold the name.

## Decide what the host must guarantee

If a public value must depend on private data, agree on the transformation
with the policy owner. An `extern` declaration such as
`extern Redact(input: @Contact String): @Public String` puts that decision in
the host. Trulic trusts the declared result. Test the actual transformation
in the host, including cases where it cannot produce a safe value.
See `trulic guide stdlib` for the boundary.

Find “Ada” in `docs/generated/Shop.Badges.md`. Change the tag declaration
to `tag Contact propagates redacts blocks [Public]` and compile again. The page now hides
the name in both examples. The host can still read the data.
Review comments and examples before publication.
See `trulic guide tags` for protection of a whole rule.
