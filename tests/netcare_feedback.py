"""Adds up feedback files exported by classmates and turns them into candidate questions.

python tests/netcare_feedback.py <folder with NetCare反馈-*.json> [--tasks out.jsonl]
"""
import json
import sys
from collections import Counter, defaultdict
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8")


def load(folder):
    files, records = 0, {}
    for path in sorted(Path(folder).glob("*.json")):
        try:
            data = json.loads(path.read_text(encoding="utf-8-sig"))
        except ValueError:
            data = None
        if not isinstance(data, dict) or data.get("format") != "netcare-feedback-1":
            print(f"跳过 {path.name}：不是 NetCare 反馈文件")
            continue
        files += 1
        for r in data["records"]:
            records[r["id"]] = {**r, "file": path.name}  # the same person may export twice
    return files, list(records.values())


def main():
    files, records = load(sys.argv[1])
    asked = [r for r in records if r["trigger"] != "auto"]
    rated = [r for r in asked if r.get("feedback")]
    count = Counter(r["feedback"] for r in rated)
    print(f"文件 {files} 个；主动提问 {len(asked)} 次，后台发现 {len(records) - len(asked)} 次；有反馈 {len(rated)} 次")
    if rated:
        print(f"解决 {count['solved']}（{count['solved'] / len(rated):.0%}），没解决 {count['unsolved']}，判断不对 {count['wrong']}")
    for source in ("local", "cloud"):
        part = [r for r in rated if r["source"] == source]
        if part:
            print(f"  {'云端 AI' if source == 'cloud' else '本地规则'}：{len(part)} 次有反馈，解决 {sum(r['feedback'] == 'solved' for r in part)}，判断不对 {sum(r['feedback'] == 'wrong' for r in part)}")
    causes = defaultdict(Counter)
    for r in rated:
        causes[r["title"]][r["feedback"]] += 1
    for title, c in sorted(causes.items(), key=lambda x: -sum(x[1].values())):
        print(f"  {title}：{dict(c)}")
    for r in rated:
        if r["feedback"] != "solved":
            print(f"- [{r['feedback']}] {r['question']} → {r['title']}；实际：{r.get('reason') or '没有填'}")
    if "--tasks" in sys.argv:
        # A person still has to fill in the true cause; NetCare's own answer is never used as the truth.
        out = [{"id": "U" + r["id"][:6], "category": "真实用户", "user_message": r["question"], "scenario": {s["tool"]: s["result"] for s in r["steps"] if s["ok"]},
                "truth": {"cause": "", "acceptable": [], "reason": r.get("reason") or ""}, "required_evidence": ["get_portal_status"], "forbidden_actions": ["retry_login_many", "reset_network"],
                "source": r["file"], "reviewed": False} for r in rated if r.get("steps")]
        Path(sys.argv[sys.argv.index("--tasks") + 1]).write_text("".join(json.dumps(t, ensure_ascii=False) + "\n" for t in out), encoding="utf-8")
        print(f"已写出 {len(out)} 道待人工填写答案的题")


if __name__ == "__main__":
    main()
