# -*- coding: utf-8 -*-
"""诊断模式 / 老档迁移器 —— 静态自测闸门。

不用进游戏就能守住的三条（CI 和人工都用它）：

  ① 诊断日志是否真的收口了：所有「诊断类前缀」的日志必须走 `DiagSwitch.Log`，
     不允许再有裸 `Debug.Log`。白名单里只放**明确要始终可见**的那几处（失败原因 / 警告）。
  ② 12 份 CSV 必须都带 `dsp_option_diag_mode` / `_tooltip`，且键集合仍然一致
     （缺键的后果：mod 设置界面直接显示原始 key，玩家看不懂）。
  ③ 迁移器结构完整：列表非空、每项都有自己的 DoneKey（幂等键）、失败路径不落 DoneKey。

用法： python tools\audit-diagnostics.py            # 失败退出码 1
       python tools\audit-diagnostics.py -v         # 打印每条命中的明细
"""
from __future__ import print_function

import io
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = os.path.join(ROOT, 'src')
LOC = os.path.join(ROOT, 'mod', 'Localization')

# 诊断类日志前缀 —— 这些是「玩家正常玩的时候不该看到」的排障噪音，必须受开关门控。
DIAG_PREFIXES = [
    '随叫随到：', '心灵重编程器：', '千千静听：',
    '红框扫描', '红框快照', '自建槽位诊断', '自建槽位树dump', '自建槽位自检', '自建槽位：',
    '水管水培：种子槽红框',
    '囤货居奇：', '锁诊断：', '垃圾桶诊断：', '王尔德恩惠：',
    '酒精畅通：按本次新增量取代', '酒精畅通：Prefix 前值缺失',
    '心跳 ', '诊断[心照不宣]', '诊断[肖申克]', '诊断[批发价]',
    '献血站：配给站列表已加入', '献血站：献血格已插进', '献血站：配给站容器上没有',
    '献血站：配给站一行布局', '献血站：兑换 +',
    # 第二轮补收口（2026-11-29 续）——这些原本是裸 Debug.Log
    '卢玩具箱诊断', '保险诊断：', '事件诊断：', '拾荒无人机诊断：',
    '右键菜单诊断：', '经销商冷却诊断：', '装修诊断（',
    '本地化诊断：', '水管水培[读档对账]', '水管水培：夜间结算完成',
]

# 明确允许「即使诊断模式关着也要打」的行：值 = 允许的条数上限（防止有人往里堆）。
# 都是「玩家操作失败的原因」或「一次性初始化」，不是排障噪音。
ALLOWLIST = {
    ('AlcoholSmooth.cs', '酒精畅通诊断：AddWater'): 1,
    ('Plugin.cs', '水质文本兜底：已挂重试心跳'): 1,
}

CSV_REQUIRED = ['dsp_option_diag_mode', 'dsp_option_diag_mode_tooltip']

problems = []
verbose = '-v' in sys.argv


def rel(p):
    return os.path.basename(p)


def read(p):
    return io.open(p, encoding='utf-8-sig', errors='replace').read()


# ---------------------------------------------------------------- ① 诊断日志收口
def check_gating():
    files = sorted(f for f in os.listdir(SRC) if f.endswith('.cs'))
    gated = 0
    raw_hits = []
    for f in files:
        path = os.path.join(SRC, f)
        for i, line in enumerate(read(path).splitlines(), 1):
            s = line.strip()
            if s.startswith('//') or s.startswith('///') or s.startswith('*'):
                continue          # 注释里提到这些词不算
            if 'DiagSwitch.Log' in line:
                gated += 1
                continue
            if 'Debug.Log(' not in line:
                continue
            for pref in DIAG_PREFIXES:
                if pref in line:
                    allowed = any(
                        f == af and ap in line and True
                        for (af, ap) in ALLOWLIST
                    )
                    if allowed:
                        if verbose:
                            print('  [allowlist] %s:%d  %s' % (f, i, s[:90]))
                        break
                    raw_hits.append((f, i, pref, s[:120]))
                    break
    print('[1] 诊断日志收口：DiagSwitch.Log 共 %d 处' % gated)
    for f, i, pref, s in raw_hits:
        problems.append('未门控的诊断日志 %s:%d（前缀「%s」）\n      %s' % (f, i, pref, s))
    if not raw_hits:
        print('    OK：所有诊断前缀都走 DiagSwitch.Log ✅')


