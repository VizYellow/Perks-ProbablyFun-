# feature-diagnostics 交付说明（诊断模式 + 老档迁移器）

> 分支 `feature-diagnostics`｜**未 bump 版本、未发布、未部署**（线上仍是 0.9.791）
> 基线：master `2fdfcfa`（本分支已 ff 到该点，之前 eaaa09c/43d1ab7 的旧版已并入 master）

---

## 一、诊断模式开关

### 它是什么

玩家在**游戏自己的 mod 设置**（模组列表 → 该 mod → 设置）里看到一个新复选框 **「诊断模式」**，
默认**关**。勾上之后，本 mod 那些排障用的详细日志才输出；关着时只有关键 `LogWarning` / `LogError`。

值落在 `persistentDataPath/ModConfigs/traits_probably_fun.json`，**全局一份、跨存档**。
翻开关**即时生效**（`ConfigEntry<bool>.OnChanged` 在改设置当下触发），不用重启游戏。

### 实现（`src/DiagSwitch.cs`）

| 点 | 做法 |
|---|---|
| 注册 | `Plugin.OnEnable` → `DiagSwitch.Init()` → `ModHelper.GetConfig(ModId).Define("dsp_diag_mode", false, "诊断", label, tooltip)` |
| 缓存 | `_enabled` 字段；`Enabled` 属性首次访问时 `Init()` 兜底，避免有人早于 OnEnable 调用 |
| 门控 | `DiagSwitch.Log(msg)` 内部 `if (!Enabled) return;` —— 散落日志一律改调它 |
| 横幅 | 勾上时打 `[DSP] 诊断模式已开启 vX.Y.Z`；触发点：①`Init`（模组加载＝日志最开头）②每次读档 |
| 即时性 | `OnChanged` 翻开关立刻更新 `_enabled`，并打一行「已开启/已关闭」 |

### 关于「日志开头那行版本」（要求④）

原实现（旧版）把 `_announced` 做成**每进程只置一次** —— 玩家一次会话里反复读档/换档，
从第二个档起就再也看不到横幅，等于要求没落地。已修：新增 `DiagSwitch.ResetAnnounce()`，
在 `Plugin.HandleGameLoaded`（每次读档）调，保证**每一档读档后都能看到一次**版本行。

**开门（每天一次）故意不复位** —— 否则会变成每天刷一行横幅。

### 收口范围

诊断日志从原来的 48 处扩到 **79 处** `DiagSwitch.Log` 调用点。

第一轮覆盖：`随叫随到`(10) `千千静听`(6) `心灵重编程器`(4) `自建槽位/红框扫描`(9)
`囤货居奇`(3) `酒精畅通`(2) `锁诊断`(2) `王尔德恩惠`(2) `垃圾桶诊断`(1) `心跳`(1)
`献血站`(4) `水管水培`(2) `读档迁移器内部`(7) `诊断三连（心照不宣/肖申克/批发价）`(3) 等。

第二轮补上此前漏网的：`卢玩具箱诊断`(3) `保险诊断`(1) `事件诊断`(1)
`拾荒无人机诊断`(1) `右键菜单诊断`(1) `经销商冷却诊断`(1) `装修诊断`(1)
`本地化诊断`(1) `水管水培[读档对账]`(3) `水管水培：夜间结算完成`(1) `经销商`(2)。

**日志内容一字未改**，只把 `Debug.Log(Plugin.LogTag + "…")` 换成 `DiagSwitch.Log("…")`
（`DiagSwitch.Log` 自己会补 `Plugin.LogTag`，所以消息本体原样保留）。

大块诊断（红框持续扫描 `RedScanTick`、槽位 `DumpAll`/`TreeDump`）在**入口处**就
`if (!DiagSwitch.Enabled) return;`，关掉时整段不跑，零开销。

**顺带修的两处「先算后判」**（关了开关还在白干活，属真实性能问题）：
- `Diag.cs` 心跳：原来每 60 秒先 `Snapshot()` 采一遍 `PlayerStore` / `EmporiumEntry` /
  `clientStack`，再交给门控丢掉。现在先判 `Enabled`，关着时直接跳过取样。
- `HydroQuestion` 夜间结算摘要：`SlotsDump()` 要拼一长串，改成先判开关再拼。

**没有门控的「经销商：」开局流水**（`初始信用点` / `厂家名片` / `储藏区整理` 等）是
玩家正常能看到的开局状态行，不算排障噪音，保留原样；只收口了明确带「诊断」字样的
`经销商冷却诊断`。

