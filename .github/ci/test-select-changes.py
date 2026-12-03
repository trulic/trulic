import importlib.util
from pathlib import Path
import unittest
import sys
import json
import os
import subprocess
import tempfile

sys.dont_write_bytecode = True

spec = importlib.util.spec_from_file_location("selection", Path(__file__).with_name("select-changes.py"))
selection = importlib.util.module_from_spec(spec)
spec.loader.exec_module(selection)


class TestSelection(unittest.TestCase):
    def test_exact_lanes(self):
        cases = {
            "src/Trulic.Compiler/Parser.cs": (True, False, True),
            "src/Trulic.Compiler/Syntax/Token.cs": (True, False, True),
            "src/Trulic.Compiler/Analysis/SymbolTable.cs": (True, False, True),
            "src/Trulic.Compiler/Syntax/Parsing/Parser.Declarations.cs": (True, False, True),
            "src/Trulic.Compiler/Syntax/RetiredTransitionSpellings.cs": (True, False, True),
            "src/Directory.Packages.props": (True, False, False),
            "src/Trulic.Compiler.Tests/snapshot.md": (True, False, False),
            "global.json": (True, False, False),
            "examples/new.trulic": (True, False, True),
            ".agents/skills/new/fixture.trulic": (True, False, True),
            "stdlib/new.trulic": (True, False, True),
            "patterns/new.trulic": (True, False, True),
            "samples/bad/new.trulic": (True, False, True),
            "docs/generated/index.html": (True, False, False),
            "docs/generated/module.md": (True, False, False),
            "docs/spec/doc-artifact.schema.json": (True, False, False),
            "docs/language-reference.md": (False, True, False),
            "README.md": (False, True, True),
            "THIRD-PARTY-NOTICES.md": (True, False, True),
            ".agents/skills/review/SKILL.md": (False, True, False),
            "AGENTS.md": (False, True, False),
            "skills-lock.json": (False, False, False),
            ".agents/skills/review/settings.json": (False, False, False),
            "vscode-extension/src/extension.ts": (False, True, True),
            "vscode-extension/syntaxes/trulic.tmLanguage.json": (False, True, True),
            "vscode-extension/test/markdownGrammar.test.ts": (False, True, True),
            "vscode-extension/test/renamed.test.ts": (False, True, True),
            "vscode-extension/README.md": (False, True, True),
            "vscode-extension/schemas/trulic.schema.json": (True, False, True),
            ".github/workflows/extension.yml": (True, False, True),
            ".github/ci/select-changes.py": (True, False, True),
            ".github/actions/select-changes/action.yml": (True, False, True),
            "unfamiliar/new.input": (True, False, True),
        }
        for path, expected in cases.items():
            with self.subTest(path=path):
                self.assertEqual(expected, selection.select([path]))

    def test_union_and_empty(self):
        self.assertEqual((False, False, False), selection.select([]))
        self.assertEqual((True, True, True), selection.select([
            "src/new.cs", "README.md", "vscode-extension/package.json"]))

    def test_manual_and_unknown_events_run_all(self):
        for event in ("workflow_dispatch", "unknown"):
            self.assertEqual((True, True, True), selection.select([], event))
        self.assertEqual((False, True, True), selection.select(["README.md"], "push"))

    def test_deleted_and_renamed_inputs_are_in_diff(self):
        self.assertEqual(["old.cs", "new.md", "line\nbreak.md"],
                         selection.decode_paths(b"old.cs\0new.md\0line\nbreak.md\0"))

    def test_real_pr_diff_uses_all_commits_and_both_rename_paths(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)

            def git(*args):
                return subprocess.check_output(["git", *args], cwd=root).decode().strip()

            git("init", "-q")
            git("config", "user.email", "ci-test@example.invalid")
            git("config", "user.name", "CI test")
            (root / "original.cs").write_text("original")
            git("add", ".")
            git("commit", "-qm", "base")
            base = git("rev-parse", "HEAD")
            git("mv", "original.cs", "README.md")
            git("commit", "-qm", "rename")
            (root / "skills-lock.json").write_text("{}")
            git("add", ".")
            git("commit", "-qm", "skills")
            event = root / "event.json"
            event.write_text(json.dumps({"pull_request": {
                "base": {"sha": base}, "head": {"sha": git("rev-parse", "HEAD")}}}))
            output = root / "output"
            env = dict(os.environ, GITHUB_EVENT_NAME="pull_request", GITHUB_EVENT_PATH=str(event),
                       GITHUB_OUTPUT=str(output), CI_LANE="net")
            subprocess.run([sys.executable, str(Path(selection.__file__).resolve())],
                           cwd=root, env=env, check=True, capture_output=True)
            self.assertEqual("net=true\ndocs=true\nextension=true\nrun=true\n", output.read_text())
            output.unlink()
            event.write_text(json.dumps({"before": base, "after": git("rev-parse", "HEAD")}))
            env["GITHUB_EVENT_NAME"] = "push"
            subprocess.run([sys.executable, str(Path(selection.__file__).resolve())],
                           cwd=root, env=env, check=True, capture_output=True)
            self.assertEqual("net=true\ndocs=true\nextension=true\nrun=true\n", output.read_text())
            output.unlink()
            event.write_text(json.dumps({"before": "0" * 40, "after": git("rev-parse", "HEAD")}))
            subprocess.run([sys.executable, str(Path(selection.__file__).resolve())],
                           cwd=root, env=dict(env, GITHUB_EVENT_NAME="push"), check=True, capture_output=True)
            self.assertEqual("net=true\ndocs=true\nextension=true\nrun=true\n", output.read_text())
            env["GITHUB_EVENT_NAME"] = "pull_request"
            event.write_text(json.dumps({"pull_request": {
                "base": {"sha": "missing"}, "head": {"sha": "missing"}}}))
            failed = subprocess.run([sys.executable, str(Path(selection.__file__).resolve())],
                                    cwd=root, env=env, capture_output=True)
            self.assertNotEqual(0, failed.returncode)

    def test_extension_deletion_and_rename_select_audits(self):
        for operation in ("delete", "rename"):
            with self.subTest(operation=operation), tempfile.TemporaryDirectory() as directory:
                root = Path(directory)

                def git(*args):
                    return subprocess.check_output(["git", *args], cwd=root).decode().strip()

                git("init", "-q")
                git("config", "user.email", "ci-test@example.invalid")
                git("config", "user.name", "CI test")
                source = root / "vscode-extension/test/markdownGrammar.test.ts"
                source.parent.mkdir(parents=True)
                source.write_text("test source")
                git("add", ".")
                git("commit", "-qm", "base")
                base = git("rev-parse", "HEAD")
                if operation == "delete":
                    git("rm", "vscode-extension/test/markdownGrammar.test.ts")
                else:
                    git("mv", "vscode-extension/test/markdownGrammar.test.ts",
                        "vscode-extension/test/renamed.test.ts")
                git("commit", "-qm", operation)
                event = root / "event.json"
                event.write_text(json.dumps({"pull_request": {
                    "base": {"sha": base}, "head": {"sha": git("rev-parse", "HEAD")}}}))
                output = root / "output"
                subprocess.run([sys.executable, str(Path(selection.__file__).resolve())], cwd=root,
                               env=dict(os.environ, GITHUB_EVENT_NAME="pull_request",
                                        GITHUB_EVENT_PATH=str(event), GITHUB_OUTPUT=str(output), CI_LANE="net"),
                               check=True, capture_output=True)
                self.assertEqual("net=false\ndocs=true\nextension=true\nrun=false\n", output.read_text())

    def test_force_push_runs_all_lanes_when_previous_tip_is_missing(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)

            def git(*args):
                return subprocess.check_output(["git", *args], cwd=root).decode().strip()

            git("init", "-q")
            git("-c", "user.name=CI test", "-c", "user.email=ci-test@example.invalid",
                "commit", "-qm", "rewritten tip", "--allow-empty")
            event = root / "event.json"
            event.write_text(json.dumps({
                "before": "1" * 40, "after": git("rev-parse", "HEAD"), "forced": True,
            }))
            output = root / "output"
            env = dict(os.environ, GITHUB_EVENT_NAME="push", GITHUB_EVENT_PATH=str(event),
                       GITHUB_OUTPUT=str(output), CI_LANE="net")
            subprocess.run([sys.executable, str(Path(selection.__file__).resolve())],
                           cwd=root, env=env, check=True, capture_output=True)
            self.assertEqual("net=true\ndocs=true\nextension=true\nrun=true\n", output.read_text())


if __name__ == "__main__":
    unittest.main()
