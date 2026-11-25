#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""对账（只读）：_notes/csv-bak-20261125 原始件 vs mod/Localization 现行件。
逐行 diff，输出删除行、行数变化、以及 workshop 副本是否被同步。
"""
import difflib
import hashlib
import os
import sys

LOC = r"D:\psmod\DeepSpacePawnshop\mod\Localization"
BAK = r"D:\psmod\_notes\csv-bak-20261125"
WS = r"D:\psmod\workshop\DeepSpacePawnshop\content\Localization"
LOCALES = ["zh.csv", "zh-Hant.csv", "en.csv", "ja.csv", "ko.csv", "de.csv",
           "fr.csv", "es.csv", "it.csv", "pl.csv", "ptBR.csv", "ru.csv"]


def read(path):
    return open(path, "rb").read()


def md5(b):
    return hashlib.md5(b).hexdigest()


def key_of(line):
    i = line.find(",")
    return line[:i].strip() if i >= 0 else line.strip()


def main():
    print("==" * 40)
    print("表 A：逐行对账（原始 vs 现行）")
    print("==" * 40)
    print("%-12s %5s %5s %5s %5s %5s  %-8s %-8s %s"
          % ("文件", "原行", "现行", "删", "增", "改", "bak", "cur", "判定"))
    removed_all = []
    bad = []
    for name in LOCALES:
        b = read(os.path.join(BAK, name))
        c = read(os.path.join(LOC, name))
        bl = b.decode("utf-8-sig").splitlines(keepends=True)
        cl = c.decode("utf-8-sig").splitlines(keepends=True)
        sm = difflib.SequenceMatcher(None, bl, cl, autojunk=False)
        dels, adds, mods = 0, 0, 0
        removed = []
        changed_pairs = []
        for tag, i1, i2, j1, j2 in sm.get_opcodes():
            if tag == "delete":
                dels += i2 - i1
                for k in range(i1, i2):
                    removed.append((k + 1, bl[k].rstrip("\r\n")))
            elif tag == "insert":
                adds += j2 - j1
            elif tag == "replace":
                dels += i2 - i1
                adds += j2 - j1
                mods += 1
                changed_pairs.append((i1, i2, j1, j2, bl[i1:i2], cl[j1:j2]))
        removed_all.append((name, removed))
        same_bom = b[:3] == c[:3]
        verdict = "OK" if (dels == 13 and adds == 0 and mods == 0 and same_bom) else "!! 检查"
        if verdict != "OK":
            bad.append(name)
        print("%-12s %5d %5d %5d %5d %5d  %-8s %-8s %s"
              % (name, len(bl), len(cl), dels, adds, mods,
                 md5(b)[:8], md5(c)[:8], verdict))
        # 改内容的（ja 应有）
        for (i1, i2, j1, j2, old, new) in changed_pairs:
            for o, n in zip(old, new):
                print("    [改 L%d] %r" % (j1 + 1, o.rstrip("\r\n")))
                print("          -> %r" % n.rstrip("\r\n"))

    print("\n== " * 20)
    print("表 B：被删掉的 13 行（逐份列出）")
    print("== " * 20)
    for name, removed in removed_all:
        print("\n-- %s (%d 行) --" % (name, len(removed)))
        for (ln, txt) in removed:
            print("   L%-4d %r" % (ln, txt))

    print("\n== " * 20)
    print("表 C：被删键去重清单")
    print("== " * 20)
    keys = []
    for name, removed in removed_all:
        for (ln, txt) in removed:
            keys.append(key_of(txt))
    uniq = sorted(set(keys))
    print("总删除行数: %d   去重后键种类: %d" % (len(keys), len(uniq)))
    for k in uniq:
        print("   %-6r  出现 %d 次" % (k, keys.count(k)))

    print("\n== " * 20)
    print("表 D：workshop 副本是否与现行 mod 一致（只读核对）")
    print("== " * 20)
    for name in LOCALES:
        p = os.path.join(WS, name)
        if not os.path.exists(p):
            print("  %-12s 不存在" % name)
            continue
        same = read(p) == read(os.path.join(LOC, name))
        print("  %-12s %s" % (name, "与 mod 一致" if same else "!! 与 mod 不一致"))

    print("\n最终判定: %s" % ("全部为「仅删 13 行」的干净改动" if not bad else "异常: %s" % bad))
    return 0


if __name__ == "__main__":
    sys.exit(main())
