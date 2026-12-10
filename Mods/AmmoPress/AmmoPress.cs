using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using CUCoreLib.Registries;
using UnityEngine;
using HarmonyLib;

namespace AmmoPress
{
    /// <summary>
    /// 散装子弹装填 / 压子弹
    ///  1) 弹壳收集器：工业警戒色的 12 号霰弹盒，120 发，塑料块 ×1 合成
    ///  2) F 键标记的弹匣，附近有散装弹时自动压弹
    /// 不自动收集弹壳——弹壳要手动取出来做子弹。
    /// </summary>
    [BepInPlugin("com.local.ammopress", "散装子弹装填", "2.10.7")]
    public class Plugin : BaseUnityPlugin
    {
        internal const string ShellCollector = "shellcollector";
        internal const int ShellCapacity = 120;

        /// <summary>拾取区所在的层（空层，与 Item 层互开，见层矩阵 row 7/11）</summary>
        internal const int ZoneLayer = 11;

        /// <summary>已装配的收集器，脉冲拾取时从这里挑目标，避免全场扫描</summary>
        internal static readonly List<AmmoScript> Collectors = new List<AmmoScript>();

        /// <summary>
        /// 专属弹种：AmmoType 只有 Pistol/Rifle/Shotgun，枚举允许未定义值，
        /// 用 99 代表"空弹壳"，避免被霰弹枪（Shotgun=2）当成实弹吃进去。
        /// </summary>
        internal const int CasingAmmoType = 99;

        internal static GunScript.AmmoType Casing => (GunScript.AmmoType)CasingAmmoType;

        internal static Plugin Instance;
        internal static BepInEx.Logging.ManualLogSource Log;
        internal static ConfigEntry<bool> AutoFill;
        internal static ConfigEntry<float> AutoFillRadius;
        internal static ConfigEntry<float> PulseInterval;
        internal static ConfigEntry<float> PulseSize;
        internal static ConfigEntry<float> PickupDelay;

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            AutoFill = Config.Bind("通用", "AutoFillMagazine", true,
                "自动把附近的散装子弹压进未满的弹匣（仅对 F 键标记收藏的弹匣生效）。");
            AutoFillRadius = Config.Bind("通用", "AutoFillRadius", 6f,
                "自动压弹的搜索半径（米）。");
            PulseInterval = Config.Bind("通用", "ShellPulseInterval", 0.3f,
                "（已废弃）旧版脉冲间隔，现改为常驻触发器，此项不再生效。");
            PulseSize = Config.Bind("通用", "ShellPulseSize", 9f,
                "透明触发箱的边长（格）。9 格可覆盖弹壳从枪口到落地的全部范围。");
            PickupDelay = Config.Bind("通用", "ShellPickupDelay", 0.75f,
                "弹壳被触发箱检测到后，延迟多久收进收集器（秒）。留出抛壳飞行的时间；"
                + "检测到就锁定，之后即使被后坐力冲远或玩家跑开也照收。");

            gameObject.AddComponent<AutoFiller>();
            gameObject.AddComponent<ShellPulseZone>();
            try
            {
                var h = new Harmony("com.local.ammopress.patch");
                h.PatchAll(typeof(CollectorSetupPatch));
                h.PatchAll(typeof(SaveLoadGuardPatch));
                h.PatchAll(typeof(CasingPatch));
                h.PatchAll(typeof(UnloadCasingPatch));
                h.PatchAll(typeof(AmmoTypeToCasingPatch));
                Logger.LogInfo("补丁已应用: 收集器装配 / 弹壳弹药化 / 取出弹壳");
            }
            catch (Exception e) { Logger.LogWarning("补丁失败: " + e.Message); }
            StartCoroutine(Init());
        }

        private IEnumerator Init()
        {
            float waited = 0f;
            // 不设硬性超时：主菜单可能停留很久，物品表要等进世界才建立
            while (!HasItems())
            {
                waited += 1f;
                if (Mathf.Abs(waited % 60f) < 0.01f)
                    Logger.LogInfo("仍在等待物品表（已 " + Mathf.RoundToInt(waited) + " 秒）");
                yield return new WaitForSecondsRealtime(1f);
            }
            Logger.LogInfo("物品表就绪（等待 " + Mathf.RoundToInt(waited) + " 秒），开始注册");

            try { RegisterCollector(); }
            catch (Exception e) { Logger.LogError("注册弹壳收集器失败: " + e); }
            StartCoroutine(WatchLanguage());
            try { }
            catch (Exception e) { Logger.LogError("注册弹壳收集器失败: " + e); }
        }

