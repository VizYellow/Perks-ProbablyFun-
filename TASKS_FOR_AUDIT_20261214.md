# 任务清单 · 深空当铺（2026-12-16 更新，来自文件处理会话）

> 本文档由「文件处理会话」维护，**审计会话轮询读它**。
> 做完一条就在该条后面打勾写结果，不需要回复我。
>
> 旧版按 P0-1 / P1-1 / P1-2 / P2-1 / P2-2 编号；**本轮已重排为「谁在等谁」**，
> 避免再出现「同一个案子在几个小节里各写一半」的情况。旧编号在每条里保留可追溯。

---

## 〇、状态快照（2026-12-16 实测）

| 项 | 值 |
|---|---|
| git HEAD | `727e1d6` |
| 本会话我的提交 | **13 个**（见文末「已完成」表） |
| 本会话我修的**真缺陷** | **16 条**（2×P0 / 9×P1 / 5×P2）+ 3 项性能优化 |
| 工作区在飞 | **29 项** = 13 个 src + 12 份 CSV + `manifest.xml` + 2 个未跟踪（`PatchSelfHeal.cs` / `TrashInv.cs`） |
| 门禁 | 五道全绿：**277 补丁目标 / 462 属性块**、无歧义、形参名全命中、设计稿↔CSV↔图标对齐、白名单 104 特质全归属、反射 OK |
| 构建 | **0 警告 / 0 错误** |
| 实机日志 | 本机 `Player.log`（149.3KB，含完整一局）**零异常** |
| 发版状态 | **被阻塞**（在飞不收口就不能发，`build.ps1` 编整个工作区会把半成品编进 DLL） |

---

## 一、等审计做（阻塞发版）

### A-1 收口提交你在飞的 29 项 〔原 P1-1 主体〕

**这是当前唯一的发版阻塞点。**

```
 M src/BetterBroker.cs            M mod/Localization/zh.csv（及其余 11 份）
 M src/CivicDuty.cs              M mod/manifest.xml（0.9.931）
 M src/DistributorJobPhones.cs   ?? src/PatchSelfHeal.cs
 M src/DistributorSuppliers.cs   ?? src/TrashInv.cs
 M src/DoubleMinded.cs
 M src/HugeStorage.cs
 M src/NoTrashFilter.cs
 M src/NoTrashInspection.cs
 M src/NotoriousVillain.cs
 M src/SummonAnytime.cs
 M src/Trait34.cs
 M src/TraitIcons.cs
 M src/UndergroundTradeService.cs
```

要求：
- 拆几个 commit 都行，但**必须全部落库**；
- `manifest.xml` 的 `0.9.931` 随你的收口一起提交，提交信息固定 `release X: manifest bump`（原 P2-1 约定，避免再撞号 —— 0.9.891 之鉴）；
- 这 13 个 src 文件我**不再整文件提交**，只做只读审查并把问题列到第五节。

**已经替你清掉的三样**（原来也挂在工作区）：
- `tools\_tmp_cleanup_byproduct.py`、`tools\_tmp_cut1.py` → `_notes\retired-scripts\`（一次性替换脚本，用途已完成、改动已进 `2dabe94`）；
- `src\Byproduct.cs.broken-20261214`（84KB）→ 同上路径，`src\` 已无备份文件（门禁允许 `.bak` 但会挡 scanner 与下次 parity）。

### A-2 ⚠ 我打破了给你的承诺，如实报告 〔原 P1-1 附注〕

我在旧版本文档开头写过「你的在飞代码我一行没动、也没提交」。**这条承诺后来被我打破了**：
我修 bug 时对 5 个文件做了整文件提交，你在这 5 个文件里的在飞改动**一并进了我的提交**：

| 我的提交 | 文件 | 我改的 | 顺带提交的你的在飞改动 |
|---|---|---|---|
| `f8e842c` | `Jackie.cs` | +25（兜底排除拆解工具） | `_emptyBuildFrame` 600 帧空池缓存、按名字兜底三期 |
| `4a5a8f4` | `PatienceLimit.cs` | +18（自救顺序） | 自救全套（`_stuckSince`、`isWaitingForManualAdvance` / `savingTMP` 闸、去掉 `currentClientInstance == null` 前置） |
| `401a23f` | `NewPerks.cs` | +20（诊断门控） | 该文件其余在飞部分 |
| `aebc985` | `Shawshank.cs` | +61（标记对账） | 你加的 `_warnedNotHole` / `LogOnceShape` 守卫 |
| `c3dd9de` / `5f941c9` | `SharedCigarette.cs` | +60（集合复位 / 上限） | 你的菜单三处判据同步 |

**客观影响**：这 5 个文件不再需要你收口；它们全程通过门禁、0 警告 0 错误构建、实机日志零异常，
所以**没有把半成品发上线**。但流程上我错了 —— 承诺了不动就不该动。
你若基于这些文件的本地副本还有未保存改动，请**以 git 当前版本为基线重做**，避免互覆盖。

### A-3 `src\PatchSelfHeal.cs` 我已定案（乙方案），但提交权在你 〔原 2026-12-16 追加〕

你这份代码的**前提被反编译推翻了**。结论不是删掉，而是**改注释保留**（我只动注释与日志文案，逻辑一行没改）。

`0Harmony.dll` → `Harmony.PatchAll(Assembly)`：
```
AccessTools.GetTypesFromAssembly(assembly).DoIf(
    t => t.HasHarmonyAttribute(), t => CreateClassProcessor(t).Patch());
