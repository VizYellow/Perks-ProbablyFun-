#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""只读复核：确认 12 份 CSV 当前状态是否已等于「删掉 13 行垃圾块 + 修好 ja 两行」的目标态。
不改任何文件。
"""
import os
import sys

LOC_DIR = r"D:\psmod\DeepSpacePawnshop\mod\Localization"
LOCALES = ["zh.csv", "zh-Hant.csv", "en.csv", "ja.csv", "ko.csv", "de.csv",
           "fr.csv", "es.csv", "it.csv", "pl.csv", "ptBR.csv", "ru.csv"]
# 昨晚审计时的原始行数
ORIG = {"zh.csv": 736, "zh-Hant.csv": 736, "en.csv": 736, "ja.csv": 745,
        "ko.csv": 745, "de.csv": 744, "fr.csv": 737, "es.csv": 744,
        "it.csv": 737, "pl.csv": 744, "ptBR.csv": 737, "ru.csv": 744}
EXPECT_KEYS = 691


def load(path):
    raw = open(path, "rb").read()
    bom = raw.startswith(b"\xef\xbb\xbf")
    text = raw.decode("utf-8-sig")
    return raw, bom, text, text.splitlines(keepends=True)


def key_of(line):
    i = line.find(",")
    return line[:i].strip() if i >= 0 else line.strip()


def main():
    print("%-12s %6s %6s %6s %6s %6s  %s"
          % ("文件", "原行", "现行", "差", "条目", "dsp键", "状态"))
    base = None
    problems = []
    for name in LOCALES:
        path = os.path.join(LOC_DIR, name)
        raw, bom, text, lines = load(path)
        rows = []
        garbage = []
        blanks = []
        for i, ln in enumerate(lines, 1):
            s = ln.strip()
            if not s:
                blanks.append(i)
                continue
            if s.startswith("#"):
                continue
            k = key_of(ln)
            if k.startswith("dsp_"):
                rows.append(k)
            else:
                garbage.append((i, k, ln.rstrip("\r\n")))
        d = len(lines) - ORIG[name]
        kset = set(rows)
        if base is None:
            base = kset
        diff = (base - kset) | (kset - base)
        status = "OK"
        if d != -13:
            status = "!! 行数差=%d" % d
            problems.append("%s 行数差 %d" % (name, d))
        if garbage:
            status += " !! 残留垃圾行%d" % len(garbage)
            problems.append("%s 残留垃圾 %s" % (name, garbage))
        if blanks:
            status += " !! 空行%d" % len(blanks)
            problems.append("%s 空行 %s" % (name, blanks))
        if diff:
            status += " !! 键集差异%d" % len(diff)
            problems.append("%s 键集差异 %s" % (name, sorted(diff)[:5]))
        if len(kset) != EXPECT_KEYS:
            status += " !! 键数=%d(应%d)" % (len(kset), EXPECT_KEYS)
            problems.append("%s 键数 %d" % (name, len(kset)))
        print("%-12s %6d %6d %6d %6d %6d  %s"
              % (name, ORIG[name], len(lines), d, len(rows), len(kset), status))

    # 锚点相邻性
    print("\n-- 锚点检查（rename 与 open 必须相邻，中间 0 行）--")
    for name in LOCALES:
        _, _, _, lines = load(os.path.join(LOC_DIR, name))
        ks = [key_of(l) for l in lines]
        ir = [i for i, k in enumerate(ks) if k == "dsp_preset_rename"]
        io = [i for i, k in enumerate(ks) if k == "dsp_preset_open"]
        gap = io[0] - ir[0] - 1 if ir and io else None
        flag = "OK" if gap == 0 else "!! 间隔=%s" % gap
        print("  %-12s rename@%d open@%d 间隔=%s %s"
              % (name, ir[0] + 1 if ir else -1, io[0] + 1 if io else -1, gap, flag))
        if gap != 0:
            problems.append("%s 锚点间隔 %s" % (name, gap))

    # ja 目标行
    print("\n-- ja.csv 目标行 --")
    _, _, _, jl = load(os.path.join(LOC_DIR, "ja.csv"))
    for n in (115, 117, 118, 119, 120):
        print("  L%-4d %r" % (n, jl[n - 1].rstrip("\r\n")))

    print("\n结论: %s" % ("当前状态已是目标态，无需再改" if not problems
                          else "有问题: %s" % problems))
    return 0


if __name__ == "__main__":
    sys.exit(main())
