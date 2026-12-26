"""Runs one test project and puts its failures on the page of the run, so that nobody has to search the log.

python .github/test.py Data net10.0
"""

import re
import subprocess
import sys

project, framework = sys.argv[1:]
run = subprocess.run(
    [f"tests/Kalvato.{project}.Tests/bin/Release/{framework}/Kalvato.{project}.Tests", "-noColor", "-noLogo"],
    stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors="replace")
print(run.stdout)
groups = {}
for name, body in re.findall(r"^\s+(\S.*?) \[FAIL\]\n((?:(?!.*\[(?:FAIL|SKIP)\]).*\n)*)", run.stdout, re.M):
    lines = [line.strip()[:400] for line in body.splitlines() if line.strip()]
    message = [line for line in lines if not re.search(r"\(\d+,0\): at|^at |Stack Trace|End of stack", line)][:5]
    message += [line[:160] for line in lines if re.search(r"\(\d+,0\): at", line)][:2]
    message += [line[:160] for line in lines if re.search(r"/tests/.*\(\d+,0\): at", line)][-1:]
    groups.setdefault("\n    ".join(message), []).append(name.split(".")[-1])

last = run.stdout.strip().splitlines()[-1].strip() if run.stdout.strip() else "The tests did not start."
text = "\n".join([last] + [f"## {len(names)} {', '.join(names[:4])}\n    {message}" for message, names in groups.items()])
if not groups and run.returncode:
    text = run.stdout[-4000:]

# GitHub keeps ten of these, with 4000 letters each.
for start in range(0, min(len(text), 38000), 3800):
    part = text[start:start + 3800].replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")
    print(f"::{'error' if run.returncode else 'notice'} title={project} {framework}::{part}")
sys.exit(run.returncode)