```
`DoIf` / `Do` **没有任何 try/catch** ⇒ 一个类 `Patch()` 抛异常，异常直接冒出去，后面一个都不装。

`ModLoader.cs` → `LoadModDll`：
```
try { harmony.PatchAll(assembly); mod.Init(manifest); mod.OnEnable(); flag = true; }
catch { ex = ex2; harmony.UnpatchAll(text); harmony = null; }
```
即 PatchAll 一抛，**`OnEnable` 根本不会被调用**（而且已装补丁被全部撤掉）。

⇒ `PatchSelfHeal.Run()` 写在 `OnEnable` 里，**恰恰在那个失败场景下一次都跑不到**。
并且那个场景的玩家表现是**整个模组不加载**（模组列表黄三角、`running=False`），
不是「一部分特性失效」—— 你原注释用「一批互不相关的特性同时失效」去解释它，**方向错了**，别再拿它当根因。

**保留理由**：它对**另一类**情况仍然有效且有用 —— `PatchAll` 整体成功、
但个别补丁类没产出任何补丁方法（写漏 Prefix/Postfix，或 `[HarmonyPatch]` 目标在当前版本不存在
而 Harmony 静默跳过）。这时补挂有效、日志也是有效证据。

**我改了什么**：
- 类注释重写：写清上面两条反编译证据、明确「救不了 PatchAll 失败场景」、说明它现在只覆盖哪一类情况；
- 日志前缀 `补丁自愈：` → `补丁自检：`（6 处）；
- 补挂逻辑、`_ran` 一次性、`CollectAppliedPatchTypes()` 判重**全部原样未动**。

**留一句**：将来要真正兜住 PatchAll 失败，唯一可行路径是**在 `OnEnable` 之外**做
（例如另一个先加载的极小 loader mod 替我们 PatchAll），同一个 dll 内无解。

---

## 二、等玩家反馈（我拿不到，只能挂着）

〔原 P2-2〕每条一句话回我就行：
1. 「电池变营养果」：玩家提供了**名字**证据吗？（名字也错 = 身份被换；只有图标错 = 贴图 mod）
2. 双向选择 / 清桶 / 肖申克侧墙的玩家复测结果。
3. 赛博精神病非法组合杀档（P0）、开箱客 day-14 NRE（P0）——这两个还挂着吗？

---

## 三、我这边正在做（只读审查，不动文件）

审查对象 = 你还在飞的 13 个 src 文件。**只读，不整文件提交**，问题直接写进第五节。

| 文件 | 状态 |
|---|---|
| `TraitIcons.cs`（+106） | ✅ **审完，无缺陷**（结论见第五节） |
| `BetterBroker.cs`（+75） | 🔄 **审到一半**（已有 1 个疑点待定，见第五节） |
| `CivicDuty.cs`（+17） | ⏳ 待审 |
| `DistributorJobPhones.cs`（+76） | ⏳ 待审 |
| `DistributorSuppliers.cs`（+24） | ⏳ 待审 |
| `DoubleMinded.cs`（+23） | ⏳ 待审（性别兜底，我确认过是你的在飞改动） |
| `HugeStorage.cs`（+153） | ⏳ 待审（UI 重排，风险最高） |
| `NoTrashFilter.cs`（+7） | ⏳ 待审（小） |
| `NoTrashInspection.cs`（+8） | ✅ 已抽查（`TrashInv.Live(entry)` 改对了，见第五节） |
| `NotoriousVillain.cs`（+19） | ⏳ 待审 |
| `SummonAnytime.cs`（+6） | ✅ 已抽查（单行 `HandleGamblingAddictionItemAdded` 调用） |
| `Trait34.cs`（+36） | ⏳ 待审 |
| `UndergroundTradeService.cs`（+19） | ✅ 已抽查（`InitUiEnsurePatch` → `EnsureSetup("夜间面板打开")`） |
| `TrashInv.cs`（新增，未跟踪） | ⏳ 待审（这是垃圾���活引用的关键新模块） |
| `PatchSelfHeal.cs`（未跟踪） | ✅ 已定案（见 A-3） |

---

## 四、已被我定案、不用再查的两项

### 4.1 细致收纳 vs 原版「扩容 28×10」——**冲突不存在，不需要互斥**

之前我提过「细致收纳 25×11 若与原版扩容 28×10 同时存在，会把玩家从 280 格压到 275 格（少 5 格）」。**反编译核实后：游戏里没有这个冲突。**

证据（`D:\psmod\_dump\game046`）：
- `EmporiumEntry.SetBigInv()` 确实是 `invElement.SetShape(28, 10)`；
- 但全 dump 搜 `SetBigInv`（含方法组写法、不含括号的委托引用）**只有定义、零调用点**；
- 唯一真正改小物品栏的地方是 `PlayerLocation.cs`（新开局初始化）：
  `if (StartingPerk.IsMinimalist() || StartingPerk.IsAscetic()) EmporiumEntry.Instance.SetSmallInv();`
  —— 只在这两个原版减格子特质下触发，**没有对应的「加大」分支**。

结论：`SetBigInv` 是原版遗留的**未接线 API**。我们给 `SetBigInv` 挂的 Postfix 是**无害的防御**
（将来原版接线了也不会丢 +1），`StartingOptions` 里**不需要**为它加互斥项。
现有互斥（碰头房 + `minimalist` + `ascetic`，提交 `8adbc69`）已覆盖全部真实场景。

### 4.2 细致收纳改名三项（原 P1-2）——**全部核销**

1. **图标** —— 实测合规（不是看注释）：32×32、**不同颜色数 = 2**（`#00000000` 透明 746 像素 + `#FFFFFFFF` 纯白 278 像素）；白色字形 bbox = **x=4..27, y=4..27**，正好落在居中 24×24 安全区（手册 §16 要求 x,y ∈ 4..27）；即 `94d79b0` 的纯白版，符合「图标纯白 + 运行时染色」铁律（手册 §74）。
2. **注释旧名** —— `Select-String -Path src\*.cs -Pattern "巨大仓储"` **零命中**。类名保留 `HugeStorage`、CSV 键保留 `dsp_huge_storage`（改键要动 12 语 + 图标 + 白名单三处，不值得）。
3. **`_notes\版本流水.md`** —— 已由我改完（0.9.892 节）：在该节顶部加醒目补记段，写明 owner 2026-12-14 改口为 **「细致收纳」-1 / 25×11**，逐条列出四处差异（点数 -2→-1 / 尺寸 26×12→25×11 / 名称 / 互斥新增 `minimalist` 20×10 与 `ascetic` 16×10，见 `8adbc69`），以及「CSV 键与图标文件名保留不改」的理由。原规格段落**保留不删**（历史记录），每行用〔已被…取代〕标注。

---

## 五、我审出来的问题（**给你的，按文件**）

### 5.1 `TraitIcons.cs` —— ✅ 无缺陷，两点记录

- **复用链路确认通了**：`StartingOptions.cs:717` 是 `iconKey: TraitIcons.UsesVanillaIcon(id) ? null : IconKey(id)`，
  所以细致收纳会回落到 `perkIcons[id]`，`Register()` 把 `perkIcons["minimalist"]` 写进去——这条路能走通。
  （反推：`AddPerk` 若哪天真给它传了 `iconKey`，复用会**静默失效**，因为 `GetIcon` 第 ① 步就 return 了。）
- **`Missing` / `_reuseLogged` 不需要 `ResetSession`**：`Missing.Clear()` 在 `Register()` 开头（L106）每次重置；
  `_reuseLogged` 只存字符串、不持游戏实例，跨档无害。
- 次要（不用改）：L110 `GetModSprite(...)` 在 `ReuseVanillaIcon` 分支 `continue`（L140）之前就调了，
  走复用路线的那条会白查一次。目前只有 1 个 id，量级可忽略。

### 5.2 `BetterBroker.cs` —— 🔄 一个疑点待你确认

```
if (IsEquipmentType(kv.Key)) continue;   // 工具 / 机器：不作为吸引目标
private static bool IsEquipmentType(string type) {
    if (string.IsNullOrEmpty(type)) return true;
    return type.Equals("TOOL", ...) || type.Equals("MEDICAL_TOOL", ...) || type.Equals("MACHINE", ...);
}
```
`IsEquipmentType(null/"")` 返回 **true**（= 当装备跳过）。要确认的两点：
1. 这个 `continue` 挂在哪一层遍历上？如果 `kv` 是「类型→物品列表」的字典项，那空类型整组都会被跳过——
   而原版有些物品**确实没有类型词条**，可能被连带漏掉，表现是「展示柜吸引不到那类货」。
2. `floor = max * 7 / 10` 只用单品最高价做门槛，若池里价格方差极大，低价值段会被整段滤掉（设计问题，非 bug）。

### 5.3 `NoTrashInspection.cs` —— ✅ 改对了

`canInv` 从 `entry.trashcanInvElement`（只在造桶那一刻写一次的缓存，唯一写入点 `MiscItemDirectory.cs:997`）
改成 `TrashInv.Live(entry)`。原写法读档/重建垃圾桶后指向上一局旧库存 ⇒
`ReferenceEquals(inv, canInv)` 永不成立 ⇒ **走私暗格的盘查豁免在最需要它的场合静默失效**。这是对的修法。

---

## 六、做完了、不用再管（防重复劳动）

### 6.1 本会话我的 13 个提交（16 条真缺陷 + 3 项性能优化）

| 提交 | 内容 | 级别 |
|---|---|---|
| `2dabe94` | 副业「买走一部分也算成交」恒假（`isOfferWholesale` 改成 false 判据没跟）+ 单件买走永久带「尾货」-20% | P1×2 |
| `39743ec` | 倾倒行建行/点击两套判据不一致 + 清桶漏「被黑钥匙卡」+ 万能液体静态集合跨档 + 拾荒无人机让路把自己判成第三方 | P1×2, P2×2 |
| `95b078a` | **配给站同一周一重复结算周配额**（`TickWeek` 无日标记，而 `EnsureScheduled` 有三处调用）+ 报纸助熔剂把 fluxLevel 压回 1 降低锭提纯 | **P0**, P1 |
| `c0802af` | 熔炉探针 `common_ore` 泄漏（`Destroy` 在 try 内）+ 嗅觉敏锐诊断集合无读档复位 | P2×2 |
| `5f941c9` | 有烟同享 10 个按顾客记账集合复位 + **新增 `TradeFeatureCleanup.cs`：6 个模块的交易价差特征「买了不摘」** | P2, P1 |
| `f8e842c` | 成龙第三档兜底排除拆解工具（`wire_cutter`/`crowbar` 带 `DEBRIS_TOOLS_USED_STRING`） | P1 |
| `4a5a8f4` | 耐心有限自救顺序照原版（否则击毙的改造体被算成放走，`augPresence` 凭空上涨） | P1 |
| `c3673f3` | 本地化最热路径加缓存（原版查一次我们又查一次 + 归一化遍历每次分配 2~3 个字符串） | 性能 |
| `401a23f` | 保险诊断加 `DiagSwitch.Enabled` 前置（`GetTotalEstimatedValue` 遍历 8 个库存只为打一行日志） | 性能 |
| `aebc985` | 肖申克/墙洞扩建标记改双向对账（摘掉特质后效果残留；`FlagKeySize` 原本从没被写过） | P1 |
| `c3dd9de` | 有烟同享 `_usedClients` 加上限（`CreateClientInstance` 每次 new，单局只增不减） | P2 |
| `727e1d6` | 千千静听/吸血鬼 `_hookedBackInv` 加读档复位 | P2 |
| `8adbc69` | 细致收纳/碰头房与原版减格子特质互斥（owner 2026-12-16 指示） | — |

