# 编码与流程规范（硬性）· 2026-12-16

> **性质**：这不是建议，是**验收标准**。违反即打回，不允许商量。
> **适用范围**：`D:\psmod\DeepSpacePawnshop\src\` 全部代码、构建、发版。
> **立规依据**：本文件每一款都对应一次真实事故 / 一条反编译证据 / 一个玩家在工坊的原话。
> 没有证据支撑的条款一条都不写；写了就必须能追溯到具体行号或玩家留言。
>
> **谁来守**：程序审计会话（下称「程序」）。文件处理会话（下称「我」）也在守，我违反过的同样列进来。
> **不是骂人，是记账**。骂完不改，下一版再炸一次，还是玩家买单。

---

## 零、先看这三张账单

### 账单 A：本轮我按证据抓出的 21 条，全部已修并入库

| # | 缺陷 | 玩家/证据 | 级别 | 提交 |
|---|---|---|---|---|
| 1 | 成龙合成出「鱼」+ 卡 44 秒（全量枚举 10,355 个 id） | Cro 原话 | **P0** | `16a22bf` |
| 2 | 全部商人一键买下后仓所有非自有货 | ReanSilver 原话 | **P0** | `ff59501` |
| 3 | 一贫如洗开局 × 知名恶棍 → 资金翻倍 | Andrea 原话 | **P0** | `1cadf1c` |
| 4 | 配给站同一个周一重复结算周配额 | 代码自查 | **P0** | `95b078a` |
| 5 | 副业「买走一部分也算成交」判据恒假 | 代码自查 | P1 | `2dabe94` |
| 6 | 单件买走的货永久带「尾货 −20%」 | 代码自查 | P1 | `2dabe94` |
| 7 | 倾倒行建行/点击两套判据不一致 | 代码自查 | P1 | `39743ec` |
| 8 | 清桶漏「被黑钥匙卡」白名单 | 反编译 `PlayerStore.IsNeverCleared` | P1 | `39743ec` |
| 9 | 报纸助熔剂把 fluxLevel 压回 1，降低锭提纯 | 反编译 `MachineFurnace` | P1 | `95b078a` |
| 10 | 耐心有限自救顺序反了 → 击毙的改造体被算成放走 | 反编译 `OnArrestDialoguePlayed:886` | P1 | `4a5a8f4` |
| 11 | 肖申克存档标记只写不清 → 摘掉特质后效果残留 | 代码自查 | P1 | `aebc985` |
| 12 | **6 个模块**的交易价差特征「买了不摘」 | 反编译 `BuyItem` | P1 | `5f941c9` |
| 13 | 万能液体静态集合跨档泄漏 | 手册 §67 | P2 | `39743ec` |
| 14 | 拾荒无人机让路把自己判成第三方 → 整局不加口袋 | 玩家「失效了」 | P2 | `39743ec` |
| 15 | 熔炉探针 `common_ore` 异常路径泄漏 | 代码自查 | P2 | `c0802af` |
| 16 | 嗅觉敏锐诊断集合无读档复位 | 手册 §67 | P2 | `c0802af` |
| 17 | 有烟同享 `_usedClients` 无上限，单局只增不减 | 代码自查 | P2 | `c3dd9de` |
| 18 | 千千静听/吸血鬼 `_hookedBackInv` 无复位 | 手册 §67 | P2 | `727e1d6` |
| 19 | 本地化最热路径每次调用做两次全 mod 遍历 + 字符串分配 | 反编译 `ModHelper.GetLocalized` | 性能 | `c3673f3` |
| 20 | 保险诊断遍历 8 个库存跑完整价格链，只为打一行日志 | 反编译 `GetTotalEstimatedValue` | 性能 | `401a23f` |
| 21 | **部署失配：所有修复从未到达玩家** | 三处 DLL 哈希比对 | **事故** | 见 §六 |

### 账单 B：三个病根，21 条里 15 条是它们生的

1. **改了判据/口径，没查所有引用点** —— 5 条（#5 #7 #8 #9 #14）
2. **挂了特征/委托/标签，没有摘的路径** —— 7 处（#6 #12 #13 #16 #17 #18 #11）
3. **照抄原版顺序或字段语义时，抄错/抄反** —— 3 条（#2 #3 #10）

**这三条不除，你修完 21 条，下一版还是会长出新的 21 条。**

### 账单 C：我自己也犯的错（同样入规，别以为我在骂你）

| 我的错 | 后果 | 变成哪一条 |
|---|---|---|
| 假设「`box_cutter`/`kitchen_cleaver` 是厨具，要排除」 | 差点把 2 把真武器排掉 | §三·1 先反编译再改判据 |
| 改用 `DEBRIS_TOOLS_USED_STRING` 标签排除 | 把白名单里的正牌 `crowbar` 排掉了 | §三·1 同上（第二次犯错） |
| 删除脚本正则 `[\s\S]*?` 跨全文件匹配 | 一次删掉 308 行（应为 65 行） | §四·3 删除必须行号锚定 + 断言 |
| 说「工作区干净」 | 实际 29 项在飞 | §四·5 不许用截断管道下结论 |
| 整文件提交 5 个文件 | 把审计在飞的半成品一起提交了 | §四·2 提交前必查 `git diff <file>` |

---

## 一、判据类铁律（对应病根 1）

### 1.1 改任何判据字段，必须全工程 grep 每个引用点

**反面教材（本轮 #5）**：`Byproduct.cs` 把副业客户改成 `c.isOfferWholesale = false`（语义正确），
但 `RememberSupplierSalePatch` 的判据还是
```csharp
if (client == null || !client.isOfferWholesale) return;   // ← 对我们自己的客户恒为假
```
⇒ 「买走一部分也算成交」这个功能，**从改动那天起就是死的**，没有任何报错、没有任何日志。

**规范**：
1. 改一个字段的赋值，先跑 `Select-String -Path src\*.cs -Pattern "<字段名>"`，把**每一处**列出来；
2. 每一处标注「读 / 写 / 只写日志」；
3. 凡「读」的地方，逐条判断改后语义是否仍成立；
4. 提交说明里**必须**写出「影响哪些调用点」——这是手册 §61 早就写的，你没做。

### 1.2 语义反直觉的字段，改之前必须反编译确认，不许凭字段名猜

**反面教材（本轮 #2，最严重的一次）**：`isMultiBuyDisabled`。

名字听起来是「禁用多买」，你的理解是「设 `false` = 允许一件一件买」。
反编译 `NegociationUIManager.BuildSelling` 原文：
```csharp
List<GameItem> nonOwnedBackInvItems = GetNonOwnedBackInvItems();
List<GameItem> list = nonOwnedBackInvItems;
if (storeClient.isMultiBuyDisabled && nonOwnedBackInvItems.Count > 1)
{
    GameItem item = ((selectedItem != null && nonOwnedBackInvItems.Contains(selectedItem))
                     ? selectedItem : nonOwnedBackInvItems[0]);
    list = new List<GameItem> { item };      // 只留「你选中的那一件」
}
```
而 `GetNonOwnedBackInvItems()` = `GetBackInvItems()` 里 `!GeneralHelper.IsItemOwned(item)` 的**全部**。

⇒ **`isMultiBuyDisabled = false` 的真实含义是「页脚合计 = 后仓所有非自有货之和，一次买下全部」。**
你按字段名的直觉设成 `false`，直接把 owner「只是不用全买」的要求做成了「一键全买」，
玩家 ReanSilver 在工坊公开留言，还被 Steam 自动检查屏蔽了一条。

**规范**：
- 凡字段名里有 `disable` / `enable` / `allow` / `is` / `has` 的，**必须**反编译看它被读取的那一侧，
  而不是看你赋值的那一侧；
- 反向判据（true 表示禁止、false 表示允许，或相反）在代码里注释必须写明**两种取值的真实后果**，
  不许只写「设成 X 就对了」。

### 1.3 阈值/倍数类常量改动，必须核对原版同一处算法

**反面教材（本轮 #9）**：报纸当助熔剂写成 `fluxLevel = 1;`（无条件）。
反编译 `MachineFurnace` 原文：
```csharp
int num4 = MachineryHelper.GetCurrentQualityBonus(furnace) / 100;
if (gameItem4 != null) num4--;                                   // 爆破模块 -1
if (advanced_flux_agent != null) { if (num4 < 1) num4 = 1; }      // 只抬不降
else if (flux_agent != null && num4 < 1) { num4 = 1; flux_agent.Destroy(); }
```
原版是**只在 `< 1` 时抬到 1**；无条件赋值会把品质加成给的 2、3 **压回 1**，
而 `IngotPurityHelper.SetPurityFromInput` 用 `num2 + fluxLevel` 查纯度档 ⇒ **锭变差**。

**规范**：凡「保底 / 封顶 / 倍数 / 四舍五入」类逻辑，必须把这句原版代码原样抄进注释，
并在旁边写「我们只在 X 条件下才动，其余保持原值」。禁止无条件覆盖原版计算出来的中间量。

---

## 二、生命周期类铁律（对应病根 2）

### 2.1 挂任何东西，必须同时交出一个「摘」的路径

**这是本轮最成片的缺陷，一次 7 处。** 具体表现：

| 挂的东西 | 谁摘 | 你的代码 |
|---|---|---|
| `TemporaryBuying` 交易价差特征 | **没人摘** | 6 个模块（`Byproduct` / `DoubleMinded` / `OpeningBonus` / `SharedCigarette` / `ThousandMiles` / `Vampire`）只在「摆上客户区 / 摆上内柜 / 换客户」重算，**玩家买走不触发** |
| `_usedClients` 顾客记账 | **无上限** | `StoreClientInstance.CreateClientInstance` 每次 `new`，单局只增不减 |
| `_hookedBackInv` 库存钩子 | **无复位** | 千千静听 / 吸血鬼 |
| `common_ore` 探针 | **异常路径漏** | `Destroy` 在 try 末尾，循环体一抛就漏 |
| `_rockBottomSettled`（本轮 #3） | **被人为提前复位** | `ResetSession()` 在 `OnNewGame` 中段把它刷回 false |

**原版不会替我们兜底**，反编译证据：
- `EmporiumEntry.RemoveTemporaryClientFeatureFromItems()`（离店清理）只 `RemoveAll(featureType == ClientTemporary)`，**不碰 `TemporaryBuying`**；
- `PlayerStore.BuyItem(GameItem)`（PlayerStore.cs:2868）只调 `item.RemoveFeatureRelatedToEvent()`（只清 `Event`）+ `ItemFeatureList.RemovePerfumeFeatures(item)` + `item.OnAddedToWeightedArea(ignoreOnItemAddedToWeighted: true)`；
- 只有 `AcceptBarter()`（换货）会调 `RemoveFeatureTemporaryBuying()`。

⇒ 单件买走的那条路，**`TemporaryBuying` 是没人清的**。买走的东西永久带 −20% / ±5% / +8%，
玩家以后再卖给谁都是错价，表现为「这件东西价格坏了」。

**规范（写成检查表，每次加功能逐条打勾）**：
1. `AddItemFeature` / `EnableTag` / 挂委托 / `Delegate.Combine` / 写 `ModData` / 写静态集合 ——
   **每一种都要在同一屏代码里写出「谁摘」「什么时候摘」**，写不出来就是没写完；
2. 摘的时机必须覆盖：玩家买走、卖出、销毁、离店、换日、**读档/换存档**；
3. 一次性标记只能在「真的做成了」之后落账（手册 §65）；**先做可失败的事，后落防重复标记**；
4. 集合类必须给上限或按天裁剪，不许「只 Add 从不 Remove」。

### 2.2 静态可变状态：新增一个，就问一句「读档谁清」

**反面教材（本轮 #13 #16 #17 #18 + 手册 §67 已记过一次）**：
`HashSet<GameItem>` / `Dictionary<StoreClient,…>` / `GameItem` / `GameInventory` 这类
**持有游戏实例**的静态字段，换存档后旧实例永远不会再被访问，却被静态字段钉住不放，
连同整条物品图 / 库存图一起泄漏。

**规范**：
- 静态字段只允许三种形态：
  - ① **标量缓存**（int/bool/float 计数器、帧号）—— 可以不复位，但要注释「为什么无害」；
  - ② **纯字符串集合**（诊断去重用）—— 可以不复位；
  - ③ **持有游戏实例的集合/引用** —— **必须**有 `ResetSession()`，并挂进 `Plugin` 读档入口那一排；
- `ResetSession()` 里每清一个字段，旁边写明它持有什么、不清会怎样；
- **不许**把「复位时机」塞进会被开局流程中途调用的方法（见 2.3）。

### 2.3 复位时机：只能放在「正牌生命周期起点」，不许在中段

**反面教材（本轮 #3，本轮第三严重）**：一贫如洗 × 知名恶棍资金翻倍。

反编译新开局时序（`EmporiumEntry.cs`，`saveSlot == -1` 分支）：
```
PlayerStore.Instance.StartNewGame();                 // ① StartNewGamePostfix
StartingPerkContent.HandleNewGamePerkBeforeItems();
AddStartingItem();       // ② 内部 FireOnNewGameStarted → StartingOptions.OnNewGame
PlayerStore.Instance.HandleSkipIntro();
StartingPerkContent.HandleNewGamePerk();             // ③ HandleNewGamePerkPostfix
PlayerStore.Instance.InitialSave();
```
`StartingOptions.OnNewGame`（②）里同时有：
- L854 `NotoriousVillain.GrantAtStart("OnNewGame 补差")` ← 先发钱
- L905 `NotoriousVillain.ResetSession()` ← 后把守卫刷成 false

于是 ③ 的 `if (!_rockBottomSettled)` 再次成立 ⇒ `ResetLedger()` + 全额再发一次 ⇒ **翻倍**。

**规范**：
- 复位方法按语义命名并**分家**：`ResetForNewGame()`（只在新局起点，任何发放之前）
  与 `ResetSession()`（读档复位）**不许混用**；
- 复位调用点必须注释出「它在时序里的位置，前面是什么、后面是什么」；
- 凡「一次性开关」被复位，必须问：**复位点之后，还有没有同一件事会被再触发一次？**

---

## 三、反编译驱动铁律（防止「凭感觉改」）

### 3.1 改判据之前先反编译；猜出来的术语一律不算证据

我本轮在同一件事上**错了两次**，这是最贵的教训：

**第一次**：我看到关键词表里有 `cutter` / `cleaver` / `wrench`，就断言「会误收厨具工具」，
加了 `TOOL` / `KITCHEN` 类型排除。
**反编译 `MeleeWeaponItemDirectory.InitDirectory()` 原文**：
```csharp
Add("kitchen_knife", () => CreateKitchenKnife());
Add("box_cutter", () => CreateBoxCutter());
Add("combat_knife", () => CreateCombatKnife());
Add("kitchen_cleaver", () => CreateKitchenCleaver());
Add("combat_machete", () => CreateCombatMachete());
Add("pipe_weapon", () => CreatePipeWeapon());
Add("stun_baton", () => StunBaton());
Add("crowbar", () => CreateCrowbarWeapon());
Add("hatchet", () => CreateHatchetWeapon());
Add("glass_shard_shiv", () => CreateGlassShiv());
Add("skinning_knife", () => CreateSkinningKnife());
```
`box_cutter` 与 `kitchen_cleaver` **就是这 11 把里的正牌武器**（词条 `JUNK,MAKESHIFT,MELEE_WEAPON,WEAPON`），
我那个「排除」差点把它们排掉。

**第二次**：我改按 `DEBRIS_TOOLS_USED_STRING` / `DEBRIS_PROGRESS_INT` 标签排除 ——
结果 **`crowbar` 也在 11 把白名单里**，它同时带那个标签，又被我排掉了。

**规范**：
1. 任何「这个物品是不是 X」的判断，**先 `psdec type` 看它的创建函数里 `SetGameItemType` / `EnableTag` 到底写了什么**；
2. 判断「哪些是原版登记的全部」时，**直接抄目录类的 `Add(...)` 列表**，不许从关键词反推；
3. 用标签做排除之前，先确认**目标白名单里的每一项是否也带那个标签**；
4. 一个判据改了两版还不对，就停下来换方案（白名单），不要再打第三个补丁。

### 3.2 全量枚举一律禁止，白名单 + 逐项校验

**反面教材（本轮 #1）**：成龙兜底对 10,355 个 id 逐个 `DirectoryMaster.Item(id)` 造实例再筛再 Destroy
⇒ 玩家实测**卡死 44 秒**，而且选中了非武器（「合成出来是一条鱼」）。

全 dump 807 个登记 id 实测，关键词命中的**非武器**有：
- 6 个打印芯片：`printer_chip_combat_knife` / `printer_chip_kitchen_knife` / `printer_chip_hatchet` /
  `printer_chip_box_cutter` / `printer_chip_kitchen_cleaver` / `printer_chip_combat_machete`（类型 `MODULE`）
- 10 个攻击表现对象：`knife_attack` / `cleaver_attack` / `hatchet_attack` / `crowbar_attack` /
  `combat_knife_attack` / `combat_machete_attack` / `fireaxe_attack` / `fireaxe_big_attack` /
  `stun_baton_damage` / `stun_baton_stun`
- 2 个拆解工具：`wire_cutter` / `wrench_orange`

**规范**：
1. 禁止 `DirectoryMaster.GetIdentifierList<GameItem>()`（无参 = 全表）用在**任何会被玩家点击触发的路径**上；
2. 需要「某类物品全集」时，抄原版目录类的 `Add(...)` 列表做白名单；
3. 白名单每一项都要**运行时双校验**：`对象非 null` **且** `确实带目标词条` **且** `关键属性有效`；
4. 一个都不剩时，**明确失败并且不消耗玩家资源**（本例 `DoMerge` 在 `ChooseWeapon` 返回 null 时
   立即 `return false`，此时垃圾还没 `Destroy` —— 这才是正确形态）。

### 3.3 原版「批量方法」不等于「每个特质调一次」

**反面教材（本轮 #3 的错判根因）**：你在注释里写
> 「`HandleNewGamePerk` 这条后置**会被调用多次**（每个开局特质结算一次）」

反编译 `StartingPerkContent.HandleNewGamePerk()` 原文是一连串 `if`：
```csharp
if (StartingPerk.IsSaving()) { PlayerStore.Instance.playerCash += 150; }
if (StartingPerk.IsBadLease()) { PlayerStore.Instance.rentValue += 40; }
if (StartingPerk.IsConvict()) { StoreReputation.ModReputationRaw("FACTION_SECURITY", -30); }
...
```
**是一次性批量方法**，整局只调用一次。你把这个当成根因，于是修了个不存在的问题，
真根因（守卫被中途复位）就漏过去了。

**规范**：写进注释的每一条「根因」，要么贴反编译原文，要么标明「未证实，待验证」。
**不许把猜测写成根因**——它会误导下一个人（包括你自己）跳过真正的病灶。

---

## 四、提交与工作区规范

### 1. 一个提交只做一件事，提交说明必须能回答四个问题

必须包含：
1. **现象**（玩家原话 / 日志原文 / 哪个函数不对）；
2. **根因**（带 `文件:行号` 或反编译原文）；
3. **改了什么**（旧值 → 新值，或加了哪几行）；
4. **怎么验证的**（门禁结果、构建警告数、日志证据）。

本轮合格的例子见 `_notes\commit-msg-jackie-whitelist.txt`，
不合格的例子：`release X: manifest bump`（这类只允许出现在版本号提交里）。

### 2. 提交前必须 `git diff --stat` + `git diff <目标文件>` 逐个过

**我本轮违反过两次**：整文件 `git add` 把审计在飞的半成品一起提交了
（`Jackie.cs` / `PatienceLimit.cs` / `NewPerks.cs` / `Shawshank.cs` / `SharedCigarette.cs`）。
已在本文件 §账单 C 与 `TASKS_FOR_AUDIT_20261214.md` A-2 记账。

**规范**：`git add <file>` 之后、`git commit` 之前，**必须** `git diff --cached --stat` 确认改动行数与预期一致。
差异超过预期就 `git reset` 重来。

### 3. 删除代码：行号锚定 + 断言，禁止跨文件正则

**我本轮违反过**：`re.search(r"(\n[ \t]*/// <summary>[\s\S]*?)?\n...private static bool LooksLikeMeleeByIdentifier")`
里的 `[\s\S]*?` 从文件开头一路匹配，**一次删掉 308 行（应为 65 行）**。
靠的是刚做的备份 `Jackie.cs.bak-20261216-215747` 才恢复。

**规范**：
1. 批量删除前**先备份整文件**到 `_notes\retired-scripts\`，并把被删片段单独存一份 `.txt`；
2. 用**行号索引**定位，不用跨行正则；
3. 必须写 `assert`：`assert 40 <= removed_count <= 90`，超出预期立即中止；
4. 删完检查「残留引用 = 0」与「相邻内容仍在」。

### 4. `mod\` 与 `src\` 卫生

- `mod\` **不许**出现 `.bak` / `~` / `.tmp` / `.orig`；
- `src\` 不许放备份（`Byproduct.cs.broken-20261214` 已移到 `_notes\retired-scripts\`）；
- 一次性脚本不许留在 `tools\`（`_tmp_*.py` 两个已移走）；可复用脚本进 `_tools\`。

### 5. 不许用截断管道下结论

**我本轮违反过**：`git status --short | Select-Object -First 30 | ForEach-Object {$_.Line}`
输出为空，我就说「工作区干净」，实际有 29 项在飞。
**规范**：核状态一律用原始输出（`git status --short` 不带任何管道裁剪），
或用 `Measure-Object -Line` 先报总数再列明细。

---

## 五、门禁与自查（必须通过的硬性关口）

### 5.1 `build.ps1` 五道门禁全绿，且补丁目标数必须报出来

基线：**277 个补丁目标 / 462 属性块 / 0 警告 / 0 错误**。
数字变了必须解释（本轮新增 `TradeFeatureCleanup` 两处 Postfix，276→277 是预期的）。
**警告一条都不许留**——历史上 CS0104 `Object` 歧义、Harmony 参数名不匹配都是从警告冒出来的。

### 5.2 本会话产出的可复用自查脚本（放 `D:\psmod\_tools\`，发版前跑一遍）

| 脚本 | 查什么 | 对应本文件哪条 |
|---|---|---|
| `audit-5-9-loc-patches.py` | 文本类补丁里是否裸调 `StartingOptions.Has` / `PlayerStore.Instance`（会让**整包不加载**） | 手册 §5.9 |
| `audit-loc-keys2.py` | 代码引用的 key 是否都在 12 份 CSV + 12 语键集合是否一致 | 手册 §14 |
| `scan-static-state.py` / `scan-static-entities.py` | 静态可变状态有无读档复位、是否持有旧档实体 | §2.2 |
| `scan-moddata-keys.py` | 存档键「只写不读 / 只读不写 / 形近 typo」 | §2.1-3 |
| `scan-trait-removal.py` | 特质被摘掉后效果是否残留（标记只写不清） | §2.1 |
| `scan-delegate-accum2.py` | 委托 `+=` / `Delegate.Combine` 有无判重 | 手册 §54 |
| `scan-costly-logs.py` | 只用于日志的高开销调用有无 `DiagSwitch.Enabled` 门控 | §七 |
| `find-missing-targets.py` | 补丁目标是否都存在于当前游戏版本 | 手册 §12 |
| `check-item-types.py` | 按 id 关键词判类型前，先核实真实类型词条 | §3.1 |
| `check-major-types.py` / `check-machine-major.py` | `MAJOR_TYPES_LIST` 键空间是否覆盖你想排除的类型 | §3.1 |

### 5.3 `MAJOR_TYPES_LIST` 只有 11 个键，别对不存在的键写排除

反编译 `TypeHelper.MAJOR_TYPES_LIST`：
```csharp
public static readonly List<string> MAJOR_TYPES_LIST = new List<string>
{
    "FOOD", "MEDICAL", "MATERIAL", "HOUSEHOLD_GOOD", "SUBSTANCE", "WEAPON", "WATER", "ARMOR", "TOOL", "MODULE", "AMMUNITION"
};
```
`MACHINE`（作为 `SetGameItemType` 出现 167 次）和 `MEDICAL_TOOL`（3 次）**都不在这个列表里**，
所以 `GetTypesByValue(all, MAJOR_TYPES_LIST)` 的键**永远不可能是它们**。
`BetterBroker.IsEquipmentType` 里那两个分支是死代码。
**规范**：对「枚举/白名单的键空间」做排除前，先把那个列表原文抄出来看。

---

## 六、发版规范（含本轮最严重的一起事故）

### 6.1 事故复盘：所有修复从未到达玩家

2026-12-16 三处 DLL 哈希实测：

| 位置 | 哈希 | 时间 |
|---|---|---|
| `mod\TraitsProbablyFun.dll`（源） | `78D0DE81…` | 22:11（刚构建） |
| `workshop\…\content\TraitsProbablyFun.dll` | `ED43D411…` | **18:06** |
| 游戏 `Mods\TraitsProbablyFun\TraitsProbablyFun.dll` | `ED43D411…` | **18:06** |

⇒ 本轮修的 21 条（含拾荒无人机让路、酒当工具等）**一条都没进玩家手里**。
工坊上「拾荒无人机失效了」「好多特性失效了」「酒当工具失效了」多条同时出现，
很大一部分就是**旧 DLL** 的结果，不是新 bug。

已处置：游戏未运行 → `.\build.ps1 -Deploy` → 两处哈希现在一致 `83A89BA3…`。

### 6.2 发版七步（一步不许跳）

1. `git log --oneline -3` 确认没有别人在飞的 `release X: manifest bump`（多会话，手册 §70）；
2. `.\build.ps1` → 五道门禁全绿、**0 警告 0 错误**、补丁目标数 == 277（变了要解释）；
3. `Copy-Item mod\* → workshop\DeepSpacePawnshop\content\ -Recurse -Force`；
4. 上传：`WorkshopUploader.exe -w D:\psmod\workshop\DeepSpacePawnshop --id 3834226532 --desc-lang …\desc-lang`；
5. `--info 3834226532` 核三样：`size` == 本地 content 总字节、`vis=Public`、12 语 `descLen` 全对；
6. **三处 DLL 哈希必须一致**（`mod\` / `workshop\content\` / 游戏 `Mods\`）——本轮就是这里失守；
7. 进游戏跑一局，日志查四条：
   `[DSP] Init: traits_probably_fun vX`、`[DSP] registered scenarios … + N perks`、
   `[ModLoader] Item sprite loaded ×N`、`[DSP] trait icons registered: N`
   —— **N 必须等于 104，不是 22**（22 = 发布包缺图，P0 级信号），且 `Exception` 零出现。

### 6.3 玩家报障先查版本与哈希，再开始改代码

本轮教训：四条「失效」报告，至少两条是旧 DLL。
**规范**：收到报障，第一件事要玩家/自己确认三处 DLL 哈希与 `manifest` 版本，
确认是当前构建之后再动代码。否则你会在一个「早已修好」的 bug 上白改一通，
还可能把好好的代码改坏（本轮 #1 / #2 都是在旧 DLL 语境下被报告、但本身确实是真 bug，才没白改）。

---

## 七、性能与日志规范

### 7.1 诊断日志的高开销参数必须前置门控

`DiagSwitch.Log(message)` 是**先求值再传参**（不是惰性）。所以
```csharp
DiagSwitch.Log(Plugin.LogTag + " 保险诊断：" + PlayerStore.Instance.GetTotalEstimatedValue() ...);
```
即使诊断关闭，`GetTotalEstimatedValue()` 照样执行 —— 它要遍历**8 个库存**并对每件物品调
`GetNegociatedValue()`，等于每次跑完整条价格补丁链，只为拼一行没人看的字符串。

**规范**：一行日志的参数里出现任何「遍历 / 全表 / 造实例 / 价格计算」的调用，
必须写成 `if (DiagSwitch.Enabled) { … }` 包起来。

### 7.2 热路径不许做重复查找与字符串分配

`ModHelper.GetLocalized` 是 UI 每帧几十上百次的路径。原版自己已经做
`ModLoader.Mods.Find(m => m.Manifest.ID == modId)` + 语言表查找；
我们的 Prefix 又做了一遍，外面还套 `CurrentLocaleCode()` 和归一化兜底
（对**每张语言表**做 `ToLowerInvariant().Replace("-","").Replace("_","")`，每次分配 2~3 个新字符串）。

**规范**：热路径补丁必须缓存（键 = 影响结果的输入全集），并且
**换语言 / 换档 / 换 mod 集合时必须失效**。缓存要有容量上限与负缓存（记「查过但没有」）。

---

## 八、注释与文档规范

1. **注释写「为什么」不写「是什么」**——`// 设置宽度为 25` 是噪音；`// 设 25 是因为原版 SetSmallInv 是 20，owner 要 +1 宽` 才有用。
2. **每处绕过原版的地方必须贴反编译原文**（带文件与行号），例如 `OnArrestDialoguePlayed:886`。
3. **已知限制要写在代码旁**，不许只写在提交说明里（提交说明会被忘，代码不会）。
4. **不确定就写「未证实」**，不许把猜测写成根因（§3.3）。
5. 反手写过的错注释**必须改正**——本轮 `PatchSelfHeal.cs` 里
   「`PatchAll` 顺序执行会让后面都不装，所以补偿」这条，被两条反编译证据推翻：
   - `Harmony.PatchAll(Assembly)`：`AccessTools.GetTypesFromAssembly(assembly).DoIf(t => t.HasHarmonyAttribute(), t => CreateClassProcessor(t).Patch());` —— `DoIf` / `Do` **没有 try/catch**；
   - `ModLoader.LoadModDll`：`try { harmony.PatchAll(assembly); mod.Init(manifest); mod.OnEnable(); flag = true; } catch { harmony.UnpatchAll(text); harmony = null; }`
   ⇒ PatchAll 一抛，**`OnEnable` 根本不会被调用**，所以那个「自愈」在自己的目标场景里一次都跑不到。
   而且那个场景的玩家表现是**整个模组不加载（黄三角 / running=False）**，不是「一部分特性失效」。
   这两条都是错的根因，必须改成事实。

