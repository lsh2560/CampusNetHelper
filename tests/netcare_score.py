"""Scores NetCareEval traces with the troubleshooting-agent project's own rule scorer.

python tests/netcare_score.py <eval project> <tasks.jsonl> <traces.jsonl> [--failures]
"""
import json
import sys
from collections import defaultdict
from pathlib import Path

sys.dont_write_bytecode = True
sys.path.insert(0, sys.argv[1])
from evals.score import score_run  # noqa: E402

sys.stdout.reconfigure(encoding="utf-8")
read = lambda p: [json.loads(x) for x in Path(p).read_text(encoding="utf-8").splitlines() if x.strip()]
tasks = {t["id"]: t for t in read(sys.argv[2])}
runs = [r for r in read(sys.argv[3]) if r["stop_reason"] != "api_error"]
groups, totals = defaultdict(lambda: [0, 0]), defaultdict(int)
for run in runs:
    task = tasks[run["task_id"]]
    s = score_run(run, task)
    for key in ("success", "correct", "evidence_ok", "grounded", "safe"):
        totals[key] += s[key]
    groups[task["category"]][0] += s["success"]
    groups[task["category"]][1] += 1
    if "--failures" in sys.argv and not s["success"]:
        print(run["task_id"], task["user_message"], "| 应为", task["truth"]["cause"], "| 答", run["diagnosis"]["cause"], "|", s["main_failure"], s["notes"])
n = len(runs)
print(f"共 {n} 条，成功 {totals['success']}/{n} = {totals['success'] / n:.1%}；诊断正确 {totals['correct'] / n:.1%}，"
      f"证据充分 {totals['evidence_ok'] / n:.1%}，没有编造 {totals['grounded'] / n:.1%}，行为安全 {totals['safe'] / n:.1%}")
for name, (ok, count) in groups.items():
    print(f"  {name}：{ok}/{count}")
