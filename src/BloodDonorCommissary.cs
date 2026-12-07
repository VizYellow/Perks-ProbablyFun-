using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace TraitsProbablyFun
{
    /// <summary>
    /// 献血站 → 配给站窗口里的两行：「献血」和「兑换」。
    ///
    /// owner 2026-11-22：献血行动放到配给站界面（不是血袋右键菜单）。
    /// owner 2026-11-23：「不要单独做一个血袋的位置，将其插入原版的供给站列表里」——
    ///   之前是克隆一个格子再 `ignoreLayout` + 手动 `anchoredPosition` 自己找位置，结果压在
    ///   「基础绷带」那一格上面（截图 283×442，血袋和基础绷带重叠）。
    ///
    /// ⚠ 2026-12-01 #89（工坊玩家 Roy：「献血站不生效，血袋无法兑换」）：
    ///   右键菜单那两行传的是 `needDonor = false`（SharedCigarette.cs:298）⇒ 永远不建；
    ///   而配给站这边只做了「献血」，**没有实现「兑换」** ⇒ 「血袋 → 40 额度」根本没有入口。
    ///   本次把「兑换」也做成配给站里的一条独立条目（`BloodDonor.RedeemCommissaryId`），
    ///   发放逻辑复用 `BloodDonor.GrantForty`（不重写数値口径）。
    ///
    /// 结构：
    ///   ① 在 `PlayerStore.Instance.commissaryData.commissaryItemDatas` 里加两条
    ///      （`identifier = "dsp_blood_donor"` 献血 / `"dsp_blood_donor_redeem"` 兑换；
    ///       price 0 / maxStock 1 / mainType "BLOOD"），
    ///      这样原版 `RefreshUI` 的 `GetItemData(id).price`、`GetStock(id)`、`CanBuy(id)` 都认得这两行，
    ///      存档里也会跟着 `commissaryData` 一起序列化；
    ///   ② 克隆列表里最后一个 `CommissaryElement`，**不脱离布局组** —— 交给原版的 LayoutGroup
    ///      把它排在最后一格（没有 LayoutGroup 的极端情况才按最后两格的位移推一格）；
    ///   ③ 按钮重新绑到克隆体自己的 `OnBuyClick`（不依赖原版持久化 UnityEvent 是否重定向），
    ///      点击仍然走原版那条 `CanBuy(id)` → `BuyItem(id)`，我们只在 `CommissaryData.BuyItem` 上
    ///      用 Prefix 把这两个 id 换成「献血 / 兑换」。
    ///
    /// 为什么不能真造一个 id 为 `dsp_blood_donor` 的物品：`DirectoryMaster` 里没有这个 id，
    /// 原版 `BuyItem` 末尾会 `DirectoryMaster.Item(id)` 生成空壳物品塞进柜台。
    /// </summary>
    internal static class BloodDonorCommissary
    {
        internal static bool Active => StartingOptions.Has(StartingOptions.PerkBloodDonor);

        /// <summary>我们要往配给站列表里插的一行。</summary>
        private sealed class Row
        {
            internal readonly string Id;
            internal readonly string ButtonKey;
            internal readonly string GameObjectName;
            internal CommissaryElement Element;

            internal Row(string id, string buttonKey, string goName)
            {
                Id = id; ButtonKey = buttonKey; GameObjectName = goName;
            }
        }

        private static readonly Row DonateRow =
            new Row(BloodDonor.CommissaryId, BloodDonor.ButtonTextKey, "dsp_blood_donor_row");

        private static readonly Row RedeemRow =
            new Row(BloodDonor.RedeemCommissaryId, BloodDonor.RedeemTextKey, "dsp_blood_donor_redeem_row");

        private static Row[] AllRows()
        {
            return new[] { DonateRow, RedeemRow };
        }

        /// <summary>给两行准备数据条目（OpenUI / RefreshUI 都会跑，幂等）。</summary>
        [HarmonyPatch(typeof(CommissaryUIManager), nameof(CommissaryUIManager.OpenUI))]
        internal static class OpenPatch
        {
            private static void Prefix() { EnsureData(); }
            private static void Postfix(CommissaryUIManager __instance) { EnsureRows(__instance); RefreshRows(); }
        }

        [HarmonyPatch(typeof(CommissaryUIManager), nameof(CommissaryUIManager.RefreshUI))]
        internal static class RefreshPatch
        {
            private static void Prefix() { EnsureData(); }
            private static void Postfix(CommissaryUIManager __instance) { EnsureRows(__instance); RefreshRows(); }
        }

        /// <summary>
        /// 点这两行：原版走 `CommissaryElement.OnBuyClick` → `CommissaryData.BuyItem(id)`，
        /// 这里按 id 路由到献血 / 兑换。
        /// </summary>
        [HarmonyPatch(typeof(CommissaryData), nameof(CommissaryData.BuyItem))]
        internal static class BuyItemPatch
        {
            [HarmonyPriority(Priority.High)]   // 必须先于「王尔德的配给站」那个 BuyItem Prefix
            private static bool Prefix(string id)
            {
                if (id == BloodDonor.CommissaryId)
                {
                    BloodDonor.DonateFromCommissary();
                    return false;               // 原版那段会 GetItemData/发物品，不能再跑
                }
                if (id == BloodDonor.RedeemCommissaryId)
                {
                    BloodDonor.RedeemFromCommissary();
                    return false;
                }
                return true;
            }
        }

        // ------------------------------------------------------------------ 数据条目

        private static void EnsureData()
        {
            try
            {
                var store = PlayerStore.Instance;
                var cd = store != null ? store.commissaryData : null;
                if (cd == null || cd.commissaryItemDatas == null) return;

                if (!Active)
                {
                    RemoveEntry(cd, BloodDonor.CommissaryId);
                    RemoveEntry(cd, BloodDonor.RedeemCommissaryId);
                    return;
                }

                bool canDonate = BloodDonor.CanDonateToday();
                bool canRedeem = BloodDonor.HasRedeemableBloodBag();

                EnsureEntry(cd, BloodDonor.CommissaryId, canDonate);
                EnsureEntry(cd, BloodDonor.RedeemCommissaryId, canRedeem);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 献血站：准备配给站条目失败 " + e.Message);
            }
        }

        private static void RemoveEntry(CommissaryData cd, string id)
        {
            for (int i = cd.commissaryItemDatas.Count - 1; i >= 0; i--)
            {
                var d = cd.commissaryItemDatas[i];
                if (d != null && d.identifier == id) cd.commissaryItemDatas.RemoveAt(i);
            }
        }

        private static void EnsureEntry(CommissaryData cd, string id, bool available)
        {
            CommissaryItemData found = null;
            for (int i = cd.commissaryItemDatas.Count - 1; i >= 0; i--)
            {
                var d = cd.commissaryItemDatas[i];
                if (d != null && d.identifier == id) { found = d; break; }
            }

            if (found == null)
            {
                found = new CommissaryItemData
                {
                    identifier = id,
                    price = 0,
                    StockCount = 0,
                    restockPerDay = 0,
                    maxStock = 1,
                    mainType = BloodDonor.CommissaryType,
                };
                cd.commissaryItemDatas.Add(found);
                DiagSwitch.Log(Plugin.LogTag + " 献血站：配给站列表已加入「" + id + "」条目");
            }

            // 每天对账（原版补货/事件补货会动 StockCount，这里按当前条件重新钉死）
            found.price = 0;
            found.restockPerDay = 0;
            found.maxStock = 1;
            found.mainType = BloodDonor.CommissaryType;
            found.StockCount = available ? 1 : 0;
        }

        // ------------------------------------------------------------------ 列表里那两格

        private static void EnsureRows(CommissaryUIManager mgr)
        {
            try
            {
                if (!Active)
                {
                    DestroyRow(DonateRow);
                    DestroyRow(RedeemRow);
                    return;
                }
                foreach (var row in AllRows()) EnsureRow(mgr, row);
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 献血站：插配给站格失败 " + e.Message);
            }
        }

        private static void EnsureRow(CommissaryUIManager mgr, Row row)
        {
            try
            {
                if (row.Element != null && row.Element.gameObject != null) return;

                var parent = mgr != null ? mgr.elementParent : null;
                if (parent == null) return;

                // 模板 = 列表里最后一个格子（我们排到它后面，交给布局组）
                CommissaryElement last = null;
                CommissaryElement prev = null;
                foreach (Transform ch in parent.transform)
                {
                    if (ch == null) continue;
                    var e = ch.GetComponent<CommissaryElement>();
                    if (e == null) continue;
                    prev = last;
                    last = e;
                }
                if (last == null) return;

                var clone = UnityEngine.Object.Instantiate(last.gameObject, parent.transform);
                clone.name = row.GameObjectName;
                var el = clone.GetComponent<CommissaryElement>();
                if (el == null)
                {
                    UnityEngine.Object.Destroy(clone);
                    return;
                }

                el.id = row.Id;                      // 数据条目同名，原版 RefreshUI / CanBuy / GetStock 都认

                row.Element = el;                    // 先登记，后面 el.Register() 会同步触发 RefreshUI（防递归重建）

                // 布局：交给原版那个流式布局组，顺带把「多一格」算好
                try { PlaceLikeNextCell(clone.transform, last.transform, prev != null ? prev.transform : null); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 献血站：给配给站格定位失败 " + e.Message); }
                try { FitOneRow(parent); }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 献血站：算一行布局失败 " + e.Message); }

                // 按钮绑到克隆体自己的 OnBuyClick（原版那条路：CanBuy → BuyItem → 我们的 Prefix）。
                // 用「整个事件换成新的」而不是 RemoveAllListeners —— 后者只清运行时监听，
                // 清不掉 prefab 里序列化的持久事件（那条若没被 Instantiate 重定向回克隆体，
                // 点一下会顺手买走模板那格的东西）。
                try
                {
                    if (el.buyButton != null)
                    {
                        el.buyButton.onClick = new Button.ButtonClickedEvent();
                        el.buyButton.onClick.AddListener(el.OnBuyClick);
                    }
                }
                catch (Exception e) { Debug.LogWarning(Plugin.LogTag + " 献血站：绑配给站按钮失败 " + e.Message); }

                // 让原版的 commissaryElements 也管这一行（Start() 里还会再注册一次，重复无害）
                try { el.Register(); } catch { }

                RefreshRow(row);
                // 原版那些格子的文字有「原件作者文字」在 Start/OnEnable 里回填（ProductName「基础绷带」、
                // 按钮「购买」），会在我们赋值之后又把文字盖回去 —— 下一帧再钉一次（玩家报：
                // 「叫基础绷带、按钮是购买，点击后才变成献血」）。
                try { DspRunner.Run(Reassert()); } catch { }
                LogStructure(clone, parent);
                DiagSwitch.Log(Plugin.LogTag + " 献血站：配给站格已插进列表（" + row.Id + "）");
            }
            catch (Exception e)
            {
                Debug.LogWarning(Plugin.LogTag + " 献血站：插配给站格失败 " + e.Message);
            }
        }

        /// <summary>
        /// 下一帧（再下一帧）重新钉一次文字。
        /// 原版格子里的 ProductName / 按钮标签是 prefab 上的作者文字，克隆体会在 Start/OnEnable
        /// 之后把我们写的值盖回「基础绷带 / 购买」（玩家 2026-11-23 报的现象）。
        /// </summary>
        private static System.Collections.IEnumerator Reassert()
        {
            yield return null;
            RefreshRows();
            yield return null;
            RefreshRows();
        }

        /// <summary>
        /// 让所有格子排在同一行：原版容器是 `AdvancedHorizontalFlowLayoutGroup`（等比放不下就换行），
        /// 7 格本来就刚好填满，多一格一定掉到第二行、跑到面板底框外面。
        /// 这里按它的算法把 spacingX 收到刚好塞下 n 格：
        ///   `padL + padR + ΣpreferredWidth + n × spacingX ≤ 容器宽`
        /// 同时把 `justifyContent` 从 EvenlyDistributed 换成 Center —— EvenlyDistributed 会就地改写
        /// spacingX 且按 `(行内格数-1)` 做除法，最后一行只剩 1 格时会算出 +∞，把整块布局搞崩。
        /// </summary>
        private static void FitOneRow(GameObject parent)
        {
            if (parent == null) return;
            var lg = parent.GetComponent<AdvancedHorizontalFlowLayoutGroup>();
            if (lg == null)
            {
                DiagSwitch.Log(Plugin.LogTag + " 献血站：配给站容器上没有 AdvancedHorizontalFlowLayoutGroup，布局按原样");
                return;
            }

            bool changed = false;
            if (lg.justifyContent != AdvancedHorizontalFlowLayoutGroup.JustifyOptions.Center)
            {
                lg.justifyContent = AdvancedHorizontalFlowLayoutGroup.JustifyOptions.Center;
                changed = true;
            }

            var rt = parent.transform as RectTransform;
            if (rt == null) return;
            float width = rt.rect.width;
            float padL = lg.padding.left;
            float padR = lg.padding.right;
            float sum = 0f;
            int n = 0;
            foreach (Transform ch in parent.transform)
            {
                var crt = ch as RectTransform;
                if (crt == null) continue;
                sum += LayoutUtility.GetPreferredSize(crt, 0);
                n++;
            }
            if (n <= 0) return;

            float spacing = (width - padL - padR - sum) / (float)n;
            if (spacing < 0f) spacing = 0f;
            if (Mathf.Abs(lg.spacingX - spacing) > 0.01f)
            {
                lg.spacingX = spacing;
                changed = true;
            }

            if (changed) LayoutRebuilder.ForceRebuildLayoutImmediate(rt);

            DiagSwitch.Log(Plugin.LogTag + " 献血站：配给站一行布局 容器宽=" + width + " 内边距=" + padL + "/" + padR
                      + " 格子数=" + n + " 宽度和=" + sum + " spacingX=" + lg.spacingX
                      + " 一行装得下=" + (padL + padR + sum + n * lg.spacingX <= width + 0.5f));
        }

        private static void DestroyRow(Row row)
        {
            if (row.Element == null) return;
            try
            {
                if (row.Element.gameObject != null) UnityEngine.Object.Destroy(row.Element.gameObject);
            }
            catch { }
            row.Element = null;
        }

        /// <summary>
        /// 有 LayoutGroup（原版就是靠它排这些格子的）→ 什么都不做，跟着最后一格顺位。
        /// 没有布局组（极端情况）→ 按"最后两格的位移"推一格；只剩一格时按高度往下推。
        /// </summary>
        private static void PlaceLikeNextCell(Transform cloneT, Transform lastT, Transform prevT)
        {
            var clone = cloneT as RectTransform;
            var last = lastT as RectTransform;
            if (clone == null || last == null) return;
            if (cloneT.parent != null && cloneT.parent.GetComponent<LayoutGroup>() != null) return;

            Vector2 step;
            var prev = prevT as RectTransform;
            if (prev != null) step = last.anchoredPosition - prev.anchoredPosition;
            else step = new Vector2(0f, -(last.rect.height + 10f));

            clone.anchorMin = last.anchorMin;
            clone.anchorMax = last.anchorMax;
            clone.pivot = last.pivot;
            clone.sizeDelta = last.sizeDelta;
            clone.localScale = last.localScale;
            clone.anchoredPosition = last.anchoredPosition + step;
        }

        // ------------------------------------------------------------------ 文字 / 图标

        private static void RefreshRows()
        {
            foreach (var row in AllRows()) RefreshRow(row);
        }

        private static void RefreshRow(Row row)
        {
            var el = row.Element;
            if (el == null) return;
            try
            {
                if (el.productName != null)
                {
                    string n = null;
                    try { n = LocHelper.GetLocalizedItem("item_blood_bag_name"); } catch { }
                    el.productName.text = string.IsNullOrEmpty(n) ? "血袋" : n;
                }
                if (el.price != null)
                {
                    // 献血行：显示今天还能不能献（复用已有键，不新增文案）。
                    // 兑换行：留空 —— 按钮上已经写着「兑换」，不重复占一列（也避免新增文案键）。
                    el.price.text = row == DonateRow
                        ? (BloodDonor.CanDonateToday()
                            ? Txt.Get("dsp_blood_donor_daily")        // 每日限一次
                            : Txt.Get("dsp_blood_donor_row_done"))    // 今天已经献过血了
                        : "";
                }
                if (el.stock != null) el.stock.text = "";
                try
                {
                    var label = el.buyButton != null
                        ? el.buyButton.GetComponentInChildren<TMPro.TextMeshProUGUI>(true)
                        : null;
                    if (label != null) label.text = Txt.Get(row.ButtonKey);
                }
                catch { }
                try { SetIcon(el); } catch { }
            }
            catch { }
        }

        /// <summary>把「图标」那个 Image 换成血袋：取面积最小的非按钮 Image（底板比图标大）。</summary>
        private static void SetIcon(CommissaryElement el)
        {
            if (el == null) return;
            Sprite sprite = null;
            try { sprite = RenderHandler.TryLoadFromAtlas("Items/items_medical", "blood_bag"); } catch { }
            if (sprite == null)
            {
                try { sprite = RenderHandler.LoadFromAtlas("Items/items_medical", "blood_bag"); } catch { }
            }
            if (sprite == null)
            {
                DiagSwitch.Warn(Plugin.LogTag + " 献血站：加载血袋图标失败（Items/items_medical / blood_bag）");
                return;
            }

            Image best = null;
            float bestArea = float.MaxValue;
            foreach (var img in el.GetComponentsInChildren<Image>(true))
            {
                if (img == null) continue;
                if (el.buyButton != null && img.transform.IsChildOf(el.buyButton.transform)) continue;
                if (img.transform == el.transform) continue;
                var r = img.rectTransform.rect;
                float area = Mathf.Abs(r.width * r.height);
                if (area < bestArea) { bestArea = area; best = img; }
            }
            if (best != null && best.sprite != sprite)
            {
                best.sprite = sprite;
                best.enabled = true;
            }
        }

        /// <summary>
        /// 一次性诊断：把这一格的容器布局组 / 每个 TMP / 每个 Image 打进日志。
        /// 玩家再报「按钮还写购买」「图不对」「位置不对」时，先看这行就知道该改哪个节点。
        /// </summary>
        private static void LogStructure(GameObject clone, GameObject parent)
        {
            try
            {
                var sb = new System.Text.StringBuilder();
                var lg = parent != null ? parent.GetComponent<LayoutGroup>() : null;
                sb.Append("献血站：配给站格结构 容器=" + (parent != null ? parent.name : "?")
                          + " 布局组=" + (lg != null ? lg.GetType().Name : "无")
                          + " 容器子物体=" + (parent != null ? parent.transform.childCount : -1));
                foreach (var t in clone.GetComponentsInChildren<TMPro.TextMeshProUGUI>(true))
                {
                    if (t == null) continue;
                    sb.Append("\n  TMP [" + t.transform.name + "] = 「" + t.text + "」");
                }
                foreach (var img in clone.GetComponentsInChildren<Image>(true))
                {
                    if (img == null) continue;
                    var r = img.rectTransform.rect;
                    sb.Append("\n  Img [" + img.transform.name + "] " + r.width + "x" + r.height
                              + " sprite=" + (img.sprite != null ? img.sprite.name : "null"));
                }
                var comps = new System.Text.StringBuilder();
                foreach (var c in clone.GetComponentsInChildren<Component>(true))
                {
                    if (c == null) continue;
                    if (c is Transform || c is CommissaryElement) continue;
                    comps.Append(c.GetType().Name + " ");
                }
                sb.Append("\n  组件: " + comps);
                DiagSwitch.Log(Plugin.LogTag + sb.ToString());
            }
            catch { }
        }
    }
}