### 刻意**不**门控的（白名单）

| 位置 | 为什么 |
|---|---|
| `AlcoholSmooth.cs`「酒精畅通诊断：AddWater(…)」 | `f6181b4` 有意放出：该特质被玩家连报 3 次「不生效」而开关默认关，等日志的路被堵死。本身 `DiagPerKind=3` 限次，不刷屏 |
| `Plugin.cs`「水质文本兜底：已挂重试心跳」 | 一次性初始化行 |
| 所有 `Debug.LogWarning` / `Debug.LogError` | 关键 WARN/ERROR **始终输出**（这是要求里的「只保留关键警告与错误」） |

---

## 二、老档迁移器

### 它是什么

读档完成（`Plugin.HandleGameLoaded`）后自动跑一遍的轻量迁移器：幂等、只读判断 + 最小写入、
每步打日志、**任何失败都不阻断读档**。

### 结构（`src/SaveMigrations.cs`）

```
SaveMigrations
  ├─ interface IMigration { Name; Run(reason); }
  ├─ List<IMigration> Migrations = { new RemoveStraySilvertongue() }   ← 以后往这里加
  └─ RunAll(reason)   每项独立 try/catch，一项炸不影响其它项
```

加新迁移的模板（含两条铁律）写在文件头注释里，照抄即可。
`tools\audit-diagnostics.py` 会强制检查：每项都必须有 `DoneKey` 幂等键、
失败路径和「前置对象没就绪」分支**都不许**落 `DoneKey`。

### 第一批迁移项：清掉误加的 `dsp_silvertongue`

幂等键 `dsp_migration_silvertongue_v1`。

**判据只认铁证**：`ModData.GetBool("dsp_vampire_granted_silvertongue") == true`（旧 bug 时代的
授予键，只有真被旧吸血鬼误加的档才有）**且**身上确实还有 `dsp_silvertongue`，才删。

> ⚠ 这是第二版判据。第一版写的是「非吸血鬼档 ⇒ 删」，**方向反了**，被审计判 P0：
> `dsp_silvertongue` 是本 mod 的正向特质，非吸血鬼玩家有三条合法来路（开局自选 /
> 雄星壮志抽到 / 心灵重编程器装上），那样会误删合法特质。详见审计记录 2026-12-06。

**本轮顺手修掉的三个隐患**（都在同一个迁移项里）：

1. **PlayerStore 未就绪时曾直接落 `DoneKey`** → 这一档永久跳过、迁移等于没跑。
   现在 `return` 不落键，下次读档重试。
2. **`Donkey` 失败分支曾落 `DoneKey`** → 异常一次就永久放弃。现在 catch 里不落键。
3. **`StartingPerk.RemovePerk` 只删第一个匹配项**，且元素 `id == null` 时会抛 NRE
   （`StartingPerk.cs:239-249`）。改成自己倒序全删（`RemoveAll`），重复项和脏档都覆盖。

删除成功那一行**恒定可见**（`Debug.Log`，不走开关）—— 玩家日志里能查到我们动了他的数据；
常规「已迁移过/无需处理」走 `DiagSwitch.Log` 门控。

---

## 三、12 语设置项文案（已落地，可交文案会话润色）

两条 key，已写进全部 12 份 CSV（`tools\add-diag-option-keys.py`，幂等、保留 BOM/LF）：

