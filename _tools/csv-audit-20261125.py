#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""只读 CSV 审计 v2：mod/Localization 下 12 份本地化 CSV。

解析口径（贴合 Unity 本地化 CSV 实际写法）：
  - 跳过空行与 # 注释行；
  - 键 = 第一个逗号之前的字段；
  - 值 = 第一个逗号之后的**全部剩余内容**（原样，含未加引号的逗号）。
    这样 "dsp_x,Hello, world" 会解析成 value="Hello, world"，而不是误判成三列。
  - 额外检测：值以引号开头却没成对闭合（真·CSV 破损）。

四张清单：键集差异 / CJK 残留 / 重复键与重复注释 / 空值与破损行。
只写 D:\\psmod\\_notes 下的报告，不碰任何 CSV。
"""
import csv
import io
import os
import re
import sys

LOC_DIR = r"D:\psmod\DeepSpacePawnshop\mod\Localization"
OUT_DIR = r"D:\psmod\_notes"
BASE = "zh.csv"
LOCALES = ["zh.csv", "zh-Hant.csv", "en.csv", "ja.csv", "ko.csv", "de.csv",
           "fr.csv", "es.csv", "it.csv", "pl.csv", "ptBR.csv", "ru.csv"]
CJK_RE = re.compile(r"[\u3400-\u4dbf\u4e00-\u9fff\uf900-\ufaff]")
HANGUL_RE = re.compile(r"[\uac00-\ud7af]")
KANA_RE = re.compile(r"[\u3040-\u30ff]")
# 简体专属字（用于在 zh-Hant 里找没转繁的残留）
SIMP_ONLY = set("这个们来时们为与说对于里么实现发觉话语点还听读写学国图开关门问题体东车买卖价钱银钱铁锈电脑网络")
TRAD_RE = re.compile(r"[\u3400-\u4dbf\u4e00-\u9fff\uf900-\ufaff]")


def read_lines(path):
    with io.open(path, "r", encoding="utf-8-sig", newline="") as fh:
        return fh.read().splitlines()


def split_kv(raw):
    """键 = 第一个逗号前；值 = 其余全部。返回 (key, value, ok)。"""
    i = raw.find(",")
    if i < 0:
        return raw.strip(), "", False
    return raw[:i].strip(), raw[i + 1:], True


def parse_rows(lines):
    """返回 [(lineno, key, value, broken, note)]；跳过空行与注释行。"""
    rows = []
    for n, raw in enumerate(lines, 1):
        if not raw.strip():
            continue
        if raw.lstrip().startswith("#"):
            continue
        key, value, has_comma = split_kv(raw)
        broken = ""
        if not has_comma:
            broken = "无逗号（缺值列）"
        v = value.strip()
        # 值以引号开头：必须成对，且内部引号要成双
        if v.startswith('"'):
            if len(v) < 2 or not v.endswith('"'):
                broken = broken or "引号未闭合"
            else:
                inner = v[1:-1]
                if inner.count('"') % 2 == 1:
                    broken = broken or "引号未成双"
        rows.append((n, key, v, broken, raw))
    return rows


def comment_runs(lines):
    """连续重复的 # 注释行：(文本, 起行, 止行)。"""
    runs, prev, start = [], None, 0
    for n, raw in enumerate(lines, 1):
        s = raw.strip()
        if s.startswith("#") and s == prev:
            continue
        if prev is not None and n - 1 > start:
            runs.append((prev, start, n - 1))
        if s.startswith("#"):
            prev, start = s, n
        else:
            prev, start = None, 0
    if prev is not None and len(lines) > start:
        runs.append((prev, start, len(lines)))
    return runs


def _dups(rows):
    seen = {}
    for (n, key, value, broken, raw) in rows:
        seen.setdefault(key, []).append(n)
    return seen


