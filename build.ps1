# 构建 深空当铺 mod
#
#   .\build.ps1            编译，产物落到 .\mod\TraitsProbablyFun.dll
#   .\build.ps1 -Deploy     编译 + 同步到 游戏\Mods\TraitsProbablyFun\（首次启用要进游戏点确认，之后重编自动加载）
#   .\build.ps1 -Clean      先清理
#
# 注意：只在「能力集合不变」时才能免批准热迭代；新增能力要先改 manifest.xml 再重新批准。

param(
    [switch]$Deploy,
    [switch]$Clean
)

$ErrorActionPreference = 'Stop'


$root    = Split-Path -Parent $MyInvocation.MyCommand.Path

# 门禁 0：mod\ 里不许有备份/临时文件。
# 2026-11-25 事故：Localization 下的 *.csv.bak-* 被一起发到工坊，玩家侧所有 mod 文本消失。
$strayList = @(Get-ChildItem (Join-Path $root 'mod') -Recurse -File | Where-Object { $_.Name -match '\.bak|~$|\.tmp$|\.orig$' })
if ($strayList.Count > 0) {
 $names = @($strayList | ForEach-Object { $_.FullName })
 throw ('[stray] mod\ 里有备份/临时文件，绝不能随发布一起发出去：' + [Environment]::NewLine + ($names -join [Environment]::NewLine))
}
$dotnet  = 'C:\Users\ASUS\.dotnet-sdk9\sdk9\dotnet.exe'
$project = Join-Path $root 'src\TraitsProbablyFun.csproj'
$outDll  = Join-Path $root 'src\bin\Release\TraitsProbablyFun.dll'
$modDir  = Join-Path $root 'mod'
$gameMods = 'D:\SteamLibrary\steamapps\common\Probably Stolen\Mods\TraitsProbablyFun'

if ($Clean) {
    Remove-Item (Join-Path $root 'src\bin'), (Join-Path $root 'src\obj') -Recurse -Force -ErrorAction SilentlyContinue
}

# 门禁：描述文案里不允许出现「换行 + 括号批注」。
# 那是设计稿里写给我看的备注（例如「（破旧熔炉的模组质量-60）」），玩家不该看到。
# 行内括号是游戏数值（「挎包（普通）」「（75KJ）」），允许保留。
$lintBad = @()
Get-ChildItem (Join-Path $modDir 'Localization\*.csv') -ErrorAction SilentlyContinue | ForEach-Object {
    $csvName = $_.Name
    Get-Content $_.FullName -Encoding UTF8 |
        Where-Object { $_ -match '_description,' -and $_ -match '\\n[（(]' } |
        ForEach-Object { $lintBad += "$csvName :: $($_.Split(',')[0])" }
}
if ($lintBad.Count -gt 0) {
    throw ("[lint] 以下描述的括号批注不该出现在游戏文案里（删掉换行后的括号段）：`n" + ($lintBad -join "`n"))
}

# 门禁 2：Harmony 补丁目标「同名重载」必须显式给参数类型。
# 否则 PatchAll 解析目标时抛 AmbiguousMatchException，**整个 mod 被判加载失败**
# （游戏日志：[ModLoader] audit: … running=False error="AmbiguousMatchException…"）。
# 校验逻辑与反编译产物对照，见 tools\check-harmony-overloads.ps1
$overloadGate = Join-Path $root 'tools\check-harmony-overloads.ps1'
if (Test-Path $overloadGate) {
    $gateOut = & powershell -NoProfile -ExecutionPolicy Bypass -File $overloadGate 2>&1
    $gateOut | ForEach-Object { "$_" }
    if ($LASTEXITCODE -ne 0) { throw "[harmony-gate] 有歧义补丁，构建中断" }
}

# 门禁 3：Harmony 补丁的形参名必须存在于目标方法的某个重载里。
# 写错名字会在 PatchAll 时抛 "Parameter "x" not found in method ..."，整个 mod 直接不加载
# （玩家侧就只剩一条 Exception 弹窗）。审计脚本见 _tools\audit-patch-params.py。
$paramAudit = Join-Path $root '..\_tools\audit-patch-params.py'
if (Test-Path $paramAudit) {
    $auditOut = & python $paramAudit 2>&1
    $auditOut | ForEach-Object { "$_" }
    if ($LASTEXITCODE -ne 0) { throw "[harmony-params] 有补丁参数名对不上目标方法，构建中断" }
}

# 门禁 3.5：稳定版 API 子集（2026-12-21 0.9.945 稳定版读档 P0 整改）
# 本机 Steam 是 open_beta：直接引用只在 beta 有的成员 → 稳定版玩家 JIT MissingMethodException。
# 用稳定版 dump（game046 / live1014_all）对照 open_beta dump；发现 β-only 直接中断。
$stableApi = Join-Path $root '..\_tools\audit-stable-api-check.py'
if (Test-Path $stableApi) {
    $stableOut = & python $stableApi 2>&1
    $stableOut | ForEach-Object { "$_" }
    if ($LASTEXITCODE -ne 0) { throw "[stable-api] 稳定版 API 子集门禁未通过（有只在 open_beta 有的 API 引用），构建中断" }
}