        internal static bool _registered;

        /// <summary>读档前确保收集器已注册，避免存档里的实例创建失败</summary>
        internal static void EnsureRegistered()
        {
            if (_registered) return;
            try { Plugin.Instance?.RegisterCollectorSafely(); _registered = true; }
            catch (Exception e) { Plugin.Log.LogWarning("读档前补注册失败: " + e.Message); }
        }

        private void RegisterCollectorSafely()
        {
            try
            {
                if (!HasItems()) return;
                if (Item.GlobalItems.ContainsKey(ShellCollector)) { _registered = true; return; }
                RegisterCollector();
                _registered = true;
            }
            catch { }
        }

        /// <summary>物品颜色样本里的绿色（Item.ColorSwatches[2]）</summary>
        internal const int GreenSwatch = 2;

        /// <summary>
        /// 收集器是否处于「启用」状态：F 键收藏 或 颜色设成绿色，满足其一才工作。
        /// 未收藏也不是绿色的收集器不会自动吸弹壳。
        /// </summary>
        internal static bool IsCollectorArmed(AmmoScript mag)
        {
            var it = mag != null ? mag.GetComponent<Item>() : null;
            if (it == null) return false;
            return it.favourited || it.colorSwatch == GreenSwatch;
        }

        /// <summary>是否至少有一个「启用中且够得着、还有空位」的收集器；没有就不用开触发箱</summary>
        internal static bool HasArmedCollector()
        {
            var body = PlayerCamera.main != null ? PlayerCamera.main.body : null;
            if (body == null) return false;
            Vector3 center = body.transform.position;
            float r = AutoFillRadius.Value;

            for (int i = Collectors.Count - 1; i >= 0; i--)
            {
                var m = Collectors[i];
                if (m == null) { Collectors.RemoveAt(i); continue; }
                if (!IsCollectorArmed(m)) continue;                       // 没收藏、也不是绿色
                if (m.rounds >= m.maxRounds) continue;                    // 满了
                if (Vector3.Distance(m.transform.position, center) > r) continue;  // 丢在远处
                return true;
            }
            return false;
        }

        private static float _armedCheckAt = -1f;
        private static bool _armedCached;

        /// <summary>HasArmedCollector 的缓存版：触发事件里会频繁调用，0.25 秒内复用结果</summary>
        internal static bool HasArmedCollectorCached()
        {
            if (Time.unscaledTime - _armedCheckAt < 0.25f) return _armedCached;
            _armedCheckAt = Time.unscaledTime;
            _armedCached = HasArmedCollector();
            return _armedCached;
        }

        private static FieldInfo _idField;

        /// <summary>
        /// 取 Item.id。挂在 Item.Awake 上的补丁每发子弹都会走一遍，
        /// GetField 的反射查找必须缓存，否则全自动时每发都付一次。
        /// </summary>
        internal static string IdOf(Component item)
        {
            if (item == null) return null;
            if (_idField == null)
                _idField = item.GetType().GetField("id",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            return _idField?.GetValue(item) as string;
        }

        /// <summary>该收集器是否被设成绿色（绿色只收地上的，不收背包里的）</summary>
        internal static bool IsCollectorGreen(AmmoScript mag)
        {
            var it = mag != null ? mag.GetComponent<Item>() : null;
            return it != null && it.id == ShellCollector && it.colorSwatch == GreenSwatch;
        }

        /// <summary>
        /// 是否存在「收藏」的收集器（绿色不算）。
        /// 只有它需要连背包/物品栏里的弹壳一起收——物理触发箱碰不到背包里的东西。
        /// </summary>
        internal static bool HasFavouritedCollector()
        {
            for (int i = Collectors.Count - 1; i >= 0; i--)
            {
                var m = Collectors[i];
                if (m == null) { Collectors.RemoveAt(i); continue; }
                if (m.rounds >= m.maxRounds) continue;
                var it = m.GetComponent<Item>();
                if (it == null) continue;
                if (!it.favourited) continue;
                if (it.colorSwatch == GreenSwatch) continue;   // 绿色走「只收地上」那一套
                return true;
            }
            return false;
        }

        /// <summary>
        /// 收背包/物品栏里的弹壳（收藏模式）。
        /// 这些弹壳 rb.simulated=false，物理触发箱和区域查询都碰不到，只能主动遍历。
        /// </summary>
        internal static int CollectHeldShells()
        {
            int n = 0;
            try
            {
                var list = Item.allItems;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var it = list[i];
                    if (it == null || it.id != "casing") continue;
                    if (it.transform.parent == null) continue;      // 只看背包/手上的
                    var round = it.GetComponent<AmmoScript>();
                    if (round == null || round.itemType != AmmoScript.AmmoItemType.Round) continue;

                    var mag = FindCollector(it.transform.position, true);
                    if (mag == null) continue;

                    int before = mag.rounds;
                    mag.LoadRound(round);
                    if (mag.rounds > before) n++;

                    if (n >= 20) break;      // 每拍最多 20 枚，避免一次销毁上百个卡一帧
                }
            }
            catch { }
            return n;
        }