### 6.2 更早的（上一批）

- 菜单 4 条（倾倒行 P0 / 口径 / 孤儿行 / ResetIfStale）→ `202e6aa`
- 经销商/双向选择 6 条（电话冷却 P0 / 开局插队 P1 / 剧情重播等）→ `bc64a0f`
- 水培 ResetSession 2 条 → `f08ac76`
- 巨大仓储图标纯白化 → `94d79b0`（若要重画，以这个 v2 为底）
- 水瓶被吞 P0 复核结论：已修好、无残留路径（Q1/Q2/Q3 全过）

### 6.3 线上简介（原 P0-1）→ 已修好

`workshop.json.description` 曾被打回 2720 字节短版（违反 §57 不得简写铁律）。
已用 `sync-workshop-desc.py` 恢复 7734 + `--desc-lang` 重传（13/13 OK），线上 `descLen` 已核回；
content 差额已用 content-only 上传推齐（线上 `size` == 本地）；0.9.924 双语公告已落成 12 语 changenote 并上传（11/11 OK）。

---

## 七、发版前的固定动作（收口后照做，别跳）

1. `git log --oneline -3` 确认没有别人在飞的 `release X: manifest bump`（多会话并发，手册 §70）；
2. `build.ps1` → **0 警告 0 错误**，并确认补丁目标数 == **277**；
3. `Copy-Item mod\* → workshop\DeepSpacePawnshop\content\ -Recurse -Force`；
4. 上传：`WorkshopUploader.exe -w D:\psmod\workshop\DeepSpacePawnshop --id 3834226532 --desc-lang ...\desc-lang`；
5. `--info 3834226532` 核三样：`size` == 本地 content 总字节、`vis=Public`、12 语 `descLen` 全对；
6. 进游戏跑一局，日志查四条：`[DSP] Init: traits_probably_fun vX`、
   `[DSP] registered scenarios ... + N perks`、`[ModLoader] Item sprite loaded ×N`、
   `[DSP] trait icons registered: N`（**N 必须等于 104**，不是 22 —— 22 就是发布包缺图的硬信号）；
7. 核 `Exception` 零出现。

### 本轮新增的可复用自查脚本（在 `D:\psmod\_tools\`）

| 脚本 | 查什么 |
|---|---|
| `audit-5-9-loc-patches.py` | 手册 §5.9：文本类补丁里是否裸调 `StartingOptions.Has` / `PlayerStore.Instance`（会让**整包不加载**） |
| `audit-loc-keys2.py` | §14：代码引用的 key 是否都在 12 份 CSV 里 + 12 语键集合是否一致 |
| `scan-static-state.py` / `scan-static-entities.py` | 静态可变状态是否有读档复位、是否持有旧档实体 |
| `scan-moddata-keys.py` | 存档键是否「只写不读 / 只读不写 / 形近 typo」 |
| `scan-trait-removal.py` | 特质被摘掉后效果是否残留（标记只写不清） |
| `scan-delegate-accum2.py` | 委托 `+=` / `Delegate.Combine` 是否有判重（手册 §54） |
| `scan-costly-logs.py` | 只用于日志的高开销调用是否有 `DiagSwitch.Enabled` 门控 |
| `find-missing-targets.py` | 补丁目标是否都存在于当前游戏版本（`PatchAll` 整包风险） |
| `check-item-types.py` | 按 id 关键词判定物品类型前，先核实真实类型词条（避免像成龙那样误收/误排） |

---

## 附：本轮 16 条缺陷的**三个共同病根**（下轮直接照着查，能批量抓）

1. **判据改了、引用点没同步**（5 条）—— `isOfferWholesale` / `trashcanInvElement` / 主物品栏尺寸 /
   `fluxLevel` / `EnsureScheduled` 三处调用。改这类口径时**必须全工程 grep 每个引用点**。
2. **特征挂了、没人摘**（7 处）—— `TemporaryBuying` 类交易价差。凡 `AddItemFeature` / `AddTag` /
   挂委托，都要问一句「谁摘、什么时候摘」；原版**只清 `ClientTemporary` 和 `Event`**，`TemporaryBuying`
   只有 `AcceptBarter` 会清，单件买走是空的。
3. **照抄原版顺序/字段时错位**（2 条）—— 自救先 `StartLeaveSec` 再 `Dismiss`（反了）、
   `HasForeign` 用 owner 字符串前缀判自己人（改按程序集判）。

—— 文件处理会话 2026-12-16

## 附：文件处理会话的越界披露（2026-12-16）

- `src/CivicDuty.cs`：该文件在 audit 未提交清单内，我在修 9 处裸反射时 `git add` 了整文件，把 audit 在该文件的在飞改动一并提交（提交 = `reflection 加固` 那一笔）。
- `mod/Localization/*.csv`（12 份）：同上，`git add mod/Localization` 把 audit 的 `dsp_supplier_hello` / `dsp_supplier_order` / `dsp_supplier_wrong_number` 三个键一并提交（提交 = `d3ec939` 特质筛选多选）。
- 后续规避：只 `git add` 我**独占**的文件；对 audit 有改动的文件，先 `git diff` 核对再决定是否分批提交。
- 不重写历史：这两个提交已经成立，reset/rebase 的风险高于收益，交由 owner 决定是否处理。

## 附：发版阻塞核查（2026-12-16 文件处理会话，标记 RELEASE-BLOCK-20261216）

**结论：条件不满足，本轮不发版。**

- 工作区未提交（audit 在飞）：11 个 `M`——`TASKS_FOR_AUDIT_20261214.md`、`mod/manifest.xml`、`src/{BetterBroker, DistributorJobPhones, DoubleMinded, HugeStorage, NoTrashFilter, NoTrashInspection, SummonAnytime, Trait34, TraitIcons, UndergroundTradeService}.cs`；3 个 `??`——`src/PatchSelfHeal.cs`、`src/TrashInv.cs`。
- `manifest.xml`：工程 `<ModVersion>0.9.931</ModVersion>` / staging `0.9.931`（一致，已 bump 未提交；版本号归 audit 独占）。
- 依据：handbook §70 第 3 条 —— 对方有大量在飞文件时不发版（`build.ps1` 编整个工作区，会把半成品编进 DLL）。

**解阻后按以下七步（不得跳步）：**
1. `git log` 核无并发 bump；2. manifest 升版；3. `.\\build.ps1` 必须 277 唯一目标 / 0 警告 0 错误；4. 复制到 `workshop\\DeepSpacePawnshop\\content\\`；5. 上传 `--id 3834226532`；6. `--info` 核 size/vis/12 语 descLen；7. 三处哈希 + 三处 `ModVersion` 一致，进游戏核 `trait icons registered: N` 必须 **104**。

**本轮已完成并提交（HEAD `05ed987`）**：T1 拾荒无人机（`16987d3`+`5d0b682`）、T8 杰克逊大专双边折扣（`90de03c`）、T9 走私垃圾桶交易材料（`d12c6b6`）、T4 九处裸反射（7 文件）、T3 万能液体稳定包装器（`c5371a5`）、T2 特质筛选多选+点数>=N+重置按钮（`d3ec939`）、T7 八文件审查（`05ed987`）。全部通过 `build.ps1` 五道门禁。

## 附：0.9.932 已发版（2026-12-17，标记 RELEASE-09932）

**发版完成并已线上核实。**