| 语种 | `dsp_option_diag_mode` | `dsp_option_diag_mode_tooltip` |
|---|---|---|
| zh | 诊断模式 | 勾上后日志会输出本模组的详细诊断信息（排查问题用）；默认关闭，只保留关键警告与错误。 |
| zh-Hant | 診斷模式 | 勾上後日誌會輸出本模組的詳細診斷資訊（排查問題用）；預設關閉，只保留關鍵警告與錯誤。 |
| en | Diagnostic mode | When enabled, the log prints this mod's detailed diagnostic messages (useful for troubleshooting). Off by default; only key warnings and errors are kept. |
| ja | 診断モード | オンにすると、このMODの詳細な診断情報がログに出力されます（トラブルシューティング用）。既定ではオフで、重要な警告とエラーのみが記録されます。 |
| ko | 진단 모드 | 켜면 이 모드의 상세 진단 정보가 로그에 출력됩니다(문제 해결용). 기본값은 꺼짐이며, 중요한 경고와 오류만 기록됩니다. |
| ru | Режим диагностики | Если включено, в журнал выводятся подробные диагностические сообщения этого мода (для поиска неисправностей). По умолчанию выключено: остаются только важные предупреждения и ошибки. |
| de | Diagnosemodus | Wenn aktiviert, schreibt das Log ausführliche Diagnosemeldungen dieser Mod (zur Fehlersuche). Standardmäßig aus; nur wichtige Warnungen und Fehler bleiben erhalten. |
| fr | Mode diagnostic | Une fois activé, le journal affiche les messages de diagnostic détaillés de ce mod (pour le dépannage). Désactivé par défaut ; seuls les avertissements et erreurs importants sont conservés. |
| es | Modo de diagnóstico | Si se activa, el registro muestra los mensajes de diagnóstico detallados de este mod (para solucionar problemas). Desactivado de forma predeterminada; solo se conservan los avisos y errores importantes. |
| it | Modalità diagnostica | Se attiva, il registro mostra i messaggi diagnostici dettagliati di questa mod (per la risoluzione dei problemi). Disattivata per impostazione predefinita; restano solo avvisi ed errori importanti. |
| pl | Tryb diagnostyczny | Po włączeniu dziennik zawiera szczegółowe komunikaty diagnostyczne tego moda (przydatne przy rozwiązywaniu problemów). Domyślnie wyłączony; pozostają tylko ważne ostrzeżenia i błędy. |
| ptBR | Modo de diagnóstico | Quando ativado, o log exibe as mensagens de diagnóstico detalhadas deste mod (para solução de problemas). Desativado por padrão; apenas avisos e erros importantes são mantidos. |

**分区名**「诊断」是硬编码中文串（`ModConfig.Define` 的 `section` 是 `string` 立即求值，
不是 `Func<string>`，且 `ModConfigWindow` 直接拿它当小标题显示）。沿用 `PresetSettings`
的既有约定（那儿也是硬编码「开局预设」）。**要本地化得先让 ModConfig 支持 Func 分区名**——
已写在代码注释里，别在这一处硬改。

---

## 四、怎么验

### 1) 构建 + 全部门禁

```powershell
cd D:\psmod\DeepSpacePawnshop
.\build.ps1
```
期望（实测）：`[harmony-gate] 257 目标 / 400 属性块` → `audit-patch-params 394/0` →
`release-parity OK` → `[1]~[4] 诊断自测全绿` → **`0 个警告 0 个错误`**。

> 副本哈希那条 `[warn] DLL 三处副本不一致` 是**预期**的：本分支不部署、不发布。

### 2) 诊断关 / 开 两种日志对比（进游戏）

**A. 关（默认）**
1. 清空 `Player.log`，启动游戏进一个已有存档。
2. 期望只看到这些（不含任何「随叫随到：」「千千静听：」「囤货居奇：」「心跳」等）：
   ```
   [DSP] Init: traits_probably_fun v0.9.791 ...
   [DSP] 诊断模式：设置项已注册（当前=关）
   [DSP] registered scenarios ... + N perks
   [DSP] OnNewGame scenario=... perks=[...]
   ```
   **不应**出现 `诊断模式已开启 v…`。
3. 玩一天（开门→接待→成交→打烊）：日志里不应有「囤货居奇：」「锁诊断：」「王尔德恩惠：」
   「千千静听：」「随叫随到：」「心跳」这些行。

**B. 开**
1. 模组列表 → 本 mod → 设置 → 勾上 **诊断模式** → 应用。
2. 期望**立刻**出现：
   ```
   [DSP] 诊断模式已开启 v0.9.791
   ```
3. 再存档→读档一次，期望**再出现一次**：
   ```
   [DSP] 诊断模式已开启 v0.9.791（读档）
   ```
   （这条是要求④的验收点；旧实现第二个档起就没有了。）
4. 继续玩，期望开始出现详细行：`随叫随到：…`、`千千静听：…`、`囤货居奇：…`、`心跳 day=… items=…` 等。
5. 取消勾选 → 期望：`[DSP] 诊断模式已关闭（此后只输出关键 WARN/ERROR）`，之后详细行立刻停止。

**C. 即时生效**：B 的 5 步不用重启游戏，说明 `OnChanged` 生效。

### 3) 迁移器

**构造测试档**（复制一份存档再试，别拿主档）：
- 让 `dsp_vampire_granted_silvertongue = true`（旧吸血鬼误加过的档），且 `startingPerks` 里有 `dsp_silvertongue`。
- 读档 → 期望 **恒可见** 一行：
  ```
  [DSP] 老档迁移[油嘴滑舌]：已移除旧 bug 误加的 dsp_silvertongue ×1（有旧授予铁证，读档）
  ```