        /// <summary>
        /// 给一枚弹壳挑一个收集器：已启用、未满、弹种匹配、离角色最近。
        /// forHeldShell = true 表示这枚弹壳在背包/手里，绿色收集器不收这种。
        /// </summary>
        internal static AmmoScript FindCollector(Vector3 shellPos, bool forHeldShell = false, bool ignoreDistance = false)
        {
            var body = PlayerCamera.main != null ? PlayerCamera.main.body : null;
            Vector3 center = body != null ? body.transform.position : shellPos;
            float r = AutoFillRadius.Value;
            AmmoScript best = null;
            float bestD = float.MaxValue;

            for (int i = Collectors.Count - 1; i >= 0; i--)
            {
                var m = Collectors[i];
                if (m == null) { Collectors.RemoveAt(i); continue; }
                if (!IsCollectorArmed(m)) continue;      // 未收藏、非绿色：不吸
                if (forHeldShell && IsCollectorGreen(m)) continue;   // 绿色不收背包里的
                if (m.rounds >= m.maxRounds) continue;
                if (m.ammoType != Casing) continue;
                float d = Vector3.Distance(m.transform.position, center);
                if (!ignoreDistance && d > r) continue;
                if (d < bestD) { bestD = d; best = m; }
            }
            return best;
        }

        private const string ZH_NAME = "弹壳收集器";
        private const string EN_NAME = "Shell Collector";

        private static void ApplyLanguage(bool en)
        {
            try
            {
                if (Item.GlobalItems != null && Item.GlobalItems.TryGetValue(ShellCollector, out var info) && info != null)
                    info.fullName = en ? EN_NAME : ZH_NAME;

                var dict = Locale.currentLang?.other;
                if (dict != null && dict.ContainsKey(ShellCollector))
                    dict[ShellCollector] = en ? EN_NAME : ZH_NAME;
            }
            catch { }
        }

        private System.Collections.IEnumerator WatchLanguage()
        {
            bool last = IsEnglish();
            while (true)
            {
                yield return new WaitForSecondsRealtime(1f);
                bool now = IsEnglish();
                if (now == last) continue;
                last = now;
                ApplyLanguage(now);
                Logger.LogInfo("[语言] 弹壳收集器 → " + (now ? EN_NAME : ZH_NAME));
            }
        }

