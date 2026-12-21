# 门禁：Harmony 补丁目标「同名重载」检查
#
# 背景（踩过）：`[HarmonyPatch(typeof(X), nameof(X.M))]` 在 M 有重载时，Harmony 用
# AccessTools.Method(type, name) 解析 → 抛 AmbiguousMatchException → PatchAll 整体失败
# → 整个 mod 被判 running=False（不是只有这一条补丁失效）。
# 所以：目标方法有重载时，属性里必须显式给参数类型 `new[] { typeof(...) }`。
#
# 用法：
#   powershell -File check-harmony-overloads.ps1
#   退出码 0 = 通过；1 = 有歧义补丁（build.ps1 会因此中断）
param(
    [string]$SrcDir = 'D:\psmod\DeepSpacePawnshop\src',
    [string]$DumpDir = ''   # 2026-12-21: empty = auto pick newest _dump\game*\_global (old default _dump\game was Nov dump)
)
if (-not $DumpDir) {
    $DumpDir = (Get-ChildItem 'D:\psmod\_dump' -Directory -Filter 'game*' |
        ForEach-Object { Join-Path $_.FullName '_global' } |
        Where-Object { Test-Path $_ } |
        Sort-Object { (Get-ChildItem $_ -Filter *.cs | Sort-Object LastWriteTime -Descending | Select-Object -First 1).LastWriteTime } -Descending |
        Select-Object -First 1)
    if (-not $DumpDir) { $DumpDir = 'D:\psmod\_dump\game_20261219\_global' }
    Write-Output "[harmony-gate] 使用 dump: $DumpDir"
}

$ErrorActionPreference = 'Stop'
if (-not (Test-Path $DumpDir)) {
    Write-Output "[harmony-gate] 跳过：找不到反编译产物 $DumpDir（换成 --dump 全量落地后再跑）"
    exit 0
}

# ---------- 1) 扫出所有 [HarmonyPatch(...)] 属性（可能跨行） ----------
function Get-AttributeBlocks([string]$text) {
    $blocks = @()
    $i = 0
    while (($i = $text.IndexOf('[HarmonyPatch(', $i)) -ge 0) {
        $start = $i
        $depthParen = 0
        $depthBrace = 0
        $j = $i
        $end = -1
        while ($j -lt $text.Length) {
            $ch = $text[$j]
            if ($ch -eq '(') { $depthParen++ }
            elseif ($ch -eq ')') { $depthParen-- }
            elseif ($ch -eq '{') { $depthBrace++ }
            elseif ($ch -eq '}') { $depthBrace-- }
            elseif ($ch -eq ']' -and $depthParen -eq 0 -and $depthBrace -eq 0) { $end = $j; break }
            $j++
        }
        if ($end -lt 0) { break }
        $blocks += $text.Substring($start, $end - $start + 1)
        $i = $end + 1
    }
    return $blocks
}

$targets = @()
foreach ($f in Get-ChildItem $SrcDir -Filter '*.cs') {
    $raw = [System.IO.File]::ReadAllText($f.FullName, [System.Text.Encoding]::UTF8)
    foreach ($block in Get-AttributeBlocks $raw) {
        $m = [regex]::Match($block, 'HarmonyPatch\(\s*typeof\(\s*([A-Za-z0-9_\.]+)\s*\)\s*,\s*(?:nameof\(\s*[A-Za-z0-9_\.]+\.([A-Za-z0-9_]+)\s*\)|"([A-Za-z0-9_]+)")')
        if (-not $m.Success) { continue }
        $type = $m.Groups[1].Value
        $method = if ($m.Groups[2].Value) { $m.Groups[2].Value } else { $m.Groups[3].Value }
        $hasTypes = ($block -match 'new\s*(\[\s*\]|Type\s*\[\s*\])\s*\{') -or ($block -match ',\s*new\s+Type\s*\[')
        $targets += [pscustomobject]@{
            File = $f.Name; Type = $type; Method = $method; HasTypes = $hasTypes
        }
    }
}

# 注意：不能按 (Type, Method) 去重 —— 同一个方法可能被多处补丁，只要有一处没给参数类型就是隐患
$groups = $targets | Group-Object { "$($_.Type).$($_.Method)" }
Write-Output ("[harmony-gate] 扫到补丁目标 " + $groups.Count + " 个（属性块 " + $targets.Count + " 处）")

# ---------- 2) 到反编译产物里数重载 ----------
$typeFiles = @{}
Get-ChildItem $DumpDir -Recurse -Filter '*.cs' | ForEach-Object {
    $n = [System.IO.Path]::GetFileNameWithoutExtension($_.Name)
    if (-not $typeFiles.ContainsKey($n)) { $typeFiles[$n] = @() }
    $typeFiles[$n] += $_.FullName
}

$bad = @()
$unknown = @()
foreach ($g in $groups) {
    $one = $g.Group[0]
    if (-not $typeFiles.ContainsKey($one.Type)) { $unknown += "$($one.Type).$($one.Method)"; continue }
    $maxCount = 0
    foreach ($path in $typeFiles[$one.Type]) {
        $text = [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8)
        $c = ([regex]::Matches($text, '(?m)^\s*(?:public|private|internal|protected)[^\r\n]*\b' + [regex]::Escape($one.Method) + '\s*(?:<[^>]*>)?\s*\(')).Count
        if ($c -gt $maxCount) { $maxCount = $c }
    }
    if ($maxCount -le 1) { continue }
    foreach ($entry in $g.Group) {
        if (-not $entry.HasTypes) {
            $bad += ("{0}.{1} 有 {2} 个重载，但 {3} 里的 [HarmonyPatch] 没给参数类型" -f $entry.Type, $entry.Method, $maxCount, $entry.File)
        }
    }
}

if ($unknown.Count -gt 0) {
    Write-Output ("[harmony-gate] 提示：这些类型在反编译产物里没找到，跳过检查（" + $unknown.Count + " 个）：" + ($unknown -join ', '))
}

if ($bad.Count -gt 0) {
    Write-Output ''
    Write-Output '================ HARMONY 歧义门禁未通过 ================'
    foreach ($b in $bad) { Write-Output ("  ✗ " + $b) }
    Write-Output ''
    Write-Output '  改法：[HarmonyPatch(typeof(X), nameof(X.M), new[] { typeof(string), typeof(int) })]'
    Write-Output '  原因：同名重载时 Harmony 无法按名字解析，PatchAll 会整体抛 AmbiguousMatchException，mod 直接不加载。'
    Write-Output '========================================================'
    exit 1
}

Write-Output '[harmony-gate] 通过：没有缺参数类型的歧义补丁'
exit 0