- 再存档、再读档 → 不再删（幂等），开诊断能看到 `本档已迁移过，跳过`。

**不该动的档**：`startingPerks` 里有 `dsp_silvertongue` 但**没有**那个铁证键
（= 玩家自己选的 / 雄星壮志抽到的 / 重编程器装的）→ 读档**绝不能**删。

**失败不阻断读档**：把迁移项人为搞炸（例如临时在 `Run` 里 `throw`），读档应正常进游戏，
日志里只有一条 `老档迁移[油嘴滑舌]：失败（下次读档重试）`，且下次读档仍会重试。

### 4) 静态自测（不用进游戏）

```powershell
python tools\audit-diagnostics.py
python D:\psmod\_tools\audit-modscan-risks.py
```
两条都应 `OK` + 退出码 0。`audit-diagnostics.py` 已接进 `build.ps1` 当**门禁 5**，
实测能抓住「把某处门控改回裸 Debug.Log」这种回退。

---

## 五、已知留白 / 风险

| # | 风险 | 说明与处置 |
|---|---|---|
| 1 | **诊断默认关 → 老玩家日志突然变安静** | 设计意图。但玩家报 bug 时**必须引导他勾上诊断模式再复现**，否则我们又有可能「等不到日志」。建议工坊回复模板加一句：「模组设置里勾选『诊断模式』，复现一次，把 Player.log 发我」 |
| 2 | **分区名「诊断」是中文** | 非中文玩家在设置里看到中文小标题。不影响功能（复选框标签/说明是 12 语齐全的）。要彻底解决需改 ModConfig 支持 Func 分区名，属框架改动，本轮不做 |
| 3 | **迁移项判据依赖旧授予键** | 如果某个老档被旧 bug 误加过、但那个键后来被清掉了（例如玩家在旧版本里又触发过收回），该档不会被清。这是**故意保守**：宁可留下一个多余特质，也不误删合法特质。原始 power 见审计记录 |
| 4 | **迁移器在两处不再落 DoneKey** | 意味着「异常/未就绪」的档每次读档都会重试一次。有 try/catch 兜住，代价只是多一点日志。这比「永久跳过」安全 |
| 5 | **`RemoveAll` 绕过 `StartingPerk.RemovePerk`** | 我们自己倒序删 `PlayerStore.Instance.startingPerks`。行为等价于原版（原版也是从这张表删），额外覆盖重复项与脏档。**只在这个迁移项里用**，其它地方仍走原版 API |
| 6 | **酒精畅通诊断未收口** | `f6181b4` 的有意决定（连续 3 次玩家报「不生效」而拿不到日志）。有 `DiagPerKind=3` 限次。如果 owner 要求严格「关掉就一行都没有」，把它改回 `DiagSwitch.Log` 即可（一行） |
| 7 | **未部署、未发布** | 本分支只到「能构建、门禁全绿」。`mod\` / workshop `content\` / 游戏 `Mods\` 三处 DLL 哈希**故意不一致**（没跑 `-Deploy`）。发版前照旧走 `build.ps1 -Deploy` + 上传流程 |

---

## 六、改动文件清单

| 文件 | 改动 |
|---|---|
| `src/DiagSwitch.cs` | 横幅每档可见（`ResetAnnounce`）、`Version` 取值、分区名说明 |
| `src/Plugin.cs` | 读档调 `ResetAnnounce`；开门不复位（加注释说明） |
| `src/SaveMigrations.cs` | 三个幂等/健壮性修复（未就绪不落键、失败不落键、`RemoveAll` 全删）+ 可扩展模板注释 |
| `src/Diag.cs` | 心跳日志收口 |
| `src/Trait34.cs`（囤货居奇）`src/LockDiagnostics.cs` `src/WildFavorDiag.cs` `src/TrashDropDiag.cs` `src/HydroQuestion.cs` `src/AlcoholSmooth.cs` `src/BloodDonor.cs` `src/BloodDonorCommissary.cs` | 诊断日志收口（内容未改） |
| `mod/Localization/*.csv`（12 份） | +2 键 ×12（717 → 719） |
| `tools/add-diag-option-keys.py` | 新增：12 语文案落地脚本（幂等） |
| `tools/audit-diagnostics.py` | 新增：静态自测/门禁（4 组检查） |
| `build.ps1` | 新增门禁 5（调 `audit-diagnostics.py`） |