        internal static bool IsEnglish()
        {
            try
            {
                var n = Locale.currentLang?.name ?? "";
                return n.IndexOf("english", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch { return false; }
        }

        private static bool HasItems()
        {
            try { return Item.GlobalItems != null && Item.GlobalItems.Count > 0; }
            catch { return false; }
        }

        private void RegisterCollector()
        {
            if (Item.GlobalItems.ContainsKey(ShellCollector))
            {
                Logger.LogInfo("弹壳收集器已存在，跳过");
                return;
            }
            if (!Item.GlobalItems.ContainsKey("boxof12gauge"))
            {
                Logger.LogWarning("找不到 boxof12gauge 模板");
                return;
            }

            var src = Item.GlobalItems["boxof12gauge"];
            var info = new ItemInfo();
            foreach (var f in typeof(ItemInfo).GetFields(BindingFlags.Public |
                         BindingFlags.NonPublic | BindingFlags.Instance))
            {
                try { f.SetValue(info, f.GetValue(src)); } catch { }
            }

            bool en = IsEnglish();
            info.fullName = en ? "Shell Collector" : "弹壳收集器";
            info.description = en
                ? "A hazard-striped box for storing spent shell casings.\n" +
                  "<color=#ffd54f>| Capacity: 120 casings (2.4u)</color>\n" +
                  "<color=#ffcc80>| Casings can be taken out and reloaded into shells</color>\n" +
                  "<color=#7ee787>| Paint it green (item color) to only pick up casings lying on the ground</color>"
                : "工业警戒色涂装的弹壳收纳盒，用来集中存放打空的弹壳。\n" +
                  "<color=#ffd54f>┃容量 120 枚空弹壳（2.4u）</color>\n" +
                  "<color=#ffcc80>┃弹壳可取出，用于复装子弹</color>\n" +
                "<color=#7ee787>┃染成绿色时：只拾取地图上散落的弹壳，不碰背包里的</color>";
            info.category = "tool";
            info.weight = 0.4f;
            info.value = 22;

            ItemRegistry.Register(ShellCollector, info, HazardSprite());
            Logger.LogInfo("已注册物品: " + ShellCollector + "（弹壳收集器）");

            RecipeRegistry.Register(new Recipe
            {
                INT = 3,
                category = Recipes.RecipeCategory.Tools,
                items = new List<RecipeItem> { Solid("plasticchunk") },
                result = new RecipeResult { id = ShellCollector, amount = 1, isLiquid = false, resultCondition = 1f }
            });
            Logger.LogInfo("配方：塑料块×1 → 弹壳收集器");
            EnsureRecipePresent();
        }

        /// <summary>
        /// 兜底：某些加载顺序下 CUCoreLib 的注入补丁可能先于注册执行，
        /// 导致配方停留在 RegisteredRecipes 里没进游戏列表。这里检查并补插。
        /// </summary>
        private static void EnsureRecipePresent()
        {
            try
            {
                if (Recipes.recipes == null) { Plugin.Log.LogWarning("配方表尚未建立，跳过兜底"); return; }

                foreach (var r in Recipes.recipes)
                {
                    if (r?.result != null && r.result.id == ShellCollector)
                    {
                        Plugin.Log.LogInfo("配方已存在（第 " + (r.index + 1) + " 条）");
                        return;
                    }
                }

                var recipe = new Recipe
                {
                    INT = 3,
                    category = Recipes.RecipeCategory.Tools,
                    items = new List<RecipeItem> { Solid("plasticchunk") },
                    result = new RecipeResult { id = ShellCollector, amount = 1, isLiquid = false, resultCondition = 1f }
                };
                Recipes.recipes.Add(recipe);
                Plugin.Log.LogInfo("兜底注入完成：配方表共 " + Recipes.recipes.Count + " 条");
            }
            catch (Exception e) { Plugin.Log.LogWarning("兜底注入失败: " + e.Message); }
        }

        private static RecipeItem Solid(string id) =>
            new RecipeItem(0f) { specific = true, specificId = id };

        /// <summary>把霰弹盒贴图染成工业警戒色（黄黑斜条纹）</summary>
        internal Sprite HazardSpritePublic() => HazardSprite();

        private static Sprite HazardSprite()
        {
            try
            {
                var go = Utils.Create("boxof12gauge", Vector3.zero, 0f);
                if (go == null) return null;
                var sr = go.GetComponentInChildren<SpriteRenderer>();
                var baseSprite = sr != null ? sr.sprite : null;
                UnityEngine.Object.Destroy(go);
                if (baseSprite == null)
                {
                    Plugin.Log?.LogWarning("取不到 boxof12gauge 的贴图，图标会是空白");
                    return null;
                }

                var tex = baseSprite.texture;
                var r = baseSprite.textureRect;
                int w = Mathf.Max(1, (int)r.width), h = Mathf.Max(1, (int)r.height);

                var copy = new Texture2D(w, h, TextureFormat.RGBA32, false);
                var px = tex.GetPixels((int)r.x, (int)r.y, w, h);
                for (int i = 0; i < px.Length; i++)
                {
                    int x = i % w;
                    int y = i / w;
                    float lum = px[i].r * 0.3f + px[i].g * 0.59f + px[i].b * 0.11f;

                    // 上半部分是盒盖 → 纯黑；下半部分是盒身 → 黄黑斜条纹
                    bool lid = y > h * 0.62f;
                    if (lid)
                    {
                        px[i] = new Color(lum * 0.22f, lum * 0.22f, lum * 0.22f, px[i].a);
                    }
                    else
                    {
                        px[i] = new Color(Mathf.Clamp01(lum * 1.55f),
                                          Mathf.Clamp01(lum * 1.15f),
                                          Mathf.Clamp01(lum * 0.12f), px[i].a);
                    }
                }
                copy.SetPixels(px);
                copy.Apply(false, false);
                copy.filterMode = tex.filterMode;
                copy.wrapMode = tex.wrapMode;

                return Sprite.Create(copy, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f),
                                     baseSprite.pixelsPerUnit, 0, SpriteMeshType.FullRect);
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("染色失败: " + e.Message);
                return null;
            }
        }
    }

