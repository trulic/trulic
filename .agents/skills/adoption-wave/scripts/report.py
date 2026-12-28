# /// script
# requires-python = ">=3.10"
# dependencies = ["markdown-it-py==4.0.0"]
# ///
"""Render the host's adoption log as a standalone HTML report."""

import argparse
import json
import re
from html import escape
from pathlib import Path
from string import Template
from urllib.parse import unquote

from markdown_it import MarkdownIt


SKILL = Path(__file__).resolve().parents[1]
REPO = SKILL.parents[2]
DECISION_SECTIONS = {"open questions", "settled decisions"}
FINDING_PREFIX = r"(?:Q|SA|C|R)-"


def decision_summary(snapshot):
    if snapshot is None:
        return {}, ""
    records = snapshot.get("decisions")
    if (snapshot.get("incomplete") is not False or not isinstance(records, list)
            or snapshot.get("total", {}).get("decisions") != len(records)
            or snapshot.get("total") != snapshot.get("filtered")):
        raise ValueError("Use a complete, unfiltered 'trulic decisions list --json' result.")
    links = {}
    parts = ['<h2 id="decision-log">Business decisions</h2>']
    states = {"Open": "Open", "Current": "Current", "NeedsReview": "Needs review", "Unconfirmed": "Unconfirmed"}
    for record in records:
        status = states[record["status"]]
        if record.get("restricted") is not False:
            parts.append(f"<p>Restricted decision · {status}</p>")
            continue
        name = record["id"]
        if not name or name in links:
            raise ValueError("Each public decision needs a unique ID.")
        key = f"decision-{len(links) + 1}"
        links[name] = key
        parts.append(f'<h3 id="{key}">{escape(record["question"])}</h3>')
        parts.append(f"<p>{escape(name)} · {status}</p>")
        for field in record.get("fields", []):
            if field["kind"] in ("decision", "because", "team", "date"):
                parts.append(f'<p><strong>{field["kind"].capitalize()}</strong> {escape(field["text"])}</p>')
        for target in record["targets"]:
            label = escape(target["selector"])
            reasons = escape(" ".join(target["reasons"]))
            strength = " · Sampled" if target["sampled"] else ""
            parts.append(f'<p><code>{label}</code> · {states[target["status"]]}{strength} {reasons}</p>')
    if snapshot["pending"]:
        parts.append("<p>Some changes await acknowledgement.</p>")
    return links, "\n".join(parts)


def report(source: str, snapshot=None) -> str:
    md = MarkdownIt("commonmark", {"html": False}).enable("table").disable("image")
    env = {}
    tokens = md.parse(source, env)
    if not tokens or tokens[0].type != "heading_open" or tokens[0].tag != "h1":
        raise ValueError("Start ADOPTION-FINDINGS.md with # and the application name.")

    title = escape(tokens[1].content)
    sections, waves, questions = {}, {}, {}
    anchors = set()
    section = None
    for i, token in enumerate(tokens):
        if token.type != "heading_open" or token.level != 0:
            continue
        text = tokens[i + 1].content.strip()
        normalized = " ".join(text.casefold().split())
        if normalized == "restricted decision":
            if token.tag != "h3" or section not in DECISION_SECTIONS:
                raise ValueError("Put '### Restricted decision' under Open questions or Settled decisions.")
            if i + 3 < len(tokens):
                following = tokens[i + 3]
                if following.type != "heading_open" or following.tag not in ("h2", "h3"):
                    raise ValueError("Remove all details under '### Restricted decision' before rendering.")
            continue
        if token.tag == "h2":
            section = normalized
            key = "section-" + str(len(sections) + 1)
            if section == "waves" or section in DECISION_SECTIONS:
                key = section.replace(" ", "-")
            sections[key] = escape(text)
            if section in DECISION_SECTIONS:
                if i + 3 >= len(tokens) or tokens[i + 3].type != "heading_open" or tokens[i + 3].tag != "h3":
                    raise ValueError(f"Start {text} with a level-three entry or omit the empty section.")
        elif section == "settled decisions":
            raise ValueError("Move public decisions to their wave. Keep protected decisions anonymous.")
        elif token.tag == "h3" and section in ("waves", "open questions"):
            prefix = "Wave " if section == "waves" else "Q-"
            match = re.fullmatch(rf"{prefix}(0|[1-9][0-9]*) — (.+)", text)
            if not match:
                raise ValueError(f"Expected '{token.markup} {prefix}1 — Title', found '{text}'.")
            key = prefix.lower().replace(" ", "-") + match[1]
            if section == "waves":
                waves[key] = escape(text)
            else:
                questions[key] = escape(text)
        elif token.tag == "h4" and section == "waves" and re.match(FINDING_PREFIX + r"[0-9]", text):
            match = re.fullmatch(rf"({FINDING_PREFIX}(?:0|[1-9][0-9]*)) — .+", text)
            if not match or not waves:
                raise ValueError("Put findings under their wave with a heading such as '#### SA-1 — Title'.")
            key = match[1].lower()
        else:
            continue
        if key in anchors:
            raise ValueError(f"Duplicate report link #{key}. Keep one entry per ID.")
        anchors.add(key)
        token.attrSet("id", key)

    if not waves:
        raise ValueError("Add a wave under ## Waves. See REPORT.md.")
    decisions, summary = decision_summary(snapshot)
    if summary:
        sections["decision-log"] = "Business decisions"
        anchors.update(["decision-log", *decisions.values()])
    for token in tokens:
        for child in token.children or ():
            href = child.attrGet("href") or ""
            if href.lower().startswith("decision:"):
                name = unquote(href[len("decision:"):])
                if name not in decisions:
                    raise ValueError("A decision link lacks a public record. Check the snapshot and redact every affected wave.")
                child.attrSet("href", "#" + decisions[name])
            if href.startswith("#") and unquote(href[1:]) not in anchors:
                raise ValueError(f"Missing destination for report link {href}.")

    def links(entries):
        return "\n".join(f'<a href="#{key}">{label}</a>' for key, label in entries)

    overview = {}
    for key, label in sections.items():
        overview[key] = label
        if key == "open-questions":
            overview.update(questions)

    template = Template((SKILL / "assets/report.html").read_text(encoding="utf-8"))
    return template.substitute(
        title=title,
        dark=(REPO / "docs/brand/logo-dark.svg").read_text(encoding="utf-8"),
        light=(REPO / "logo.svg").read_text(encoding="utf-8"),
        navigation=links(overview.items()),
        history=links(reversed(waves.items())),
        latest=next(reversed(waves)),
        body=md.renderer.render(tokens[3:], md.options, env) + summary,
    )


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path, help="Host folder with ADOPTION-FINDINGS.md")
    parser.add_argument("--decisions", type=Path, help="Complete output from trulic decisions list --json")
    args = parser.parse_args()
    root = args.root
    output = root / "ADOPTION-REPORT.html"
    try:
        snapshot = None
        if args.decisions:
            snapshot = json.loads(args.decisions.read_text(encoding="utf-8-sig"))
            if not isinstance(snapshot, dict):
                raise ValueError("Expected a decision report.")
        page = report((root / "ADOPTION-FINDINGS.md").read_text(encoding="utf-8-sig"), snapshot)
        output.write_text(page, encoding="utf-8", newline="\n")
    except (KeyError, TypeError, AttributeError):
        parser.error("Use an unmodified decision report.")
    except (OSError, ValueError) as error:
        parser.error(str(error))
    print(output.resolve())
