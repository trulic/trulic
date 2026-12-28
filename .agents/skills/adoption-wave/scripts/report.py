# /// script
# requires-python = ">=3.10"
# dependencies = ["markdown-it-py==4.0.0"]
# ///
"""Render the host's adoption log as a standalone HTML report."""

import argparse
import re
from html import escape
from pathlib import Path
from string import Template

from markdown_it import MarkdownIt


SKILL = Path(__file__).resolve().parents[1]
REPO = SKILL.parents[2]


def report(source: str) -> str:
    md = MarkdownIt("commonmark", {"html": False}).enable("table").disable("image")
    env = {}
    tokens = md.parse(source, env)
    if not tokens or tokens[0].type != "heading_open" or tokens[0].tag != "h1":
        raise ValueError("Start ADOPTION-FINDINGS.md with # and the application name.")

    title = escape(tokens[1].content)
    sections, waves, questions = {}, {}, {}
    section = None
    for i, token in enumerate(tokens):
        if token.type != "heading_open" or token.level != 0:
            continue
        text = tokens[i + 1].content.strip()
        if token.tag == "h2":
            section = text
            key = "section-" + str(len(sections) + 1)
            if text in ("Waves", "Open questions"):
                key = text.lower().replace(" ", "-")
            group = sections
        elif token.tag == "h3" and section in ("Waves", "Open questions"):
            group = waves if section == "Waves" else questions
            prefix = "Wave " if group is waves else "Q-"
            match = re.fullmatch(rf"{prefix}(0|[1-9][0-9]*) — (.+)", text)
            if not match:
                raise ValueError(f"Expected '### {prefix}1 — Title', found '{text}'.")
            key = prefix.lower().replace(" ", "-") + match[1]
        else:
            continue
        if key in group:
            raise ValueError(f"Duplicate report link #{key}. Keep one entry per ID.")
        group[key] = escape(text)
        token.attrSet("id", key)

    if not waves:
        raise ValueError("Add a wave under ## Waves. See REPORT.md.")
    if "open-questions" in sections and not questions:
        raise ValueError("Give each open question a Q-number or omit the empty section.")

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
        body=md.renderer.render(tokens[3:], md.options, env),
    )


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path, help="Host folder with ADOPTION-FINDINGS.md")
    root = parser.parse_args().root
    output = root / "ADOPTION-REPORT.html"
    try:
        page = report((root / "ADOPTION-FINDINGS.md").read_text(encoding="utf-8-sig"))
        output.write_text(page, encoding="utf-8", newline="\n")
    except (OSError, ValueError) as error:
        parser.error(str(error))
    print(output.resolve())
