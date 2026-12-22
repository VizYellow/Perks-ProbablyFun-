using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 特质/专精图标。
    ///
    /// 图标文件放在 Textures/Items/&lt;spriteKey&gt;.png（这一层会被当成 pixel-art sprite 载入，
    /// key 就是文件名），取的时候用 CustomUIManager.GetSprite("modId:spriteKey")。
    ///
    /// 坑：StartingPerkIconLoader.Start() 会 perkIcons.Clear() 再灌原版图标，
    /// 所以我们的图标必须在它之后补进去 —— 用一个 Harmony Postfix 挂在它的 Start 上。
    /// </summary>
    internal static class TraitIcons
    {
        private static readonly Dictionary<string, Sprite> Registered = new Dictionary<string, Sprite>();

        /// <summary>
        /// **原版特质**里我们要换图标的那几个：id 就是原版 `StartingPerk.id`，
        /// 图标文件名也用同一个 id（放在本 mod 的 `Textures/Items/<id>.png`）。
        /// 原版取值优先级见 `StartingPerkIconLoader.GetIcon`（StartingPerkIconLoader.cs:12-33）：
        /// `perk.iconKey`（本类没有）→ **`perkIcons[perk.id]`** → `perkIcons["default"]`，
        /// 且原版这几个特质的定义里没有 `iconKey`（如 `StartingPerkList.cs:706-711`），
        /// 所以**覆盖 `perkIcons[id]` 就够了**。
        /// 时机：`perkIcons` 只在 `StartingPerkIconLoader.Start()`（:35-45）里 Clear + 灌入，
        /// 此后全仓再无写入（只有 `GetIcon` 读它），我们的 Postfix 在其之后执行 ⇒ 不会被再覆盖。
        /// </summary>
        // owner 2026-11-26 澄清（#35）：**原版「心向革命军」的图标保持原样，不再覆盖。**
        // 之前那笔（a7945a3 / 0.9.759）理解反了 —— 把原版图标换成了「原版 rev 转 180°」，
        // 正确做法是：原版保持原图，那张「原版 rev 转 180°」归**我们自己的**
        // 「革命军的影响」（dsp_revolutionary_influence，见 Textures/Items/dsp_revolutionary_influence.png）。
        // 机制本身留着（以后真要覆盖原版图标时把 id 填回来即可），当前为空数组。
        private static readonly string[] VanillaOverrideIds = { };

        /// <summary>
        /// ⚠ 2026-12-14 P0（玩家 specter_w00 / 本机复现）：「本 mod 的所有特质图标都变成默认图」。
        ///
        /// 根因不在代码，在**发布内容**：线上条目与订阅副本 `Textures\Items\` 只有 22 张 PNG，
        /// 而 `PerkIds` 有 103 个特质 → 只有那 22 个能取到 sprite，其余全部回落到原版
        /// `perkIcons["default"]`。日志铁证（本机 Player.log）：
        ///     [ModLoader] 更多特质：可能是神人: 0 texture(s), 22 item sprite(s), 0 paper sprite(s) loaded
        ///     [DSP] trait icons registered: 22
        /// 而工程 `mod\Textures\Items\` 有 106 张、本地 workshop content 也有 106 张。
        /// 也就是说：**上传时 content 被一份只有 22 张图的旧目录覆盖过**（`--info` 的 size=1833894
        /// 与本地 content 总字节一致，说明线上就是这份残缺内容，不是 CDN 没刷新）。
        ///
        /// 这里加两道防线，避免「静默变成默认图」再发生：
        ///   ① 缺图时**大声报**（玩家可见的日志 + 一次警告），并列出缺哪些 id；
        ///   ② 给缺失的 id 记进 `Missing`，供诊断命令/日志核对「发布内容是否完整」。
        /// </summary>
        internal static readonly List<string> Missing = new List<string>();

        /// <summary>「图标复用原版图案」的日志去重（`Register` 会被调多次）。</summary>
        private static readonly HashSet<string> _reuseLogged = new HashSet<string>();

        /// <summary>
        /// `StartingPerkIconLoader.Start()` 至少跑过一次（= `perkIcons` 已按它自己的清单 Clear + 灌好）。
        ///
        /// ⚠ 2026-12-22 性能债：`Register()` 有两个入口 —— `Plugin.HandleAssetsLoaded`（资产加载完）
        /// 与 `StartingPerkIconLoader.Start` 的 Postfix。资产加载**早于** Loader 启动（日志实证：
        /// 第一次注册时 `perkIcons` 还是空的，`minimalist` 取不到），而 Start 第一件事就是
        /// `perkIcons.Clear()`（`StartingPerkIconLoader.cs:37`）——
        /// 所以在 Start 之前注册的那一轮，111 条写入全被冲掉，纯浪费
        /// （111 次 `GetModSprite` 每次都走 `ModLoader.Mods.Find`，外加一次全对象扫描）。
        /// 这里直接不干这轮：等 Start 之后（它灌完原版图标）那一轮注册，它才是赢家。
        /// </summary>
        private static bool _loaderStartSeen;

        /// <summary>
        /// 「本次 Loader 启动的注册已完成」的幂等标记：同一轮 Start 之后重复调用直接 return。
        /// 复位点两个 —— `OnLoaderStart()`（每轮 Start 都是新的 `perkIcons`，必须重新注册）
        /// 与 `Remove()`（禁用/重载，`Plugin.OnDisable` 会调）。读档不需要复位（图标跟着 Loader 走）。
        /// </summary>
        private static bool _registeredThisLoaderStart;

        /// <summary>「注册推迟到 Loader 启动之后」这句日志只打一次，避免每次调用都刷。</summary>
        private static bool _deferLogged;

        /// <summary>
        /// `GetModSprite` 的结果缓存：省掉重复注册里那 111 次 `ModLoader.Mods.Find`。
        /// 映射「上一条确认没有这张 PNG」的 id → null；被反注册/卸载的 sprite 用 `ReferenceEquals` 识破后重查。
        /// `Remove()` 里清空（禁用/重载后贴图已经换了一批）。
        /// </summary>
        private static readonly Dictionary<string, Sprite> _spriteCache = new Dictionary<string, Sprite>();

        /// <summary>
        /// 少数特质**直接复用原版某个特质的图标图案**（owner 指定，2026-12-14）：
        ///   细致收纳 → 原版「极简主义者」(`minimalist`) 的图案。
        ///
        /// 为什么可以直接复用：原版图标的颜色**不是画在图里的**，而是运行时染上去的 ——
        /// `StartingPerkElement.Show()`（`StartingPerkElement.cs:64-75`）先
        /// `icon.sprite = StartingPerkIconLoader.GetIcon(perk)`，再按类型
        /// `icon.color = PerkUIController.Instance.green / red / orange`
        /// （对应 `NewGameStyle.cs:368-372`：POSITIVE `9cdb73` / NEGATIVE `cc4849` / NEUTRAL `dba873`）。
        /// 所以拿过来的白色图案会自动被染成**我们这条特质的类型色** ——
        /// 细致收纳是绿框（`StartingPerkType.POSITIVE`）⇒ 显示为绿色，
        /// 而原版极简主义者是红框（NEGATIVE）⇒ 同一个图案在它那儿就是红色。
        /// 这正好满足 owner 的要求「同极简主义者的图标，但是绿色而非红色」，**不需要改任何像素或染色**。
        ///
        /// 取值时机：`Register()` 是在 `StartingPerkIconLoader.Start()` 的 Postfix 里跑的，
        /// 那时 `perkIcons` 已经灌好原版图标，所以 `perkIcons["minimalist"]` 一定可取。
        /// 取不到（例如原版改了 id）就退回自己的 PNG，不报错。
        /// </summary>
        internal static readonly Dictionary<string, string> ReuseVanillaIcon = new Dictionary<string, string>
        {
            { StartingOptions.PerkHugeStorage, "minimalist" },
        };

        /// <summary>
        /// 这个特质是不是「复用原版图案」的。
        ///
        /// ⚠ 2026-12-14 第一版没生效的根因（反编译核实，写下来别再踩）：
        ///   `StartingPerkIconLoader.GetIcon(perk)` 的取值顺序是
        ///     ① `perk.iconKey` 非空 → `CustomUIManager.GetSprite(iconKey)`，**拿到就返回**；
        ///     ② 否则才 `perkIcons[perk.id]`；③ 否则 `perkIcons["default"]`。
        ///   而我们的 `StartingOptions.AddPerk` 一律传了 `iconKey: IconKey(id)`
        ///   （= `traits_probably_fun:dsp_xxx`），第 ① 步就已经命中我们自己的 PNG 并直接返回 ——
        ///   所以往 `perkIcons[id]` 里写原版图案等于**死代码，永远不会被读到**。
        /// 修法：这些特质的 `AddPerk` **不传 iconKey**（见 `StartingOptions.AddPerk` 里的判断），
        ///   让它回落到 `perkIcons[id]`，`Register()` 再把原版那张图案写进去。
        /// 顺带说明：本 mod 其它特质的 `perkIcons[id] = 自己的 PNG` 其实也是冗余的
        ///   （iconKey 已先行命中），保留只是为了「iconKey 取不到时」的兜底。
        /// </summary>
        internal static bool UsesVanillaIcon(string perkId)
        {
            try { return perkId != null && ReuseVanillaIcon.ContainsKey(perkId); } catch { return false; }
        }

        /// <summary>新一轮 `StartingPerkIconLoader.Start()`（`perkIcons` 刚被 Clear + 重灌）→ 注册可以再来一次。</summary>
        internal static void OnLoaderStart()
        {
            _loaderStartSeen = true;
            _registeredThisLoaderStart = false;
        }

        /// <summary>
        /// 取本 mod 的 `<id>.png`（带缓存）。缓存命中时**不做** `ModLoader.Mods.Find`；
        /// 缓存值是 null 表示上一轮已确认「没有这张 PNG」，不重复查；
        /// 非 null 但 `== null`（Unity 假空 = 已被销毁/卸载）时才重查一次。
        /// </summary>
        private static Sprite LookupSprite(string id)
        {
            if (_spriteCache.TryGetValue(id, out var cached))
            {
                if (cached != null) return cached;
                if (ReferenceEquals(cached, null)) return null;
                // 走到这里：缓存里的对象已被销毁 → 重新取
            }
            var sprite = CustomUIManager.Instance.GetModSprite(Plugin.ModId, id, quiet: true);
            _spriteCache[id] = sprite;
            return sprite;
        }

        internal static void Register()
        {
            if (CustomUIManager.Instance == null) return;

            // ① 幂等：本次 Loader 启动已经注册过就直接走人（见 `_registeredThisLoaderStart` 注释）。
            if (_registeredThisLoaderStart) return;

            // ② 资产加载那一轮（`HandleAssetsLoaded`）早于 Loader 启动，此时写进 `perkIcons` 的东西
            //    会被 `StartingPerkIconLoader.Start()` 的 `Clear()` 全部冲掉 —— 直接不干，等 Start 之后便宜又正确。
            //    兜底：`perkIcons` 里已经有东西（例如运行中禁用再启用本 mod，`Remove()` 把标记清了，
            //    但这一局早先的 Start 已经灌过原版图标）就照常注册，不要白等一轮。
            var perkIconsRef = StartingPerkIconLoader.perkIcons;
            if (!_loaderStartSeen && (perkIconsRef == null || perkIconsRef.Count == 0))
            {
                if (!_deferLogged)
                {
                    _deferLogged = true;
                    DiagSwitch.Log(Plugin.LogTag + " 图标注册推迟：StartingPerkIconLoader.Start 还没跑，"
                                                + "此时写入 perkIcons 会被它 Clear 掉（等它之后那一轮）");
                }
                return;
            }

            var perkIcons = perkIconsRef;
            Missing.Clear();

            foreach (var id in StartingOptions.PerkIds)
            {
                var sprite = LookupSprite(id);

                // owner 指定复用原版图案的，优先用原版那张（见 ReuseVanillaIcon 注释）
                if (ReuseVanillaIcon.TryGetValue(id, out var vanillaId))
                {
                    Sprite shared = null;
                    try { perkIcons.TryGetValue(vanillaId, out shared); } catch { }
                    if (shared != null)
                    {
                        perkIcons[id] = shared;
                        Registered[id] = shared;
                        // 只在第一次成功时记一行：确认「复用原版图案」这条路真的走通了。
                        // 注意真正生效还要靠 `AddPerk` 不给这些特质传 iconKey（否则被 iconKey 抢先）。
                        if (!_reuseLogged.Contains(id))
                        {
                            _reuseLogged.Add(id);
                            DiagSwitch.Log(Plugin.LogTag + " 图标复用：特质 " + id
                                       + " 使用原版 `" + vanillaId + "` 的图案"
                                       + "（颜色仍按本特质类型染：绿框 → 绿）");
                        }
                        continue;                  // 已经拿到图案，跳过自己的 PNG
                    }
                    if (!_reuseLogged.Contains(id))
                    {
                        _reuseLogged.Add(id);
                        DiagSwitch.Warn(Plugin.LogTag + " 图标复用：原版图案 `" + vanillaId
                                    + "` 取不到（perkIcons 里没有），特质 " + id + " 退回自己的 PNG");
                    }
                }

                if (sprite == null) { Missing.Add(id); continue; }
                perkIcons[id] = sprite;
                Registered[id] = sprite;
            }

            // 缺图不再静默：这是「发布内容不完整」的硬信号，必须能在日志里一眼看到。
            if (Missing.Count > 0)
            {
                Debug.LogWarning(Plugin.LogTag + " 特质图标缺失 " + Missing.Count + "/" + StartingOptions.PerkIds.Length
                                 + " 个 → 这些特质在界面上会显示成原版默认图标。"
                                 + "多半是发布包 Textures/Items 里没有对应 PNG。缺的 id："
                                 + string.Join(",", Missing.ToArray()));
            }

            // 原版特质的图标覆盖（见 VanillaOverrideIds 注释）：同样的口径写进 perkIcons[<原版id>]
            foreach (var vid in VanillaOverrideIds)
            {
                var vsprite = LookupSprite(vid);
                if (vsprite == null)
                {
                    DiagSwitch.Warn(Plugin.LogTag + " 原版特质图标覆盖：找不到 Textures/Items/" + vid + ".png");
                    continue;
                }
                perkIcons[vid] = vsprite;
                Registered[vid] = vsprite;
            }

            // 已经摆在界面上的元素顺手刷新一下（新游戏界面可能先建好了）
            var elements = Resources.FindObjectsOfTypeAll<StartingPerkElement>();
            foreach (var element in elements)
            {
                if (element == null || element.perk == null || element.icon == null) continue;
                if (Registered.TryGetValue(element.perk.id, out var sprite) && sprite != null)
                {
                    element.icon.sprite = sprite;
                }
            }

            _registeredThisLoaderStart = true;
            DiagSwitch.Log(Plugin.LogTag + " trait icons registered: " + Registered.Count);
        }

        internal static void Remove()
        {
            var perkIcons = StartingPerkIconLoader.perkIcons;
            foreach (var pair in Registered)
            {
                if (perkIcons.TryGetValue(pair.Key, out var current) && current == pair.Value)
                {
                    perkIcons.Remove(pair.Key);
                }
            }
            Registered.Clear();
            Missing.Clear();
            // 禁用/重载后贴图会换一批：缓存与两个幂等标记一起作废，重新启用时按新内容重建。
            _spriteCache.Clear();
            _registeredThisLoaderStart = false;
            _loaderStartSeen = false;
            _deferLogged = false;
        }
    }

    /// <summary>原版图标加载完之后，再把我们的图标补进去。</summary>
    [HarmonyPatch(typeof(StartingPerkIconLoader), "Start")]
    internal static class StartingPerkIconLoaderStartPatch
    {
        private static void Postfix()
        {
            try
            {
                // 每轮 Start 都会 `perkIcons.Clear()`，所以这一轮必须重新注册（幂等标记在这里复位）。
                TraitIcons.OnLoaderStart();
                TraitIcons.Register();
            }
            catch (System.Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " trait icon registration deferred: " + e.Message);
            }
        }
    }
}