---

## 九、违规判定

| 违规 | 判定 |
|---|---|
| 改判据不 grep 全部引用点 | **不合格**，退回 |
| 凭字段名猜语义，没反编译 | **不合格**，退回 |
| 挂了特征/委托/标签没有摘的路径 | **不合格**，退回 |
| 新增持有游戏实例的静态字段没有 `ResetSession` | **不合格**，退回 |
| 在玩家可点击路径上用全量枚举 | **不合格**，退回 |
| 把猜测写成根因 | **不合格**，退回 |
| 提交说明缺「现象/根因/改动/验证」任一 | **不合格**，退回 |
| 整文件 `git add` 带上别人在飞的改动 | **不合格**，退回并记账 |
| 门禁有 1 条警告 | **不合格**，退回 |
| 三处 DLL 哈希不一致就宣布发版完成 | **不合格**，退回 |

**连续两次被判不合格的同一类问题，第三次改之前先来问我（owner）**，不许自己再打补丁。

---

## 十、发版前自查清单（逐条打勾，缺一条不许发）

```
[ ] build.ps1 五道门禁全绿，补丁目标 277（有变化已解释）
[ ] 0 警告 0 错误
[ ] 我改的每个判据字段，全工程 grep 过所有引用点，逐个确认
[ ] 我改的每个语义反直觉字段，反编译看过「读取那一侧」
[ ] 我新挂的每个特征/委托/标签/存档键，都有摘的路径，且覆盖 买走/卖出/销毁/离店/换日/读档
[ ] 我新增的每个持有游戏实例的静态字段，都有 ResetSession 并挂进 Plugin
[ ] 我的复位方法没有塞进开局流程中段
[ ] 没有在玩家可点击路径上用全量枚举
[ ] 注释里的每个「根因」都有反编译原文或标明「未证实」
[ ] 九张自查脚本跑过：§5.2 那 9 个
[ ] 12 份 CSV 键集合一致，新增 key 12 语齐全
[ ] 新特质：PerkIds + AddPerk(含互斥) + 12 语 CSV + 32×32 纯白图标(bbox 4..27) + 白名单 + 分类
[ ] git diff --cached --stat 确认改动范围符合预期
[ ] 提交说明含 现象/根因/改动/验证
[ ] build.ps1 -Deploy 后三处 DLL 哈希一致
[ ] 进游戏跑一局：trait icons registered == 104，Exception 零
```

---

## 附：本轮我给玩家的三条结论（写作口吻留给 owner）

1. **成龙卡顿与合成出鱼**：已改为原版 11 把近战武器白名单 + 双重校验，全量枚举已彻底移除；
   找不到合规武器时提示失败且**不消耗材料**。
2. **强制全买**：`isMultiBuyDisabled` 语义写反了，已改正（副业客户与四位供货商）；
   现在可以真正一件一件买。
3. **一贫如洗 × 知名恶棍翻倍**：守卫标记被开局中段复位，已改正；
   现在每局只结算一次。

—— 文件处理会话 2026-12-16