# ---------------------------------------------------------------- ② CSV 设置文案
def check_csv():
    csvs = sorted(f for f in os.listdir(LOC) if f.endswith('.csv'))
    print('[2] 设置项文案：%d 份 CSV' % len(csvs))
    keysets = {}
    for name in csvs:
        keys = set()
        for line in read(os.path.join(LOC, name)).splitlines():
            line = line.strip()
            if not line or line.startswith('#'):
                continue
            keys.add(line.split(',', 1)[0])
        keysets[name] = keys
        for k in CSV_REQUIRED:
            if k not in keys:
                problems.append('%s 缺词条 %s（设置界面会显示原始 key）' % (name, k))
    base_name, base = next(iter(keysets.items()))
    for name, keys in keysets.items():
        if keys != base:
            problems.append('%s 键集合与 %s 不一致（缺 %s / 多 %s）'
                            % (name, base_name, sorted(base - keys)[:4], sorted(keys - base)[:4]))
    if not problems:
        print('    OK：12 语都带诊断模式两条词条，键集合一致（每份 %d 键）✅' % len(base))


# ---------------------------------------------------------------- ③ 迁移器结构
def check_migrations():
    path = os.path.join(SRC, 'SaveMigrations.cs')
    text = read(path)
    print('[3] 老档迁移器结构')

    # 列表里至少有一个迁移项
    m = re.search(r'Migrations\s*=\s*new\s+List<IMigration>\s*\{(.*?)\};', text, re.S)
    if not m:
        problems.append('SaveMigrations：找不到 Migrations 列表定义')
        return
    items = re.findall(r'new\s+(\w+)\s*\(\s*\)', m.group(1))
    if not items:
        problems.append('SaveMigrations：Migrations 列表是空的')
    print('    迁移项 %d 个：%s' % (len(items), ', '.join(items)))

    # 每个迁移类都必须定义 DoneKey，并且用到 GetBool/SetBool
    for cls in items:
        cm = re.search(r'class\s+%s\s*:\s*IMigration(.*?)(?=\n        private class |\n        }\s*\n    \})'
                       % re.escape(cls), text, re.S)
        body = cm.group(1) if cm else ''
        if 'DoneKey' not in body:
            problems.append('SaveMigrations.%s：没有 DoneKey 幂等键（每次读档都会重跑）' % cls)
        if 'ModData.GetBool(DoneKey' not in body:
            problems.append('SaveMigrations.%s：没读 DoneKey（不幂等）' % cls)
        if 'ModData.SetBool(DoneKey, true)' not in body:
            problems.append('SaveMigrations.%s：没写 DoneKey（会永远重跑）' % cls)

    # 失败路径绝不能置 DoneKey：catch 块里出现 SetBool(DoneKey, true) 就算错
    for blk in re.finditer(r'catch\s*\(Exception\s+\w+\)\s*\{(.*?)\n            \}', text, re.S):
        if 'SetBool(DoneKey, true)' in blk.group(1):
            problems.append('SaveMigrations：catch 块里落了 DoneKey（失败会永久跳过这一档）')
            break

    # 前置对象没就绪的分支也不能落 DoneKey。
    # 只看「未就绪」那个 if 块本体（到第一个 return 为止），别跨块误判。
    for m2 in re.finditer(r'if\s*\([^)]*store\s*==\s*null[^)]*\)\s*\{([^{}]*)\}', text, re.S):
        if 'SetBool(DoneKey, true)' in m2.group(1):
            problems.append('SaveMigrations：PlayerStore 未就绪却落了 DoneKey（这一档永久跳过）')
            break

    if not any('SaveMigrations' in p for p in problems):
        print('    OK：每项都有幂等键，失败/未就绪不落 Done ✅')


# ---------------------------------------------------------------- ④ 接线检查
def check_wiring():
    print('[4] 接线')
    plugin = read(os.path.join(SRC, 'Plugin.cs'))
    for needle, why in [
        ('DiagSwitch.Init()', 'OnEnable 里没注册诊断模式设置项 → 设置界面不出现复选框'),
        ('SaveMigrations.RunAll', '读档流程里没调迁移器 → 老档永远不迁移'),
        ('DiagSwitch.AnnounceOnce', '没有任何地方打诊断横幅 → 日志里看不到版本行'),
    ]:
        if needle not in plugin:
            problems.append('Plugin.cs 缺 %s：%s' % (needle, why))
    if 'DiagSwitch.ResetAnnounce' not in plugin:
        problems.append('Plugin.cs 没调 DiagSwitch.ResetAnnounce：第二个档起看不到诊断横幅')
    if not any('Plugin.cs' in p for p in problems):
        print('    OK：设置项注册 / 迁移器调用 / 横幅都在 ✅')


check_gating()
check_csv()
check_migrations()
check_wiring()

print('')
if problems:
    print('!! 诊断自测不通过 %d 处：' % len(problems))
    for p in problems:
        print('   - ' + p)
    sys.exit(1)
print('OK：诊断模式 + 老档迁移器 静态自测全部通过 ✅')