# 门禁 4：发版一致性 —— 设计稿表里的每个 id 都要有 CSV 词条 + 图标；12 份 CSV 键集合必须一致。
# （漏键的后果：切到该语言时特质名显示成 key；漏图：特质在界面里是空白方块。）
# 副本哈希不一致只 warning（游戏在跑时 DLL 被占用，属于正常的「还没部署」）。脚本见 _tools\audit-release-parity.py。
$parityAudit = Join-Path $root '..\_tools\audit-release-parity.py'
if (Test-Path $parityAudit) {
    $parityOut = & python $parityAudit 2>&1
    $parityOut | ForEach-Object { "$_" }
    if ($LASTEXITCODE -ne 0) { throw "[release-parity] 设计稿 / CSV / 图标 有缺口，构建中断" }
}

# 门禁 5：雄心壮志候选池完整性 —— 每个 AddPerk 的特质必须「在白名单」或「在显式排除表」。
# （#94：囤货居奇 cost=3 但白名单漏加，玩家永远抽不到它，构建/运行/日志全正常，只在群里被报出来。）
# 判定口径与维护方式见脚本头注释。脚本：_tools\audit-ambition-whitelist.py
$wlAudit = Join-Path $root '..\_tools\audit-ambition-whitelist.py'
if (Test-Path $wlAudit) {
    $wlOut = & python $wlAudit $root 2>&1
    $wlOut | ForEach-Object { "$_" }
    if ($LASTEXITCODE -ne 0) { throw "[ambition-whitelist] 有特质既不在白名单也不在排除表，构建中断（否则玩家永远抽不到它）" }
}

# 2026-12-07 反射门禁：禁止对「值类型」字段用 FieldRefAccess/MethodRefAccess/PropertyRefAccess。
# 背景：0.9.807 被工坊扫描器拒载（reflection-external），根因就是
#   AccessTools.FieldRefAccess<GameItemElement, bool>("destroyed") —— bool 是值类型私有字段，
#   RefAccess 会生成 ref IL，扫描器判「通过反射访问系统和引擎的内部实现」。
# ⚠「游戏自己的类型」**不是**安全理由（那一次栽的就是游戏类型）。
# 值类型字段要改走 FieldInfo.GetValue/SetValue（装箱访问）。脚本：_tools\audit-reflection-gate.py
$refAudit = Join-Path $root '..\_tools\audit-reflection-gate.py'
if (Test-Path $refAudit) {
    $refOut = & python $refAudit 2>&1
    $refOut | ForEach-Object { "$_" }
    if ($LASTEXITCODE -ne 0) { throw "[reflection-gate] 反射门禁未通过（见上：值类型 RefAccess / computed type / 框架泛型实参 / GetType() 喂 AccessTools），构建中断（上线会被工坊扫描器拒载）" }
}

& $dotnet build $project -c Release -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "build failed" }

Copy-Item $outDll (Join-Path $modDir 'TraitsProbablyFun.dll') -Force
"[build] ok -> $(Join-Path $modDir 'TraitsProbablyFun.dll')"

if ($Deploy) {
    New-Item -ItemType Directory -Force -Path $gameMods | Out-Null
    # ⚠ 清掉游戏目录里的 *.bak* 备份：游戏扫描器（ModScanner.ScanFolderFiles）会逐个文件嗅探头部，
    #   任何 .dll.bak-xxxx 这类 PE 头内容都会被判成 payload-file → 整个模组无法激活（owner 2026-11-22 踩到）。
    #   备份一律别放进 Mods 目录，否则下次部署也会被这里清掉。
    Get-ChildItem -Path $gameMods -Recurse -File -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '\.bak' } |
        Remove-Item -Force -ErrorAction SilentlyContinue
    # ⚠ 顺序有讲究：游戏开着时 DLL 会被锁住（`user-mapped section open`）。
    #   以前 `Copy-Item mod\* ` 一起拷，manifest 先落地、DLL 拷失败 →
    #   游戏目录变成「manifest 说 v0.9.426、DLL 还是 0.9.425」，日志和实际行为对不上，
    #   排查时会白跑好几轮。现在：先拷 manifest 以外的所有东西，DLL 成功落地后**最后**再拷 manifest。
    $files = Get-ChildItem (Join-Path $modDir '*') -Force
    $manifest = $files | Where-Object { $_.Name -eq 'manifest.xml' }
    $others = $files | Where-Object { $_.Name -ne 'manifest.xml' }
    $dllFailed = $false
    try {
        if ($others) { Copy-Item $others $gameMods -Recurse -Force -ErrorAction Stop }
    }
    catch {
        $dllFailed = $true
        "[deploy] !! 拷贝失败（DLL 被游戏占用？）：$($_.Exception.Message)"
    }
    if (-not $dllFailed) {
        try { if ($manifest) { Copy-Item $manifest $gameMods -Force -ErrorAction Stop } }
        catch { "[deploy] !! manifest 拷贝失败：$($_.Exception.Message)" }
        "[deploy] -> $gameMods"
    }
    else {
        "[deploy] 游戏目录保持旧版（manifest 也**没有**更新，版本号不会骗人）。关掉游戏后重跑：.\\build.ps1 -Deploy"
    }
    $log = Join-Path $env:USERPROFILE 'AppData\LocalLow\Questing Goose Studio\Probably Stolen\Player.log'
    "[deploy] 启动游戏后看日志：Select-String '$log' -Pattern 'DeepSpacePawnshop|\[DSP\]|ModLoader'"
}