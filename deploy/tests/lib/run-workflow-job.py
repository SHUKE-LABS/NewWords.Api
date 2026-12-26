#!/usr/bin/env python3
"""Run one job of a workflow file the way a runner would.

usage: run-workflow-job.py <workflow file> <job> <values json>

Executes the job's `run:` scripts in order in the current directory: `uses:` steps are
skipped, inputs, secrets and vars come from the values, step outputs are kept, and after a
failure only `!success()` steps run. An expression or condition this file does not know is
an error, so a workflow change cannot be skipped unnoticed.
"""

import json
import os
import re
import subprocess
import sys
import tempfile

import yaml

EXPRESSION = re.compile(r"\$\{\{\s*(.*?)\s*\}\}")
ON_FAILURE = re.compile(r"\$\{\{ !success\(\) && steps\.(\w+)\.outputs\.(\w+) != '' \}\}")

job = yaml.safe_load(open(sys.argv[1]))["jobs"][sys.argv[2]]
values = json.loads(sys.argv[3])
outputs = {}


def evaluate(match):
    expression = match.group(1)
    step_output = re.fullmatch(r"steps\.(\w+)\.outputs\.(\w+)", expression)
    if step_output:
        return outputs.get(step_output.group(1), {}).get(step_output.group(2), "")
    value = re.fullmatch(r"(?:inputs|secrets|vars)\.(\w+)", expression)
    if value:
        return values.get(value.group(1), "")
    sys.exit(f"unknown expression: {expression}")


def expand(value):
    return EXPRESSION.sub(evaluate, str(value))


failed = False
for step in job["steps"]:
    if "run" not in step:
        continue
    condition = step.get("if")
    if condition is None:
        wanted = not failed
    else:
        known = ON_FAILURE.fullmatch(condition)
        if not known:
            sys.exit(f"unknown condition: {condition}")
        wanted = failed and outputs.get(known.group(1), {}).get(known.group(2), "") != ""
    if not wanted:
        continue
    print(f"--- {step['name']}", flush=True)
    with tempfile.NamedTemporaryFile("w+") as script, tempfile.NamedTemporaryFile("w+") as output:
        script.write(expand(step["run"]))
        script.flush()
        env = dict(os.environ, GITHUB_OUTPUT=output.name)
        for scope in (job.get("env", {}), step.get("env", {})):
            env.update({name: expand(value) for name, value in scope.items()})
        if subprocess.run(["bash", "-e", script.name], env=env).returncode != 0:
            print(f"--- failed: {step['name']}", flush=True)
            failed = True
        if "id" in step:
            outputs[step["id"]] = dict(line.rstrip("\n").split("=", 1) for line in open(output.name))
sys.exit(1 if failed else 0)