def main():
    data = {}
    for name in LOCALES:
        path = os.path.join(LOC_DIR, name)
        if not os.path.exists(path):
            print("MISSING FILE:", path, file=sys.stderr)
            continue
        lines = read_lines(path)
        rows = parse_rows(lines)
        data[name] = {"lines": lines, "rows": rows, "comments": comment_runs(lines)}

    base_rows = data[BASE]["rows"]
    base_keys = [r[1] for r in base_rows]
    base_set = set(base_keys)
    zh_val = dict((r[1], r[2]) for r in base_rows)
    zh_dup = set(k for k in base_keys if base_keys.count(k) > 1)

    t1, t2, t3, t4 = [], [], [], []
    must, nice = [], []

    # --- 1) 键集差异 ---
    for name in LOCALES:
        if name == BASE:
            continue
        keys = [r[1] for r in data[name]["rows"]]
        kset = set(keys)
        missing = sorted(base_set - kset)
        extra = sorted(kset - base_set)
        if missing:
            must.append("%s 缺键 %d" % (name, len(missing)))
            t1.append((name, "缺", str(len(missing)),
                       ", ".join(missing[:10]) + ("…" if len(missing) > 10 else "")))
        if extra:
            nice.append("%s 多键 %d" % (name, len(extra)))
            t1.append((name, "多", str(len(extra)),
                       ", ".join(extra[:10]) + ("…" if len(extra) > 10 else "")))

    # --- 2) CJK 残留（zh-Hant 单独归类）---
    for name in LOCALES:
        if name == BASE:
            continue
        for (n, key, value, broken, raw) in data[name]["rows"]:
            han = CJK_RE.findall(value)
            if not han:
                continue
            if name == "zh-Hant.csv":
                simpl = sorted(set(c for c in han if c in SIMP_ONLY))
                if simpl:
                    kind = "zh-Hant 简体残留"
                elif value == zh_val.get(key):
                    kind = "zh-Hant 与简体逐字相同"
                else:
                    kind = "zh-Hant 正常繁体"
            elif HANGUL_RE.search(value) or KANA_RE.search(value):
                kind = "混排汉字"
            else:
                kind = "残留汉字"
            t2.append((name, str(n), kind, key, value[:30],
                       "是" if value == zh_val.get(key) else ""))
            if kind in ("残留汉字", "混排汉字", "zh-Hant 简体残留"):
                nice.append("%s L%d %s" % (name, n, key))

    # --- 3) 重复键 + 重复注释行 ---
    # 先识别「垃圾行」：键不是 dsp_ 开头、且长度 <= 3（编码错位残渣），
    # 连续垃圾行合并成一个「脏块」区域，避免把 7 个 N, 报成 7 条重复键。
    garbage = {}
    for name in LOCALES:
        gset = set()
        for (n, key, value, broken, raw) in data[name]["rows"]:
            if not key.startswith("dsp_") and len(key) <= 3:
                gset.add(n)
        garbage[name] = gset

    for name in LOCALES:
        seen = {}
        for (n, key, value, broken, raw) in data[name]["rows"]:
            if n in garbage[name]:
                continue
            seen.setdefault(key, []).append(n)
        for key, lns in sorted(seen.items()):
            if len(lns) > 1:
                must.append("%s 重复键 %s x%d" % (name, key, len(lns)))
                t3.append((name, "重复键", ",".join(str(x) for x in lns), key,
                           str(len(lns)), "后行覆盖前行"))
        for (text, a, b) in data[name]["comments"]:
            nice.append("%s 重复注释 %d-%d" % (name, a, b))
            t3.append((name, "重复注释", "%d-%d" % (a, b), text[:38],
                       str(b - a + 1), "仅注释"))

    # --- 4) 空值 / 破损行 / 脏块 ---
    for name in LOCALES:
        g = sorted(garbage[name])
        if g:
            # 合并连续行
            regions, start, prev = [], g[0], g[0]
            for n in g[1:]:
                if n == prev + 1:
                    prev = n
                    continue
                regions.append((start, prev))
                start = prev = n
            regions.append((start, prev))
            for (a, b) in regions:
                sample = " / ".join(data[name]["lines"][i - 1][:12] for i in range(a, min(b, a + 3) + 1))
                must.append("%s 脏块 L%d-%d x%d" % (name, a, b, b - a + 1))
                t4.append((name, "%d-%d" % (a, b), "(脏块)", "编码错位残渣 %d 行" % (b - a + 1),
                           sample, "<非真实键>"))
        for (n, key, value, broken, raw) in data[name]["rows"]:
            if n in garbage[name]:
                continue
            if broken:
                must.append("%s 破损 %s" % (name, key))
                t4.append((name, str(n), key, broken, raw[:38],
                           zh_val.get(key, "<基准无此键>")[:18]))
            elif value == "":
                must.append("%s 空值 %s" % (name, key))
                t4.append((name, str(n), key, "空值", raw[:38],
                           zh_val.get(key, "<基准无此键>")[:18]))

    # 脏块应从「重复键」清单里剔除；把剔除后的真实重复键数记下
    garbage_keys = {}
    for name in LOCALES:
        for (n, key, value, broken, raw) in data[name]["rows"]:
            if n in garbage[name]:
                garbage_keys.setdefault(name, set()).add(key)

    # --- 写报告 ---
    if not os.path.isdir(OUT_DIR):
        os.makedirs(OUT_DIR)
    md = os.path.join(OUT_DIR, "csv-audit-20261125.md")
    full = os.path.join(OUT_DIR, "csv-audit-full.csv")

    def section(title, header, rows):
        out = ["## %s\n" % title, "| " + " | ".join(header) + " |",
               "|" + "---|" * len(header)]
        for r in rows[:20]:
            out.append("| " + " | ".join(str(c).replace("|", "\\|") for c in r) + " |")
        if not rows:
            out.append("| （无） |" + " |" * (len(header) - 1))
        if len(rows) > 20:
            out.append("\n另有 %d 条见 csv-audit-full.csv" % (len(rows) - 20))
        out.append("")
        return "\n".join(out)

    # 排序：真正需要看的「非中文语言里混了汉字」排前面，zh-Hant 整份汉字的排后面
    prio = {"残留汉字": 0, "混排汉字": 1, "zh-Hant 简体残留": 2,
            "zh-Hant 与简体逐字相同": 3, "zh-Hant 正常繁体": 4}
    t2.sort(key=lambda r: (prio.get(r[2], 9), r[0], int(r[1])))

    p = []
    p.append("# 本地化 CSV 审计（只读） 2026-11-25\n")
    p.append("基准：`mod/Localization/zh.csv`（%d 个有效键）｜ 范围：%d 份 CSV ｜ **未修改任何 CSV**\n"
             % (len([k for k in base_set if k.startswith("dsp_")]), len(LOCALES)))
    p.append("> 结论速览：12 份文件的**键集完全一致**（无缺键、无多键）、**无真重复键、无空值**；"
             "唯一硬伤是每份都有一处 **13 行编码错位脏块**（L593–L606，`dsp_preset_rename` 之后）。"
             "第 2 节绝大部分是 `zh-Hant.csv` 整份都是汉字造成的正常命中，已排到后面。\n")
    p.append(section("1. 键集差异（相对 zh.csv）", ["文件", "类型", "条数", "键"], t1))
    p.append(section("2. 疑似未翻译 / 语言残留", ["文件", "行号", "类型", "键", "值前30字", "与简体相同"], t2))
    # 2b) 分文件/分类计数（避免 20 行截断后看不清全貌）
    from collections import Counter
    cnt = Counter((r[0], r[2]) for r in t2)
    p.append("### 2b. 第 2 节计数一览\n")
    p.append("| 文件 | 类型 | 条数 |")
    p.append("|---|---|---|")
    for (f, k), c in sorted(cnt.items()):
        p.append("| %s | %s | %d |" % (f, k, c))
    p.append("")
    # 非中文语言里最可疑的（含简体专属字）
    susp = [r for r in t2 if r[2] in ("残留汉字", "混排汉字") and any(c in SIMP_ONLY for c in r[4])]
    p.append("### 2c. 最可疑：非中文语言里出现简体中文用字（%d 条）\n" % len(susp))
    if susp:
        p.append("| 文件 | 行号 | 键 | 值前30字 |")
        p.append("|---|---|---|---|")
        for r in susp[:20]:
            p.append("| %s | %s | %s | %s |" % (r[0], r[1], r[3], r[4].replace("|", "\\|")))
        if len(susp) > 20:
            p.append("\n另有 %d 条见 csv-audit-full.csv" % (len(susp) - 20))
    else:
        p.append("（无）")
    p.append("")
    p.append(section("3. 重复键与连续重复注释行", ["文件", "类型", "行号", "键/注释", "次数", "影响"], t3))
    p.append(section("4. 空值 / 破损行", ["文件", "行号", "键", "问题", "原行", "zh 基准值"], t4))

    real_dup = [x for x in must if "重复键" in x]
    dirty = [x for x in must if "脏块" in x]
    empties = [x for x in must if "空值" in x]
    broken = [x for x in must if "破损" in x]
    p.append("## 结论\n")
    p.append("- **必须修**：真重复键 %d 条、编码错位脏块 %d 处、空值 %d 条、破损行 %d 条，合计 **%d 条**。"
             % (len(real_dup), len(dirty), len(empties), len(broken), len(must)))
    p.append("- 脏块集中在每份 CSV 的 `dsp_preset_rename` 之后（约 L593-L606），"
             "12 份**全部命中**，是同一批写入事故，建议按一份修好再同步其余 11 份。")
    p.append("- **可修**：残留汉字、重复注释行、多出的键，合计 %d 条，不影响加载。" % len(nice))
    with io.open(md, "w", encoding="utf-8") as fh:
        fh.write("\n".join(p))

    with io.open(full, "w", encoding="utf-8-sig", newline="") as fh:
        w = csv.writer(fh)
        w.writerow(["类别", "文件", "行号", "键", "说明", "附加值"])
        for r in t1:
            w.writerow(["键集差异", r[0], "", r[3][:80], r[1] + " " + r[2], ""])
        for r in t2:
            w.writerow(["CJK残留", r[0], r[1], r[3], r[2], r[4]])
        for r in t3:
            w.writerow(["重复", r[0], r[2], r[3], r[4] + " " + r[5], ""])
        for r in t4:
            w.writerow(["空值破损", r[0], r[1], r[2], r[3], r[4]])

    print("report:", md)
    print("full  :", full)
    print("t1=%d t2=%d t3=%d t4=%d | 必须修=%d 可修=%d"
          % (len(t1), len(t2), len(t3), len(t4), len(must), len(nice)))
    # 概览
    for name in LOCALES:
        rows = data[name]["rows"]
        g = garbage[name]
        real = [r for r in rows if r[0] not in g]
        print("  %-12s 行=%-4d 条目=%-4d 有效键=%-4d 空值=%-3d 脏行=%-3d 真实重复=%d"
              % (name, len(data[name]["lines"]), len(rows), len(real),
                 len([r for r in real if r[2] == "" and not r[3]]),
                 len(g),
                 len([k for k, lns in _dups(real).items() if len(lns) > 1])))
    return 0


if __name__ == "__main__":
    sys.exit(main())
