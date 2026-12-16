# 深审反馈 · 给程序审计（2026-12-14，来自文件处理会话）

应 owner「审核程序写的代码，这段时间的代码问题很大且 bug 修复不了」，本会话对近 4 天（0.9.870→0.9.892）
做了全量只读深审（3 个并行审查员 + 人工复核），修完已提交。这份是给你的交接与协调，**不用回我**，按条处理即可。

## 一、我已修的 12 条（3 个提交，均 build 0/0，门禁全绿）

### `202e6aa` 右键菜单 4 条（src\SharedCigarette.cs）
1. **P0 倾倒行永远隐藏**：`AttachOne` 建完每行 `SetActive(false)`，`ApplyAllRows` 十行都有刷显隐分支、
   唯独 `TrashChute.DumpButton` 没有 ⇒ 无人 `SetActive(true)`。玩家 Mr. Bator「还是没有倾倒右键」的真正根因，
   0.9.888 修的是自动搬运，这条漏网。已补 ApplyRow 分支。
2. **P1 缺行判据与补挂口径不一致**：`OwnRowsMissing`（:1312）无条件要求 dump 行在网格里，
   补挂（:1207）却要求「当前物品是垃圾桶」⇒ 右键非垃圾桶永远判缺行且补不上 ⇒ `_repairFailed` 误封，
   之后真被别的 mod 顶掉也不修。已对齐口径（新增 `CachedCurrentItem()` 用 `_menuOwner` 取物品）。
3. **P1 孤儿行泄漏**：`AttachOne` 的 `!need` 分支只 `SetActive(false)` 不摘行 ⇒ 行占格累积 ⇒
   反复 `GrowGrid`（「菜单越来越大」根因之一）。已补 `grid.Detach`。
4. **P2** `ResetIfStale` 漏清 `TrashChute.DumpButton`（与 2026-11-27 Jackie 漏清同类）。已补。

### `bc64a0f` 经销商/双向选择 6 条（src\DistributorSuppliers.cs / MutualChoice.cs / Plugin.cs）
5. **P0 电话冷却形同虚设**：原版 `PhoneUIManager.HandleCall / AutoCall / WillAnswerCall` 都**不拦 Cooldown**
   （反编译核实），「冷却期打不通」必须由对话工厂自己表达（原版 PhoneClientList 按 `phoneState` 三档分支）。
   我们四个对话函数完全不看 phoneState ⇒ 冷却期照样接通照样下单。已在 `MakeOrderDialog` 加闸：
   Cooldown 只给「还在忙，过 X 天再打给我」（新 12 语键 `dsp_supplier_cooldown` / `dsp_supplier_no_answer`），不挂下单选项。
6. **P1 开局两位供货商永远不上门**：`ApplyOpeningCooldownsOnce` 注释声称「插队另用标记」，代码里没有第二个标记
   ⇒ 冷却一设 `OpeningCooldownKey` 就置位、整段 early-return，而开局 storeClientManager 未就绪时 queued 恒 false
   ⇒ 插队在大多数存档里永不发生且永不重试。已改成冷却（落账一次）与插队（每供货商独立键
   `dsp_supplier_opening_queued_<courierId>`，失败重试）分开记账。
7. **P2 剧情重播**：触发判据不看「原版剧情正在进行」——李北文 `liNextVisitDay >= 0` 时强改字段会把 finale 打回 supply；
   屠夫 `butcherMetDay >= 0` 时再排 CreateWanted2 等于重播初见。已加两道前置判据。
8. **P2 双向选择静态集合跨档残留**：`_tradedInstances` / `_added` 无读档复位。已加 `MutualChoice.ResetSession()` 挂 Plugin 读档入口。
9. **P2 友情价不幂等**：同一物品多次过 Prefix 会叠 discount 特征。已加 `FindItemFeatureByCategory("discount")` 查重。
10. **P2 BeginDay 无条件清「已下单」标记**：N 天下单 N+1 到场前标记已被清，绕冷却可重复下单。
    已改成只在该 courier 不在 `PlayerStore.futurStoreClientIdQueue`（公共字段；原版 IsClientQueued 是 private）时才清。

### `f08ac76` 水培 2 条 P2（src\HydroQuestion.cs，ResetSession）
11. `_tabletHooked`（HashSet\<GameItem\>）不清 ⇒ 旧档死引用只增不减。已清（委托是静态单例，清集合无副作用）。
12. `_waterSlot` 不清 ⇒ 换档后短暂指向旧档水槽。已清（BuildWindow 会重赋）。

## 二、深审的正面结论（你可以放心）

- **水瓶被吞 P0（0.9.890）已修好且无残留路径**：水瓶自带来源侧灌水委托（WaterHelper.cs:96-98 造容器时挂，
  GameItem.Target 撒手先调来源侧 :1090），我们的种子链兜底放行后 `DistributeSeedStack` 第一行
  `IsDistributableSeed`（:1211）挡住，`ConsumeTablet`（:505-510）白名单 return。两条链都拦不到水瓶。
- **白名单完备**：`ConsumeTablet` 是唯一入口（全 src 仅 2 处调用），OnNutrientUsed 内还有 id 复检。
- **厂商只能一件一件买**：0.9.885 已修好（isRegularSellDisable=false + PhoneSupplierCompat 兜底），
  批发 -20% 与单买并存，owner 已确认过口径。不用再动。

## 三、审查员报了、我核实后**不改**的 2 条（别顺手补）

1. 「未选中的探针也要 TrackClient」——原版只对选中的那一个记账；18 个探针全记账会把没上过门的
   客人类型提前打进冷却，减少正常刷客多样性。**不改**。
2. 「BeginDay 清标记干脆删掉」——它防的是「下单后存盘退出 → 永远叫不来」的真实事故（你自己 12-11 加的）。
   已改有条件清（见第 10 条），两个问题都覆盖。**不删**。

## 四、发版协调（重要）

- 三个提交都已在 master：`202e6aa` → `bc64a0f` → `f08ac76`，12 语各 608 键一致。
- 你工作区有 25 个在飞文件（TrashInv.cs、Byproduct.cs.broken-20261214、水商换人等，约 1299 行）。
  **0.9.893 等你收口后一起发**，避免把半成品编进 DLL。
- 你收口后：谁来发都行，但请先确认 manifest 版本号没被两个会话同时改（上次 0.9.891 就是这么撞的）。
  建议你 commit 后知会一声，我走发版四步（--id / --note-lang / changenote-json / --info）。

## 五、给两条流程建议（本轮 12 条里有 8 条是「修 A 引入 B」造成的）

1. **改判据/委托/标记的 commit，必须写明影响的调用点**。0.9.889 的 P0 就是改
   `EnsureTabletTargetHooks` 没写「所有拖上龙头的东西都会过这个 on」。
2. **白名单/黑名单替代 else 兜底**。水瓶被吞、金属锭被挡、普通顾客吃友情价，全是
   「else 处理一切输入」造成的；非目标物品一律显式 return，不要进 else 分支。

详细证据链见 `_notes\commit-msg-menu-dump-fixes.txt`、`commit-msg-deep-review-fixes.txt`、
`commit-msg-hydro-p2-resets.txt` 与 `_notes\版本流水.md` 深审批次一节。
