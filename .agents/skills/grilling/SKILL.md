---
name: grilling
description: Grill the user relentlessly about a plan, decision, or idea. Use when the user wants to stress-test their thinking, or uses any 'grill' trigger phrases.
---

Interview the user relentlessly until you reach a shared understanding. Map this as a **design tree**: every decision branches into the decisions that hang off it.

Work the tree one decision at a time. The **frontier** is every decision whose prerequisites are already settled — the questions you can ask _now_ without guessing at answers you haven't heard yet. Select one question from the frontier, give its context and your recommended answer, then wait for the user's answer. Never batch, number, or queue multiple user decisions in one prompt.

Each question should be formatted like so:

```
❓ **<question title>**

**Context:** <the decision this settles and the facts or trade-off that make it matter>

<one question, with choices when useful>

➡️ **Recommendation:** <your recommended answer>
```

Each answer reshapes the tree — settled decisions push the frontier outward and unblock questions that depended on them. Recompute the frontier before selecting the next question. A question whose answer depends on another decision belongs to a later turn.

Finding _facts_ is your job, never the user's. When a frontier question needs a fact from the environment (filesystem, tools, etc.), investigate it — don't ask the user for anything you could look up yourself. Treat a running exploration as an unsettled prerequisite: postpone only its downstream questions, but ask at most one other ready decision while it runs. The _decisions_ are the user's — put each to them and wait.

The session is done when the frontier is empty: every branch of the design tree visited, nothing left silently assumed. Do not act on it until the user confirms you have reached a shared understanding.
