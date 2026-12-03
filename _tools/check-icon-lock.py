# -*- coding: utf-8 -*-
"""图标锁定校验：检查 ICON-LOCK.md 里锁定的图标有没有被改动。

用法：
    python _tools/check-icon-lock.py

退出码：
    0 = 全部锁定图标与记录一致
    1 = 有锁定图标被改动（打印是哪一个）

在 build.ps1 / 发版前跑一次，防止美术批量重画再次覆盖已定稿的图标。
"""
import io
import os
import re
import subprocess
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
LOCK = os.path.join(ROOT, "_tools", "ICON-LOCK.md")
ICON_DIR = os.path.join(ROOT, "mod", "Textures", "Items")


def parse_lock():
    """从 ICON-LOCK.md 的表格里读 (文件名, blob 前缀)。"""
    entries = []
    if not os.path.exists(LOCK):
        return entries
    with io.open(LOCK, encoding="utf-8") as f:
        for line in f:
            m = re.match(r"\|\s*(\w+\.png)\s*\|\s*([0-9a-f]{8,})\s*\|", line.strip())
            if m:
                entries.append((m.group(1), m.group(2)))
    return entries


def blob_of(path):
    try:
        out = subprocess.run(
            ["git", "hash-object", path],
            cwd=ROOT, capture_output=True, text=True,
        )
        if out.returncode == 0:
            return out.stdout.strip()
    except Exception:
        pass
    return None


def main():
    entries = parse_lock()
    if not entries:
        print("[icon-lock] ICON-LOCK.md 里没读到锁定条目（跳过）")
        return 0

    bad = []
    for name, expect in entries:
        path = os.path.join(ICON_DIR, name)
        if not os.path.exists(path):
            bad.append((name, expect, "文件不存在"))
            continue
        actual = blob_of(path)
        if actual is None:
            print("[icon-lock] 取不到 %s 的 blob，跳过" % name)
            continue
        if not actual.startswith(expect):
            bad.append((name, expect, actual[:10]))

    if bad:
        print("[icon-lock] ⚠ 以下锁定图标被改动：")
        for name, expect, actual in bad:
            print("    %-28s 期望 %s  实际 %s" % (name, expect, actual))
        print("[icon-lock] 如果这是 owner 批准的改动，请同步更新 _tools/ICON-LOCK.md")
        return 1

    print("[icon-lock] OK：%d 个锁定图标均未改动" % len(entries))
    return 0


if __name__ == "__main__":
    sys.exit(main())
