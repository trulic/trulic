"""Run the trial's positive and negative controls on disposable copies."""

import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

from trial import check, run


def control(root, task, edits, missed=None):
    with tempfile.TemporaryDirectory() as temp:
        project = Path(temp) / task
        shutil.copytree(root / task, project)
        source = project / "Rule.trulic"
        text = source.read_text()
        for before, after in edits:
            if text.count(before) != 1:
                raise ValueError(before)
            text = text.replace(before, after)
        source.write_text(text)
        print(run(project, "trulic", "compile").splitlines()[-1], flush=True)
        try:
            check(project, task)
        except subprocess.CalledProcessError as error:
            if not missed or error.returncode != 1 or error.stdout != missed:
                raise
            print("Detected the expected failure.")
        else:
            if missed:
                raise ValueError(f"Missed {missed}")


if __name__ == "__main__":
    root = Path(sys.argv[1])
    control(root, "shipping", [(">= 6000", ">= 5001"), ("(5999) == 490", "(5001) == 0")], "4999 pass\n5000 FAIL\n5999 pass\n6000 pass\n")
    control(root, "shipping", [("cents >= 6000", "cents == 5000 || cents >= 6000"), ("(5000) == 490", "(5000) == 0")],
            "4999 pass\n5000 pass\n5999 FAIL\n6000 pass\n")
    control(root, "shipping", [(">= 6000 ? 0 : 490", "< 5000 ? 490 : 0"), ("(5000) == 490", "(5000) == 0"),
                              ("(5999) == 490", "(5999) == 0")])
    control(root, "order", [])
    minimum = [("amount == Total", "amount >= Total")]
    overpaid = "20.00 pass\n1999 pass\n2001 FAIL\n"
    control(root, "order", minimum, overpaid)
    paid = "Pay(Order.Draft, 20.00) is { Status: OrderStatus.Paid }"
    control(root, "order", minimum + [(paid, paid + "\n      " + paid.replace("20.00", "20.01"))],
            overpaid)