    /// <summary>
    /// 弹壳收集器只有 ItemInfo，没有实体组件。物品实例化后补上 AmmoScript，
    /// 否则它只是个"能拿在手上的图标"，既装不了弹壳也取不出来。
    /// </summary>
    [HarmonyPatch]
    internal static class SaveLoadGuardPatch
    {
        [HarmonyTargetMethod]
        private static MethodBase TargetMethod()
        {
            Type t = null;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try { t = asm.GetType("SaveSystem"); if (t != null) break; } catch { }
            }
            return t?.GetMethod("TryLoadGame", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance);
        }

        [HarmonyPrefix]
        private static void Prefix() { Plugin.EnsureRegistered(); }
    }

    [HarmonyPatch]
    internal static class CollectorSetupPatch
    {
        private static Sprite _hazard;

        [HarmonyTargetMethod]
        private static MethodBase TargetMethod()
        {
            var t = AccessTools.TypeByName("Item");
            return t?.GetMethod("Awake", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                ?? t?.GetMethod("Start", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        }

        [HarmonyPostfix]
        private static void Postfix(object __instance)
        {
            try
            {
                var item = __instance as Component;
                if (item == null) return;

                if (Plugin.IdOf(item) != Plugin.ShellCollector) return;

                // 收集器是「弹匣型」，装的是被我们改成 Round 的弹壳
                var ammo = item.GetComponent<AmmoScript>();
                if (ammo == null)
                {
                    ammo = item.gameObject.AddComponent<AmmoScript>();
                    ammo.itemType = AmmoScript.AmmoItemType.Magazine;
                    ammo.ammoType = Plugin.Casing;      // 专属弹种，不与霰弹枪互通
                    ammo.maxRounds = Plugin.ShellCapacity;
                    ammo.rounds = 0;
                    Plugin.Log?.LogInfo("已为弹壳收集器装配 AmmoScript（120 枚弹壳容量）");
                }

                // 登记到缓存列表：脉冲触发器每拍直接从这儿挑，不做全场扫描
                if (!Plugin.Collectors.Contains(ammo)) Plugin.Collectors.Add(ammo);

                // 重量强制 0.2u（Info 与实际可能不同步）
                try
                {
                    var statsF = item.GetType().GetField("Stats", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    var stats = statsF?.GetValue(item);
                    var wF = stats?.GetType().GetField("weight");
                    if (wF != null) wF.SetValue(stats, 0.2f);
                }
                catch { }

                // 贴图：首次取到后缓存，避免每次都算
                if (_hazard == null) _hazard = Plugin.Instance.HazardSpritePublic();
                var sr = item.GetComponent<SpriteRenderer>();
                if (sr != null && _hazard != null && sr.sprite != _hazard) sr.sprite = _hazard;
            }
            catch (Exception e) { Plugin.Log?.LogWarning("收集器装配失败: " + e.Message); }
        }
    }

    /// <summary>
    /// 让空弹壳具备弹药性质（Round），这样弹匣型的收集器才能把它 LoadRound 进去；
    /// 同时把收集器的「取出」改成生成空弹壳，而不是原版的实弹。
    /// </summary>
    [HarmonyPatch]
    internal static class CasingPatch
    {
        [HarmonyTargetMethod]
        private static MethodBase TargetMethod()
        {
            var t = AccessTools.TypeByName("Item");
            return t?.GetMethod("Awake", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        }

        [HarmonyPostfix]
        private static void Postfix(object __instance)
        {
            try
            {
                var item = __instance as Component;
                if (item == null) return;
                if (Plugin.IdOf(item) != "casing") return;

                if (item.GetComponent<AmmoScript>() == null)
                {
                    var ammo = item.gameObject.AddComponent<AmmoScript>();
                    ammo.itemType = AmmoScript.AmmoItemType.Round;
                    ammo.ammoType = Plugin.Casing;       // 专属弹种
                    ammo.maxRounds = 1;
                    ammo.rounds = 1;
                }
            }
            catch { }
        }
    }

    /// <summary>
    /// 原版 AmmoTypeToItem 的默认分支返回 "geofruit"：
    /// 收集器的 ammoType 是自定义值（99），一旦走到原版 UnloadRound 就会生成地灵果。
    ///
    /// 联机时物品 id 会变成 Together 的数字网络 ID，靠 id 判断收集器并不可靠，
    /// 所以这里直接修正映射：自定义值一律映射到真正的空弹壳资源 "casing"。
    /// 单机开枪掉弹壳用的也是这个资源，确认有效。
    /// </summary>
    [HarmonyPatch]
    internal static class AmmoTypeToCasingPatch
    {
        [HarmonyTargetMethod]
        private static MethodBase TargetMethod()
        {
            var t = AccessTools.TypeByName("AmmoScript");
            return t?.GetMethod("AmmoTypeToItem", BindingFlags.Public | BindingFlags.Static);
        }

        [HarmonyPostfix]
        private static void Postfix(object __0, ref string __result)
        {
            try
            {
                if (__0 == null) return;
                if (Convert.ToInt32(__0) == 99) __result = "casing";
            }
            catch { }
        }
    }

    [HarmonyPatch]
    internal static class UnloadCasingPatch
    {
        [HarmonyTargetMethod]
        private static MethodBase TargetMethod()
        {
            var t = AccessTools.TypeByName("AmmoScript");
            return t?.GetMethod("UnloadRound", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        }

        [HarmonyPrefix]
        private static bool Prefix(object __instance)
        {
            try
            {
                var ammo = __instance as Component;
                if (ammo == null) return true;
                var item = ammo.GetComponent<Item>();
                if (item == null || item.id != Plugin.ShellCollector) return true;   // 只管我们的盒子

                var roundsF = ammo.GetType().GetField("rounds");
                int rounds = roundsF != null ? Convert.ToInt32(roundsF.GetValue(ammo)) : 0;
                if (rounds <= 0) return false;   // 空盒，什么都不做

                // 直接实例化原版预制体，绕开 Utils.Create / CUCoreLib 的模板缓存。
                // 那条路上 casing 的模板曾被错误地建成地灵果，之后每次返回的都是它的副本：
                // id 仍是 casing（所以旧校验能过），外观却是地灵果。
                GameObject go = null;
                var prefab = Resources.Load<GameObject>("casing");

                // 诊断：确认预制体本身到底是什么
                Plugin.Log?.LogWarning("[退弹诊断] prefab="
                    + (prefab != null ? prefab.name : "null")
                    + " 收集器id=" + (item != null ? item.id : "null"));
                if (prefab != null)
                {
                    go = UnityEngine.Object.Instantiate(prefab, ammo.transform.position, Quaternion.identity) as GameObject;
                }
                if (go == null) go = Utils.Create("casing", ammo.transform.position, 0f);   // 兜底
                if (go != null)
                {
                    var made = go.GetComponent<Item>();

                    // 兜底：如果这条创建路径被别的模组接管、返回了别的物品（例如模板回退成地灵果），
                    // 宁可销毁也不要塞进背包——弹壳收集器退出来必须是弹壳。
                    if (made == null || made.id != "casing")
                    {
                        Plugin.Log?.LogWarning("[退弹] 生成物不是弹壳: "
                            + (made != null ? made.id : "无 Item 组件") + "，已销毁");
                        UnityEngine.Object.Destroy(go);
                        return false;
                    }

                    PlayerCamera.main?.body?.AutoPickUpItem(made);
                }

                roundsF.SetValue(ammo, rounds - 1);
                return false;                    // 拦掉原版（会生成实弹）
            }
            catch { return true; }
        }
    }

    /// <summary>
    /// 自动压弹：把附近散装子弹填进「F 键标记」且未装满的弹匣。
    /// 走原版 AmmoScript.LoadRound；弹壳收集器容量也在这里维持 120。
    /// </summary>
    internal class AutoFiller : MonoBehaviour
    {
        private float _next;

        private void Update()
        {
            if (!Plugin.AutoFill.Value) return;
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 0.75f;   // 原 1.5 秒，按需求减半

            try
            {
                var body = PlayerCamera.main != null ? PlayerCamera.main.body : null;
                if (body == null) return;

                var all = UnityEngine.Object.FindObjectsOfType<AmmoScript>();
                if (all == null || all.Length == 0) return;

                float r = Plugin.AutoFillRadius.Value;
                var mags = new List<AmmoScript>();
                var rounds = new List<AmmoScript>();

                foreach (var a in all)
                {
                    if (a == null) continue;
                    var item = a.GetComponent<Item>();

                    // 弹壳收集器：容量拉到 120
                    if (item != null && item.id == Plugin.ShellCollector && a.maxRounds != Plugin.ShellCapacity)
                    {
                        a.maxRounds = Plugin.ShellCapacity;
                        a.rounds = Mathf.Min(a.rounds, a.maxRounds);
                    }

                    // 收集器重量固定 0.2u（Stats 可能在初始化后被覆盖）
                    if (item != null && item.id == Plugin.ShellCollector)
                    {
                        try
                        {
                            var sf = item.GetType().GetField("Stats", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                            var st = sf?.GetValue(item);
                            var wf = st?.GetType().GetField("weight");
                            if (wf != null && Mathf.Abs(Convert.ToSingle(wf.GetValue(st)) - 0.2f) > 0.01f)
                                wf.SetValue(st, 0.2f);
                        }
                        catch { }
                    }

                    if (Vector3.Distance(a.transform.position, body.transform.position) > r) continue;

                    if (a.itemType == AmmoScript.AmmoItemType.Magazine)
                    {
                        if (a.rounds >= a.maxRounds) continue;
                        if (item == null || !item.favourited) continue;   // 只压标记过的弹匣
                        mags.Add(a);
                    }
                    // 弹壳不在这里处理：由 ShellPulseZone 的触发箱即时拾取
                    else if (item == null || item.id != "casing") rounds.Add(a);
                }

                if (mags.Count == 0 || rounds.Count == 0) return;

                int loaded = 0;
                foreach (var mag in mags)
                {
                    // 收集器被自定义为绿色（颜色样本 2）时：只收地图上散落的弹壳，
                    // 不动玩家背包里的（背包里的弹壳 Item.body 指向持有者）。
                    bool groundOnly = IsGreenCollector(mag);

                    foreach (var rd in rounds)
                    {
                        if (rd == null) continue;
                        if (mag == null || mag.rounds >= mag.maxRounds) break;
                        if (rd.ammoType != mag.ammoType) continue;
                        if (groundOnly && IsHeldByBody(rd)) continue;

                        int before = mag.rounds;
                        mag.LoadRound(rd);
                        if (mag.rounds > before) loaded++;
                        if (loaded >= 30) break;
                    }
                    if (loaded >= 30) break;
                }

                if (loaded > 0)
                    Plugin.Log?.LogInfo("[自动压弹] 本次填入 " + loaded + " 发（半径 "
                        + r.ToString("F0") + " 米）");
            }
            catch (Exception e) { Plugin.Log?.LogWarning("自动压弹异常: " + e.Message); }
        }

        /// <summary>该弹匣/收集器是否被自定义成绿色</summary>
        private static bool IsGreenCollector(AmmoScript ammo)
        {
            try
            {
                var item = ammo != null ? ammo.GetComponent<Item>() : null;
                return item != null && item.id == Plugin.ShellCollector && item.colorSwatch == Plugin.GreenSwatch;
            }
            catch { return false; }
        }

        /// <summary>
        /// 弹壳是否在背包/手上，而不是散落在地图上。
        /// 游戏把物品放进背包槽位或肢体时会 SetParent，丢到地上时 SetParent(null)，
        /// 所以「有父级」就是「不在世界地面上」。
        /// </summary>
        private static bool IsHeldByBody(AmmoScript round)
        {
            try
            {
                return round != null && round.transform.parent != null;
            }
            catch { return false; }
        }
    }

    /// <summary>
    /// 弹壳拾取：常驻一个 9×9 的透明触发箱挂在角色身上，只产生重叠事件，不参与物理。
    /// 撞到弹壳时只登记、不当场收，等一会儿再装填。
    /// 这样弹壳能完整飞出去（抛壳动画看得见），而玩家被后坐力冲开、弹壳飞远也不影响回收：
    /// 登记那一刻就锁定了，之后不再校验距离。
    /// </summary>
    internal class ShellPulseZone : MonoBehaviour
    {
        private sealed class Pending
        {
            public Item item;
            public float due;
            public int attempts;
        }

        private GameObject _zone;
        private BoxCollider2D _col;
        private Body _bound;
        private float _lastLog;
        private int _collected;

        private readonly List<Pending> _pending = new List<Pending>();

        private void Start() { StartCoroutine(BindLoop()); }

        /// <summary>角色可能换人/读档，低频确认一次箱子挂对了人</summary>
        private IEnumerator BindLoop()
        {
            while (true)
            {
                yield return new WaitForSeconds(1f);
                try { EnsureZone(); } catch { }
            }
        }

        private void EnsureZone()
        {
            var body = PlayerCamera.main != null ? PlayerCamera.main.body : null;
            if (body == null) return;
            if (_zone == null || _col == null) Build(body);
            else if (_bound != body) Rebind(body);

            _col.size = Vector2.one * Mathf.Max(1f, Plugin.PulseSize.Value);
            _col.enabled = true;          // 常驻开启，不再定时开关
        }

        private float _nextHeld;
        private int _logSum;

        private void Update()
        {
            try
            {
                // 背包/物品栏里的弹壳：rb.simulated=false，物理碰不到，每 0.5 秒主动扫一次
                if (Time.unscaledTime >= _nextHeld)
                {
                    _nextHeld = Time.unscaledTime + 1f;
                    if (Plugin.HasFavouritedCollector()) _collected += Plugin.CollectHeldShells();
                }

                if (_pending.Count > 0) Flush();

                if (_collected > 0) { Report(_collected); _collected = 0; }
            }
            catch (Exception e) { Plugin.Log?.LogWarning("弹壳拾取异常: " + e.Message); }
        }

        /// <summary>到期的装填；装不进（满了 / 弹种不符）就留到 1 秒后再试</summary>
        private void Flush()
        {
            float now = Time.unscaledTime;

            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var p = _pending[i];
                if (p.item == null) { _pending.RemoveAt(i); continue; }
                if (now < p.due) continue;

                var round = p.item.GetComponent<AmmoScript>();
                if (round == null) { _pending.RemoveAt(i); continue; }

                // ignoreDistance：登记时就锁定了，玩家跑开或弹壳飞远都要照收
                var mag = Plugin.FindCollector(p.item.transform.position, false, true);
                if (mag != null)
                {
                    int before = mag.rounds;
                    mag.LoadRound(round);
                    if (mag.rounds > before) { _pending.RemoveAt(i); _collected++; continue; }
                }

                p.attempts++;
                p.due = now + 1f;
                if (p.attempts > 60) _pending.RemoveAt(i);   // 一分钟都收不进去就放弃
            }

            if (_collected > 0) { Report(_collected); _collected = 0; }
        }

        private void Report(int n)
        {
            _logSum += n;
            if (Time.unscaledTime - _lastLog < 10f) return;
            _lastLog = Time.unscaledTime;
            Plugin.Log?.LogInfo("[弹壳拾取] 最近收到 " + _logSum + " 枚");
            _logSum = 0;
        }

        /// <summary>撞到弹壳：登记，不当场收</summary>
        internal void Enqueue(Collider2D other)
        {
            if (other == null) return;
            if (!Plugin.HasArmedCollectorCached()) return;   // 没有可用的收集器，不必排队
            var item = other.GetComponent<Item>();
            if (item == null || item.id != "casing") return;
            if (item.transform.parent != null) return;       // 背包/手里的走 CollectHeldShells

            for (int i = 0; i < _pending.Count; i++)
                if (_pending[i].item == item) return;        // 已经登记过

            _pending.Add(new Pending
            {
                item = item,
                due = Time.unscaledTime + Mathf.Max(0f, Plugin.PickupDelay.Value)
            });
        }

        private void Build(Body body)
        {
            if (_zone != null) Destroy(_zone);
            _zone = null;
            _col = null;

            _zone = new GameObject("AmmoPressPickupZone");
            _zone.layer = Plugin.ZoneLayer;
            _zone.transform.SetParent(body.transform, false);
            _zone.transform.localPosition = Vector3.zero;

            _col = _zone.AddComponent<BoxCollider2D>();
            _col.isTrigger = true;
            _col.size = Vector2.one * Mathf.Max(1f, Plugin.PulseSize.Value);

            // 只与 Item 层产生接触。不加这一句，9×9 的箱子会跟地形 tile、角色肢体、
            // 敌人一路触发事件，角色跑动时每帧都在产生 Enter —— 这是之前掉帧的主因。
            try { _col.includeLayers = 1 << 7; } catch { }
            try { _col.excludeLayers = 0; } catch { }

            _zone.AddComponent<ShellPulseCollector>().Zone = this;
            _bound = body;
        }

        private void Rebind(Body body)
        {
            _zone.transform.SetParent(body.transform, false);
            _zone.transform.localPosition = Vector3.zero;
            _bound = body;
        }

        private void OnDestroy()
        {
            if (_zone != null) Destroy(_zone);
            _pending.Clear();
        }
    }

    /// <summary>触发箱回调：只认 id == "casing"，交给 Zone 排队</summary>
    internal class ShellPulseCollector : MonoBehaviour
    {
        internal ShellPulseZone Zone;

        private void OnTriggerEnter2D(Collider2D other)
        {
            try { if (Zone != null) Zone.Enqueue(other); }
            catch { }
        }
    }
}
