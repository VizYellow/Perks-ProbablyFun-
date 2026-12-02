#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
贡献者自检（不需要游戏本体 / 反编译产物）

用法：
    python tools/selfcheck.py

检查项：
    1. 12 份 CSV 键集完全一致、无重复键
    2. 描述里没有「换行 + 括号批注」（构建门禁 1 同款）
    3. StartingOptions.cs 里 AddPerk 登记的**特质** id，在 12 份 CSV 里都有
       <id>_name + <id>_description，且图标 Textures/Items/<id>.png 存在
    4. mod/ 下没有 .bak / .tmp / .orig / ~$ 临时文件

注意：CSV 里还有大量 dsp_* 键是物品名/事件名/角色名（如 dsp_vanessa、
dsp_new_world_rep_*），它们不是特质，没有 description 配对也不需要图标，本脚本不查。

退出码：0 = 全过；1 = 有问题（逐条打印）。

完整的 5 道构建门禁（Harmony 补丁重载/参数名等）需要游戏反编译产物，
由维护者在合并前跑 build.ps1；这个脚本只查静态资源。
"""

import glob
import io
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MOD = os.path.join(ROOT, 'mod')
CSV_DIR = os.path.join(MOD, 'Localization')
ICON_DIR = os.path.join(MOD, 'Textures', 'Items')
SRC = os.path.join(ROOT, 'src')

problems = []


def read_keys():
    """返回 {csv名: 键集合}，同时收集重复键与括号批注问题。"""
    keysets = {}
    csvs = sorted(glob.glob(os.path.join(CSV_DIR, '*.csv')))
    if not csvs:
        problems.append('找不到任何 CSV：%s' % CSV_DIR)
        return keysets

    for path in csvs:
        name = os.path.basename(path)
        txt = io.open(path, encoding='utf-8-sig', errors='replace').read()
        keys = set()
        for lineno, line in enumerate(txt.splitlines(), 1):
            s = line.strip()
            if not s or s.startswith('#'):
                continue
            key = s.split(',', 1)[0]
            if key in keys:
                problems.append('%s:%d 重复键 %s' % (name, lineno, key))
            keys.add(key)
            if '_description,' in s and re.search(r'\\n[（(]', s):
                problems.append('%s:%d 描述里有换行+括号批注（内部备注会显示给玩家）：%s'
                                % (name, lineno, key))
        keysets[name] = keys

    if keysets:
        base_name, base_keys = next(iter(keysets.items()))
        for name, keys in keysets.items():
            if keys != base_keys:
                only_a = sorted(base_keys - keys)[:5]
                only_b = sorted(keys - base_keys)[:5]
                problems.append('%s 键集与 %s 不一致（缺 %s / 多 %s）'
                                % (name, base_name, only_a, only_b))
    return keysets


def registered_perks():
    """从 StartingOptions.cs 的 AddPerk 调用 + 常量定义，得到已登记特质的 dsp_* id。"""
    path = os.path.join(SRC, 'StartingOptions.cs')
    if not os.path.exists(path):
        problems.append('找不到 src/StartingOptions.cs，无法核对特质登记')
        return set()
    txt = io.open(path, encoding='utf-8-sig', errors='replace').read()
    consts = dict(re.findall(
        r'public const string (Perk[A-Za-z0-9_]+)\s*=\s*"(dsp_[a-z0-9_]+)"', txt))
    used = set(re.findall(r'AddPerk\(\s*(Perk[A-Za-z0-9_]+)\s*,', txt))
    ids = set(consts[u] for u in used if u in consts)
    if not ids:
        problems.append('没能从 StartingOptions.cs 解析出任何 AddPerk 特质（脚本正则可能要更新）')
    return ids


def check_perks(ids, keysets):
    if not ids or not keysets:
        return
    base_name, base_keys = next(iter(keysets.items()))
    for pid in sorted(ids):
        for suffix in ('_name', '_description'):
            key = pid + suffix
            if key not in base_keys:
                problems.append('已登记特质 %s 在 %s 里缺键 %s' % (pid, base_name, key))
        icon = os.path.join(ICON_DIR, pid + '.png')
        if not os.path.exists(icon):
            problems.append('已登记特质 %s 缺图标 %s' % (pid, os.path.relpath(icon, ROOT)))


def check_stray():
    for path in glob.glob(os.path.join(MOD, '**', '*'), recursive=True):
        if not os.path.isfile(path):
            continue
        name = os.path.basename(path)
        if re.search(r'\.bak|\.tmp$|\.orig$|~$', name):
            problems.append('mod/ 下有临时/备份文件（禁止随发布发出）：%s'
                            % os.path.relpath(path, ROOT))


def main():
    keysets = read_keys()
    ids = registered_perks()
    check_perks(ids, keysets)
    check_stray()

    if problems:
        print('[selfcheck] 发现 %d 个问题：' % len(problems))
        for p in problems:
            print('  - ' + p)
        return 1
    print('[selfcheck] OK：%d 份 CSV 键集一致、%d 个登记特质的文案与图标齐全、mod/ 无临时文件'
          % (len(keysets), len(ids)))
    return 0


if __name__ == '__main__':
    sys.exit(main())