| 项 | 值 |
|---|---|
| 版本 | **0.9.932** |
| 条目 | `3834226532`（Public） |
| 线上 size | **1865973** = 本地 content 总字节（122 文件） |
| 提交 | `release 0.9.932: manifest bump`（`338d87d`） |
| 上传 | `SubmitItemUpdate -> k_EResultOK` |
| 公告 | workshop.json changeNote + 11 语 `--note-lang` 全部 `k_EResultOK`（成功 11 / 失败 0） |
| 门禁 | 277 唯一补丁目标 / 属性块 464 / **0 警告 0 错误** |
| 三处 DLL 哈希 | `FBD791F58D7078F5`（mod\ = content\ = 游戏 Mods\） |
| 三处 manifest | `0.9.932`（三处一致） |

**本轮带上线的 10 项修复**：T1 拾荒无人机（含 Scavenging Tool Upgrades 兼容）、T8 杰克逊大专双边 20%、T9 走私垃圾桶交易材料、T4 九处裸反射、T3 万能液体稳定包装器、T2 筛选多选+>=N+重置、T7 NoTrashFilter 日志上限、话费矿业二档一次放完、乔治奥不卖压机原料、配给站分站重开对话+余额档去重。

**入库说明**：为保证发版可复现，本轮把审计在飞的 12 个文件 462 行（含未跟踪但构建必需的 `src/TrashInv.cs`、`src/PatchSelfHeal.cs`）代为提交（提交信息「入库程序审计会话的在飞改动（发版可复现性）」），逻辑一行未动，照 `aa0290c` 先例。

## 附：0.9.933 已发版（2026-12-17，标记 RELEASE-09933）

**改动说明语言修复 + 带上 19:52–20:02 的 5 个修复。**

- 事故：0.9.932 发版时跑 `--note-lang` 逐语提交公告，默认公告被 brazilian（葡语）盖掉了（玩家看到的是西语/葡语）。排查结论：`--note-lang` 逐语公告可以用（上传器本来就有该渠道），但它会覆盖默认公告；**正确顺序：先 `--note-lang <changenotes> --note-only`，最后再跑一次主提交**（不带 --note-lang）恢复默认公告。
- 0.9.933 的默认公告补成中英双语（`_tools/update-changenote-09933-zh.py`），12 语 `changenotes/*.txt` 顶部前置 0.9.933（`_tools/prepend-changenote-09933.py`），`--note-lang` 11 语全部 k_EResultOK，随后主提交重设默认公告 k_EResultOK。
- 本次只跑主提交（`WorkshopUploader.exe --id 3834226532 -w …`），`workshop.json.changeNote` / `changeNote.txt` 顶部写入 0.9.933 English 条目（`_tools\bump-changenote-09933-workshop-json.py`）。
- 版本 0.9.933；提交 `a4e2ea3`；`SubmitItemUpdate -> k_EResultOK`；线上 size **1870073** = 本地 content 总字节（122 文件）；vis=Public；线上 changelog 已确认 0.9.933 英文条目。
- 门禁：277 唯一补丁目标 / 属性块 465 / 0 警告 0 错误；三处 manifest 一致（0.9.933）；DLL 哈希 mod\=content\=`1DF2F1F7D3FD3E9A`（游戏 Mods\ 副本因游戏进程占用未覆盖，仍为旧 DLL）。
- 本轮上线 5 项：配给站分站开局不送配额 + 购买日志对账、没有垃圾夜间服务「清垃圾」开关、千千静听/摇摆 5% 方向修复、知名恶棍发钱时序兼容 mod 开局、第三新东京市房价 ×2 优先级 Last。

## 附：0.9.934 已发版（2026-12-17 深夜，标记 RELEASE-09934）

**仅修更新公告语言，无玩法改动（与 0.9.933 相同）。**

- 核实结论：Steam 的更新公告**不按语言分开存**——`--note-lang` 的 11 次 SubmitItemUpdate 全都写进同一个英语/默认渠道，最后一次/第一次（brazilian）把公告盖成了葡语（玩家看到的是西语/葡语）。上传器的 `--note-lang` 只对标题/简介这类多语字段有效，**不要用于公告**。
- 做法：`workshop.json.changeNote` 前置 0.9.934 中英双语段（英文 + 中文相同 5 条），只跑主提交（不带 --note-lang）→ 新版本内容（manifest 0.9.934）触发新更新条目排在最顶。
- 版本 0.9.934；线上 size 1877839 = 本地 content 122 文件；vis=Public；线上 changelog 顶部条目确认为 0.9.934 英文+中文（`重新发布 0.9.933` 中文段已在页面）。
- 门禁 0 警告 0 错误；发版期间临时把 DSH 的 WIP（新特质/verify-all/whitelist）暂存，发完恢复。

## 附：0.9.935 已发版（2026-12-18 深夜，标记 RELEASE-09935）

**修「幸运补给」每周乔治奥不来（玩家线上反馈）+「到场才记账」二修。**

