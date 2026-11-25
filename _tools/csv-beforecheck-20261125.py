#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""预检（只读）：mod/Localization 12 份 CSV 的垃圾块位置与行数。
只在 dsp_preset_rename 与 dsp_preset_open 之间扫描。
"""
import io
import os
import sys

LOC_DIR = r"D:\psmod\DeepSpacePawnshop\mod\Localization"
LOCALES = ["zh.csv", "zh-Hant.csv", "en.csv", "ja.csv", "ko.csv", "de.csv",
           "fr.csv", "es.csv", "it.csv", "pl.csv", "ptBR.csv", "ru.csv"]


def load(path):
    raw = open(path, "rb").read()
    bom = raw.startswith(b"\xef\xbb\xbf")
    text = raw.decode("utf-8-sig")
    return raw, bom, text, text.splitlines(keepends=True)


def key_of(line):
    i = line.find(",")
    return line[:i].strip() if i >= 0 else line.strip()


def main():
    ok = True
    for name in LOCALES:
        path = os.path.join(LOC_DIR, name)
        raw, bom, text, lines = load(path)
        ends = set()
        for ln in lines:
            if ln.endswith("\r\n"):
                ends.add("CRLF")
            elif ln.endswith("\n"):
                ends.add("LF")
        idx_r = [i for i, l in enumerate(lines) if key_of(l) == "dsp_preset_rename"]
        idx_o = [i for i, l in enumerate(lines) if key_of(l) == "dsp_preset_open"]
        print("\n== %s ==" % name)
        print("  BOM=%s 行尾=%s 总行数=%d" % (bom, "/".join(sorted(ends)) or "无", len(lines)))
        print("  dsp_preset_rename -> 0基行号 %s (显示行 %s)"
              % (idx_r, [i + 1 for i in idx_r]))
        print("  dsp_preset_open   -> 0基行号 %s (显示行 %s)"
              % (idx_o, [i + 1 for i in idx_o]))
        if len(idx_r) != 1 or len(idx_o) != 1:
            print("  !! 锚点不唯一，跳过判断")
            ok = False
            continue
        a, b = idx_r[0], idx_o[0]
        if b <= a:
            print("  !! open 在 rename 之前，异常")
            ok = False
            continue
        between = lines[a + 1:b]
        bad = []
        good = []
        for off, ln in enumerate(between, a + 2):
            k = key_of(ln)
            if ln.lstrip().startswith("#"):
                good.append((off, "注释", k))
            elif k.startswith("dsp_"):
                good.append((off, "dsp键", k))
            else:
                bad.append((off, k, ln.rstrip("\r\n")))
        print("  中间行数=%d  垃圾行=%d  非垃圾=%d" % (len(between), len(bad), len(good)))
        print("  垃圾键: %s" % ", ".join(repr(k) for _, k, _ in bad))
        for (off, k, ln) in bad:
            print("    L%-5d %r" % (off, ln))
        if good:
            print("  !! 中间夹着非垃圾行：%s" % good)
        if len(bad) != 13:
            print("  !! 垃圾行数不是 13")
            ok = False
    print("\n预检结论: %s" % ("全部可安全执行" if ok else "有异常，需人工确认"))
    # ja 特定检查
    path = os.path.join(LOC_DIR, "ja.csv")
    raw, bom, text, lines = load(path)
    for n in (117, 118):
        print("ja L%d: %r" % (n, lines[n - 1].rstrip("\r\n")))
    return 0


if __name__ == "__main__":
    sys.exit(main())
