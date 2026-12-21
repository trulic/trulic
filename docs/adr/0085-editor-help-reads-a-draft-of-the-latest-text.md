---
status: accepted
date: 2026-12-20
---

# ADR-0085. Answer editor requests from the latest text

The last complete analysis may predate the call for which an author needs parameter names.
A second resolver in the editor could disagree with the compiler about imports, labels or capabilities.

For completion and signature help, analyze a temporary draft of the latest text in its actual scope.
A blank at the cursor and closing delimiters can make an incomplete expression readable by the ordinary binder.
Cancel an answer if newer text arrives.

This costs another analysis per request.
The choice assumes that one analysis remains affordable during an edit and that a blank can occupy an expression slot.
A partial statement keyword or missing arm can still prevent a parse.
Completion can then fall back to the last stored analysis.
An edit that changes the document requires stronger evidence of its position ([ADR-0086](0086-editor-drafts-leave-the-result-to-the-author.md)).
