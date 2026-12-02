# 参与贡献

感谢你愿意帮《更多特质：可能是神人》修 bug 或做自己的特质。这个仓库是**作者自用工程直接公开**的，注释里有很多内部排障笔记，看着可能乱，但贡献路径其实很简单。

## 三条路，按你擅长的方式选

| 你想做什么 | 怎么做 |
|---|---|
| **报告 bug** | 开 Issue，选「Bug 反馈」模板。给出游戏版本、mod 版本、复现步骤、Player.log 相关行。 |
| **提特质点子** | 开 Issue，选「特质建议」模板。写清效果、点数、互斥关系。 |
| **自己动手改** | 建分支 → 改 → 跑自检 → 开 PR。往下看。 |

**建议先开 Issue 再开 PR**：哪怕只是两句「我打算这样修」，也能避免你花半天写完发现方向不对。

---

## 一、本地环境

### 必需

- **.NET SDK 9**（编译目标 `netstandard2.1`，语言版本 C# 9）
- **游戏本体《Probably Stolen》**（Steam 4348910，当前适配 0.46D）——编译要引用游戏自带的托管 DLL

### 编译前改两个本机路径

`src/TraitsProbablyFun.csproj` 和 `build.ps1` 里写死了作者的本机路径，clone 后必须改成你自己的：

| 文件 | 位置 | 改成你的游戏安装目录 |
|---|---|---|
| `src/TraitsProbablyFun.csproj` | `<GameManaged>` | `<你的游戏目录>\Probably Stolen_Data\Managed` |
| `build.ps1` | `$dotnet` | 你的 `dotnet.exe` 路径（或改成 `dotnet` 走 PATH） |
| `build.ps1` | `$gameMods` | `<你的游戏目录>\Mods\TraitsProbablyFun` |

⚠️ **这三个路径不要提交到 PR**。如果为了方便改了它们，提交前改回原值，或在 PR 里明确说明"仅本地测试改过路径"。

### 编译与部署

```powershell
.\build.ps1           # 编译 → mod\TraitsProbablyFun.dll
.\build.ps1 -Deploy   # 编译 + 同步到游戏 Mods 目录（先关游戏）
.\build.ps1 -Clean    # 清理后重编
```

构建会跑 5 道门禁，全部通过才算成功（0 警告 0 错误）。

---

## 二、贡献流程

```bash
# 1. 从 main 建分支，名字带用途
git switch main
git pull
git switch -c fix/locale-poll        # 修 bug
git switch -c perk/my-new-perk       # 加特质
git switch -c docs/how-to-build      # 改文档

# 2. 改完跑自检 + 构建
python tools/selfcheck.py            # 不需要游戏本体，见下
.\build.ps1                          # 需要游戏本体

# 3. 提交（信息写清楚改了什么、为什么）
git add -A
git commit -m "修复：光谱仪语言切换后水质文本不跟随"

# 4. 推送并开 PR
git push -u origin fix/locale-poll
# 去 GitHub 页面开 Pull Request，填模板
```

### 分支命名约定

- `fix/xxx` — 修 bug
- `perk/xxx` — 新增特质
- `docs/xxx` — 文档
- `refactor/xxx` — 重构
- `test/xxx` — 自检/测试

### commit 信息

写**人看得懂的中文**就行，说明"改了什么、为什么"，不要只写 `update`。例如：

- ✅ `修复：献血站兑换行克隆了兄弟格的脏状态`
- ✅ `新增特质：回收站（每夜回收 1 件废品）`
- ❌ `fix`
- ❌ `修改了一些东西`

---

## 三、自检（没有游戏也能跑）

`tools/selfcheck.py` 是纯 Python 脚本，**只查仓库内的静态资源**，不需要游戏本体：

```bash
python tools/selfcheck.py
```

检查内容：

- 12 份 CSV 键集是否完全一致、有没有重复键（缺键会导致切语言显示裸键名）
- 描述里有没有不该出现的「换行 + 括号批注」
- **已登记的特质**（`AddPerk` 里的 id）在 12 份 CSV 里都有 `dsp_<id>_name` + `_description`，且图标 `dsp_<id>.png` 存在
- `mod/` 下有没有 `.bak` / `.tmp` / `.orig` 等会被误发布的文件

> CSV 里还有大量 `dsp_*` 键是物品名、事件名、角色名（如 `dsp_vanessa`、`dsp_new_world_rep_*`），
> 它们不是特质，没有 description 配对、也不需要图标，自检不会拿它们报错。

退出码 0 = 全部通过。**改完 CSV 或加特质后务必跑一遍。**

完整的 5 道构建门禁（Harmony 补丁重载、参数名等）需要游戏反编译产物，只有作者本机能跑，**你在 PR 里说明改了什么即可，合并前作者会跑完整构建。**

---

## 四、新增特质完整清单

这是最容易漏的清单。漏任何一项，玩家侧都会看到显示异常或功能失效。

### 1. 在 `src/StartingOptions.cs` 登记

① **加 id 常量**（顶部 `public const string` 区）：

```csharp
public const string PerkMyPerk = "dsp_my_perk";   // 我的特质 0
```

② **加进 `PerkIds` 数组** —— 不加这里不会被注册。

