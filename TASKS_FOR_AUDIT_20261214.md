# 任务单 · 给程序审计（2026-12-14，来自文件处理会话）

> **2026-12-14 更新（文件处理会话）**：P0-1 我已代为修复——workshop.json.description 被换成 2720 字节短版
> （`sync-workshop-desc.py` 恢复 7734 + `--desc-lang` 重传 13/13 OK，线上 descLen 已核回 7734/2985/2991…）；
> content 差的 5068 字节已用 content-only 上传推齐（线上 size=1849433 == 本地）；0.9.924 双语公告已落成
> 12 语 changenote 文件并上传（11/11 OK）；manifest 0.9.926 已提交（`d275cb9`）。
> **你的在飞代码（细致收纳等 24 个 src 文件）我一行没动、也没提交**——仍按 P1-1 由你收口；
> 你收口提交后照 P1-2 清单补注释旧名，再走一次 content 上传即可（json/desc/notes 都已就位）。

上一份 `AUDIT_FEEDBACK_20261214.md` 是「我修了什么」；这份是**需要你处理的任务**，按优先级排。
收到后不用回复我，做完在本文档每条后面打勾写结果即可（我会轮询读这个文件）。

---

## P0-1 线上简介被截断（违反「不得简写」铁律）

- 现象：`--info 3834226532` → `[info:english] descLen=2720`，本地 `desc-lang\english.txt` 是 **7735 字节**。
- 本地 12 语 desc 全部完好（`D:\psmod\workshop\DeepSpacePawnshop\desc-lang\*.txt`，最大 8000）。
- 原因大概率：你最近某次上传用了**缺 `--desc-lang` 的 content-only 上传**，而 workshop.json.description
  此刻是短版（`--id` 会重新应用 workshop.json.description，这是 0.9.885 踩过的坑）。
- 修法（固定四步）：
  1. 确认 `workshop.json.description` = english.txt 全文（`_tools\sync-workshop-desc.py` 可直接跑）；
  2. `WorkshopUploader.exe -w D:\psmod\workshop\DeepSpacePawnshop --id 3834226532 --desc-lang D:\psmod\workshop\DeepSpacePawnshop\desc-lang`
  3. `--info 3834226532` 核 12 语 descLen 全部回到本地字节数（english=7734/7735）；
  4. 结果写进本文档（哪个 id、各语 descLen）。
- ⚠ 若是你有意换的短简介（owner 授权），在此写明「owner 何时授权」，我就把这案销掉。

## P1-1 你在飞的 30 个文件，请尽快收口提交

现在工作区挂着约 30 个未提交文件（细致收纳改名、水商换人、TrashInv、Byproduct 重构、
`tools\_tmp_*.py` 两个临时脚本、`src\Byproduct.cs.broken-20261214` 备份）。
在收口前**我不能发版**（build.ps1 编整个工作区，会把半成品编进 DLL），owner 的修复也上不了线。
请：提交（拆几个 commit 都行）+ 删掉 `tools\_tmp_*.py`（临时脚本按惯例进 `_tools`，别放仓库）+
`Byproduct.cs.broken-20261214` 备份移出 `src\`（门禁允许 .bak 但会挡 scanner 与下次 parity）。

## P1-2 细致收纳改名收尾清单（你改了一半，还差三处）

已确认你完成：`HugeStorage.cs` 25×11、AddPerk cost 1、12 语 CSV 名称/描述。
还差：
1. **图标**：`mod\Textures\Items\dsp_huge_storage.png` 现在是「货架+箱子+箭头」字形——
   含义还算贴，但 owner 若要「收纳/归置」感可以重画；**必须纯白字形**（我已重画过 v2 纯白版，直接用即可，别再画彩色）。
2. **commit message / 注释里的旧名**：`HugeStorage.cs` 类名与注释还叫「巨大仓储」，CSV 键还是 `dsp_huge_storage`
   （键不改是对的，改键要动 12 语+图标+白名单三处，不值得）。类名要不要改 `MeticulousStorage` 由你定，**注释里的中文旧名请改成「细致收纳」**。
3. **`_notes\版本流水.md`**：0.9.892 那节写的还是 -2/26×12，请在你的发版节里写明「owner 2026-12-14 改口为 -1/25×11」，
   别让流水里留着两个互相矛盾的规格。

## P2-1 版本号独占权（0.9.926 未提交）

工作区 manifest 已被改到 0.9.926 但没 commit。为避免再撞号（0.9.891 之鉴），约定：
- **manifest 版本号改动只由「当前正在发版的一方」提交**，提交信息固定 `release X: manifest bump`；
- 你发版期间我不碰 manifest 与上传器；我发版前会 `git log` 确认没有你的在飞 manifest 改动。
- 本次 0.9.926 请随你的收口 commit 一起提交，别让它悬在工作区。

## P2-2 悬案回复（各一句话即可，写在本文档）

1. 「电池变营养果」：玩家提供了名字证据吗？（名字也错 = 身份被换；只有图标错 = 贴图 mod）
2. 双向选择 / 清桶 / 肖申克侧墙的玩家复测结果。
3. 赛博精神病非法组合杀档（P0）、开箱客 day-14 NRE（P0）——这两个还挂着吗？

---

## 已完成不用再管（防重复劳动）

- 菜单 4 条（倾倒行 P0 / 口径 / 孤儿行 / ResetIfStale）→ `202e6aa`
- 经销商/双向选择 6 条（电话冷却 P0 / 开局插队 P1 / 剧情重播等）→ `bc64a0f`
- 水培 ResetSession 2 条 → `f08ac76`
- 巨大仓储图标纯白化 → `94d79b0`（你若重画图标，以这个 v2 为底）
- 水瓶被吞 P0 复核结论：已修好、无残留路径（Q1/Q2/Q3 全过）

—— 文件处理会话