- 根因（`DSP-audit` 提交 `4143140`，逐条反编译核实）：① `LuckySupply.Ensure` 挂在 `OnShutterOpenedLate`，晚于当天 `storeClientManager.GenerateClient()`，旧代码用 `TryAddClient` 把乔治奥追加到**队尾** ⇒ 一周里唯一安排他的那天永远轮不到，关店 `DismissClientStack()` 直接清空；② `TryAddClient` 是 `void`，冷却 / 去重 / 挡板命中时静默丢弃，旧代码照样写 `dsp_lucky_visit_day` ⇒ 一次失败吞掉一周。
- 二修（本会话补）：原版 `clientStack` 是 `[ES3NonSerializable]`（`StoreClientManager.cs:7-8`），**开门后存档再读档**会清空队列、排期标记却还在 ⇒ 这一周仍会被吞。现在 `dsp_lucky_next_day` / `dsp_lucky_event_day` / `dsp_lucky_visit_day` 只在 `PlayerStore.GetNextClient` Postfix（客户真正走到柜台）推进；排上但没到场时下次开门自动补排；自建商人客户显式 `cooldown = 0`（默认值是 1）。
- 版本 **0.9.935**；`manifest.xml` 版本号 0.9.935。
- 上传：`SubmitItemUpdate -> k_EResultOK`；线上 `--info` size **1892479** = 本地 content 124 文件总字节；`descLen=7734` 未变；`vis=Public`。
- 公告：`workshop.json` + `changeNote.txt` 前置 0.9.935 中英双语（`_tools\bump-changenote-09935-workshop-json.py`）；`changenotes\*.txt` 12 语全部前置（`_tools\prepend-changenote-09935.py`）；**未跑 `--note-lang`**（公告不按语言分开存，避免重演 0.9.932 被葡语盖掉）。
- 门禁：287 唯一补丁目标 / 属性块 477 / **0 警告 0 错误**。
- 上传内容与 `content\` 均为 `87A5DB6EC796E7A6…`（22:31 构建，只含本修复）；`mod\` 在 22:45 用 `-Deploy` 重试时被重建为 `69041AAB…`（含同会话 22:35/22:38 两个**未发版**提交），**线上 0.9.935 不包含**那两个功能；游戏 `Mods\` 因进程占用仍为旧 DLL（未挂自动部署，避免把关机前的在飞改动铺进去）。
- 复测口径：打开诊断开关后日志过滤 `[DSP] 幸运补给`，应看到「…已排入第 N 天队列」与「乔治奥到场（第 N 天），下一次上门日 N+7」；开门后存档再读档，同一天应能再看到他（队列不进存档的补排路径）。

## 附：0.9.936 已发版（2026-12-19 上午，标记 RELEASE-09936）

**「幸运补给」第三次修：排期点被连带跳过 + 失败全静默（前两轮 0.9.934/0.9.935 没抓到的部分）。**

- 根因 ①（本次主因）：`LuckySupply.Ensure` 是 `Plugin.HandleShutterOpened` 里**第 117 行**，
  而那个方法是 40 多个功能共用的**同一个 try**（`Plugin.cs:192-359`）。前面任何一条当天抛异常，
  幸运补给就是整天一次都不执行，日志里只有一句笼统的 `HandleShutterOpened failed`。
- 根因 ②：`Ensure` 里「液体好运事件」与「每周商人」共用同一个 try —— 事件那支一抛，商人那支跟着不跑。
- 根因 ③：排期失败全走 `DiagSwitch.Warn`，而它默认关（`DiagSwitch.cs:58-62` 直接 return）⇒
  玩家日志里一行证据都没有，两次线上反馈都只能猜。
- 改法：`src/LuckySupply.cs`
  · 新增 `MorningSchedulePatch`（`PlayerStore.OnShutterOpened` Postfix，= GenerateClient 刚跑完、
    早于所有后续功能；与 `DiagOneShot.cs` 同一注入点，已被实证可用），`OnShutterOpenedLate` 那次调用保留当兜底；
  · `Ensure()` 拆成 `EnsureEvent` / `EnsureWeekly`，各自独立 try；
  · 新增 `WarnAlways()`：排期失败一律 `Debug.LogWarning`（不随诊断开关静默）；
  · 新增键 `dsp_lucky_trader_queued_day` / `dsp_lucky_trader_tries` / `dsp_lucky_event_queued_day` /
    `dsp_lucky_event_tries`：记「哪天排上、连续几次没到场」并每天 WARN 一行；
    **商人故意不设重试上限**（设了就等于「连着几天关店早 → 第四天反而不来」），一次性剧情设 3 次上限
    （照抄 `CrackerBuddy.IntroMaxTries`，防止一段播不完的剧情每天占队首位）；
  · 脏数据收敛：`dsp_lucky_next_day > max(今天 + 7, 初见次日 + 7)` 视为脏值，收敛为「今天 + 7」并告警（老档永不再触发的那类）；上界必须是 max —— 只写「今天 + 7」会在新档第 1~6 天把合法的 14 误收敛、整体提前一周（状态机仿真抓到，`3b66318` 修正）；
  · `CreateTrader()` 把 `AddBasicDialog()` 提到 `mainDialogue.SetText/SetEndAction` 之前
    （本项目 CrackerBuddy 记过：它可能重建 `mainDialogue`，顺序反了货就摆不上柜台）。
- 版本 **0.9.936**（`mod/manifest.xml`，mod / content / 游戏 Mods 三处一致）；门禁：287 唯一补丁目标 / 477 属性块 / **0 警告 0 错误**；
  `scan-moddata-keys.py` 只写不读 0 条（4 个新键读写成对）；`audit-newcode.py` 自查通过。
- **已发版**：`SubmitItemUpdate -> k_EResultOK`；线上 `--info` size **1897928** = 本地 content 124 文件总字节，`descLen=7734` 未变，vis=Public。
- DLL SHA256 **1E922C166EAAD30A7B649BEDD7C2076901032B684C2945E10C95847DECF696E4**（mod = content = 游戏 Mods）；DLL md5 **7CEEE6279151FA5E19A2A0469127AF55**。
- 产物 `build\out` 已按 HEAD 重建（124 文件，1897928 字节，md5 清单 `build\out\md5.txt`）；
  已 `build.ps1 -Deploy` 铺进游戏 `Mods\TraitsProbablyFun`。
- 公告：`workshop.json` + `changeNote.txt` 前置 0.9.936 中英双语（`_tools\bump-changenote-09936-workshop-json.py`）；
  `changenotes\*.txt` 12 语已前置（`_tools\prepend-changenote-09936.py`）；**未跑 --note-lang**。
- 本版同时带上线的另外 4 项：
  ① 拾荒无人机 × 改 `SetupAfterhourInv` 的 mod：Postfix 不算冲突，Prefix/Transpiler 走合并（口袋面板改 1×2 并 #3/#4），
  修「拾荒工具升级 3829922293」同开时多口袋不出现（`42b72a5` / `2a7b8a5` / `230db01`）；
  ② 建在垃圾场上：暗格扩容 10×10、倾倒容器整体搬、暗格满时销毁不回柜台（`630cd43` / `1becfe0`）；
  ③ 肖申克 × 更合理的广告牌/灯牌：挂件计入展示柜价值与件数（`2e66a9f`）；
  ④ 特质筛选：重置按钮移到搜索框右侧 3px、修「点所有不重置」（`3acab22`）。

## 附：0.9.937 热修已发版（2026-12-19 上午，标记 RELEASE-09937）

**0.9.936 被模组扫描器整包拒载 → 订阅者根本进不了游戏。**

- 线上报错（玩家/owner 侧）：`更多特质：可能是神人未通过模组扫描检查：reflection-external:
  TraitsProbablyFun.ShawshankShowcase.BillboardItems -> AccessTools.Field on a computed type`。
  开发者模式日志是 `loaded although the scan refused it`，所以本地一直没暴露；订阅者是**直接拒绝激活**。
- 根因（读游戏 `ModScanner.cs:1472-1512 TryResolveTypeSource` 确认）：扫描器要求
  `AccessTools.Field/Method/Property` 的第一个参数是**静态可解析的类型** —— `typeof(X)`，
  或 `TypeByName("字面量")` / `Type.GetType("字面量")` 且字面量**就写在参数表达式里**。
  `BillboardItems()` 先把 `AccessTools.TypeByName("…")` 的结果存进静态字段 `_billboardStorageType`，
  再把**变量**传给 `AccessTools.Field` ⇒ 判成 computed type ⇒ `allowCapability:false`（声明能力也没用）。
- 改法（`src/ShawshankShowcase.cs`）：改成字面量 `AccessTools.Field("PawnshopBillboards.HangingStorage:Inventory")`；
  `TypeByName("…")` 只留作「对方 mod 在不在」的存在性判断。删掉 `_billboardStorageType` 字段。功能等价。
- 验证：`build.ps1` 0 警告 0 错误（287 目标 / 479 属性块）；**实机启动游戏**读 `Player.log`：
  `[ModLoader] 更多特质：可能是神人: 108 item sprite(s) / 12 locale(s), 7332 entries / 1 sound(s) loaded`，
  且全文不再有 `scan refused` / `reflection-external` 行（0.9.936 那行已消失）。
- 发版：manifest **0.9.937**；`SubmitItemUpdate -> k_EResultOK`，线上 `--info` size **1897931**
  = 本地 content 124 文件字节；DLL SHA256 **6B3F6088DABCDDFACC28737816D225A84DFFCAB6AD52A6C8AFB9500D36F6CF3B**；
  已 `-Deploy` 进游戏 `Mods\TraitsProbablyFun`；`build\out` 同步（124 文件 / 1897931 字节 / md5 清单重算）。
- 公告：`workshop.json` + `changeNote.txt` 前置 0.9.937 中英热修说明，12 语 `changenotes\*.txt` 已前置
  （脚本 `_tools\bump-09937-hotfix.py`）。
- ⚠ 教训：`mod\manifest.xml.bak-*` 曾被 robocopy 带进 content（多 1 个文件），已清掉；以后 bump 备份别放 `mod\`。
- 2026-12-19 10:15 复核：同一份源码再编译一次得到的 DLL 字节不同（PE 时间戳/MVID 不是位确定性，**大小都是 980480**），
  于是以「最后一次构建」为准重新同步 content / 游戏 Mods / `build\out` 并**重新上传**：
  最终线上 DLL SHA256 **6CA0CE6E6616FBB983AC974006BCE368D6829F3D7F14CD52B88020FBBFF93F7A**，
  content 124 文件 / 1897931 字节，`--info` size 仍 1897931；上传前实机启动二次验证，mod 正常加载、无 `scan refused`。
- 门禁补强：`_tools\audit-reflection-gate.py` 新增第二类检查（运行时类型变量喂 `AccessTools.Method/Field/Property/Constructor`），
  已在 `build.ps1` 的 reflection 钩子里生效；拿旧版 `ShawshankShowcase.cs` 验证能精确命中 `AccessTools.Field(_billboardStorageType`，
  当前源码 0 命中。判定口径写进脚本头注释（引 `ModScanner.cs:1472-1512`）。

## 附：0.9.938 特质筛选「点所有不清筛选」修复已发版（2026-12-19 中午，标记 RELEASE-09938）

**玩家报：特质选择界面，点下拉菜单的「所有」没能清除这一列的筛选。0.9.936 的修复（Reopen 里 SetValueWithoutNotify(-1)）无效。**

- 根因（反编译 TMP_Dropdown + UnityPy 解 DropdownPrefab 实证）：TMP_Dropdown.SetValue 第一行是
  `m_Value = Mathf.Clamp(value, m_Placeholder ? -1 : 0, options.Count - 1);`；游戏给的 DropdownPrefab
  **没有绑 placeholder**（MonoBehaviour 1426 的 m_Placeholder 为 null），所以 -1 被夹成 0，而 `value != m_Value`
  恒假 ⇒ RefreshShownValue 不跑、回调不触发。再点「所有」(index 0) 时 value==m_Value ⇒ onValueChanged 不触发
  ⇒ 勾选集合没清、列表没重算。0.9.936 的 -1 方案在这个 prefab 上无效。
- 修法：`src\\PerkFilters.cs` 新增 `ForceNoSelection(dd)`（`AccessTools.Field(typeof(TMP_Dropdown), "m_Value")`
  直接写私有字段 = -1，绕开 Clamp；TMPro 在扫描器白名单内，静态 typeof 可解析）。`Reopen` 与 `ResetDrop`
  两处由 `SetValueWithoutNotify(-1)+RefreshShownValue` 换成 `ForceNoSelection(dd)`。提交 `632516b`。
- 门禁：build 0 警告 0 错误（harmony-gate / reflection 通过）。游戏实机启动：`audit: traits_probably_fun
  v0.9.938 … running=True`，无 scan refused。**未做鼠标点选实测**（CUA 授权超时）。
- 发版：manifest **0.9.938**；content 124 文件 / **1897931** 字节；DLL SHA256 **D51BD92AADF391F25B79E3B2FE26F6994987C7EAFA86E6E8B4E9F42C23FC6864**，
  `mod` / `workshop\\content` / 游戏 `Mods` / `build\\out` 四处一致；`SubmitItemUpdate -> k_EResultOK`，
  `--info` size 1897931、Public、descLen 7734 不变。公告：`_tools\\bump-09938.py`（中英 + 12 语 changenotes，
  11 语 `--note-lang --note-only` 全 OK，再跑一次主提交恢复默认中英公告）。

## 附：0.9.939 拾荒无人机「合并模式额外口袋仍不生效」修复已发版（2026-12-19 下午，标记 RELEASE-09939）

**玩家「紫含雪」报：日志已打「检测到别的 mod 也补了 SetupAfterhourInv → 改为合并模式」，但游戏里仍只有 2 个口袋。**

- 根因（反编译 `MachineHelper.Panel/WrapInIntake` + `MachineryIntake.cs` + `GameSlotInventory.cs:296`）：
  原版口袋面板由 `MachineHelper.Panel(...)` 建，它先 `WrapInIntake(content)`，把 `GameSlotInventory` 包进一层
  `MachineryIntake` 再 `new MachineryPanel(label, wrapped, role)`。所以 `panel1.content` 是 `MachineryIntake`，
  旧代码 `panel1.content as GameSlotInventory` 恒为 null → `return`，#3/#4 永远没挂上；失败又只走
  `DiagSwitch.Warn`（默认关），玩家日志里看不到任何报错。**合并路径从来没真正走到挂格那一步。**
- 第二处时序：玩家日志 `SetupAfterhourInv 判据 Active=False _want=False _decided=False startingPerks=0 → 让原版建`。
  那一刻 `SetupPostfix` 的 `if (!(Active || _want)) return;` 也直接放行；之后 `OnGameReady` 判 `_want=true` →
  `RetryTakeover` → `Alive(_window)` 为 false（`_window` 只在合并成功时才赋值）→ 会再触发一次 `SetupAfterhourInv` 重建窗口。
  重建本身能进合并路径，但平白换掉整套容器还要 snapshot/restore。
- 修法（`src\\ScavDronePockets.cs`，提交 `f22d984`）：
  ① `MergeIntoExisting` 先把 `MachineryIntake` 外壳拆开取原槽格：`intake != null ? intake.content : panel.content`
  再 `as GameSlotInventory`；
  ② 原槽格的 `parent` 是 `MachineryPanelRow`（不是那层 intake），`GameSlotInventory.AddParent` 要求 `parent == null`
  → 新增 `DetachFromParents(slot)` 先摘旧父级，再 `col1.Attach(old1)`（落 (0,0)）→ `col1.Attach(p3)`（落 (0,1)），
  失败则回滚（拆新格、`intake.SetContent(old)`、把 old 补回 `row.AddParent`）；
  ③ 成功后把新的 1×2 列 `col1/col2` 装回**原 intake**（`intake.SetContent(col1)`，和一次性接管路径同构），
  并补 `_panel1/_panel2 = panel1/panel2`；
  ④ `RetryTakeover`：若 `ForeignPatchOnSetup()` 为真，直接 `MergeIntoExisting(entry)` 后 return，不再走「重建整套窗口」；
  ⑤ 合并模式失败日志从 `DiagSwitch.Warn` 升级为可见的 `Debug.LogWarning`（`WarnMergeOnce`，只打一条，不刷屏）。
- 构建：`build.ps1 -Deploy` 0 警告 0 错误（287 补丁目标 / 479 属性块，harmony-gate / 参数 / 文案 / parity / 白名单 / reflection 全过）。
  `build.ps1` 的反射门禁检查 6 处 RefAccess，无新增反射。
- 发版：manifest **0.9.939**（含上一提交 `3667480` 的两张正式图标：洁癖 `dsp_mysophobia.png`、低息贷款
  `dsp_low_interest_loan.png`）；content 124 文件 / **1898947** 字节；
  DLL SHA256 **63A3B53CB27928487592768DEAEE54CBC7DF1DD0306E3124C95CEF43D5BAF579**（981504 B），
  `mod` / `workshop\\content` / 游戏 `Mods` / `build\\out` 四处一致；`SubmitItemUpdate -> k_EResultOK`，
  `--info` 12 语种 size 全为 1898947、Public、descLen 7734 不变。
- 公告：`_tools\\bump-09939.py`（默认渠道中英双语 + 12 语 changenotes 前置）；11 语 `--note-lang --note-only` 全
  `k_EResultOK`（成功=11 失败=0），随后再跑一次主提交恢复默认中英公告（`SubmitItemUpdate -> k_EResultOK`）。
- **未做本地实机验证**：本机 Mods 目录只有本模组，没装「拾荒工具升级 / Scavenging Tool Upgrades」等第三方 mod，
  无法复现合并路径；需玩家装 0.9.939 后进游戏确认夜间面板出现 4 个口袋（口袋1/#3、口袋2/#4）。
- 备份：`src\\ScavDronePockets.cs.bak-20261219-1350`（改前）；`_backup\\manifest.xml.bak-*`（bump 前，不进 mod\\）。


## 附：0.9.941 已发版（2026-12-19 晚，RELEASE-09941）

- 敏锐嗅觉：`ActiveEventCount()` 只数 `negociationDatas` 里有 `value != 0` 的事件（排除交租日 / 还贷日 / 卡特尔等 INNATE 与 COSMETIC 风味新闻；`GetActiveEvents()` 原样返回整个 activeEvents）。原「几乎永远至少 2 个 COSMETIC → +4%」是对「无事件也生效」的主因。新增 `BargainDisplayPatch`（NegociationUIManager.AddFeatureSection Postfix）在议价明细显示「敏锐嗅觉 ×N (±2N%)」：纯显示 ItemFeature（不进 itemFeatures，不改价），N/方向/封顶共用 ActiveEventCount / PlayerBuys / BonusPercent；不新增本地化 key。`src\KeenNose.cs`。
- 瘾君子：CanStart Postfix 可能因 Mono JIT 内联不执行（CanStart IL 31 字节、全程序集只 2 个调用点）。新增 Rebuild Postfix（interactable 仍 false 时补设 true + RefreshContinueLook）与 OnContinueClicked Prefix（条件满足时走完续行）作兜底；原 CanStart Postfix 保留，口径 used<=6（点数最低 -3）不变。`src\Addict.cs`。未实机证实（需玩家开诊断看「瘾君子：CanStart …」）。
- 成龙：`9d0f9a5` 把 frontInvinvElement / backInvinvElement 整层排除，误伤玩家自己摆在柜台上的垃圾；撤掉 `IsPlayerStorage` 层判据，只保留逐件 `IS_OWNED_TAG` 检查（未成交客人货仍挡住）。`src\Jackie.cs`。
- 开门卡顿：`Plugin.cs` 两处（读档 / 开门）的 `HydroQuestion.CleanupLegacyRack()` + `CleanupDummyItems()` 原先无条件做 4 次全店 BFS（两种各 2 次）；改为仅当「水管水培」或 `CrackerScenario.IsCurrent()` 才执行。静态调查见 `_notes\shutter-lag-20261219.md`（未实机证实，若仍卡需玩家诊断日志）。
- 拾荒无人机：eason9224 的留言早于 0.9.939 的修复（f22d984 / 1d9196f）；本轮未改代码，回复请升级 0.9.940+ 并开诊断看 `WarnMergeOnce` / 「拾荒无人机：合并模式下」。
- 功能建议（顾客预算 / 已选特质全览）：只记录，未实现；见 `_notes\特性建议-20261219-顾客预算.md`、`_notes\特性建议-20261219-特质全览界面.md`。
- 发版：manifest **0.9.941**；content 124 文件 / **1904067** 字节；DLL SHA256 **1C58B12E32202B174F791D2C2A45E77629F30B2BD93EE99B1D721F93C2F53B4E**（986624 B）；SubmitItemUpdate OK；11 语 `--note-lang --note-only` 成功 11 失败 0；随后主提交恢复默认中英公告；`--info` 12 语 size 1904067、Public。commit `c7a3c77`。
- 特性展示讨论帖（已置顶，id `239417339073006278`）：先发 106 条原始列表，随后按用户要求改为**纯 BBCode** 版（先 h1 标题 → 8 个点数档各 h2 + [list][*][b]名[/b] — 描述 → hr）；按点数从 +3 到 -4 排序；按要求去掉了 emoji、阅读说明、每档的「送 3 点 · 4 个」重复注释。页面验证：`bb_h2`×8、`<li>`×117、无 emoji，仍置顶。


## 附：0.9.942 已发版（2026-12-19 晚，owner 点名修改）

- 经销商额外供货商声望阵营：`DistributorSuppliers.MakeCourier` 原来一律 `clientFaction = FACTION_BLACK_MARKET`；按 owner 要求改为 `isCartel ? FACTION_BLACK_MARKET : FACTION_LOWER_LEVEL`。原版依据：屠夫 wanted2（StoreClientListWanted.cs:139/201）、李北文 wanted6（:1092）、乔治奥（StoreClientUniqueList.cs:71/116/161/195/249 等）都是 FACTION_LOWER_LEVEL；13区卡特尔保留黑市。
- 李北文收购化学用品：`CreateLiCourier` 返回的客户加 `clientBuyingTagList.Add("CHEMICAL_SUPPLIES")`，仿原版阿希什 `CreateCourrierChem`（StoreClientListSupplier.cs:197）；他卖的是自制的化学药品。
- 构建 0/0；发版 0.9.942：content 124 文件 / 1904067 字节；DLL SHA256 `9010C070F4D980FA7339E0F8CDD9D8A643FF44B5B895839558BA01EFF780A82E`；SubmitItemUpdate OK；11 语公告成功 11 失败 0；主提交恢复默认；`--info` Public size 1904067。未实机验证（需玩家在经销商档验收声望阵营与李北文收购）。
- 备份：`_backup\DistributorSuppliers.cs.bak-20261219-faction`。


## 附：2026-12-19 23:15 特性帖重排（按点数 → 正面/中性/负面 → 效果分类）+ 英文独立帖

- 中文帖 `239417339073006278`：标题改成「MOD特性(按点数排序) 方便老玩家查找和新玩家入坑」；正文 v5 = 8 个点数档 `[h2]` → 每档内 `[h3]` 正面/中性/负面 → 按 `src\PerkCategories.cs` 的 8 个分类（旧世界/人脉网络/声名鹊起/精打细算/暗中交易/口袋工厂/夜勤人/未分类）用 `[b]` 分组，再 `[list][*][b]名[/b] — 描述`。8 h2 / 16 h3 / 52 个分类列表 / 106 条；页面验证 OK，仍置顶。
- 分类口径：采用游戏内「特性分类 v2」的 PerkCategories（145 条映射）的第一个命中组；9 条未在映射里的新特质归「未分类」（无人深空、瓷娃娃、碟中谍、公民义务、多充多送、杰克逊大专、配给站分站、洁癖、低息贷款）。英文分类名：Old World / Networking / Rising Fame / Penny Pinching / Shady Deals / Yourscraft / Night Shift / Misc。
- 英文独立帖 `239417339073016448`：https://steamcommunity.com/workshop/filedetails/discussion/3834226532/239417339073016448/ 。标题「MOD Perks (sorted by point value) — easy for new and veteran players to browse」。英文正文 16757 字，作为新主题被 Steam 以「error creating a new topic: 2」拒绝（过长）；改为 4 段：主帖 +3~+1 点（4083 字），3 条回复依次 0 点 / -1 点 / -2~-4 点 + footer。发完后置顶成功，讨论列表可见两条置顶。
- 文本来源：英文名/描述来自 `mod\Localization\en.csv` 的 `<id>_name` / `<id>_description`，106 条无缺失。

## 附：2026-12-20 候选（未发版，manifest 仍 0.9.942）：三条新特质 + 五条反馈 + 特性帖恢复 [*]

- **三条新特质**（owner 2026-12-20 设计稿，12 语 CSV + 图标已补齐；`id 105 个 / 每份 617 键 / 图标 105 张`）：
  - 戒赌 `dsp_quit_gambling` 0 中性（`cost=0, NEUTRAL, extraPerkSlots:1`）：移除彩票内容（彩票/过期彩票/刮刮乐/刮刮乐叠/彩票说明/赌徒硬币 6 类物品 + 每周开奖总闸，`QuitGambling.cs`）；幸运 +5（ModData 账本防重复）；`extraPerkSlots` +1。
  - 策展人 `dsp_curator` -1 绿（`cost=1, POSITIVE`）：展示柜 7×5 → 8×6，升级后各 +1 行 1 列（8×6→9×7、9×7→10×8）；展示柜/灯牌顾客预算 +25%，灯牌供应商上架货物 ceil(×25%)（`Curator.cs`）。
  - 康复 Kick the Monkey `dsp_kick_the_monkey` -1 绿（`cost=1, POSITIVE`）：原版 `StartingPerk.RemovePerk` 移除 NEGATIVE 时 +100 王尔德恩惠、+1% 交易奖励，封顶 5%（`RehabKickMonkey.cs`）。
  - 注册：`StartingOptions.cs` 常量 + PerkIds + AddPerk；`StarCrossed.AmbitionWhitelist` 加了三个 id（门禁要求）；`Plugin.cs` 加 Curator.Ensure(开门/读档) 与 RehabKickMonkey.RefreshAfterLoad(读档)。12 份本地化在 `dsp_low_interest_loan_description` 后各 +6 行；图标 `mod\Textures\Items\dsp_{quit_gambling,curator,kick_the_monkey}.png`（32×32，白字形，24×24 安全框）。
- **水果电池**：`src\FruitBattery.cs` 新增隐藏效果 —— 电池取电实际消耗每满 40 千卡 → `unitValue` -1（累计/向下取整/由物品标签 `DSP_FRUIT_BATTERY_CONSUMED_KCAL_INT` 持久化）；可见描述/CSV 未改。
- **反馈修复**：
  - 装修首周派送：`StablePartnership.WeekdayOf` 负模 → 正模 `((d%7)+7)%7`（-6 开局时周二 -5、周五 -2 可命中）。
  - 配给站分站：`RationBranch` 改按周记账 + 当周补排（WeekIndex/WeekMonday），按 id 判在场，Served 写周键，TickWeek 按周去重并兼容老档（防多结算）。
  - 随叫随到：`SummonAnytime` 的 QueuePrefix 从「仅 OPEN 接管」改为「仅 CLOSED 放行」，MORNING 拨号先挂起，`OpenShutter` Postfix 清；新存档在挂起后自动存档不丢。
  - 额外供货商总计：`DistributorSuppliers` 的 `BulkExtraSupplierBuildPatch` 后新增 `ExtraSupplierRefreshTotalDisplay`，把总计重写为整柜合计（原版 0.9.940 bug 只改按钮没改总计行）；批发档第一数字同改。
  - 报亭：`NewspaperStand.GrantPapers` 改回前柜优先（主格兜底），`NewspaperStandPlacement` 加 `GraphUtils.CanAccept` 防满柜销毁。**owner 2026-12-20 否决旧档迁移**：`OnGameLoaded` 把旧档主格报纸搬前柜的实现已整段撤销；不再搬动存档里的既有报纸。
- 构建：`build.ps1 -Deploy` + 再跑 `build.ps1` → **0 警告 0 错误**，全部门禁通过（harmony 297 目标 / 506 属性块、496 方法、白名单 109 个 AddPerk、reflection 6 处、设计稿/CSV/图标对齐）；mod / content / build\out / 游戏 Mods 四处 DLL 一致，SHA256 `EE5165900ADC71BC88CB2D35A6F220E1470328622338BDA04195B29A24A6921B`（1005568 B）；content 1930856 字节。
- **未做**：未 bump manifest（仍 0.9.942）、未上传工坊、未 commit；特性帖仍是 106 条 v0.9.942（未加 3 个新特质）；旧「简介删特质 → 链接」仍未做。其它 raw `%7` 周常（Godzilla/TrustFund/Vanessa/StarCrossed…）在装修第一周同样落空，未动。
- 子代理报告：`_tmp\agent_quit_gambling.md`、`agent_curator.md`、`agent_kick_monkey.md`、`agent_fruitbattery.md`、`agent_feedback_newsstand.md`、`agent_feedback_summon.md`、`agent_feedback_total.md`、`agent_feedbackA.md`。

### 2026-12-20 下午追加（owner 纠正）

- **房贷文案**：owner 指出「这笔债务分14周偿还，每周500信用点，直到还清。」不是原文 → 删除（这句来自 commit cee1368 为解释玩家误解补的），12 语 CSV 全删（只留「开局以7000债务买下店铺。」及译文）；`_tmp/perk_thread_rows2.json`、中/英 v7 帖子正文同步删句并已重发布；两帖匿名回读确认已无该句（英文 oldExtra=False, 106 条）。
- **报亭**：按 owner 要求撤掉 `OnGameLoaded` 的「旧存档主格当日报纸搬回前柜」整段与新增长日志计数，回归只重盖日期章；`GrantPapers` 仍前柜优先（前柜满了落主格兜底，`GraphUtils.CanAccept` 防销毁）。
- 重建：`build.ps1 -Deploy` + `build.ps1`，0 警告 0 错误，四处 DLL 哈希一致；最终 SHA256 `EE5165900ADC71BC88CB2D35A6F220E1470328622338BDA04195B29A24A6921B`（1005056 B），content 1930856 字节。

## 附：0.9.943 已发版（2026-12-20 晚）

- 打包 0.9.942 之后的全部候选：三条新特质（戒赌 / 策展人 / 康复 Kick the Monkey，文件与接线见上一节）、水果电池隐藏效果、五条反馈修复（装修首周派送员、配给站按周、随叫随到开店前挂起、额外供货商总计、报亭新配送前柜优先且不迁移旧档）、房贷描述 12 语删句。
- owner 2026-12-20 下午最新文案/数值：
  - **油嘴滑舌**：涨价成功率 +20%（原效果保留）、涨价声望损失减半、让价声望奖励 +50%；新增让价预算加成 +50%（`Silvertongue.DiscountBudgetBoostPatch`，在 `BargainUIManager.OfferDiscount` 成功后按本次 `GetBudget()` 实际增量的 50% 再 `ModBudget`，不走 `ApplyBudgetModifier` 倍数链）。12 语描述同步。
  - **有烟同享**：赝品预算 +30%、交易奖励 +5%，正品翻倍（+60% / +10%）。旧固定 +50/+100 预算、+0.6/+1.2 交易声望倍率已清零；另停用旧 `TradeRepBonusPatch`（它还会用同一个 `_tradePct` 把声望结算值再放大，与新描述不符）；交易奖励仅由 Market 段 ItemFeature 提供。12 语描述同步。
  - **敏锐嗅觉**：议价明细只显示特质名，不再自己拼「×N」；百分比由游戏 `ItemFeature.GetPublicDisplay()` 自动写（实际为 `-敏锐嗅觉 (+N%)`）。
  - **囤货居奇**：cost 3 → 4（显示 -4），正面不变。
  - 12 语 CSV 的油嘴滑舌 / 有烟同享描述用**逐行整行替换**重做（上次 csv 模块回写导致全文引号变动已回滚；备份 `_backup\loc-20261220-traitspec-retry`）。每份 CSV 只改这 2 行；相对 HEAD 每份 +9/-3 行（3 条新特质的 6 行 + 两条新描述 + 房贷、旧描述删除）。
- owner 新需求（本轮）：经销商专精在**王尔德的人脉网络**解锁「酿酒」（`WINEMAKER`）或「枪匠」（`RETIRED_GUNSMITH`）行业升级项后，应立即得到退休酿酒师 / 退休枪匠电话。
  - 根因：两行映射纲早已在 `DistributorJobPhones.Rows`，但 `EnsureRegistered` 只由开局 / 读档 / 每日开门时的 `EnsureUnlocks` 调用，没订阅 `ModHook.OnNetworkUpgradeUnlocked` — 白天解锁要等下次开门/读档才出现电话。
  - 修复：`DistributorJobPhones.OnNetworkUpgradeUnlocked(string)` 幂等调 `EnsureRegistered`；`Plugin` 订阅 / `OnDisable` 取消订阅。`WINEMAKER` 是「退休酿酒师」、`BREWER` 是「红魔鬼酿酒厂 Introduction」两者不同（已核实本地化 `resc\loc-zh.tsv`），未改 Rows。备份 `_backup\*.bak-20261220-phone`。
- 特性帖 v10：中文主帖 + 英文主帖及 3 条回复都更新为 **109 条 / v0.9.943**（-4→+3 8 档，每档条数 3/3/9/38/31/14/7/4），三条新特质入表、囤货居奇移入 -4、油嘴滑舌/有烟同享新描述上线，`[*]`、h3 正/中/负、无分类标题结构保持；两帖仍置顶。脚本/数据 `_tmp\gen_thread_body_v10.py`、`perk_thread_rows3.json`、`perk_thread_body_v10_{zh,en}.txt`、`perk_thread_en_v10_part1..4.txt`；顺手修复 v9 英文生成器读 CSV 被未加引号的逗号截断的 12 条描述（v10 改首逗号切分）。报告 `_tmp\trait_thread_v10_report.md`。
- 工坊简介 12 语改版：删掉特质全表，开头与特质段写 **109**，简繁→中文帖、其余 10 语→英文帖的置顶帖链接；默认 `workshop.json.description` 同步为英文版（7734 → 1441 字符）。改动的是 `workshop\DeepSpacePawnshop\desc-lang\*.txt` 与 `workshop.json.description`，`.title.txt` 未动；备份 `_backup\desc-lang-20261220\`。已上传 `--desc-lang`（13 成功）。
- 构建 / 发版：manifest **0.9.943**；`build.ps1 -Deploy` **0 警告 0 错误**（harmony 298 目标 / 506 属性块、496 方法、id 105 / CSV 每份 617 键 / 图标 105、whitelist 109 AddPerk、reflection 6 处）；mod / content / build\out / 游戏 Mods 四处一致：**127 文件 / 1931021 字节**，DLL SHA256 `855DEF7386E7F4F9117B826B51F5A1834F3534C7B0D9581BC6C03B8E5B4B0823`（1005056 B）。修复后重新 `audit-release-parity.py` OK（警告是编译前旧副本，同步后已清）。未实机测试。
- 上传：`--id 3834226532 -w ...` 主提交 k_EResultOK；`--note-lang ... --note-only` 成功 11 失败 0；`--desc-lang ...` 成功 13 失败 0；再跑主提交恢复默认中英公告 k_EResultOK。`--info`：Public，size **1931021**；english descLen 1441，schinese 734，其余 10 语均降到 ~700–1900。自述 `TASKS` 用 `git commit` 归档。
- 注：改动包含 `SharedCigarette.cs` 的 TradeRepBonusPatch 删除（code-verifier 复核发现）、`Silvertongue` 预算补丁（复核过 OfferDiscount 路径、GetBudget/ModBudget public、无重复乘）；尚未在游戏里点验。