③ **加 `AddPerk(...)` 调用**（`RegisterPerks` 方法内）：

```csharp
AddPerk(PerkMyPerk, 0, StartingPerk.StartingPerkType.NEUTRAL);
```

> ⚠️ **cost 口径是反的**：`cost` = 消耗的点数（正数 = 花点 = 绿框好处，负数 = 送点 = 红框坏处）。界面显示的是 `-cost`。设计稿写「+1 点」→ 代码 `cost = -1`。
>
> 有互斥特质就加第四个参数：`AddPerk(PerkMyPerk, 0, TYPE, new[] { PerkOther });`，两边都要写。

④ **如果特质需要一次性开局动作**（发初始物资、改存档状态等），在 `ApplySinglePerkStartEffect` 的 switch 里加 case：

```csharp
case PerkMyPerk: MyPerk.GrantAtStart(); break;
```

纯运行期钩子（挂上就生效、不用发东西的）**不需要** case，落 `default` 即可。

### 2. 实现特质逻辑

在 `src/` 下新建 `MyPerk.cs`（或用 Harmony 补丁挂在已有类上）。参考同类特质的写法，注意：

- **幂等**：`GrantAtStart` / `EnsureSetup` 这类方法会被开局、读档、周中发放多次调用，重复调用不能重复发物资。
- **避免静态构造碰本地化**：会被 Harmony 在 `PatchAll` 阶段解析的类，静态构造里**不要**调 `LocHelper` / `LocalizedLines`，否则 mod 整体加载失败。这类补丁要放到 `DeferredPatches` 里懒挂。

### 3. 加本地化文案（12 份 CSV 全部要加）

`mod/Localization/` 下有 12 份 CSV（zh / zh-Hant / en / de / fr / es / it / ja / ko / pl / ptBR / ru），**每份都要加两行**：

```csv
dsp_my_perk_name,我的特质
dsp_my_perk_description,"这里写描述。含英文逗号要用双引号包起来。"
```

- 只按**第一个逗号**切分；值里含 ASCII 逗号必须整体用双引号包起来。
- 12 份键集必须完全一致，否则切到缺键的语言会显示裸键名 `dsp_my_perk_name`。
- 描述里**不要**写「换行 + 括号批注」——那是设计稿给我们看的备注，玩家不该看到（构建门禁 1 会拦）。
- 不会翻译的语言可以先填英文，但**键必须有**。

### 4. 加图标

`mod/Textures/Items/dsp_my_perk.png`，规格：**32×32 纯白剪影、透明底**（游戏自己染色）。

### 5. 白名单归属（重要，最容易漏）

`StarCrossed.AmbitionWhitelist` 是「雄心壮志」周中随机发放的候选池，手工维护。新增特质必须二选一：

- 周中抽到**有意义** → 加进 `src/StarCrossed.cs` 的 `AmbitionWhitelist`
- 周中抽到**没意义**（效果只在开局结算） → 不用加，但构建门禁 5 会报错要求你确认。这时候在 PR 里说明"该特质仅开局有效，不应进周中池"，由作者在 `EXCLUDED` 表里登记。

漏了这步的后果：玩家永远抽不到你的特质，而构建/运行/日志**全都不报错**。

### 6. 跑自检

```bash
python tools/selfcheck.py
.\build.ps1    # 有游戏本体的话
```

---

## 五、PR 检查清单

开 PR 前确认：

- [ ] 从 `main` 建分支，没有把本机路径改动的提交混进去
- [ ] 跑过 `python tools/selfcheck.py`，退出码 0
- [ ] 改了 CSV 的话，12 份都改了；改了 id 的话，`PerkIds` / `AddPerk` / CSV / 图标 / 白名单都对上了
- [ ] commit 信息说明了改了什么、为什么
- [ ] PR 描述里写了**怎么验证**（比如"新开局勾该特质 → 看界面显示"）
- [ ] 如果改了 Harmony 补丁形参，说明参数名是否和游戏方法对得上

---

## 六、注意事项

- **不要往 `mod/` 放 `.bak` / `.tmp` / `.orig` 文件**：2026-11-25 出过事故，备份 CSV 被一起发到工坊，玩家侧所有 mod 文本消失。构建门禁 0 会拦。
- **不要改 `manifest.xml` 的能力集合**：新增能力要先改 manifest 再重新走游戏审批，否则无法热更新。
- **不要提交 DLL**：`mod/TraitsProbablyFun.dll` 和 `src/bin/` 都在 `.gitignore` 里，源码仓库不该带编译产物。
- **不要提交本地机器路径**：见「本地环境」一节。
- **评论/注释请克制**：仓库现有注释很多是内部排障笔记，新代码写清楚"为什么这么做"即可，不必复述历史。

---

## 七、反馈渠道

- **GitHub Issues**：bug、特质点子、咨询都在这里（推荐，方便追踪）
- **Steam 创意工坊页面**：<https://steamcommunity.com/sharedfiles/filedetails/?id=3834226532>

报 bug 时请尽量附上 Player.log 里 `[DeepSpacePawnshop]` / `[DSP]` / `ModLoader` 相关的行，能省掉大量来回。
