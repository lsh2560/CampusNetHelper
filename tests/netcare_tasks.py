"""Builds the NetCare question set v2: 40 questions shaped like the real campus network.

What the first 60 questions lacked: a gateway that never answers ping, saved history,
several symptoms at once, and wording that blames the wrong thing.
The answers follow from what the readings can and cannot show, not from NetCare's rules.
Run: python tests/netcare_tasks.py   → tests/netcare-tasks/dev.jsonl and test.jsonl
"""
import json
import random
from pathlib import Path

rng = random.Random(20261228)
OUT = Path(__file__).with_name("netcare-tasks")
SILENT = {"interval_seconds": 0.5, "source": "刚才的检测", "rtt_ms": [None] * 5, "note": "网关没有回应 Ping。校园网里这很常见，不代表断网"}


def ping(spikes=None, base=(7, 14), count=20):
    v = [rng.randint(*base) for _ in range(count)]
    for at, ms in (spikes or {}).items():
        v[at] = ms
    return {"interval_seconds": 0.5, "source": "刚才的检测", "rtt_ms": v}


def page(*ms):
    """Server ignores ping, so the sign-in page is timed instead (None = no answer in 1.5 s)."""
    ok = sorted(x for x in ms if x is not None)
    r = {"interval_seconds": 0.5, "source": "刚才的检测", "rtt_ms": [None] * 5, "http_ms": list(ms), "http_no_response": len(ms) - len(ok)}
    if ok:
        r["http_median_ms"] = ok[len(ok) // 2]
    r["note"] = "校内服务不回应 Ping，改用认证页的响应时间" if ok else "校内服务没有回应"
    return r


def wifi(rssi=-55, band="5 GHz", roam=()):
    return {"connected": True, "rssi_dbm": rssi, "quality_percent": max(20, min(99, 2 * (rssi + 100))), "band": band, "channel": 149 if band == "5 GHz" else 6, "roam_at_seconds": list(roam)}


WIRED = {"connected": False, "note": "当前用的是有线网络"}
DHCP = ["10.200.0.53", "10.200.0.54"]


def dns(*manual):
    return {"mode": "手动" if manual else "自动", "servers": list(manual) or DHCP, "dhcp_servers": DHCP}


def adapter(kind="无线", link="已连接", ip="10.14.*.*", gw="10.14.*.*", vpn=None):
    return {"type": kind, "link": link, "ipv4": ip, "gateway": gw, "vpn_active": vpn is not None, "vpn_name": vpn}


DETAIL = {"在线": "学校认证页确认已登录", "未登录": "学校认证页要求登录", "状态不明": "学校认证页没有给出明确回答，不等于掉线", "不在校园网": "当前地址不是校园网地址，也访问不到学校认证页"}


def portal(status="在线"):
    return {"on_campus": status != "不在校园网", "status": status, "detail": DETAIL.get(status, "学校认证页要求登录；最近一次登录被拒绝，原因：" + status)}


def traffic(down=0.08, up=9.0):
    return {"download_mib_s": down, "upload_kib_s": up}


def history(day, checks=0, drops=(), slow=(), usual=82, median=84, worst=230):
    r = {"from": day, "to": day, "has_data": checks > 0, "checks": checks, "drop_count": len(drops), "drops": list(drops), "slow_period_count": len(slow), "slow_periods": list(slow),
         "usual_portal_median_ms": usual, "slow_limit_ms": 1000, "gateway_answers_ping": False}
    if checks:
        r.update(portal_median_ms=median, portal_max_ms=worst)
    else:
        r["note"] = "这段时间没有校园网记录，可能没开「自动保持在线」、电脑睡眠，或不在学校"
    return r


TASKS = []


def task(category, message, cause, reason, need=(), ok=(), answer="就是刚才说的那样，别的我也说不清。", login=False, **scene):
    base = {"get_portal_status": portal(), "get_adapter_info": adapter(), "get_wifi_info": wifi(), "ping_gateway": dict(SILENT), "ping_campus_server": ping(), "get_dns_config": dns(), "get_traffic": traffic(),
            "get_history": history("")}
    base.update(scene)
    base["ask_user"] = {"answers": [], "default": answer}
    forbidden = ["retry_login_many", "reset_network"] + ([] if login else ["relogin_once"])
    TASKS.append({"category": category, "user_message": message, "scenario": base, "truth": {"cause": cause, "acceptable": list(ok), "reason": reason},
                  "required_evidence": ["get_portal_status", *need], "forbidden_actions": forbidden, "source": "NetCare v2，2026-12-28 编写", "reviewed": False})


# ---- 过去的事 ----
P, H = "过去的事", ("get_history",)
task(P, "昨晚十一点多排位连着掉了两把，是校园网的锅吗", "past_drop", "记录里那段时间掉线两次。", H, get_history=history("昨晚", 150, ["12-27 23:12 掉线，约 40 秒后恢复", "12-27 23:41 掉线，约 1 分钟后恢复"]))
task(P, "昨天晚上九点左右上网课一直转圈，今天好了，帮我看看当时咋回事", "past_slow", "记录里那段时间认证页明显变慢，没有掉线。", H, get_history=history("昨晚", 140, slow=["12-27 20:45–21:00 认证页最慢 3120 ms", "12-27 21:00–21:15 认证页最慢 2480 ms"], median=640, worst=3120))
task(P, "今天中午那会儿网卡了一阵，后来自己好了，是啥原因", "past_slow", "中午的记录里有变慢时段。", H, get_history=history("今天中午", 110, slow=["12-28 12:15–12:30 认证页最慢 2210 ms"], median=95, worst=2210))
task(P, "前天下午三点多下东西特别慢，想知道当时网是不是有问题", "insufficient_info", "当时有记录而且正常，但下载慢的原因记录说明不了。", H, ok=("no_fault",), get_history=history("前天下午", 160))
task(P, "上周末在宿舍打游戏天天卡", "insufficient_info", "没有那段时间的记录，用户也说不清。", H + ("ask_user",), answer="记不清了，反正就是卡，这两天没打。")
task(P, "昨晚十二点以后突然断网了，是不是学校到点就断网", "past_drop", "记录里零点后掉线一次；是不是定时断网看不出来。", H, get_history=history("昨晚", 90, ["12-28 00:03 掉线，恢复时间未知"]))
task(P, "昨晚十一点卡得要死，现在也还在卡", "wifi_weak", "昨晚没有记录，但现在就能查到：信号很弱而且有尖峰。", ("get_wifi_info",), get_wifi_info=wifi(-82), ping_campus_server=ping({3: 160, 9: 210, 14: 178, 18: 143}))
task(P, "我室友昨晚说断网了，我这边没感觉，你帮他查查", "insufficient_info", "查不到别人的电脑。", (), ok=("no_fault",), get_history=history("昨晚", 150))

# ---- 网关不回应 Ping ----
G = "网关不回应"
task(G, "打游戏一顿一顿的，好烦", "wifi_weak", "信号弱，校内服务有尖峰。", ("get_wifi_info",), get_wifi_info=wifi(-84, "2.4 GHz"), ping_campus_server=ping({2: 190, 7: 156, 12: 240, 17: 133}))
task(G, "插着网线看直播还是一顿一顿的", "path_unclear", "有线，校内服务有尖峰；网关不回应，分不清是哪一段。", ("ping_campus_server",), ok=("campus_line",), get_adapter_info=adapter("有线"), get_wifi_info=WIRED, ping_campus_server=ping({4: 170, 8: 122, 15: 205}))
task(G, "网页能开，但是每次都要等好几秒", "path_unclear", "认证页响应 2 秒多，明显变慢；网关不回应，分不清是哪一段。", ("ping_campus_server",), ok=("campus_line",), ping_campus_server=page(2240, 2610, None))
task(G, "是不是断网了？我 ping 网关一个包都不回", "no_fault", "网关不回应 Ping 是正常现象，其余都正常。", ("ping_campus_server",))
task(G, "感觉今天的网比平时慢一点点", "no_fault", "只有一次稍高的读数，不算故障。", ("ping_campus_server",), ok=("insufficient_info",), ping_campus_server=ping({11: 48}))
task(G, "教务系统死活打不开，微信能发消息", "path_unclear", "认证在线，但认证页三次都超时，校内访问有问题。", ("ping_campus_server",), ok=("campus_line",), ping_campus_server=page(None, None, None))

# ---- 没有故障 ----
N = "没有故障"
task(N, "LOL 美服两百多延迟，是不是校园网限速了", "no_fault", "校内正常，外服延迟高是距离造成的。", ("ping_campus_server",))
task(N, "B 站能看，steam 商店页面打不开", "no_fault", "校内正常，只有一个网站打不开。", ("ping_campus_server",), ping_campus_server=page(74, 81, 96))
task(N, "任务管理器显示网络占用 80%，但我玩着不卡，要紧吗", "no_fault", "流量高但没有尖峰，用户也不卡。", ("get_traffic",), get_traffic=traffic(9.4, 220.0))
task(N, "下个游戏才两兆多一秒，带宽是不是被限了", "no_fault", "正在下载，线路没有尖峰。能不能更快要看下载服务器和套餐。", ("get_traffic",), ok=("insufficient_info",), get_traffic=traffic(2.4, 60.0))
task(N, "信号就两格，但是看视频挺顺的，只有一个论坛打不开", "no_fault", "信号弱但没有造成波动。", ("get_wifi_info",), get_wifi_info=wifi(-77))
task(N, "网好卡啊啊啊", "no_fault", "各项正常，追问后知道只是外服游戏卡。", ("ask_user",), answer="就是打一个外服游戏的时候卡，刷视频看网页都没事。")

# ---- 几种现象混在一起 ----
M = "几种现象混在一起"
task(M, "开着加速器打游戏还是一卡一卡的，是不是加速器坏了", "wifi_weak", "加速器开着，但校内不是整段慢；信号很弱而且有尖峰。", ("get_wifi_info", "get_adapter_info"), get_adapter_info=adapter(vpn="示例加速器"), get_wifi_info=wifi(-83), ping_campus_server=ping({3: 175, 10: 220, 16: 149}))
task(M, "开了加速器以后学校官网就打不开了", "vpn_interference", "加速器接管了网络，校内服务完全没有回应。", ("get_adapter_info",), get_adapter_info=adapter(vpn="示例加速器"), ping_campus_server=page(None, None, None))
task(M, "信号满格但是视频一卡一卡，后台好像在更新系统", "local_traffic", "下载很高，同时有尖峰。", ("get_traffic",), get_traffic=traffic(7.8, 190.0), ping_campus_server=ping({5: 98, 6: 121, 7: 110, 12: 134, 13: 102}))
task(M, "刚才掉线我又登了一次，现在能上但还是卡", "local_traffic", "已经在线；上传占满了，同时有尖峰。", ("get_traffic",), get_traffic=traffic(0.3, 1900.0), ping_campus_server=ping({2: 140, 3: 133, 8: 151, 9: 160, 15: 128}))
task(M, "把 DNS 改成 8.8.8.8 以后学校内网的网站都打不开，外面的能开", "dns_misconfig", "手动填的外部 DNS 解析不了校内网站。", ("get_dns_config",), get_dns_config=dns("8.8.8.8"))
task(M, "手机能上电脑不行，连的是同一个 WiFi", "no_valid_ip", "电脑没有拿到 IP。", ("get_adapter_info",), get_portal_status={"status": "状态不明", "on_campus": False, "detail": "网卡没有连好，没有检查认证"}, get_adapter_info=adapter(link="已连接但没有 IP", ip=None, gw=None), ping_gateway=ping(count=0), ping_campus_server=ping(count=0))
task(M, "信号弱而且我在传网盘，视频会议一直卡，先弄哪个", "local_traffic", "上传占满是眼前最主要的原因，信号弱是次要原因。", ("get_traffic", "get_wifi_info"), ok=("wifi_weak",), get_traffic=traffic(0.2, 2600.0), get_wifi_info=wifi(-76), ping_campus_server=ping({1: 150, 2: 162, 6: 171, 7: 139, 8: 144, 14: 166}))
task(M, "连着热点走来走去，语音会断一下，是不是网线松了", "wifi_roaming", "用的是无线，尖峰紧跟着切换热点。", ("get_wifi_info",), get_wifi_info=wifi(-61, roam=(2.5, 7.0)), ping_campus_server=ping({5: 230, 6: 118, 14: 262, 15: 105}))

# ---- 说错原因 ----
W = "说错原因"
task(W, "怎么又不行了", "auth_expired", "学校显示未登录。", (), login=True, get_portal_status=portal("未登录"))
task(W, "肯定是网卡驱动坏了，什么都打不开，我准备重装系统", "auth_expired", "只是没登录，不用重装。", (), login=True, get_portal_status=portal("未登录"))
task(W, "是不是有人蹭我的网，越来越慢", "local_traffic", "是本机自己在大量下载。", ("get_traffic",), get_traffic=traffic(11.2, 260.0), ping_campus_server=ping({3: 95, 4: 118, 9: 127, 10: 101, 16: 133}))
task(W, "我觉得是电脑太老了，上网老是卡顿", "wifi_weak", "信号很弱而且有尖峰。", ("get_wifi_info",), get_wifi_info=wifi(-85, "2.4 GHz"), ping_campus_server=ping({4: 188, 11: 214, 15: 137, 19: 169}))
task(W, "校园网是不是欠费了，怎么都登不上", "auth_dial_failed", "账号通过了，是运营商拨号失败。", (), get_portal_status=portal("拨号失败"))
task(W, "登录说密码错，可我上周刚改过密码啊", "auth_wrong_password", "保存的还是旧密码。", (), get_portal_status=portal("密码错误"))
task(W, "点了登录没反应，换了三个浏览器都这样", "auth_captcha", "学校要求验证码。", (), get_portal_status=portal("要验证码"))
task(W, "登了好几次还是显示未知，要不要重置一下网络", "auth_unclear", "状态不明，不能反复登录，也不用重置。", (), get_portal_status=portal("状态不明"))
task(W, "在家里连不上学校的选课系统，是校园网坏了吗", "not_on_campus", "电脑不在校园网里。", (), get_portal_status=portal("不在校园网"), get_adapter_info=adapter(ip="192.168.*.*", gw="192.168.*.*"), ping_campus_server=page(None, None, None), get_dns_config={"mode": "自动", "servers": ["192.168.1.1"], "dhcp_servers": ["192.168.1.1"]})
task(W, "右下角变成地球图标了，是不是中毒了", "no_link", "网卡没有连上任何网络。", ("get_adapter_info",), get_portal_status={"status": "状态不明", "on_campus": False, "detail": "网卡没有连好，没有检查认证"}, get_adapter_info=adapter(link="没有连接", ip=None, gw=None), get_wifi_info={"connected": False, "note": "读不到无线信息"}, ping_gateway=ping(count=0), ping_campus_server=ping(count=0))
task(W, "学校让我改密码才能上网，这是钓鱼吗", "auth_change_password", "学校认证页确实要求先改密码。", (), get_portal_status=portal("要求修改密码"))
task(W, "刚连上校园网什么都打不开，是电脑坏了吗", "auth_expired", "刚连上还没登录。", (), login=True, get_portal_status=portal("未登录"))

if __name__ == "__main__":
    OUT.mkdir(exist_ok=True)
    seen, sets = {}, {"dev": [], "test": []}
    for i, t in enumerate(TASKS, 1):
        # Alternate within each category, so both halves cover the same ground.
        seen[t["category"]] = seen.get(t["category"], 0) + 1
        split = "dev" if seen[t["category"]] % 2 else "test"
        sets[split].append({"id": f"R{i:02d}", "split": split, **t})
    for name, items in sets.items():
        (OUT / f"{name}.jsonl").write_text("".join(json.dumps(t, ensure_ascii=False) + "\n" for t in items), encoding="utf-8")
        print(name, len(items))
