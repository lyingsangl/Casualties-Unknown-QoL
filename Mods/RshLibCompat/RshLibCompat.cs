// RshLib 兼容层（替换原 RshLib.dll）
//
// 原版问题：它的 Utils.Create 前缀补丁**无条件 return false**，把游戏里「按名字创建对象」
// 这条通用路径整个顶替掉，只保留了最朴素的 Resources.Load + Instantiate。
// 结果是所有依赖 Utils.Create 建 UI 的 mod（CuSaveManager、CuHotbar…）全变成黑块。
//
// 本兼容层只解决一件事：**注册表里有这个 id 才接管，没有就 return true 交还原版**。
// API 与原 RshLib 保持一致，GUID 也相同，因此依赖它的枪械加载器可以正常识别。
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace RshLib
{
    /// <summary>与原作者 API 完全一致的物品描述</summary>
    public class RshItem
    {
        public Sprite sprite;
        public ItemInfo info;
        public string baseItem;
        public Action<GameObject, string> onSpawn;
    }

    [BepInPlugin("com.rushellxyz.rshlib", "RshLib (compat)", "6.10.7")]
    public class Plugin : BaseUnityPlugin
    {
        /// <summary>保持原名，供其它 mod 直接读取</summary>
        public static readonly Dictionary<string, RshItem> itemRegistry =
            new Dictionary<string, RshItem>(StringComparer.Ordinal);

        /// <summary>联机（KrokoshaMP）标记，原库由它自己探测；这里默认单人</summary>
        public static bool krokMpEnabled;

        internal static BepInEx.Logging.ManualLogSource Log;

        /// <summary>自定义物品在掉落池里的权重倍数（1 = 与其他物品相同）</summary>
        internal static int PoolWeight = 4;

        /// <summary>开火诊断日志（配置项）</summary>
        internal static bool DiagFire;

        public static void RegisterItem(string itemId, RshItem rshItem)
        {
            if (string.IsNullOrEmpty(itemId) || rshItem == null) return;
            itemRegistry[itemId] = rshItem;

            // CUCoreLib 注册不依赖游戏的物品表，必须无条件先做：
            // 读档时 CUCoreLib 要靠 RegisteredItems 解析自定义物品 id。
            try
            {
                if (rshItem.info != null)
                {
                    EnsureGunTag(rshItem.info);
                    RegisterViaCucore(itemId, rshItem);
                }
            }
            catch (Exception e) { Log?.LogWarning("CUCoreLib 登记失败 " + itemId + ": " + e.Message); }

            // 直接写进游戏的物品表（此时 Item.GlobalItems 可能还是 null，需要重试）
            TryInjectIntoGlobalItems(itemId, rshItem);
            if (!InjectRealTemplate(itemId))
                MarkAsGunInCucore(itemId);

            SchedulePoolRebuild();
            Log?.LogInfo("[RshLib] 注册物品: " + itemId);
        }

        private static System.Reflection.FieldInfo _registeredItemsField;
        private static Type _gunPropsType;

        /// <summary>
        /// CUCoreLib 的 ChooseTemplateId 只有在 CustomItemInfo.Gun 非空时才用 pistol 模板，
        /// 否则退回 bandage（没有 GunScript）。这里给枪补上 Gun 标记。
        /// </summary>
        private static void MarkAsGunInCucore(string id)
        {
            try
            {
                if (_registeredItemsField == null)
                {
                    foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        Type t = null;
                        try { t = asm.GetType("CUCoreLib.Registries.ItemRegistry"); } catch { }
                        if (t == null) continue;
                        _registeredItemsField = t.GetField("RegisteredItems",
                            BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
                        try
                        {
                            foreach (var tt in asm.GetTypes())
                                if (tt != null && tt.Name == "GunProperties") { _gunPropsType = tt; break; }
                        }
                        catch { }
                        if (_registeredItemsField != null) break;
                    }
                }
                if (_registeredItemsField?.GetValue(null) is not System.Collections.IDictionary dict) return;
                if (!dict.Contains(id)) return;

                var info = dict[id];
                if (info == null) return;

                var gunField = info.GetType().GetField("Gun", BindingFlags.Public | BindingFlags.Instance);
                if (gunField == null) return;
                if (gunField.GetValue(info) != null) return;

                var t2 = gunField.FieldType;
                if (t2 == null) return;
                gunField.SetValue(info, Activator.CreateInstance(t2));
                Log?.LogInfo("[RshLib] 已标记为枪械（CUCoreLib 将使用 pistol 模板）: " + id);
            }
            catch (Exception e) { Log?.LogWarning("[RshLib] 标记枪械失败 " + id + ": " + e.Message); }
        }

        private static System.Reflection.FieldInfo _templateCacheField;
        private static bool _templateCacheTried;

        /// <summary>
        /// CUCoreLib 读档时用自己按 base 物品克隆的模板实例化物品，
        /// 该模板缺少枪械组件。这里直接用 baseItem 克隆出真实预制体塞进它的模板缓存。
        /// 注意：不能用 Utils.Create（它依赖 Item.GlobalItems，读档时还没建好）。
        /// </summary>
        internal static bool InjectRealTemplate(string id)
        {
            try
            {
                if (!_templateCacheTried)
                {
                    _templateCacheTried = true;
                    foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        Type[] types;
                        try { types = asm.GetTypes(); }
                        catch { continue; }
                        foreach (var t in types)
                        {
                            if (t == null || t.Name != "CustomInstantiate") continue;
                            _templateCacheField = t.GetField("_templateCache",
                                BindingFlags.NonPublic | BindingFlags.Static);
                            if (_templateCacheField != null)
                            {
                                Log?.LogInfo("[RshLib] 已接入 CUCoreLib 模板缓存: " + t.FullName);
                                break;
                            }
                        }
                        if (_templateCacheField != null) break;
                    }
                }
                if (_templateCacheField == null) return false;

                if (_templateCacheField.GetValue(null) is not Dictionary<string, GameObject> cache)
                    return false;
                if (cache.ContainsKey(id)) return true;

                if (!itemRegistry.TryGetValue(id, out var item) || item == null) return false;

                string baseId = string.IsNullOrEmpty(item.baseItem) ? "shotgun" : item.baseItem;
                var prefab = Resources.Load<GameObject>(baseId);
                if (prefab == null) return false;

                var go = UnityEngine.Object.Instantiate(prefab);
                go.name = id;
                go.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.transform.position = new Vector3(0f, -10000f, 0f);   // 模板对象放到视野外

                var sr = go.GetComponent<SpriteRenderer>();
                if (sr != null && item.sprite != null) sr.sprite = item.sprite;

                try { item.onSpawn?.Invoke(go, id); } catch { }

                // onSpawn 会把对象重新激活并挪回原位，这里再收一次：
                // 否则模板会以"飘在场景里的枪"形式出现（教程关尤其明显）
                go.SetActive(false);
                go.transform.position = new Vector3(0f, -10000f, 0f);

                cache[id] = go;
                Log?.LogInfo("[RshLib] 模板已替换为真实预制体: " + id + "（base=" + baseId + "）");
                return true;
            }
            catch (Exception e)
            {
                Log?.LogWarning("[RshLib] 注入模板失败 " + id + ": " + e.Message);
                return false;
            }
        }

        /// <summary>物品表可能晚于插件加载建立，注入失败时排队重试</summary>
        private static readonly List<(string id, RshItem item)> _pendingInject =
            new List<(string, RshItem)>();
        private static readonly List<string> _pendingTemplate = new List<string>();

        private static void TryInjectIntoGlobalItems(string itemId, RshItem rshItem)
        {
            try
            {
                var dict = GlobalItems();
                if (dict != null)
                {
                    if (rshItem.info != null) dict[itemId] = rshItem.info;
                    return;
                }
            }
            catch { }

            if (!_pendingInject.Exists(x => x.id == itemId))
                _pendingInject.Add((itemId, rshItem));
        }

        private static IEnumerator FlushPendingInject()
        {
            for (int i = 0; i < 120 && _pendingInject.Count > 0; i++)
            {
                yield return new WaitForSecondsRealtime(1f);
                try
                {
                    var dict = GlobalItems();
                    if (dict == null) continue;
                    for (int k = _pendingInject.Count - 1; k >= 0; k--)
                    {
                        var (id, it) = _pendingInject[k];
                        if (it?.info != null) dict[id] = it.info;
                        _pendingInject.RemoveAt(k);
                    }
                    for (int k = _pendingTemplate.Count - 1; k >= 0; k--)
                        if (InjectRealTemplate(_pendingTemplate[k])) _pendingTemplate.RemoveAt(k);

                    if (_pendingInject.Count == 0 && _pendingTemplate.Count == 0)
                        Log?.LogInfo("[RshLib] 物品表与模板缓存已全部就绪");
                }
                catch { }
            }
        }

        internal static ConfigEntry<bool> PerfProbe;
        internal static ConfigEntry<bool> HotProbe;

        private void Awake()
        {
            Log = Logger;
            PerfProbe = Config.Bind("诊断", "FrameProbe", false,
                "每 5 秒输出一次 FPS / 平均帧 / 最差帧 / 内存。排查卡顿时打开，平时关闭。");
            HotProbe = Config.Bind("诊断", "HotMethodProbe", false,
                "给 Limb/Body/PlayerCamera.Update 挂耗时探针并每 10 秒打一条日志。排查用，平时关闭。");
            try
            {
                GunStockChance = Config.Bind("商人", "GunStockChance", 0.3f,
                    "每个商人上架 mod 枪的概率（0~1）").Value;
                DiagFire = Config.Bind("调试", "LogFire", false,
                    "开火时打印弹药类型/伤害/弹丸数（用于确认读档后枪械参数是否正确）").Value;

                GunStockMax = Config.Bind("商人", "GunStockMax", 1,
                    "单个商人最多上架几把 mod 枪").Value;
            }
            catch { }
            StartCoroutine(FlushPendingInject());
            StartCoroutine(InstallSlingDiag());

            try { gameObject.AddComponent<ItemTrackerTick>(); } catch { }
            try { gameObject.AddComponent<WorldSnapshotTick>(); } catch { }
            // 帧时间探针默认关闭：诊断时再开，避免长期刷日志
            if (PerfProbe.Value) { try { gameObject.AddComponent<FrameTimeProbe>(); } catch { } }

            // 二分排查用：逗号分隔的补丁类名，列在这里的补丁不会挂载
            var _disabledPatches = "";
            try
            {
                var cfg = Config.Bind("调试", "DisablePatches", "",
                    "二分排查用：逗号分隔的补丁类名（如 InstantiateReturnTrace,ItemSetupPatch），列出的补丁不挂载。");
                _disabledPatches = cfg.Value ?? "";
            }
            catch { }

            // MuzzleSync 已停用：barrel 字段直接指向火光节点后不再需要每帧遍历（性能）
            try
            {
                var h = new Harmony("com.local.rshlib.compat");
                // 逐个应用，某个失败不影响其他
                var patches = new[]
                {
                    typeof(UtilsCreatePatch), typeof(ItemSetupPatch), typeof(SpawnAutofillPatch),
                    typeof(LootPoolRebuildPatch), typeof(TraderStockPatch), typeof(GunSetupPatch), typeof(GunFirePatch),
                    typeof(TemplatePatch), typeof(InstantiateReturnTrace), typeof(RichModifierGuard), typeof(MpRollbackSeedPatch), typeof(FreshRunSeedResetPatch), typeof(SlotDeleteCleanupPatch), typeof(SaveSnapshotOnSavePatch), typeof(TalkerNreGuard), typeof(AutoChargerTalkerBodyFix), typeof(BodyUseItemNreGuard), typeof(GunSlingAcceptsModGuns), typeof(SlingIgnoresGunWeight)
                };
                foreach (var pt in patches)
                {
                    if (!string.IsNullOrEmpty(_disabledPatches)
                        && _disabledPatches.IndexOf(pt.Name, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        Log?.LogInfo("[RshLib] 补丁已跳过（配置禁用）: " + pt.Name);
                        continue;
                    }
                    try { h.PatchAll(pt); Log?.LogInfo("[RshLib] 补丁应用成功: " + pt.Name); }
                    catch (Exception pe) { Log?.LogWarning("[RshLib] 补丁应用失败 " + pt.Name + ": " + pe.Message); }
                }
                Logger.LogInfo("RshLib 兼容版已加载（仅接管自定义物品，其余交还原版）");
            }
            catch (Exception e)
            {
                Logger.LogError("安装补丁失败: " + e.Message);
            }
        }

        private System.Collections.IEnumerator InstallSlingDiag()
        {
            // GunHolsters 可能比我们晚加载：最多等 30 秒
            float deadline = Time.unscaledTime + 90f;
            var h = new Harmony("com.local.rshlib.slingdiag");
            while (Time.unscaledTime < deadline)
            {
                bool a = SlingDiagPatch.TryInstall(h);
                bool b = QuickPickupClientFix.TryInstall(h);
                bool c = LimbNreGuard.TryInstall(h);
                CcLimbPostfixNpcGuard.TryInstall(h);
                if (HotProbe.Value) HotMethodProbe.TryInstall(h);
                if (a && b && c) yield break;
                yield return new WaitForSeconds(1f);
            }
            Log?.LogWarning("[枪袋诊断] 90 秒内没等到 GunHolsters 或 CUQuickPickup，放弃");
        }

        private static bool _poolDirty;
        private static float _retryAt;
        private static bool _warnedEmpty;

        /// <summary>
        /// ItemLootPool 只在游戏初始化时扫一次 Item.GlobalItems，
        /// 之后注册的物品（枪械、粉末等）永远进不了掉落/商人货池。
        /// 这里在注册后重建一次，让自定义物品能被商人和箱子刷出来。
        /// </summary>
        private static void SchedulePoolRebuild() { _poolDirty = true; Log?.LogInfo("[RshLib] 掉落池重建已排队"); }

        private void LateUpdate()
        {
            if (!_poolDirty) return;
            if (Time.unscaledTime < _retryAt) return;   // 失败后隔 1 秒再试

            Log?.LogInfo("[RshLib] 开始重建掉落池…");

            try
            {
                var t = AccessTools.TypeByName("ItemLootPool");
                var fp = t?.GetField("pool", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                var fg = typeof(Item).GetField("GlobalItems",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (fp == null || fg == null)
                {
                    _retryAt = Time.unscaledTime + 1f;
                    Log?.LogWarning("[RshLib] 找不到 pool 或 GlobalItems 字段，1 秒后重试");
                    return;
                }

                var globals = fg.GetValue(null) as IDictionary;
                if (globals == null || globals.Count == 0)
                {
                    // 物品表还没建好：保持 dirty，稍后重试（之前在这里直接 return，导致永远不重建）
                    _retryAt = Time.unscaledTime + 1f;
                    if (!_warnedEmpty) { _warnedEmpty = true; Log?.LogWarning("[RshLib] 物品表尚未就绪，等待后重试"); }
                    return;
                }
                _poolDirty = false;
                _warnedEmpty = false;

                // 不复用 InitializePool：它内部任何一个物品取 category 抛异常，
                // 整个重建都会失败（实测被自定义枪械打断）。这里逐项 try，坏一个跳过。
                var pool = Activator.CreateInstance(fp.FieldType) as IDictionary;
                if (pool == null) return;

                int skipped = 0;
                var skippedIds = new List<string>();
                foreach (DictionaryEntry e in globals)
                {
                    var id = e.Key as string;
                    if (string.IsNullOrEmpty(id)) { skipped++; continue; }
                    string cat = null;
                    try { cat = ReadCategory(e.Value); }
                    catch (Exception ex)
                    {
                        skipped++; if (skippedIds.Count < 5) skippedIds.Add(id + "(异常:" + ex.GetType().Name + ")");
                        continue;
                    }
                    if (string.IsNullOrEmpty(cat))
                    {
                        skipped++; if (skippedIds.Count < 5) skippedIds.Add(id + "(category 为空)");
                        continue;
                    }

                    if (!pool.Contains(cat)) pool[cat] = NewStringList(fp.FieldType);
                    var list = pool[cat] as IList;
                    if (list == null) { skipped++; continue; }
                    list.Add(id);
                }

                // 自定义物品加权：重复加入 id 等于提高抽取概率
                int weight = Math.Max(1, PoolWeight);
                foreach (var kv in itemRegistry)
                {
                    string cat = null;
                    try { cat = ReadCategory(kv.Value?.info); } catch { continue; }
                    if (string.IsNullOrEmpty(cat) || !pool.Contains(cat)) continue;
                    var list = pool[cat] as IList;
                    if (list == null) continue;
                    for (int i = 1; i < weight; i++) list.Add(kv.Key);
                }

                fp.SetValue(null, pool);
                Log?.LogInfo("[RshLib] 掉落池已重建：" + pool.Count + " 个分类"
                    + (skipped > 0 ? "（跳过 " + skipped + " 个：" + string.Join("、", skippedIds.ToArray()) + "）" : "")
                    + (weight > 1 ? "，自定义物品权重 ×" + weight : ""));
            }
            catch (Exception e)
            {
                _poolDirty = true;                        // 保留标记，下一轮再试
                _retryAt = Time.unscaledTime + 1f;
                Log?.LogWarning("重建掉落池失败，稍后重试: " + (e.InnerException?.Message ?? e.Message));
            }
        }

        /// <summary>
        /// 绕过掉落池，直接把自定义枪追加进商人货架。
        /// 池子那条路一直没有证据表明枪真的进去了（pool 读出来是 0 项），
        /// 这里直接改商人自己的 items 列表，最可靠。
        /// </summary>
        internal static void InjectGunsIntoTrader(object trader)
        {
            if (trader == null || itemRegistry.Count == 0) return;
            if (UnityEngine.Random.value > GunStockChance) return;

            var t = trader.GetType();
            var fi = t.GetField("items", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            var list = fi?.GetValue(trader) as IList;
            if (list == null) return;

            // 收集枪械 id
            var guns = new List<KeyValuePair<string, ItemInfo>>();
            foreach (var kv in itemRegistry)
            {
                string cat = null;
                try { cat = ReadCategory(kv.Value?.info); } catch { }
                if (!string.IsNullOrEmpty(cat) && cat == "utility")
                    guns.Add(new KeyValuePair<string, ItemInfo>(kv.Key, kv.Value?.info));
            }
            if (guns.Count == 0) return;

            // 找一个模板 TraderItem 实例的类型
            if (list.Count == 0) return;
            var sample = list[0];
            if (sample == null) return;
            var st = sample.GetType();

            // 用「替换」而不是「追加」：交易面板行数有限，追加到末尾的条目看不到
            int add = Mathf.Clamp(GunStockMax, 1, guns.Count);
            var used = new List<int>();
            int replaced = 0;
            for (int i = 0; i < add && i < guns.Count; i++)
            {
                int idx;
                int guard = 0;
                do { idx = UnityEngine.Random.Range(0, list.Count); guard++; } while (used.Contains(idx) && guard < 20);
                if (used.Contains(idx)) continue;
                used.Add(idx);

                var pick = guns[UnityEngine.Random.Range(0, guns.Count)];
                var entry = list[idx];
                if (entry == null) continue;

                var et = entry.GetType();
                var idf = et.GetField("id");
                var vf = et.GetField("value");
                if (idf == null) continue;

                string old = idf.GetValue(entry) as string;
                idf.SetValue(entry, pick.Key);

                int val = 45;
                try
                {
                    if (pick.Value != null)
                    {
                        float raw = pick.Value.value;
                        val = raw > 0f ? Mathf.RoundToInt(raw) : GunFallbackValue;
                    }
                }
                catch { val = GunFallbackValue; }
                if (vf != null)
                {
                    // TraderItem.value 是 int，塞 float 会抛异常被外层吞掉
                    if (vf.FieldType == typeof(int)) vf.SetValue(entry, val);
                    else vf.SetValue(entry, (float)val);
                }
                et.GetField("bought")?.SetValue(entry, false);

                // 保留原 preference：分组标题是按相邻 item 的 preference 变化插入的，
                // 乱改会造成界面出现大量「乐于出售/不舍出售」标题。
                replaced++;
                Log?.LogInfo("[RshLib] 货架替换: " + old + " → " + pick.Key + "（价值 " + val + "）");
            }
            Log?.LogInfo("[RshLib] 本次替换 " + replaced + " 件为 Mod 枪");
        }

        private static MethodInfo _cucoreRegister;
        private static bool _cucoreRegisterTried;

        /// <summary>
        /// 药瓶能被商人/容器刷出，是因为它们走 CUCoreLib 的 ItemRegistry.Register——
        /// 那套注册会自动把物品注入掉落池。枪只在 Item.GlobalItems 里，池子里没有。
        /// 这里补一次 CUCoreLib 注册，让枪获得同样的待遇。
        /// </summary>
        private static void RegisterViaCucore(string id, RshItem item)
        {
            try
            {
                if (!_cucoreRegisterTried)
                {
                    _cucoreRegisterTried = true;
                    foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        Type t = null;
                        try { t = asm.GetType("CUCoreLib.Registries.ItemRegistry"); } catch { }
                        if (t == null) continue;
                        foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
                        {
                            if (m.Name != "Register") continue;
                            var ps = m.GetParameters();
                            // 实际的签名：Register(string id, ItemInfo info, Sprite icon, int spawnFrequency = 1)
                            if (ps.Length >= 3 && ps[0].ParameterType == typeof(string)
                                && ps[1].ParameterType.Name == "ItemInfo")
                            { _cucoreRegister = m; break; }
                        }
                        if (_cucoreRegister != null)
                        {
                            Log?.LogInfo("[RshLib] 已接入 CUCoreLib 物品注册: " + t.FullName);
                            break;
                        }
                    }
                    if (_cucoreRegister == null) Log?.LogWarning("[RshLib] 没找到 CUCoreLib ItemRegistry.Register");
                }
                if (_cucoreRegister == null || item?.info == null) return;

                var icon = item.sprite != null ? item.sprite : ResolveSprite(id);
                var ps2 = _cucoreRegister.GetParameters();
                var args = new object[ps2.Length];
                args[0] = id;
                args[1] = item.info;
                for (int i = 2; i < ps2.Length; i++)
                {
                    var pt = ps2[i].ParameterType;
                    if (pt == typeof(Sprite)) args[i] = icon;
                    else if (pt == typeof(int)) args[i] = 1;   // 与原版枪械相同：池内 1 份
                    else args[i] = pt.IsValueType ? Activator.CreateInstance(pt) : null;
                }

                _cucoreRegister.Invoke(null, args);
                Log?.LogInfo("[RshLib] 已向 CUCoreLib 注册: " + id
                    + " ｜ 图标=" + (icon != null ? icon.name : "无（UI 可能不显示）"));
                Log?.LogInfo("[RshLib] 已向 CUCoreLib 注册: " + id);
            }
            catch (Exception e) { Log?.LogWarning("[RshLib] CUCoreLib 注册失败 " + id + ": " + e.Message); }
        }

        /// <summary>
        /// 枪包只给了 Sprite 文件路径，ItemInfo 上没有图标。
        /// 商人 UI 依赖 CUCoreLib 注册时传入的 Sprite，缺了就整行不渲染。
        /// 这里现造一个物品实例，把它的 SpriteRenderer.sprite 取出来。
        /// </summary>
        private static Sprite ResolveSprite(string id)
        {
            try
            {
                var go = Utils.Create(id, Vector3.zero, 0f);
                if (go == null) return null;
                var sr = go.GetComponentInChildren<SpriteRenderer>();
                var sp = sr != null ? sr.sprite : null;
                UnityEngine.Object.Destroy(go);
                return sp;
            }
            catch { return null; }
        }

        /// <summary>
        /// 原版枪械带 tags "cangetwet,gun"，而枪包只设置了 category/value。
        /// 商人/箱子里那条「随机枪」通道按标签筛选，缺标签就永远进不去。
        /// </summary>
        private static void EnsureGunTag(object info)
        {
            try
            {
                var fi = info.GetType().GetField("tags",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (fi == null) { Log?.LogWarning("[RshLib] 没找到 tags 字段"); return; }

                string tags = (fi.GetValue(info) as string) ?? "";
                if (tags.IndexOf("gun", StringComparison.OrdinalIgnoreCase) >= 0) return;

                fi.SetValue(info, string.IsNullOrEmpty(tags) ? "gun" : tags + ",gun");

                // 有些实现会缓存 SetTags 的结果，重新算一次
                var m = info.GetType().GetMethod("SetTags",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                try { m?.Invoke(info, null); } catch { }

                Log?.LogInfo("[RshLib] 已补 gun 标签: " + tags + " → " + fi.GetValue(info));
            }
            catch (Exception e) { Log?.LogWarning("[RshLib] 补标签失败: " + e.Message); }
        }

        /// <summary>把 RshLib 注册过的物品补进掉落池（可重复调用，不会重复加）</summary>
        internal static float GunStockChance = 0.3f;   // 每个商人上架 mod 枪的概率
        internal static int GunStockMax = 1;           // 单个商人最多几把
        internal static int GunFallbackValue = 45;      // 枪没有价值数据时用的价格   // 每个商人追加枪械的概率

        private static MethodInfo _cucoreEnsure;
        private static bool _cucoreTried;

        /// <summary>
        /// 优先调用 CUCoreLib 的 ItemLootPoolPatch.EnsureItemInLootPool(id, info)。
        /// 我们的药能正常出现在商人和容器里，靠的就是这条通道；枪走同一条就一致了。
        /// </summary>
        private static bool TryCucoreInject(string id, object info)
        {
            try
            {
                if (!_cucoreTried)
                {
                    _cucoreTried = true;
                    foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        Type t = null;
                        try { t = asm.GetType("ItemLootPoolPatch"); } catch { }
                        if (t == null) continue;
                        _cucoreEnsure = t.GetMethod("EnsureItemInLootPool",
                            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                        if (_cucoreEnsure != null)
                        {
                            Log?.LogInfo("[RshLib] 已接入 CUCoreLib 补池通道");
                            break;
                        }
                    }
                }
                if (_cucoreEnsure == null || info == null) return false;

                var ps = _cucoreEnsure.GetParameters();
                _cucoreEnsure.Invoke(null, ps.Length == 2 ? new object[] { id, info } : new object[] { id, info });
                return true;
            }
            catch { return false; }
        }

        private static bool _poolSkippedLogged;

        internal static void EnsureCustomInPool()
        {
            // 掉落池由 CUCoreLib 按 spawnFrequency 统一注入，这里不再重复塞，
            // 否则同一把枪会出现多份（曾导致尸体旁满地是枪）。
            if (!_poolSkippedLogged)
            {
                _poolSkippedLogged = true;
                Log?.LogInfo("[RshLib] 掉落权重由 CUCoreLib 接管（每把 1 份，与原版枪械一致）");
            }
            if (true) return;
            try
            {
                // 先走 CUCoreLib 通道（与药瓶完全一致的逻辑）
                int viaCore = 0, viaSelf = 0;
                foreach (var kv in itemRegistry)
                {
                    if (TryCucoreInject(kv.Key, kv.Value?.info)) viaCore++;
                    else viaSelf++;
                }
                if (viaCore > 0)
                    Log?.LogInfo("[RshLib] 补池：CUCoreLib 通道 " + viaCore + " 个，自建通道 " + viaSelf + " 个");

                var t = AccessTools.TypeByName("ItemLootPool");
                var fp = t?.GetField("pool", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                var pool = fp?.GetValue(null) as IDictionary;
                if (pool == null) return;

                int weight = Math.Max(1, PoolWeight);
                int added = 0, total = 0;
                foreach (var kv in itemRegistry)
                {
                    total++;
                    string cat = null;
                    try { cat = ReadCategory(kv.Value?.info); } catch { continue; }
                    if (string.IsNullOrEmpty(cat)) continue;

                    if (!pool.Contains(cat)) pool[cat] = NewStringList(fp.FieldType);
                    var list = pool[cat] as IList;
                    if (list == null) continue;

                    // 已经在池子里就不重复加主体，只补权重
                    bool present = false;
                    foreach (var o in list) if (o as string == kv.Key) { present = true; break; }
                    if (!present) { list.Add(kv.Key); added++; }
                    for (int i = 1; i < weight; i++) list.Add(kv.Key);
                }
                Log?.LogInfo("[RshLib] 补池完成：" + total + " 个自定义物品，新加入 " + added
                    + " 个，权重 ×" + weight);
            }
            catch (Exception e)
            {
                Log?.LogWarning("[RshLib] 补池异常: " + e.Message);
            }
        }

        /// <summary>安全读取 ItemInfo.category（自定义物品可能为 null 或抛异常）</summary>
        private static string ReadCategory(object info)
        {
            if (info == null) return null;
            var pi = info.GetType().GetProperty("category",
                BindingFlags.Public | BindingFlags.Instance);
            if (pi != null) return pi.GetValue(info) as string;
            var fi = info.GetType().GetField("category",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            return fi?.GetValue(info) as string;
        }

        /// <summary>按 pool 字段的实际类型创建 List&lt;string&gt;</summary>
        private static object NewStringList(Type poolType)
        {
            var valType = poolType.GetGenericArguments()[1];   // List<string>
            return Activator.CreateInstance(valType);
        }

        /// <summary>反射拿游戏的 Item.GlobalItems</summary>
        internal static IDictionary GlobalItems()
        {
            var f = typeof(Item).GetField("GlobalItems",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            return f?.GetValue(null) as IDictionary;
        }
    }

    /// <summary>只拦截「注册表里有的 id」，其余一律放行</summary>
    [HarmonyPatch(typeof(Utils), "Create", new[] { typeof(string), typeof(Vector2), typeof(float) })]
    /// <summary>
    /// 游戏在世界加载时会调用 ItemLootPool.InitializePool() 重建整个池子，
    /// 把我们在注册阶段塞进去的自定义物品全部冲掉。挂在它后面补一次。
    /// </summary>
    [HarmonyPatch]
    internal static class LootPoolRebuildPatch
    {
        [HarmonyTargetMethod]
        private static MethodBase TargetMethod()
        {
            var t = AccessTools.TypeByName("ItemLootPool");
            return t?.GetMethod("InitializePool",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        }

        [HarmonyPostfix]
        private static void Postfix()
        {
            try { Plugin.EnsureCustomInPool(); }
            catch (Exception e) { Plugin.Log?.LogWarning("补池失败: " + e.Message); }
        }
    }

    /// <summary>
    /// 商人库存是在世界生成时抽的，那时池子可能还没补上自定义物品。
    /// 在每次生成库存前再补一次（幂等，开销极小）。
    /// </summary>
    [HarmonyPatch]
    internal static class TraderStockPatch
    {
        [HarmonyTargetMethod]
        private static MethodBase TargetMethod()
        {
            var t = AccessTools.TypeByName("TraderScript");
            return t?.GetMethod("GenerateInventory",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        }

        [HarmonyPrefix]
        private static void Prefix()
        {
            try { Plugin.EnsureCustomInPool(); }
            catch { }
        }

        [HarmonyPostfix]
        private static void Postfix(object __instance)
        {
            try { Plugin.InjectGunsIntoTrader(__instance); }
            catch (Exception e) { Plugin.Log?.LogWarning("商人塞枪失败: " + e.Message); }
        }
    }

    [HarmonyPatch]
    /// <summary>
    /// 商店购买、容器取出等路径不一定走 Utils.Create，因此拿到的枪可能没有 GunScript 配置
    /// （装不了弹、开不了火）。这里在 Item 启动时兜底补一次 onSpawn。
    /// </summary>
    /// <summary>
    /// 枪口对齐（持续）：barrel 与 muzzleParticle 可能挂在不同的父节点上，
    /// 只设置 localPosition 无法保证世界坐标重合。这里每帧把 barrel 的世界坐标
    /// 同步到火光位置——射线起点与火光中心就必然重合。
    /// </summary>
    internal class MuzzleSync : MonoBehaviour
    {
        private Type _gunType;
        private float _nextLog;

        private void Update()
        {
            try
            {
                if (_gunType == null)
                {
                    _gunType = AccessTools.TypeByName("GunScript");
                    if (_gunType == null) return;
                }

                var body = PlayerCamera.main != null ? PlayerCamera.main.body : null;
                if (body == null) return;

                // 角色下所有 GunScript 实例（手持的、背包里的都处理，避免拿错对象）
                var guns = body.GetComponentsInChildren(_gunType, true);
                if (guns == null || guns.Length == 0) return;

                foreach (var g in guns)
                {
                    var gun = g as Component;
                    if (gun == null) continue;

                    var barrel = _gunType.GetField("barrel")?.GetValue(gun) as Transform;
                    var mp = _gunType.GetField("muzzleParticle")?.GetValue(gun) as Component;
                    if (barrel == null || mp == null) continue;

                    // 诊断数据表明：mod 枪的 barrel 挂在 InvSlot（背包槽）下，不在枪上，
                    // 所以射线起点跟枪口差一个 muzzleOffset。
                    // 在枪身下建一个基准点，把 barrel 字段指过去。
                    if (!barrel.IsChildOf(gun.transform))
                    {
                        var holder = gun.transform.Find("__muzzlepoint");
                        if (holder == null)
                        {
                            var go2 = new GameObject("__muzzlepoint");
                            holder = go2.transform;
                            holder.SetParent(gun.transform, false);
                            holder.localPosition = mp.transform.localPosition;
                            holder.localRotation = mp.transform.localRotation;
                            Plugin.Log?.LogInfo("[RshLib] 已为 " + gun.name + " 创建枪口基准点，挂载到枪身下");
                        }
                        var bf = _gunType.GetField("barrel");
                        bf?.SetValue(gun, holder);
                        barrel = holder;
                    }

                    Vector3 aim = mp.transform.position;
                    barrel.position = aim;                    // 射线起点对齐火光
                }

                if (Time.unscaledTime > _nextLog)
                {
                    _nextLog = Time.unscaledTime + 10f;
                    Plugin.Log?.LogInfo("[RshLib] 光柱/射线已对齐火光（" + guns.Length + " 把枪）");
                }
            }
            catch { }
        }
    }

    internal class RshInitMark : MonoBehaviour { }

    internal static class BarrelFix
    {
        /// <summary>
        /// New Gun Loader 把 barrel 设成了枪根（val.barrel = go.transform），
        /// 而火光是有 muzzleOffset 的子节点，导致射线起点与火光永远差一个偏移。
        /// 直接把 barrel 指成火光节点，两者成为同一个对象，偏移恒为 0。
        /// </summary>
        internal static void Apply(GameObject go, Type gunType)
        {
            try
            {
                if (go == null || gunType == null) return;
                var gun = go.GetComponent(gunType);
                if (gun == null) return;

                var mp = gunType.GetField("muzzleParticle")?.GetValue(gun) as Component;
                if (mp == null) return;

                var bf = gunType.GetField("barrel");
                if (bf == null) return;

                var cur = bf.GetValue(gun) as Transform;
                if (cur == mp.transform) return;          // 已对齐

                bf.SetValue(gun, mp.transform);
                Plugin.Log?.LogInfo("[RshLib] barrel 已指向火光节点: " + go.name);
            }
            catch { }
        }
    }

    internal static class MuzzleTip
    {
        /// <summary>取枪械 sprite 的最右点作为枪口（世界坐标）</summary>
        internal static Vector3? Tip(object gun, Type gunType)
        {
            try
            {
                var render = gunType.GetField("render",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(gun) as SpriteRenderer;
                if (render == null || render.sprite == null) return null;

                var b = render.bounds;                       // 世界空间的包围盒
                var barrel = gunType.GetField("barrel")?.GetValue(gun) as Transform;
                bool faceRight = barrel == null || barrel.right.x >= 0f;

                Vector3 p = b.center;
                p.x = faceRight ? b.max.x : b.min.x;
                return p;
            }
            catch { return null; }
        }
    }

    /// <summary>
    /// 开火瞬间修正射线起点：直接作用在「正在开火的那把枪」上，
    /// 不依赖遍历/缓存，避免拿到背包里的另一个实例。
    /// </summary>
    [HarmonyPatch]
    internal static class GunFirePatch
    {
        [HarmonyTargetMethods]
        private static IEnumerable<MethodBase> Targets()
        {
            var t = AccessTools.TypeByName("GunScript");
            if (t == null) yield break;
            foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                if (m.Name == "Fire") yield return m;
        }

        [HarmonyPrefix]
        private static void Prefix(object __instance)
        {
            try
            {
                if (__instance == null) return;
                var t = __instance.GetType();

                // 开火诊断：确认读档后的枪用的是哪种弹药与弹丸数
                try
                {
                    if (Plugin.DiagFire)
                    {
                        var ammo = t.GetField("ammoType")?.GetValue(__instance);
                        var dmg = t.GetField("damage")?.GetValue(__instance);
                        var pellets = t.GetField("pellets")?.GetValue(__instance);
                        var item = (__instance as Component)?.GetComponent<Item>();
                        Plugin.Log?.LogInfo("[开火] " + (item != null ? item.id : "?") +
                            " ammoType=" + ammo + " damage=" + dmg + " pellets=" + pellets);
                    }
                }
                catch { }

                var barrel = t.GetField("barrel")?.GetValue(__instance) as Transform;
                var mp = t.GetField("muzzleParticle")?.GetValue(__instance) as Component;
                if (barrel == null || mp == null) return;

                Vector3 aim = mp.transform.position;
                barrel.position = aim;
                barrel.rotation = mp.transform.rotation;

                var laser = t.GetField("laserLine")?.GetValue(__instance) as Component;
                if (laser != null) laser.transform.position = aim;
            }
            catch { }
        }
    }

    [HarmonyPatch]
    internal static class GunSetupPatch
    {
        [HarmonyTargetMethod]
        private static MethodBase TargetMethod()
        {
            var t = AccessTools.TypeByName("Item");
            return t?.GetMethod("Start", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        }

        private static Type _gunType;
        private static bool _gunTypeTried;
        private static FieldInfo _idField;

        internal static Type GunTypeCached()
        {
            if (!_gunTypeTried) { _gunTypeTried = true; _gunType = AccessTools.TypeByName("GunScript"); }
            return _gunType;
        }

        internal static string ItemId(Component item)
        {
            if (_idField == null)
                _idField = item.GetType().GetField("id",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            return _idField?.GetValue(item) as string;
        }

        [HarmonyPostfix]
        private static void Postfix(object __instance)
        {
            try
            {
                var item = __instance as Component;
                if (item == null) return;

                // 这一层挂在 Item.Start 上，每发子弹的弹壳都会走一遍。
                // AccessTools.TypeByName 要遍历所有程序集，绝对不能每次现查。
                var gunType = GunTypeCached();
                if (gunType == null) return;

                // —— 对所有枪械统一修基准点（含原版枪）——
                // 只要 barrel 与火光不是同一个对象就纠正；原版枪两者本来就一致，不受影响。
                if (item.GetComponent(gunType) != null && item.gameObject.GetComponent<RshInitMark>() == null)
                {
                    item.gameObject.AddComponent<RshInitMark>();
                    BarrelFix.Apply(item.gameObject, gunType);
                }

                var id = ItemId(item);
                if (string.IsNullOrEmpty(id)) return;
                if (!Plugin.itemRegistry.TryGetValue(id, out var rsh) || rsh?.onSpawn == null) return;

                var gun = item.GetComponent(gunType);

                if (gun == null)
                {
                    // 还没有 GunScript：说明是自定义枪，先补初始化（只做一次）
                    if (item.gameObject.GetComponent<RshInitMark>() == null)
                        item.gameObject.AddComponent<RshInitMark>();

                    rsh.onSpawn(item.gameObject, "");       // 商店/容器路径：补一次初始化
                    gun = gunType != null ? item.GetComponent(gunType) : null;
                    if (gunType != null) BarrelFix.Apply(item.gameObject, gunType);
                }

                // 枪口对齐：子弹用的是 GunScript.barrel.position，火光用的是 muzzleParticle。
                // 枪包只设置了火光偏移，barrel 仍沿用模板预制体的位置，所以子弹从错误的点射出。
                try
                {
                    // 无论走哪条路径都要对齐：Utils.Create 建出来的枪同样有这个问题
                    if (gun != null)
                    {
                        var barrel = gunType.GetField("barrel")?.GetValue(gun) as Transform;
                        var muzzleObj = gunType.GetField("muzzleParticle")?.GetValue(gun) as Component;
                        if (barrel != null && muzzleObj != null)
                        {
                            // 关键：barrel 与火光原本挂在不同的父节点下，
                            // 只改 localPosition 世界坐标仍然不重合。
                            // 把 barrel 挪到火光的父节点下、用同一个局部坐标，
                            // 之后就天然同步，不需要每帧对齐。
                            barrel.SetParent(muzzleObj.transform.parent, true);
                            barrel.localPosition = muzzleObj.transform.localPosition;
                            barrel.localRotation = muzzleObj.transform.localRotation;

                            Plugin.Log?.LogInfo("[RshLib] 枪口已合并到火光节点: " + id
                                + " → " + muzzleObj.transform.localPosition
                                + "（父节点 " + (muzzleObj.transform.parent != null ? muzzleObj.transform.parent.name : "无") + "）");
                        }
                    }
                }
                catch { }

                Plugin.Log?.LogInfo("[RshLib] 补初始化枪械: " + id);
            }
            catch (Exception e) { Plugin.Log?.LogWarning("[RshLib] 枪械初始化失败: " + e.Message); }
        }
    }

    internal static class UtilsCreatePatch
    {
        /// <summary>
        /// Utils.Create 有两个重载，直接写 [HarmonyPatch(type, "Create")] 会因歧义抛异常，
        /// 必须显式指定参数表。之前这个类连特性都没有，等于从未生效过。
        /// </summary>
        [HarmonyTargetMethod]
        private static MethodBase TargetMethod()
        {
            var t = AccessTools.TypeByName("Utils");
            if (t == null) { Plugin.Log?.LogWarning("[RshLib] 找不到 Utils 类型"); return null; }
            var m = t.GetMethod("Create", BindingFlags.Public | BindingFlags.Static, null,
                new[] { typeof(string), typeof(Vector2), typeof(float) }, null);
            if (m == null) Plugin.Log?.LogWarning("[RshLib] 找不到 Utils.Create(string, Vector2, float)");
            return m;
        }

        /// <summary>按 itemRegistry 里的定义克隆出自定义物品（含 onSpawn 与耐久修正）</summary>
        internal static GameObject BuildCustomItem(string id, Vector2 pos, float rot)
        {
            var parts = id.Split('$');
            var key = parts[0];
            if (!Plugin.itemRegistry.TryGetValue(key, out var item) || item == null) return null;

            var prefab = Resources.Load(string.IsNullOrEmpty(item.baseItem) ? "geofruit" : item.baseItem) as GameObject;
            if (prefab == null) return null;

            var go = UnityEngine.Object.Instantiate(prefab, pos, Quaternion.Euler(0f, 0f, rot)) as GameObject;
            if (go == null) return null;

            var sr0 = go.GetComponent<SpriteRenderer>();
            if (sr0 != null && item.sprite != null) sr0.sprite = item.sprite;

            var it0 = go.GetComponent<Item>();
            if (it0 != null) it0.id = key;
            go.name = key;

            if (item.onSpawn != null) item.onSpawn(go, parts.Length > 1 ? parts[1] : "");

            var gt0 = AccessTools.TypeByName("GunScript");
            if (gt0 != null) BarrelFix.Apply(go, gt0);

            var it3 = go.GetComponent<Item>();
            if (it3 != null && it3.condition <= 0.001f) it3.SetCondition(1f);

            return go;
        }

        /// <summary>本帧已创建过的对象，用于压掉重复创建（同帧同 id 只允许一个）</summary>
        private static readonly Dictionary<string, GameObject> _sameFrame =
            new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);
        private static int _sameFrameNo = -1;

        internal static bool AlreadyMadeThisFrame(string key, out GameObject go)
        {
            go = null;
            if (_sameFrameNo != Time.frameCount) { _sameFrame.Clear(); _sameFrameNo = Time.frameCount; }
            if (_sameFrame.TryGetValue(key, out var made) && made != null) { go = made; return true; }
            return false;
        }

        internal static void RememberThisFrame(string key, GameObject go)
        {
            if (_sameFrameNo != Time.frameCount) { _sameFrame.Clear(); _sameFrameNo = Time.frameCount; }
            _sameFrame[key] = go;
        }

        /// <summary>调用栈里是否出现过某个方法/类型名</summary>
        /// <summary>
        /// 【已停用】新 StackTrace 每次 0.1~1ms，热路径上调用会把帧率打到个位数。
        /// 需要区分调用来源请改用标志位或计数器，不要建栈。
        /// </summary>
        internal static bool StackHas(string needle)
        {
            return false;
            try
            {
                var st = new System.Diagnostics.StackTrace(2, false);
                for (int i = 0; i < st.FrameCount; i++)
                {
                    var m = st.GetFrame(i)?.GetMethod();
                    if (m == null) continue;
                    if (m.Name != null && m.Name.Contains(needle)) return true;
                    var t = m.DeclaringType;
                    if (t != null && t.Name != null && t.Name.Contains(needle)) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 必须抢在 CUCoreLib 的 CreateItemFallback 之前执行：
        /// 它 patch 的也是 Utils.Create，而 Harmony 里一个 Prefix 返回 false 只跳过原方法，
        /// 不会阻止其他 Prefix —— 两边各建一个，就成了「刷一把出两把」。
        /// </summary>
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(string id, Vector2 pos, float rot, ref GameObject __result)
        {
            try
            {
                if (string.IsNullOrEmpty(id)) return true;

                var parts = id.Split('$');
                var key = parts[0];

                // 不是我们的物品 → 交还原版，避免破坏 UI/其它 mod
                if (!Plugin.itemRegistry.TryGetValue(key, out var item) || item == null) return true;

                // 本帧已经为同一个 id 建过 → 直接复用，不再建第二个
                if (AlreadyMadeThisFrame(key, out var made))
                {
                    __result = made;
                    return false;
                }

                var prefab = Resources.Load(string.IsNullOrEmpty(item.baseItem) ? "geofruit" : item.baseItem);
                if (prefab == null) return true;

                var go = UnityEngine.Object.Instantiate(prefab, pos, Quaternion.Euler(0f, 0f, rot)) as GameObject;
                if (go == null) return true;

                var sr = go.GetComponent<SpriteRenderer>();
                if (sr != null && item.sprite != null) sr.sprite = item.sprite;

                var it = go.GetComponent<Item>();
                if (it != null) it.id = key;

                go.name = key;

                if (item.onSpawn != null)
                    item.onSpawn(go, parts.Length > 1 ? parts[1] : "");

                var gt = AccessTools.TypeByName("GunScript");
                if (gt != null) BarrelFix.Apply(go, gt);

                // 克隆出来的物品耐久默认 0，而枪等物品 destroyAtZeroCondition=true → 立刻自毁。
                // 原版预制体自带耐久，CUCoreLib 实例化也会显式设置，只有我们这条路径没有。
                var it2 = go.GetComponent<Item>();
                if (it2 != null && it2.condition <= 0.001f)
                {
                    it2.SetCondition(1f);
                    Plugin.Log?.LogInfo("[RshLib] 物品耐久为 0，已置 100%: " + key);
                }

                // 初始化/扫描图标这类调用只是借实例读数据，不该落在世界原点
                // 原点是初始化阶段创建物品的典型位置。
                // 之前这里还做了 StackHas 调用栈检查，每次都会 new StackTrace(2,false)，
                // 一帧几十次就是 40~50ms；栈只是用来区分初始化与否，用位置判断足够。
                if (pos.sqrMagnitude < 0.01f)
                {
                    go.SetActive(false);
                    go.transform.position = new Vector3(0f, -10000f, 0f);
                    Plugin.Log?.LogInfo("[追踪] 原点临时实例已移出视野: " + key + " #" + go.GetInstanceID());
                }

                RememberThisFrame(key, go);
                ItemTracker.OnCreated(go, "Utils.Create");
                __result = go;
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("创建自定义物品失败 " + id + ": " + e.Message);
                return true;   // 出了任何问题都退回复原版行为
            }
        }
    }

    /// <summary>
    /// 压住 CUCoreLib 的重复创建。
    /// 它的 UtilsCreatePatches.CreateItemFallback 也挂在 Utils.Create 上，
    /// 而 Harmony 里前缀返回 false 只跳过原方法、不会阻止其它前缀，
    /// 于是同一次调用会被建出两个物品（刷一把出两把）。
    /// 这里在它执行前看一眼：本帧同 id 已经建过就直接复用，跳过它。
    /// </summary>
    // 注意：本补丁未注册进 patches 列表。
    // 去重已由 UtilsCreatePatch 与 InstantiateReturnTrace 覆盖，
    // 这里保持关闭，避免与 CUCoreLib 的 fallback 互相干扰。
    [HarmonyPatch]
    internal static class CucoreFallbackSkip
    {
        [HarmonyTargetMethod]
        private static MethodBase TargetMethod()
        {
            try
            {
                var t = AccessTools.TypeByName("UtilsCreatePatches");
                return t != null ? AccessTools.Method(t, "CreateItemFallback") : null;
            }
            catch { return null; }
        }

        [HarmonyPriority(Priority.First)]
        private static bool Prefix(string id, ref GameObject __result)
        {
            try
            {
                if (string.IsNullOrEmpty(id)) return true;
                var key = id.Split('$')[0];
                if (UtilsCreatePatch.AlreadyMadeThisFrame(key, out var made))
                {
                    __result = made;
                    return false;
                }
            }
            catch { }
            return true;
        }
    }

    /// <summary>
    /// CUCoreLib 读档时会调用 GetOrCreateTemplate(id) 生成模板。
    /// 它自己按 base 物品克隆，缺少枪械组件；这里直接返回我们构建的真实对象。
    /// </summary>
    internal static class TemplatePatch
    {
        /// <summary>
        /// 同一个 id 只构建一次模板。以前每次 GetOrCreateTemplate 都新建一个，
        /// 取图标、读档各调一次 —— 每次都会留下一个 DontDestroyOnLoad 的幽灵物品。
        /// </summary>
        private static readonly Dictionary<string, GameObject> _cache =
            new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);

        [HarmonyTargetMethod]
        private static MethodBase TargetMethod()
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try { types = asm.GetTypes(); } catch { continue; }
                foreach (var t in types)
                {
                    if (t == null || t.Name != "CustomInstantiate") continue;
                    var m = t.GetMethod("GetOrCreateTemplate",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                        null, new[] { typeof(string) }, null);
                    if (m != null) return m;
                }
            }
            return null;
        }

        private static bool Prefix(string id, ref GameObject __result)
        {
            try
            {
                if (string.IsNullOrEmpty(id)) return true;
                if (!Plugin.itemRegistry.ContainsKey(id)) return true;

                if (_cache.TryGetValue(id, out var cached) && cached != null)
                {
                    __result = cached;
                    return false;
                }

                var go = UtilsCreatePatch.BuildCustomItem(id, Vector2.zero, 0f);
                if (go == null) return true;

                go.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.transform.position = new Vector3(0f, -10000f, 0f);
                ItemTracker.OnCreated(go, "GetOrCreateTemplate");
                _cache[id] = go;
                __result = go;

                Plugin.Log?.LogInfo("[RshLib] 读档模板由 RshLib 提供: " + id);
                return false;
            }
            catch { return true; }
        }
    }

    /// <summary>把自定义物品 id 加进控制台 spawn 命令的自动补全列表</summary>
    [HarmonyPatch("ConsoleScript", "RegisterSpawnEntities")]
    internal static class SpawnAutofillPatch
    {
        private static void Postfix()
        {
            try
            {
                var t = AccessTools.TypeByName("ConsoleScript");
                if (t == null) return;

                var search = t.GetMethod("SearchExact",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                    null, new[] { typeof(string) }, null);
                if (search == null) return;

                var cmd = search.Invoke(null, new object[] { "spawn" });
                if (cmd == null) return;

                var f = cmd.GetType().GetField("argAutofill",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                var autofill = f?.GetValue(cmd) as IList;
                if (autofill == null || autofill.Count == 0) return;

                var first = autofill[0] as IList;
                if (first == null) return;

                foreach (var id in Plugin.itemRegistry.Keys)
                {
                    bool has = false;
                    foreach (var x in first) if (x as string == id) { has = true; break; }
                    if (!has) first.Add(id);
                }
                Plugin.Log?.LogInfo("[RshLib] 已把 " + Plugin.itemRegistry.Count + " 个物品 id 加入 spawn 自动补全");
            }
            catch (Exception e) { Plugin.Log?.LogWarning("注册 spawn 补全失败: " + e.Message); }
        }
    }

    /// <summary>游戏重建物品表后，把自定义物品补回去</summary>
    [HarmonyPatch(typeof(Item), "SetupItems")]
    internal static class ItemSetupPatch
    {
        private static void Postfix()
        {
            try
            {
                var dict = Plugin.GlobalItems();
                if (dict == null) return;
                foreach (var kv in Plugin.itemRegistry)
                    if (kv.Value?.info != null) dict[kv.Key] = kv.Value.info;
            }
            catch { }
        }
    }

    /// <summary>
    /// 自定义物品实例追踪：谁建的、建在哪、之后被谁动了、什么时候销毁。
    /// 日志带 instanceID，用于排查「教程关地上莫名刷枪」这类只有加载期才出现的问题。
    /// </summary>
    internal static class ItemTracker
    {
        private sealed class Rec
        {
            public Item item;
            public int id;
            public Vector3 lastPos;
            public Transform lastParent;
            public bool lastActive;
            public float born;
        }

        private static readonly List<Rec> _recs = new List<Rec>();

        internal static void OnCreated(GameObject go, string how)
        {
            try
            {
                if (go == null) return;
                var it = go.GetComponent<Item>();
                if (it == null) return;

                // 同一个对象可能被多条路径先后登记，只记第一次
                int inst = go.GetInstanceID();
                for (int i = 0; i < _recs.Count; i++)
                    if (_recs[i].id == inst && _recs[i].item != null) return;

                var t = go.transform;
                var r = new Rec
                {
                    item = it,
                    id = go.GetInstanceID(),
                    lastPos = t.position,
                    lastParent = t.parent,
                    lastActive = go.activeSelf,
                    born = Time.realtimeSinceStartup
                };
                _recs.Add(r);

                Plugin.Log?.LogInfo("[追踪] 新建 " + it.id + " #" + r.id + " 来源=" + how
                    + " 位置=" + Fmt(r.lastPos) + " 父=" + (t.parent != null ? t.parent.name : "无")
                    + " 激活=" + r.lastActive);
                Plugin.Log?.LogInfo("[追踪] 调用栈: " + Stack());
            }
            catch { }
        }

        internal static void Tick()
        {
            try
            {
                for (int i = _recs.Count - 1; i >= 0; i--)
                {
                    var r = _recs[i];
                    if (r.item == null)
                    {
                        Plugin.Log?.LogInfo("[追踪] 已销毁 #" + r.id
                            + "（存活 " + (Time.realtimeSinceStartup - r.born).ToString("F1") + " 秒）");
                        _recs.RemoveAt(i);
                        continue;
                    }

                    var t = r.item.transform;
                    bool active = r.item.gameObject.activeSelf;
                    if ((t.position - r.lastPos).sqrMagnitude > 1f || t.parent != r.lastParent || active != r.lastActive)
                    {
                        Plugin.Log?.LogInfo("[追踪] 变动 " + r.item.id + " #" + r.id
                            + " " + Fmt(r.lastPos) + " → " + Fmt(t.position)
                            + " 父=" + (t.parent != null ? t.parent.name : "无")
                            + " 激活=" + active);
                        r.lastPos = t.position;
                        r.lastParent = t.parent;
                        r.lastActive = active;
                    }
                }
            }
            catch { }
        }

        private static string Fmt(Vector3 v)
            => "(" + v.x.ToString("F1") + "," + v.y.ToString("F1") + ")";

        /// <summary>截取调用栈，跳过 Harmony 与本层包装，只留真正的发起方</summary>
        private static string Stack()
        {
            try
            {
                var st = new System.Diagnostics.StackTrace(2, false);
                var sb = new System.Text.StringBuilder();
                int n = 0;
                for (int i = 0; i < st.FrameCount && n < 8; i++)
                {
                    var m = st.GetFrame(i)?.GetMethod();
                    var t = m?.DeclaringType;
                    if (t == null) continue;
                    var tn = t.Name;
                    if (tn == "ItemTracker" || tn == "Plugin") continue;
                    if (sb.Length > 0) sb.Append(" < ");
                    sb.Append(tn).Append('.').Append(m.Name);
                    n++;
                }
                return sb.ToString();
            }
            catch { return ""; }
        }
    }

    /// <summary>
    /// 追踪 CUCoreLib 自己那条实例化路径（InstantiateReturn → 克隆模板）。
    /// 之前那批「每个自定义枪各一把、沿地面排开」的对象就是从这里出来的，
    /// 但它是 CUCoreLib 内部调用，我们的两个入口都抓不到，只能直接监听它。
    /// </summary>
    [HarmonyPatch]
    internal static class InstantiateReturnTrace
    {
        [HarmonyTargetMethod]
        private static MethodBase TargetMethod()
        {
            try
            {
                var t = AccessTools.TypeByName("CustomInstantiate");
                if (t == null) return null;
                foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (m.Name == "InstantiateReturn") return m;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 去重：本帧同 id 已经建过就直接复用，不再让 CUCoreLib 的兜底再建一个。
        /// （之前试图给 CreateItemFallback 再套补丁，Harmony 生成 IL 失败，只能拦在这里）
        /// </summary>
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(object[] __args, ref GameObject __result)
        {
            try
            {
                if (__args == null || __args.Length < 1) return true;
                var id = __args[0] as string;
                if (string.IsNullOrEmpty(id)) return true;
                var key = id.Split('$')[0];
                if (!Plugin.itemRegistry.ContainsKey(key)) return true;

                if (UtilsCreatePatch.AlreadyMadeThisFrame(key, out var made) && made != null)
                {
                    __result = made;
                    return false;
                }
            }
            catch { }
            return true;
        }

        [HarmonyPostfix]
        private static void Postfix(object[] __args, ref GameObject __result)
        {
            try
            {
                if (__result == null || __args == null || __args.Length < 1) return;
                var id = __args[0] as string;
                if (string.IsNullOrEmpty(id)) return;
                if (!Plugin.itemRegistry.ContainsKey(id)) return;

                ItemTracker.OnCreated(__result, "InstantiateReturn");

                // 位置恰为原点、且是 Utils.Create 兜底出来的实例：
                // 调用方只是借它读图标/读数值，未必会销毁（教程关的原点正好是训练场中央）。
                // 直接把它移出视野并关掉，避免以「地上多一把枪」的形式出现。
                Vector3 pos = Vector3.zero;
                if (__args.Length > 1)
                {
                    if (__args[1] is Vector3 v3) pos = v3;
                    else if (__args[1] is Vector2 v2) pos = v2;
                }

                if (pos.sqrMagnitude < 0.01f)
                {
                    __result.SetActive(false);
                    __result.transform.position = new Vector3(0f, -10000f, 0f);
                    Plugin.Log?.LogInfo("[追踪] 原点临时实例已移出视野: " + id
                        + " #" + __result.GetInstanceID());
                }
            }
            catch { }
        }

        private static bool StackHas(string needle)
        {
            try
            {
                var st = new System.Diagnostics.StackTrace(2, false);
                for (int i = 0; i < st.FrameCount; i++)
                {
                    var m = st.GetFrame(i)?.GetMethod();
                    if (m == null) continue;
                    // CreateItemFallback 是方法名，类型名是 UtilsCreatePatches，两个都要看
                    if (m.Name != null && m.Name.Contains(needle)) return true;
                    var t = m.DeclaringType;
                    if (t != null && t.Name != null && t.Name.Contains(needle)) return true;
                }
            }
            catch { }
            return false;
        }
    }

    /// <summary>
    /// 拦住 RichModifier.Initialize 在「世界方块还没就绪」时的调用。
    ///
    /// 读档流程里 WorldGeneration 会把私有字段 worldBlocks 置空，
    /// 而 Together 的读档 Postfix 会延迟调用富矿层的 Initialize，
    /// 它在 GenerateOres 里直接访问 worldBlocks[x, y] → NullReferenceException。
    /// 这个异常会把读档协程中断，结果世界没有从存档恢复，
    /// 玩家被丢回第一层的初始登录舱。
    ///
    /// 这里在方块数组为空时直接跳过：读档本来也不需要重新随机矿脉，
    /// 矿应该由存档数据恢复。
    /// </summary>
    [HarmonyPatch]
    internal static class RichModifierGuard
    {
        private static FieldInfo _blocks;

        [HarmonyTargetMethod]
        private static MethodBase TargetMethod()
        {
            try
            {
                var t = AccessTools.TypeByName("RichModifier");
                return t?.GetMethod("Initialize", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                    null, new[] { typeof(WorldGeneration) }, null);
            }
            catch { return null; }
        }

        [HarmonyPrefix]
        private static bool Prefix(WorldGeneration world)
        {
            try
            {
                if (world == null) return false;
                if (_blocks == null)
                    _blocks = AccessTools.Field(typeof(WorldGeneration), "worldBlocks");
                if (_blocks == null) return true;

                if (_blocks.GetValue(world) == null)
                {
                    Plugin.Log?.LogWarning("[修复] worldBlocks 尚未就绪，跳过富矿层重生成（否则会中断读档）");
                    return false;
                }
                return true;
            }
            catch { return true; }
        }
    }

    /// <summary>
    /// 新开一局时把种子标记清掉，否则会沿用上一局的快照目录。
    /// </summary>
    [HarmonyPatch]
    internal static class FreshRunSeedResetPatch
    {
        [HarmonyTargetMethod]
        private static MethodBase TargetMethod()
        {
            try
            {
                var t = AccessTools.TypeByName("WorldEngineArbiter");
                return t?.GetMethod("ApplyForFreshRun", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            }
            catch { return null; }
        }

        [HarmonyPostfix]
        private static void Postfix()
        {
            try
            {
                MpRollbackSeedPatch.LastSeed = 0;
                MpRollbackSeedPatch.PendingTimeMs = 0;
                Plugin.Log?.LogInfo("[世界快照] 新开一局，快照目录重置");
            }
            catch { }
        }
    }

    /// <summary>
    /// 让多人读档按固定种子生成世界，等效于「按主机地图进入」。
    ///
    /// 现状：CU SaveManager 判定联机存档要用 krok 引擎，就把世界控制权交给 Together；
    /// 而 Together 的 mp_save 只有 4KB，仅记录「你在第几层」，不含地形也不含种子。
    /// 结果每次读档都用随机状态重画地图，玩家改动全丢。
    ///
    /// 做法：在 PrepareMpRollback 之后，如果引擎被判成 krok 且种子未激活，
    /// 就把引擎切成 Self 并 Activate 一个稳定种子。
    /// 种子优先取 sidecar 里记录的 qolSeed，没有就用 mp_save/save.sv 的 FNV 算一个并回写，
    /// 这样双端、每次读档拿到的都是同一个种子 → 生成同一张地图。
    /// </summary>
    [HarmonyPatch]
    internal static class MpRollbackSeedPatch
    {
        private static Type _arbiter;
        private static Type _seeded;

        /// <summary>回滚存档里记的玩家位置，世界生成结束后应用</summary>
        internal static bool HasPendingPos;
        internal static Vector3 PendingPos;

        /// <summary>当前世界的种子（快照按它分目录，不同存档互不覆盖）</summary>
        internal static int LastSeed;

        /// <summary>该存档记录的最后游玩时间（毫秒），用于挑对应时间点的快照</summary>
        internal static long PendingTimeMs;

        [HarmonyTargetMethod]
        private static MethodBase TargetMethod()
        {
            try
            {
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type[] ts;
                    try { ts = asm.GetTypes(); } catch { continue; }
                    foreach (var t in ts)
                    {
                        if (t == null) continue;
                        if (t.Name == "WorldEngineArbiter") _arbiter = t;
                        else if (t.Name == "SeededWorldEngine") _seeded = t;
                    }
                }
                return _arbiter != null ? AccessTools.Method(_arbiter, "PrepareMpRollback") : null;
            }
            catch { return null; }
        }

        [HarmonyPostfix]
        private static void Postfix(object[] __args)
        {
            try
            {
                if (_arbiter == null || _seeded == null) return;

                var curPi = _arbiter.GetProperty("Current",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                var cur = curPi?.GetValue(null);
                if (cur == null || cur.ToString() != "Krok") return;      // 只处理联机回档

                var actPi = _seeded.GetProperty("IsActive",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (actPi != null && (bool)actPi.GetValue(null)) return;

                var sidecar = __args != null && __args.Length > 0 ? __args[0] : null;
                CapturePos(sidecar);
                CaptureTime(sidecar);
                int seed = SeedOf(sidecar);
                if (seed == 0) return;
                LastSeed = seed;

                AccessTools.Method(_seeded, "Activate")?.Invoke(null, new object[] { seed, "" });

                var self = Enum.Parse(cur.GetType(), "Self");
                // private set 必须走 GetSetMethod(true)，PropertyInfo.SetValue 会失败
                curPi?.GetSetMethod(true)?.Invoke(null, new object[] { self });

                Plugin.Log?.LogWarning("[联机回档] 已切到种子引擎，种子 " + seed
                    + "（世界将按此种子生成，双端一致）");
            }
            catch (Exception e) { Plugin.Log?.LogWarning("[联机回档] 种子接管失败: " + e.Message); }
        }

        /// <summary>记下存档时间，读地形快照时用来挑最接近的那一份</summary>
        private static void CaptureTime(object sidecar)
        {
            try
            {
                if (sidecar == null) return;
                var pi = sidecar.GetType().GetProperty("LastPlayedAtUnixMs",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (pi == null) return;
                PendingTimeMs = Convert.ToInt64(pi.GetGetMethod(true).Invoke(sidecar, null));
            }
            catch { }
        }

        /// <summary>把 sidecar 里的玩家坐标记下来，等世界生成完再传送</summary>
        private static void CapturePos(object sidecar)
        {
            try
            {
                if (sidecar == null) return;
                var t = sidecar.GetType();
                const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

                var hasPi = t.GetProperty("HasPlayerPos", F);
                if (hasPi == null || !(bool)hasPi.GetGetMethod(true).Invoke(sidecar, null)) return;

                var xPi = t.GetProperty("PlayerX", F);
                var yPi = t.GetProperty("PlayerY", F);
                if (xPi == null || yPi == null) return;

                float x = Convert.ToSingle(xPi.GetGetMethod(true).Invoke(sidecar, null));
                float y = Convert.ToSingle(yPi.GetGetMethod(true).Invoke(sidecar, null));
                PendingPos = new Vector3(x, y, 0f);
                HasPendingPos = true;

                Plugin.Log?.LogWarning("[联机回档] 记下存档坐标 " + Fmt(PendingPos) + "，世界生成后应用");
            }
            catch { }
        }

        private static string Fmt(Vector3 v) => "(" + v.x.ToString("F1") + "," + v.y.ToString("F1") + ")";

        /// <summary>
        /// 读当前世界的种子：联机在 mp_save\STEAM_xxx\save.sv.json，
        /// 单人在根目录 save.sv.json。两处都要看，否则单人会一直拿 0，
        /// 快照全塞进 s0 目录，不同单人世界互相覆盖。
        /// </summary>
        internal static int AnyQolSeed()
        {
            try
            {
                var root = Application.persistentDataPath;
                var list = new List<string>();

                var rootMeta = System.IO.Path.Combine(root, "save.sv.json");
                if (System.IO.File.Exists(rootMeta)) list.Add(rootMeta);

                var mp = System.IO.Path.Combine(root, "mp_save");
                if (System.IO.Directory.Exists(mp))
                    list.AddRange(System.IO.Directory.GetFiles(mp, "save.sv.json", System.IO.SearchOption.AllDirectories));

                // 取修改时间最新的那份
                string newest = null;
                long newestT = 0;
                foreach (var f in list)
                {
                    long t = System.IO.File.GetLastWriteTimeUtc(f).Ticks;
                    if (t > newestT) { newestT = t; newest = f; }
                }
                if (newest == null) return 0;

                var txt = System.IO.File.ReadAllText(newest);
                int i = txt.IndexOf("\"qolSeed\"", StringComparison.Ordinal);
                if (i < 0) return 0;
                i = txt.IndexOf(':', i);
                if (i < 0) return 0;

                int j = i + 1;
                while (j < txt.Length && (txt[j] == ' ' || txt[j] == '\t')) j++;
                int start = j;
                if (j < txt.Length && txt[j] == '-') j++;
                while (j < txt.Length && char.IsDigit(txt[j])) j++;
                if (j <= start) return 0;

                return int.TryParse(txt.Substring(start, j - start), out var v) ? v : 0;
            }
            catch { return 0; }
        }

        /// <summary>优先取 sidecar 里记的种子；没有就用共享存档文件的 FNV 算一个并回写</summary>
        private static int SeedOf(object sidecar)
        {
            try
            {
                if (sidecar != null)
                {
                    var t = sidecar.GetType();
                    var pi = t.GetProperty("QolSeed",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (pi != null)
                    {
                        int cur = Convert.ToInt32(pi.GetGetMethod(true).Invoke(sidecar, null));
                        if (cur != 0) return cur;
                    }
                }
            }
            catch { }

            int seed = FnvOfSharedSave();
            if (seed == 0) return 0;

            try
            {
                if (sidecar != null)
                {
                    var pi = sidecar.GetType().GetProperty("QolSeed",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    pi?.GetSetMethod(true)?.Invoke(sidecar, new object[] { seed });
                }
            }
            catch { }

            return seed;
        }

        /// <summary>mp_save/save.sv 是双端共享的那个文件，用它算种子两边一致</summary>
        private static int FnvOfSharedSave()
        {
            try
            {
                var path = System.IO.Path.Combine(Application.persistentDataPath, "mp_save", "save.sv");
                if (!System.IO.File.Exists(path)) return 0;

                uint h = 2166136261u;
                foreach (var b in System.IO.File.ReadAllBytes(path))
                {
                    h ^= b;
                    h *= 16777619u;
                }
                int seed = (int)(h & 0x7FFFFFFF);
                return seed == 0 ? 1 : seed;
            }
            catch { return 0; }
        }
    }

    /// <summary>
    /// 世界快照：把整张地图的方块存成文件，读档时灌回去。
    ///
    /// 游戏本身只存宽高（WorldSaveData 只有 chunkWidth/chunkHeight），
    /// 读档永远是按种子重新生成，玩家挖的洞、建的墙全部丢失。
    /// 这里学泰拉瑞亚的做法——世界文件独立保存：
    ///   生成结束后 → 把 worldBlocks 整张写成 mp_save/world.&lt;层&gt;.blocks
    ///   读档生成结束 → 读回来覆盖，只重建有差异的区块
    /// 1024×1024 的 ushort 是 2MB，泰拉瑞亚的世界文件是 12MB，这个量级完全撑得住。
    /// </summary>
    internal class WorldSnapshotTick : MonoBehaviour
    {
        /// <summary>
        /// 优先复用 MiniMapLite 缓存的 worldBlocks 引用。
        /// 它每帧都在读这张表，我们存档时再反射取一遍是重复劳动（2MB）。
        /// 取不到（没装小地图）再走原来的反射路径。
        /// </summary>
        private static ushort[,] TrySharedBlocks()
        {
            try
            {
                var t = AccessTools.TypeByName("MiniMapLite.MapRenderer");
                if (t == null) return null;
                var p = t.GetProperty("SharedBlocks",
                    BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
                return p?.GetValue(null) as ushort[,];
            }
            catch { return null; }
        }

        private static byte[,] TrySharedFluid()
        {
            try
            {
                var t = AccessTools.TypeByName("MiniMapLite.MapRenderer");
                if (t == null) return null;
                var p = t.GetProperty("SharedFluid",
                    BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
                return p?.GetValue(null) as byte[,];
            }
            catch { return null; }
        }

        private static FieldInfo _blocksField;
        private bool _sawGenerating;
        private float _nextSave;

        /// <summary>独立目录，不写 mp_save，避免和存档管理器互相踩</summary>
        private static string Root
            => System.IO.Path.Combine(Application.persistentDataPath, "WorldSnapshot");

        /// <summary>按「种子 + 层」分目录：不同存档（不同种子）的世界互不覆盖</summary>
        private static string DirOf(int layer)
            => System.IO.Path.Combine(Root, "s" + MpRollbackSeedPatch.LastSeed, "l" + layer);

        private static string CurrentFile(int layer)
            => System.IO.Path.Combine(DirOf(layer), "current.blocks");

        private void Update()
        {
            try
            {
                var w = WorldGeneration.world;
                if (w == null) return;

                // 生成过程结束的那一帧：恢复快照
                if (w.generatingWorld) { _sawGenerating = true; return; }
                if (_sawGenerating)
                {
                    _sawGenerating = false;
                    Restore(w);
                    // 实验特性：联机回位传送，稳定版不启用
                    // QueuePlayerWarps();
                }

                // 生成结束后玩家对象才存在，所以每帧试着应用一次，成功即清标记
                if (!w.generatingWorld && MpRollbackSeedPatch.HasPendingPos) ApplyPendingPos();

                // 实验特性：联机回位传送，稳定版不启用
                // if (IsMultiplayerRunning()) TickPlayerWarps();

                // 不再定时保存：快照只在「游戏真正存档」时产生一份，
                // 没有存档就没有恢复点，这样文件数和存档数一一对应。
            }
            catch (Exception e) { Plugin.Log?.LogWarning("[世界快照] 异常: " + e.Message); }
        }

        private void Start()
        {
            try
            {
                if (!System.IO.Directory.Exists(Root)) { Plugin.Log?.LogInfo("[世界快照] 尚无快照目录"); return; }
                CleanOrphans();
                var files = System.IO.Directory.GetFiles(Root, "*.blocks", System.IO.SearchOption.AllDirectories);
                long totalMb = 0;
                foreach (var f in files) totalMb += new System.IO.FileInfo(f).Length;
                Plugin.Log?.LogInfo("[世界快照] 现有快照 " + files.Length + " 份，共 "
                    + (totalMb / 1024f / 1024f).ToString("F1") + " MB（按种子/层/时间点分开）");

                int shown = 0;
                foreach (var f in files)
                {
                    if (shown++ >= 8) { Plugin.Log?.LogInfo("[世界快照]   …（其余省略）"); break; }
                    var fi = new System.IO.FileInfo(f);
                    Plugin.Log?.LogInfo("[世界快照]   " + fi.Name + " "
                        + (fi.Length / 1024f).ToString("F0") + "KB 修改于 " + fi.LastWriteTime.ToString("MM-dd HH:mm"));
                }
            }
            catch { }
        }

        /// <summary>整份文件的 FNV-1a，用于比对「存的和读的是不是同一份」</summary>
        private static uint FnvOfFile(string path)
        {
            try
            {
                uint h = 2166136261u;
                using (var fs = System.IO.File.OpenRead(path))
                {
                    int n;
                    var buf = new byte[81920];
                    while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                        for (int i = 0; i < n; i++) { h ^= buf[i]; h *= 16777619u; }
                }
                return h;
            }
            catch { return 0; }
        }

        // 退出不再额外保存：正常退出前游戏会存档（SaveGame 后置已覆盖），
        // 强退则不产生快照——那本来也不是一个有效的恢复点。

        /// <summary>回滚存档里记的坐标：读档后把角色放回原处（联机下 Together 只会放到出生点）</summary>
        private static void ApplyPendingPos()
        {
            try
            {
                if (!MpRollbackSeedPatch.HasPendingPos) return;
                var body = PlayerCamera.main != null ? PlayerCamera.main.body : null;
                if (body == null) return;

                var before = body.transform.position;
                body.transform.position = MpRollbackSeedPatch.PendingPos;
                MpRollbackSeedPatch.HasPendingPos = false;

                Plugin.Log?.LogWarning("[联机回档] 玩家位置 " + Fmt(before) + " → " + Fmt(MpRollbackSeedPatch.PendingPos)
                    + "（若明显不对，说明存档坐标与游戏坐标不是同一套）");
            }
            catch { }
        }

        private static string Fmt(Vector3 v) => "(" + v.x.ToString("F1") + "," + v.y.ToString("F1") + ")";

        /// <summary>
        /// 找到刚写出的游戏存档（单人根目录 / 联机 mp_save 下最新的 save.sv）
        /// </summary>
        private static string LatestSaveFile()
        {
            try
            {
                string best = null;
                long bestT = 0;

                var root = Application.persistentDataPath;
                var single = System.IO.Path.Combine(root, "save.sv");
                if (System.IO.File.Exists(single))
                {
                    best = single;
                    bestT = System.IO.File.GetLastWriteTimeUtc(single).Ticks;
                }

                var mp = System.IO.Path.Combine(root, "mp_save");
                if (System.IO.Directory.Exists(mp))
                {
                    foreach (var f in System.IO.Directory.GetFiles(mp, "save.sv", System.IO.SearchOption.AllDirectories))
                    {
                        long t = System.IO.File.GetLastWriteTimeUtc(f).Ticks;
                        if (t > bestT) { bestT = t; best = f; }
                    }
                }
                return best;
            }
            catch { return null; }
        }

        /// <summary>
        /// 直接从存档文件里取 runTime（gzip 里的 JSON）。
        /// 比用 savedRunTime + realTimeElapsed 现算更可靠：那是同一份数据的唯一真源。
        /// </summary>
        internal static float RunTimeFromSave()
        {
            try
            {
                var path = LatestSaveFile();
                if (path == null) return -1f;

                return ParseRunTime(SaveJson(path));
            }
            catch { return -1f; }
        }

        /// <summary>供存档补丁调用：游戏一存档就同步落盘，避免只靠定时和退出</summary>
        internal static void SaveNow()
        {
            try
            {
                var w = WorldGeneration.world;
                if (w != null) Save(w, true);
            }
            catch { }
        }

        private static ushort[,] Blocks(WorldGeneration w)
        {
            // 先问 MiniMapLite 要缓存引用：它每帧都在读这张表，我们不必再反射一次
            var shared = TrySharedBlocks();
            if (shared != null) return shared;

            if (_blocksField == null)
                _blocksField = AccessTools.Field(typeof(WorldGeneration), "worldBlocks");
            return _blocksField?.GetValue(w) as ushort[,];
        }

        private static byte[] Gunzip(byte[] raw)
        {
            using (var ms = new System.IO.MemoryStream(raw))
            using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionMode.Decompress))
            using (var outMs = new System.IO.MemoryStream())
            {
                gz.CopyTo(outMs);
                return outMs.ToArray();
            }
        }

        /// <summary>
        /// 读取存档内的 JSON 字节流。三种格式都存在，必须都认：
        ///   PK..    → zip 包，内层通常还是 gzip（新格式，存档管理器打包用）
        ///   1f 8b   → 纯 gzip（旧格式 / 当前 save.sv）
        ///   其他    → 明文 JSON
        /// </summary>
        internal static byte[] SaveJson(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)) return null;

                var raw = System.IO.File.ReadAllBytes(path);
                if (raw.Length < 2) return null;

                if (raw[0] == 0x1f && raw[1] == 0x8b) return Gunzip(raw);

                if (raw[0] == (byte)'P' && raw[1] == (byte)'K')
                {
                    using (var ms = new System.IO.MemoryStream(raw))
                    using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Read))
                    {
                        foreach (var e in zip.Entries)
                        {
                            if (!e.Name.EndsWith("save.sv", StringComparison.OrdinalIgnoreCase)) continue;

                            byte[] inner;
                            using (var st = e.Open())
                            using (var outMs = new System.IO.MemoryStream())
                            {
                                st.CopyTo(outMs);
                                inner = outMs.ToArray();
                            }
                            if (inner.Length > 2 && inner[0] == 0x1f && inner[1] == 0x8b) inner = Gunzip(inner);
                            return inner;
                        }
                    }
                    return null;
                }

                return raw;
            }
            catch { return null; }
        }

        private static float ParseRunTime(byte[] json)
        {
            try
            {
                if (json == null || json.Length == 0) return -1f;

                var text = System.Text.Encoding.UTF8.GetString(json);
                int i = text.IndexOf("\"runTime\"", StringComparison.Ordinal);
                if (i < 0) return -1f;
                i = text.IndexOf(':', i);
                if (i < 0) return -1f;

                int j = i + 1;
                while (j < text.Length && (text[j] == ' ' || text[j] == '\t')) j++;
                int start = j;
                while (j < text.Length && (char.IsDigit(text[j]) || text[j] == '.' || text[j] == '-'
                       || text[j] == 'E' || text[j] == 'e' || text[j] == '+')) j++;
                if (j <= start) return -1f;

                return float.Parse(text.Substring(start, j - start),
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture);
            }
            catch { return -1f; }
        }

        /// <summary>从任意格式的存档文件取 runTime（zip / gzip / 明文都支持）</summary>
        internal static float RunTimeFromSlot(string svPath)
        {
            return ParseRunTime(SaveJson(svPath));
        }

        /// <summary>
        /// 按 runTime 删掉对应的地形与小地图（存档 = 数据的唯一依据）。
        /// </summary>
        internal static void DeleteByRunTime(float runTime, string svPath)
        {
            try
            {
                if (runTime <= 0f) return;
                int rt = Mathf.RoundToInt(runTime * 10f);

                // 存档名 42502-3-1796745568.sv 里的中间位是层号：只删这一层的数据，
                // 其他层同一时刻的存档不受牵连
                int biome = -1;
                int sid = -1;
                try
                {
                    var meta = (svPath ?? "") + ".json";
                    if (System.IO.File.Exists(meta)) sid = QolSeedOf(meta);
                }
                catch { }

                var baseName = System.IO.Path.GetFileNameWithoutExtension(svPath ?? "");
                var parts = baseName.Split('-');
                if (parts.Length >= 3 && int.TryParse(parts[1], out var b)) biome = b;

                int removed = 0;
                if (System.IO.Directory.Exists(Root))
                {
                    foreach (var seedDir in System.IO.Directory.GetDirectories(Root, "s*"))
                    {
                        if (sid > 0)
                        {
                            var sd = System.IO.Path.GetFileName(seedDir);
                            if (sd.Length < 2 || !int.TryParse(sd.Substring(1), out var ds) || ds != sid) continue;
                        }

                        string layerDir = biome >= 0
                            ? System.IO.Path.Combine(seedDir, "l" + biome)
                            : seedDir;      // 解析不出层号时才退回全量

                        if (!System.IO.Directory.Exists(layerDir)) continue;

                        foreach (var f in System.IO.Directory.GetFiles(layerDir, "h*.blocks", System.IO.SearchOption.AllDirectories))
                        {
                            var nm = System.IO.Path.GetFileNameWithoutExtension(f);
                            int dash = nm.IndexOf('-');
                            if (dash < 0) continue;
                            if (!int.TryParse(nm.Substring(dash + 1), out var v)) continue;
                            if (v != rt) continue;
                            try { System.IO.File.Delete(f); removed++; } catch { }
                        }
                    }
                }

                // 小地图不按层存（一份记录跨层共用），删除存档时不碰它，
                // 交给启动清理：只有当该时长在所有层都没有存档时才回收

                if (removed > 0)
                    Plugin.Log?.LogInfo("[世界快照] 随存档按游玩时长删除 " + removed
                        + " 份数据（时长 " + (rt / 10f).ToString("F1") + " 秒）");
            }
            catch { }
        }

        /// <summary>
        /// 存档管理器删掉某个存档时调用：把那个时间点的地形快照一并删掉。
        /// slotFullPath 形如 CuSaveManager\slots\42502\2026-12-08\42502-0-1796727788.sv，
        /// 末段就是时间戳。
        /// </summary>
        internal static void DeleteSnapshotsFor(string slotFullPath)
        {
            try
            {
                if (string.IsNullOrEmpty(slotFullPath)) return;

                var name = System.IO.Path.GetFileNameWithoutExtension(slotFullPath);
                var parts = name.Split('-');
                if (parts.Length < 3) return;
                if (!long.TryParse(parts[parts.Length - 1], out var sec) || sec <= 0) return;
                if (!int.TryParse(parts[1], out var biomeOnly)) biomeOnly = -1;

                if (!System.IO.Directory.Exists(Root)) return;

                // 只删「最接近这一秒」的那一份，避免两个存档相隔很近时误删对方的
                string best = null;
                long bestDelta = 61;
                var searchDirs = new List<string>();
                foreach (var sd in System.IO.Directory.GetDirectories(Root, "s*"))
                {
                    var ld = biomeOnly >= 0 ? System.IO.Path.Combine(sd, "l" + biomeOnly) : sd;
                    if (System.IO.Directory.Exists(ld)) searchDirs.Add(ld);
                }

                var allFiles = new List<string>();
                foreach (var d in searchDirs)
                {
                    if (System.IO.Directory.Exists(d))
                        allFiles.AddRange(System.IO.Directory.GetFiles(d, "h*.blocks"));
                }

                foreach (var f in allFiles)
                {
                    var fn = System.IO.Path.GetFileNameWithoutExtension(f);
                    int dash3 = fn.IndexOf('-');
                    var secPart2 = dash3 > 1 ? fn.Substring(1, dash3 - 1) : fn.Substring(1);
                    if (!long.TryParse(secPart2, out var t)) continue;
                    long d = Math.Abs(t - sec);
                    if (d < bestDelta) { bestDelta = d; best = f; }
                    if (d == 0) { bestDelta = 0; best = f; }     // 秒数精确相等优先
                }

                if (best != null)
                {
                    try { System.IO.File.Delete(best); }
                    catch { return; }
                    Plugin.Log?.LogInfo("[世界快照] 随存档删除 " + System.IO.Path.GetFileName(best)
                        + "（与存档相差 " + bestDelta + " 秒）");
                }
            }
            catch { }
        }

        /// <summary>一个存档的身份：种子 + 层 + 游玩时长（三段全部相等才算同一份）</summary>
        internal struct SaveIdentity
        {
            public int Seed;
            public int Layer;
            public int Rt;
            public long Mtime;
            public string Path;

            /// <summary>三段齐全且全部相等才算同一份</summary>
            public bool SameData(int seed, int layer, int rt)
                => Seed > 0 && Rt > 0 && Seed == seed && Layer == layer && Rt == rt;

            /// <summary>种子或时长缺失时，只按「层 + 时长」保守匹配，宁可多留不误删</summary>
            public bool SameLoosely(int layer, int rt)
                => Rt > 0 && Rt == rt && Layer == layer;
        }

        /// <summary>
        /// 读某个存档的身份证。
        /// 层来自文件名 42502-3-1796745568.sv 的中间位；
        /// 时长来自 .sv 内 gzip JSON；
        /// 种子来自同目录同名 .sv.json（没有就退回当前世界的种子）。
        /// </summary>
        internal static SaveIdentity IdentityOf(string svPath)
        {
            var id = new SaveIdentity { Path = svPath, Seed = -1, Layer = -1, Rt = -1 };

            try
            {
                if (string.IsNullOrEmpty(svPath) || !System.IO.File.Exists(svPath)) return id;

                id.Mtime = System.IO.File.GetLastWriteTimeUtc(svPath).Ticks;

                var name = System.IO.Path.GetFileNameWithoutExtension(svPath);
                var parts = name.Split('-');
                if (parts.Length >= 3 && int.TryParse(parts[1], out var b) && b >= 0 && b <= 20)
                    id.Layer = b;

                float rt = RunTimeFromSlot(svPath);
                if (rt > 0f) id.Rt = Mathf.RoundToInt(rt * 10f);

                var meta = svPath + ".json";
                if (System.IO.File.Exists(meta)) id.Seed = QolSeedOf(meta);
            }
            catch { }

            return id;
        }

        /// <summary>从 sidecar 文本里取 qolSeed</summary>
        private static int QolSeedOf(string metaPath)
        {
            try
            {
                var txt = System.IO.File.ReadAllText(metaPath);
                int i = txt.IndexOf("\"qolSeed\"", StringComparison.Ordinal);
                if (i < 0) return 0;
                i = txt.IndexOf(':', i);
                if (i < 0) return 0;

                int j = i + 1;
                while (j < txt.Length && (txt[j] == ' ' || txt[j] == '\t')) j++;
                int start = j;
                if (j < txt.Length && txt[j] == '-') j++;
                while (j < txt.Length && char.IsDigit(txt[j])) j++;
                if (j <= start) return 0;

                return int.TryParse(txt.Substring(start, j - start), out var v) ? v : 0;
            }
            catch { return 0; }
        }

        /// <summary>收集所有存档路径（slots 下 + mp_save + 根目录当前存档）</summary>
        private static List<string> AllSaveFiles()
        {
            var list = new List<string>();
            try
            {
                var root = Application.persistentDataPath;

                var slots = System.IO.Path.Combine(root, "CuSaveManager", "slots");
                if (System.IO.Directory.Exists(slots))
                    list.AddRange(System.IO.Directory.GetFiles(slots, "*.sv", System.IO.SearchOption.AllDirectories));

                var mp = System.IO.Path.Combine(root, "mp_save");
                if (System.IO.Directory.Exists(mp))
                    list.AddRange(System.IO.Directory.GetFiles(mp, "*.sv", System.IO.SearchOption.AllDirectories));

                var single = System.IO.Path.Combine(root, "save.sv");
                if (System.IO.File.Exists(single)) list.Add(single);
            }
            catch { }
            return list;
        }

        /// <summary>
        /// 清掉没有对应存档的地形快照：存档删了，它的世界数据也没必要留着。
        /// 判定方式：每个 h&lt;秒&gt;.blocks 去所有 .sv 的时间戳里找 ±60 秒内有没有同伴，
        /// 没有就删。current.blocks 永远保留（正常读档要用）。
        /// </summary>
        private static void CleanOrphans()
        {
            try
            {
                var saves = AllSaveFiles();
                if (saves.Count == 0)
                {
                    Plugin.Log?.LogInfo("[世界快照] 没找到任何存档文件，跳过清理（避免误删）");
                    return;
                }

                // 旧版扁平结构（6.9.3 时期没有种子/层目录），新逻辑已不再读取
                foreach (var oldF in System.IO.Directory.GetFiles(Root, "world.*.blocks"))
                {
                    try { System.IO.File.Delete(oldF); } catch { }
                }

                // 身份证缓存：只有 mtime 接近的候选才真去解压，避免启动时解 160 多个存档
                var cache = new Dictionary<string, SaveIdentity>();
                var saveMtime = new Dictionary<string, long>();
                foreach (var p in saves)
                {
                    try { saveMtime[p] = System.IO.File.GetLastWriteTimeUtc(p).Ticks; } catch { }
                }
                const long window = 10L * 60 * 1000 * 10000;   // 10 分钟（Ticks）

                SaveIdentity GetId(string p)
                {
                    if (cache.TryGetValue(p, out var c)) return c;
                    c = IdentityOf(p);
                    cache[p] = c;
                    return c;
                }

                int removed = 0;
                foreach (var seedDir in System.IO.Directory.GetDirectories(Root, "s*"))
                {
                    int seed = 0;
                    var sdName = System.IO.Path.GetFileName(seedDir);
                    if (sdName.Length < 2 || !int.TryParse(sdName.Substring(1), out seed)) continue;

                    foreach (var layerDir in System.IO.Directory.GetDirectories(seedDir, "l*"))
                    {
                        int layer = 0;
                        var ldName = System.IO.Path.GetFileName(layerDir);
                        if (ldName.Length < 2 || !int.TryParse(ldName.Substring(1), out layer)) continue;

                        foreach (var f in System.IO.Directory.GetFiles(layerDir, "h*.blocks"))
                        {
                            var fn = System.IO.Path.GetFileNameWithoutExtension(f);
                            int dash = fn.IndexOf('-');
                            if (dash < 0) continue;
                            if (!int.TryParse(fn.Substring(dash + 1), out var rt)) continue;

                            long mt = 0;
                            try { mt = System.IO.File.GetLastWriteTimeUtc(f).Ticks; } catch { }

                            bool kept = false;

                            // 先按完整身份证（种子+层+时长）
                            foreach (var p in saves)
                            {
                                var id = GetId(p);
                                if (id.SameData(seed, layer, rt)) { kept = true; break; }
                            }

                            // 身份证不全的存档（比如没有 .sv.json）只按层+时长保守匹配，宁可多留
                            if (!kept)
                            {
                                foreach (var p in saves)
                                {
                                    var id = GetId(p);
                                    if (id.Seed > 0) continue;
                                    if (id.SameLoosely(layer, rt)) { kept = true; break; }
                                }
                            }

                            if (!kept)
                            {
                                try { System.IO.File.Delete(f); removed++; } catch { }
                            }
                        }
                    }
                }

                // 小地图：minimap.<种子>.<时长>.bin，只要还有任一层存在该 (种子, 时长) 的存档就保留
                try
                {
                    foreach (var f in System.IO.Directory.GetFiles(Application.persistentDataPath, "minimap.*.*.bin"))
                    {
                        var fn = System.IO.Path.GetFileNameWithoutExtension(f);
                        var seg = fn.Split('.');
                        if (seg.Length < 4) continue;
                        if (!int.TryParse(seg[1], out var mseed)) continue;
                        if (!int.TryParse(seg[2], out var mrt)) continue;

                        bool kept = false;
                        foreach (var p in saves)
                        {
                            var id = GetId(p);
                            if (id.Seed == mseed && id.Rt == mrt) { kept = true; break; }
                        }
                        if (!kept)
                        {
                            try { System.IO.File.Delete(f); removed++; } catch { }
                        }
                    }
                }
                catch { }

                if (removed > 0)
                    Plugin.Log?.LogInfo("[世界快照] 已按身份证清理 " + removed + " 份无主数据（地形/小地图）");
            }
            catch { }
        }

        /// <summary>
        /// 挑一份快照：优先与这次读的存档时间点对应的历史副本，
        /// 没有就用最近一次保存的 current。
        /// </summary>
        private static string PickSnapshot(int layer)
        {
            try
            {
                var dir = DirOf(layer);
                if (!System.IO.Directory.Exists(dir)) return null;

                // 游玩时长最可靠，但要用「存档文件里的值」：
                // 读档那一刻内存中的 savedRunTime 可能还没赋值，会退化成 0。
                int wantRt;
                float srcRt = RunTimeFromSave();
                if (srcRt > 0f) wantRt = Mathf.RoundToInt(srcRt * 10f);
                else wantRt = Mathf.RoundToInt(SaveSystem.savedRunTime * 10f);
                if (wantRt > 0)
                {
                    string byRt = null;
                    int bestRt = int.MaxValue;
                    foreach (var f in System.IO.Directory.GetFiles(dir, "h*.blocks"))
                    {
                        var nm = System.IO.Path.GetFileNameWithoutExtension(f);
                        int dash = nm.IndexOf('-');
                        if (dash < 0) continue;
                        if (!int.TryParse(nm.Substring(dash + 1), out var rt)) continue;
                        int d = Math.Abs(rt - wantRt);
                        if (d < bestRt) { bestRt = d; byRt = f; }
                    }
                    // 0.5 秒以内算同一时刻
                    if (byRt != null && bestRt <= 5)
                    {
                        Plugin.Log?.LogInfo("[世界快照] 按游玩时长匹配到 " + System.IO.Path.GetFileName(byRt)
                            + "（时长 " + (wantRt / 10f).ToString("F1") + " 秒，相差 " + (bestRt / 10f).ToString("F1") + " 秒）");
                        return byRt;
                    }
                }

                long wantSec = MpRollbackSeedPatch.PendingTimeMs / 1000;
                if (wantSec > 0)
                {
                    string best = null;
                    long bestDelta = long.MaxValue;
                    foreach (var f in System.IO.Directory.GetFiles(dir, "h*.blocks"))
                    {
                        var name = System.IO.Path.GetFileNameWithoutExtension(f);
                        if (name.Length < 2 || !long.TryParse(name.Substring(1), out var sec)) continue;
                        long delta = Math.Abs(wantSec - sec);
                        if (delta < bestDelta) { bestDelta = delta; best = f; }
                    }
                    // 「保存并退出」时两份数据是同一刻写的，误差应在 1 分钟内
                    if (best != null && bestDelta <= 60)
                    {
                        Plugin.Log?.LogInfo("[世界快照] 匹配到 " + System.IO.Path.GetFileName(best)
                            + "（与存档相差 " + bestDelta + " 秒）");
                        return best;
                    }
                    if (best != null)
                        Plugin.Log?.LogInfo("[世界快照] 最近一份相差 " + bestDelta + " 秒，超过 1 分钟，改用最新");
                }

                var cur = CurrentFile(layer);
                return System.IO.File.Exists(cur) ? cur : null;
            }
            catch { return null; }
        }

        /// <summary>每个种子/层只留最近 10 个时间点</summary>
        private static void TrimHistory(int layer)
        {
            try
            {
                var dir = DirOf(layer);
                var files = System.IO.Directory.GetFiles(dir, "h*.blocks");
                if (files.Length <= 10) return;

                Array.Sort(files, StringComparer.Ordinal);          // h<毫秒> 文件名按时间递增
                for (int i = 0; i < files.Length - 10; i++)
                {
                    try { System.IO.File.Delete(files[i]); } catch { }
                }
            }
            catch { }
        }

        private static void Save(WorldGeneration w, bool history = false)
        {
            try
            {
                // 单人不走 PrepareMpRollback，LastSeed 会是 0，快照会全塞进 s0。
                // 这里补一次：从 sidecar（单人根目录 / 联机 mp_save）取种子。
                if (MpRollbackSeedPatch.LastSeed == 0)
                {
                    int seed = MpRollbackSeedPatch.AnyQolSeed();
                    if (seed != 0) MpRollbackSeedPatch.LastSeed = seed;
                }

                var b = Blocks(w);
                if (b == null) return;

                int wd = b.GetLength(0), ht = b.GetLength(1);
                if (wd <= 0 || ht <= 0) return;

                var path = CurrentFile(w.biomeDepth);
                var tmp = path + ".tmp";
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));

                using (var fs = System.IO.File.Create(tmp))
                using (var bw = new System.IO.BinaryWriter(fs))
                {
                    // CUB2 = 方块 + 流体。
                    // 流体数组优先取 MiniMapLite 的缓存引用（它每帧都在用，不额外反射），
                    // 取不到再自己反射一次。
                    bw.Write(System.Text.Encoding.ASCII.GetBytes("CUB2"));
                    bw.Write(wd);
                    bw.Write(ht);

                    // 1024×1024 逐元素 Write 是 100 万次调用，改成整块字节一次写。
                    // 顺序必须和读取端一致：for y -> for x（行主序）。
                    var raw = new byte[(long)wd * ht * sizeof(ushort)];
                    var oneRow = new ushort[wd];
                    int off = 0;
                    for (int y = 0; y < ht; y++)
                    {
                        for (int x = 0; x < wd; x++) oneRow[x] = b[x, y];
                        Buffer.BlockCopy(oneRow, 0, raw, off, wd * sizeof(ushort));
                        off += wd * sizeof(ushort);
                    }
                    bw.Write(raw);

                    // 流体段：0 = 无数据，1 = 跟随 1MB 数据
                    var fluid = TrySharedFluid();
                    int ffw = fluid?.GetLength(0) ?? 0, ffh = fluid?.GetLength(1) ?? 0;
                    bool fluidOk = fluid != null && ffw == wd && ffh == ht;
                    bw.Write(fluidOk ? (byte)1 : (byte)0);
                    if (fluidOk)
                    {
                        int fw = ffw, fh = ffh;
                        {
                            // 同样是行主序整块写，避免 100 万次单字节 Write
                            var fraw = new byte[(long)fw * fh];
                            var frow = new byte[fw];
                            int foff = 0;
                            for (int y = 0; y < fh; y++)
                            {
                                for (int x = 0; x < fw; x++) frow[x] = fluid[x, y];
                                Buffer.BlockCopy(frow, 0, fraw, foff, fw);
                                foff += fw;
                            }
                            bw.Write(fraw);
                        }

                    }
                }

                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
                System.IO.File.Move(tmp, path);

                // 历史副本：只在「游戏真正存档」时留一份。
                // 15 秒的定时保存只更新 current，否则每小时会堆出两百多个 2MB 文件。
                if (history) try
                {
                    // 用秒级时间戳，和存档管理器的 42502-0-<秒>.sv 对齐；
                    // 不清理旧份数——每个存档时间点保留自己的地形
                    long sec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    // 以存档文件里的 runTime 为准，取不到才退回现算
                    float srcRt = RunTimeFromSave();
                    if (srcRt < 0f) srcRt = SaveSystem.savedRunTime + w.realTimeElapsed;
                    int rt10 = Mathf.RoundToInt(srcRt * 10f);
                    var hist = System.IO.Path.Combine(DirOf(w.biomeDepth), "h" + sec + "-" + rt10 + ".blocks");
                    if (!System.IO.File.Exists(hist))
                    {
                        // 历史留档压一遍：地形数据 2MB 压完通常只剩几百 KB，
                        // 这样「按存档保留历史」才不至于把盘吃满；解压只要几毫秒。
                        using (var srcFs = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read))
                        using (var dstFs = new System.IO.FileStream(hist, System.IO.FileMode.Create, System.IO.FileAccess.Write))
                        using (var gz = new System.IO.Compression.GZipStream(dstFs,
                                   System.IO.Compression.CompressionLevel.Fastest))
                        {
                            srcFs.CopyTo(gz);
                        }
                    }
                    Plugin.Log?.LogInfo("[世界快照] 留档 h" + sec + "-" + rt10 + ".blocks（第 "
                        + w.biomeDepth + " 层，游玩时长 " + (rt10 / 10f).ToString("F1") + " 秒）");
                }
                catch { }

                uint sum = FnvOfFile(path);
                var fi = new System.IO.FileInfo(path);
                Plugin.Log?.LogWarning("[世界快照] 已保存 第 " + w.biomeDepth + " 层 种子 "
                    + MpRollbackSeedPatch.LastSeed + " " + (fi.Length / 1024f).ToString("F0") + "KB 校验=" + sum.ToString("X8"));
            }
            catch (Exception e) { Plugin.Log?.LogWarning("[世界快照] 保存失败: " + e.Message); }
        }

        /// <summary>
        /// 联机回档时只有房主的位置随存档恢复，其他玩家还停在原处。
        /// 把他们一并挪到房主身边，避免有人卡在地形里或者掉进改了位置的坑。
        /// 只处理带 Player / PlayerCamera 组件的 Body，不碰动物与尸体。
        /// </summary>
        /// <summary>待回位的玩家：目标点 + 起始点（出生点），用于判断该不该继续传</summary>
        private sealed class PendingWarp
        {
            internal string Key;
            internal Vector2 Target;
            internal Vector2 Origin;
            internal float Until;
        }

        private static readonly System.Collections.Generic.List<PendingWarp> _warps
            = new System.Collections.Generic.List<PendingWarp>();

        private const float WarpArrive = 4f;      // 到目标这么近就算到位
        private const float WarpAbandon = 6f;     // 离开起始点这么远就放弃（被物理带走/自己走了）

        /// <summary>读档后：把待回位的玩家登记下来</summary>
        internal static void QueuePlayerWarps()
        {
            _warps.Clear();
            try
            {
                var entries = LoadPlayerPositions();
                if (entries == null || entries.Count == 0) return;

                foreach (var b in UnityEngine.Object.FindObjectsOfType<Body>())
                {
                    if (b == null) continue;
                    var nb = b.GetComponent("NetBody");
                    if (nb == null) continue;

                    var key = PlayerKey(nb);
                    if (key == null || !entries.TryGetValue(key, out var target)) continue;

                    var t = nb.GetType();
                    var isLocalProp = t.GetProperty("IsLocal", BindingFlags.Public | BindingFlags.Instance);
                    if (isLocalProp != null && isLocalProp.GetValue(nb) is bool local && local) continue;

                    _warps.Add(new PendingWarp
                    {
                        Key = key,
                        Target = target,
                        Origin = ((Component)b).transform.position,
                        Until = Time.unscaledTime + 8f
                    });
                }

                if (_warps.Count > 0)
                {
                    Plugin.Log?.LogInfo("[世界快照] 待回位玩家 " + _warps.Count + " 名，开始尝试");
                    try { PlayerCamera.main?.DoAlert("正在把队友传送回原位……"); } catch { }
                }
            }
            catch { }
        }

        /// <summary>每帧推进：到位就停、跑开就停、超时就停，绝不反复硬拽</summary>
        internal static void TickPlayerWarps()
        {
            if (_warps.Count == 0) return;

            try
            {
                float now = Time.unscaledTime;

                // 每帧全场景扫描太贵（FindObjectsOfType），0.4 秒一次足够
                if (now < _nextWarpScan) return;
                _nextWarpScan = now + 0.4f;

                // 一次遍历把所有玩家的 NetBody 收起来，避免每个待传送目标各扫一遍
                var byKey = new System.Collections.Generic.Dictionary<string, Body>();
                foreach (var b in UnityEngine.Object.FindObjectsOfType<Body>())
                {
                    if (b == null) continue;
                    var nb0 = b.GetComponent("NetBody");
                    if (nb0 == null) continue;
                    var k = PlayerKey(nb0);
                    if (k != null && !byKey.ContainsKey(k)) byKey[k] = b;
                }

                for (int i = _warps.Count - 1; i >= 0; i--)
                {
                    var w = _warps[i];

                    if (now > w.Until) { _warps.RemoveAt(i); continue; }

                    if (!byKey.TryGetValue(w.Key, out var target) || target == null)
                    { _warps.RemoveAt(i); continue; }   // 人已经不在了

                    var cur = (Vector2)((Component)target).transform.position;

                    // 已经到位 → 成功，不再动
                    if (Vector2.Distance(cur, w.Target) <= WarpArrive)
                    {
                        _warps.RemoveAt(i);
                        Plugin.Log?.LogInfo("[世界快照] 玩家 " + w.Key + " 已到位");
                        continue;
                    }

                    // 已经离开出生点（被物理带走或自己走了）→ 放弃，避免反复拉扯
                    if (Vector2.Distance(cur, w.Origin) > WarpAbandon)
                    {
                        _warps.RemoveAt(i);
                        Plugin.Log?.LogInfo("[世界快照] 玩家 " + w.Key + " 已自行离开，放弃传送");
                        continue;
                    }

                    var nb2 = ((Component)target).GetComponent("NetBody");
                    var setPos = nb2.GetType().GetMethod("SetBodyPosition", BindingFlags.Public | BindingFlags.Instance);
                    setPos?.Invoke(nb2, new object[] { w.Target });
                }
            }
            catch { }
        }

        /// <summary>玩家的网络标识（NetBody.plr.playerId.id），取不到返回 null</summary>
        private static string PlayerKey(object nb)
        {
            try
            {
                var t = nb.GetType();
                var plr = t.GetField("plr", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(nb);
                if (plr == null) return null;

                var pid = plr.GetType().GetField("playerId", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(plr);
                if (pid == null) return null;

                var id = pid.GetType().GetField("id", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(pid);
                return id?.ToString();
            }
            catch { return null; }
        }

        /// <summary>玩家位置按存档身份保存：p<时长>.players，和地形快照同一层目录</summary>
        private static string PlayerPosPath()
        {
            try
            {
                var w = WorldGeneration.world;
                int layer = w != null ? w.biomeDepth : 0;

                float rt = RunTimeFromSave();
                if (rt < 0f) rt = SaveSystem.savedRunTime + (w != null ? w.realTimeElapsed : 0f);
                int rt10 = Mathf.RoundToInt(rt * 10f);

                var dir = DirOf(layer);
                if (!System.IO.Directory.Exists(dir)) System.IO.Directory.CreateDirectory(dir);
                return System.IO.Path.Combine(dir, "p" + rt10 + ".players");
            }
            catch { return null; }
        }

        /// <summary>存档时：把所有联机玩家的位置记下来（房主自己的位置存档里已有，但一起记无妨）</summary>
        internal static void SavePlayerPositions()
        {
            try
            {
                if (!IsMultiplayerRunning()) return;

                var lines = new System.Collections.Generic.List<string>();
                foreach (var b in UnityEngine.Object.FindObjectsOfType<Body>())
                {
                    if (b == null) continue;
                    var nb = b.GetComponent("NetBody");
                    if (nb == null) continue;

                    var key = PlayerKey(nb);
                    if (string.IsNullOrEmpty(key)) continue;

                    var getPos = nb.GetType().GetMethod("GetPosition", BindingFlags.Public | BindingFlags.Instance);
                    if (getPos == null) continue;
                    var pos = (Vector2)getPos.Invoke(nb, null);

                    lines.Add(key + "|" + pos.x.ToString("F2") + "|" + pos.y.ToString("F2"));
                }

                System.IO.File.WriteAllLines(PlayerPosPath(), lines);
                Plugin.Log?.LogInfo("[世界快照] 已记录 " + lines.Count + " 名玩家的位置");
            }
            catch { }
        }

        private static System.Collections.Generic.Dictionary<string, Vector2> LoadPlayerPositions()
        {
            try
            {
                var path = PlayerPosPath();
                if (!System.IO.File.Exists(path)) return null;

                var map = new System.Collections.Generic.Dictionary<string, Vector2>();
                foreach (var line in System.IO.File.ReadAllLines(path))
                {
                    var parts = line.Split('|');
                    if (parts.Length != 3) continue;
                    if (!float.TryParse(parts[1], out var x) || !float.TryParse(parts[2], out var y)) continue;
                    map[parts[0]] = new Vector2(x, y);
                }
                return map;
            }
            catch { return null; }
        }

        private static float _teleportUntil;
        private static float _nextWarpScan;

        /// <summary>是否处于联机会话（宽松判断，取不到就当单机）</summary>
        private static bool IsMultiplayerRunning()
        {
            try
            {
                var net = AccessTools.TypeByName("Together.Net");
                if (net == null) return false;
                var f = net.GetField("IsRunning", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (f != null) return (bool)f.GetValue(null);
                var pr = net.GetProperty("IsRunning", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                return pr != null && (bool)pr.GetValue(null);
            }
            catch { return false; }
        }

        /// <summary>取世界的流体数组（FluidManager.main.fluid，byte[w,h]），取不到返回 null</summary>
        private static byte[,] GetFluidArray(int w, int h)
        {
            try
            {
                // 优先用 MiniMapLite 的缓存引用（同一张表，不重复反射）
                var shared = TrySharedFluid();
                if (shared != null && shared.GetLength(0) == w && shared.GetLength(1) == h)
                    return shared;

                var t = AccessTools.TypeByName("FluidManager");
                if (t == null) return null;

                var mainF = t.GetField("main", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                var main = mainF?.GetValue(null);
                if (main == null) return null;

                var fluidF = t.GetField("fluid", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                var fluid = fluidF?.GetValue(main) as byte[,];
                if (fluid == null) return null;
                if (fluid.GetLength(0) != w || fluid.GetLength(1) != h) return null;

                return fluid;
            }
            catch { return null; }
        }

        private static void Restore(WorldGeneration w)
        {
            try
            {
                var path = PickSnapshot(w.biomeDepth);
                if (path == null) return;

                var b = Blocks(w);
                if (b == null) return;

                int wd = b.GetLength(0), ht = b.GetLength(1);
                int cs = WorldGeneration.CHUNKSIZE;

                var changed = new HashSet<Vector2Int>();

                var raw = System.IO.File.ReadAllBytes(path);
                if (raw.Length > 2 && raw[0] == 0x1f && raw[1] == 0x8b) raw = Gunzip(raw);

                using (var fs = new System.IO.MemoryStream(raw))
                using (var br = new System.IO.BinaryReader(fs))
                {
                    var magic = System.Text.Encoding.ASCII.GetString(br.ReadBytes(4));
                    if (magic != "CUB1" && magic != "CUB2") return;
                    int fw = br.ReadInt32(), fh = br.ReadInt32();
                    if (fw != wd || fh != ht)
                    {
                        Plugin.Log?.LogWarning("[世界快照] 尺寸不符（存档 " + fw + "x" + fh
                            + "，当前 " + wd + "x" + ht + "），跳过恢复");
                        return;
                    }

                    for (int y = 0; y < ht; y++)
                    {
                        for (int x = 0; x < wd; x++)
                        {
                            ushort v = br.ReadUInt16();
                            if (b[x, y] == v) continue;
                            b[x, y] = v;
                            changed.Add(new Vector2Int(x / cs, y / cs));
                        }
                    }

                    // CUB2：流体数据排在 blocks 之后，必须整块读完，
                    // 否则流位置错位（拿不到数组也要把字节读掉）
                    if (magic == "CUB2")
                    {
                        try
                        {
                            byte hasFluid = br.ReadByte();
                            if (hasFluid == 1)
                            {
                                var fluidArr = GetFluidArray(wd, ht);
                                long total = (long)wd * ht;
                                var fbuf = br.ReadBytes((int)total);
                                if (fluidArr != null && fbuf != null && fbuf.Length == total)
                                {
                                    for (int y = 0; y < ht; y++)
                                        for (int x = 0; x < wd; x++)
                                            fluidArr[x, y] = fbuf[(long)y * wd + x];
                                }
                                if (fluidArr != null)
                                    Plugin.Log?.LogInfo("[世界快照] 流体数据已恢复");
                            }
                        }
                        catch (Exception e) { Plugin.Log?.LogWarning("[世界快照] 流体恢复失败: " + e.Message); }
                    }
                }

                foreach (var c in changed) w.UpdateChunk(c);

                Plugin.Log?.LogWarning("[世界快照] 已恢复 第 " + w.biomeDepth + " 层 种子 "
                    + MpRollbackSeedPatch.LastSeed + " " + System.IO.Path.GetFileName(path)
                    + " 差异 " + changed.Count + " 区块 校验=" + FnvOfFile(path).ToString("X8"));
            }
            catch (Exception e) { Plugin.Log?.LogWarning("[世界快照] 恢复失败: " + e.Message); }
        }
    }

    /// <summary>
    /// 游戏每次存档（含存档管理器的「存档并退出」）都顺手落一次世界快照。
    /// 只靠 60 秒定时会漏掉「砸完东西立刻退出」这种操作。
    /// </summary>
    [HarmonyPatch(typeof(SaveSystem), "SaveGame")]
    internal static class SaveSnapshotOnSavePatch
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            try { WorldSnapshotTick.SaveNow(); }
            catch (Exception e) { Plugin.Log?.LogWarning("[世界快照] 存档时保存失败: " + e.Message); }
        }
    }


    /// <summary>
    /// 枪袋诊断：把 CanInsert 的判定结果与各项前置条件打出来，
    /// 用来确认到底卡在哪一步（标签 / 重量 / 白名单 / 单件上限）。
    /// 只在尝试放入枪袋时触发，平时零开销。
    /// </summary>

    /// <summary>
    /// CasualtiesCraft 的 LimbPatch 在 Limb.Update 的 Postfix 里访问了空对象
    /// （LimbPatch.cs:64），而 Limb.Update 每个肢体每帧都跑，
    /// 于是每帧抛 NullReferenceException —— 异常栈展开本身就是明显的开销。
    ///
    /// 这里只吞 NullReferenceException，其他异常照常抛出，
    /// 不掩盖真正的问题，也不影响 CasualtiesCraft 的其他功能。
    /// </summary>

    /// <summary>
    /// CasualtiesCraft 的 LimbPatch 在 Limb.Update 的 Postfix 里读 BlueBloodStatus，
    /// 但 NPC 的 Body 没有这个状态组件 → 每帧空引用。
    ///
    /// 之前的 LimbNreGuard 用 Finalizer 吞异常，只是不让它打印 —— 异常仍然被抛出和展开，
    /// 272 个肢体（17 NPC × 16）每帧抛一次，开销依然存在。
    ///
    /// 这里改成在 Postfix 前面拦一道：body 是 NPC 就直接跳过整个 Postfix，
    /// 不进入那段代码，也就不产生异常。
    /// </summary>

    /// <summary>
    /// Limb.Update 耗时探针。
    ///
    /// 目的不是修东西，是拿数据：这个方法是每肢体每帧调用的高频点，
    /// 上面挂了 CasualtiesCraft / CUMoreNpcMod / Thunder 等多个补丁。
    /// 之前一直在猜谁慢，这里直接测总耗时。
    ///
    /// Prefix 在全部 Prefix 之前，Postfix 在全部 Postfix 之后，
    /// 所以测到的是「包含所有其他补丁」的总时间。
    /// </summary>
    /// <summary>
    /// 高频方法耗时探针（Limb.Update / Body.Update / PlayerCamera.Update）。
    ///
    /// 目的不是修东西，是拿数据：这几个方法每帧被调用多次，
    /// 上面挂着 CasualtiesCraft / CUMoreNpcMod / Thunder / SimpleQoL 等多个补丁。
    /// 之前一直在猜谁慢，这里直接测。
    ///
    /// Prefix 在全部 Prefix 之前，Postfix 在全部 Postfix 之后，
    /// 所以测到的是「包含所有其他补丁」的总时间。
    /// </summary>
    internal static class HotMethodProbe
    {
        private class Counter
        {
            internal long Ticks;
            internal int Calls;
            internal long MaxTicks;
            internal string Sample;
        }

        private static readonly System.Collections.Generic.Dictionary<string, Counter> Map
            = new System.Collections.Generic.Dictionary<string, Counter>();
        private static float _nextReport;
        private static readonly string[] Targets = { "Limb", "Body", "PlayerCamera" };

        internal static bool TryInstall(Harmony h)
        {
            int ok = 0;
            foreach (var typeName in Targets)
            {
                try
                {
                    var t = AccessTools.TypeByName(typeName);
                    if (t == null) continue;
                    var m = t.GetMethod("Update",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (m == null) continue;

                    h.Patch(m,
                        prefix: new HarmonyMethod(AccessTools.Method(typeof(HotMethodProbe), nameof(Pre))),
                        postfix: new HarmonyMethod(AccessTools.Method(typeof(HotMethodProbe), nameof(Post))));
                    Map[typeName] = new Counter();
                    ok++;
                }
                catch (Exception e)
                {
                    Plugin.Log?.LogWarning("[探针] " + typeName + " 挂载失败: " + e.Message);
                }
            }
            Plugin.Log?.LogInfo("[探针] 已挂载 " + ok + " 个方法: " + string.Join(", ", Map.Keys));
            return true;
        }

        private static void Pre(out long __state)
        {
            __state = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        private static void Post(long __state, object __instance)
        {
            try
            {
                long d = System.Diagnostics.Stopwatch.GetTimestamp() - __state;
                string name = __instance != null ? __instance.GetType().Name : "?";
                Counter c;
                if (!Map.TryGetValue(name, out c)) return;

                c.Ticks += d;
                c.Calls++;
                if (d > c.MaxTicks) c.MaxTicks = d;

                float now = Time.unscaledTime;
                if (now < _nextReport) return;
                _nextReport = now + 10f;

                double freq = System.Diagnostics.Stopwatch.Frequency;
                var sb = new System.Text.StringBuilder();
                sb.Append("[探针] ");
                foreach (var kv in Map)
                {
                    var cc = kv.Value;
                    double totalMs = cc.Ticks * 1000.0 / freq;
                    double perSec = totalMs / 10.0;
                    double avgMs = cc.Calls > 0 ? totalMs / cc.Calls : 0;
                    double maxMs = cc.MaxTicks * 1000.0 / freq;
                    sb.Append(kv.Key).Append(": ").Append(perSec.ToString("F2")).Append("ms/s")
                      .Append(" (调用 ").Append(cc.Calls)
                      .Append(", 平均 ").Append(avgMs.ToString("F4")).Append("ms")
                      .Append(", 最大 ").Append(maxMs.ToString("F2")).Append("ms) ｜ ");
                    cc.Ticks = 0; cc.Calls = 0; cc.MaxTicks = 0;
                }
                Plugin.Log?.LogInfo(sb.ToString());
            }
            catch { }
        }
    }

    internal static class CcLimbPostfixNpcGuard
    {
        private static Func<Body, bool> _isNpcBody;
        private static bool _probed;
        private static bool _warned;

        internal static bool TryInstall(Harmony h)
        {
            try
            {
                var t = AccessTools.TypeByName("CasualtiesCraft.LimbPatch+LimbPatch_Update_Patch");
                if (t == null) return false;

                var post = t.GetMethod("Postfix",
                    BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
                if (post == null)
                {
                    if (!_warned) { _warned = true; Plugin.Log?.LogWarning("[守卫] LimbPatch 里没有 Postfix"); }
                    return true;
                }

                var pre = new HarmonyMethod(AccessTools.Method(typeof(CcLimbPostfixNpcGuard), nameof(Prefix)));
                h.Patch(post, prefix: pre);
                Plugin.Log?.LogInfo("[守卫] 已拦住 CasualtiesCraft 对 NPC 肢体的处理");
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("[守卫] LimbPatch 挂载失败: " + e.Message);
                return true;
            }
        }

        // ---- 运行时追踪：验证拦截是否精准 ----
        private static int _passed, _skipped;
        private static float _nextReport;
        private static string _samplePass, _sampleSkip;

        private static bool Prefix(Limb __instance)
        {
            try
            {
                if (__instance == null) return false;
                var body = __instance.body;
                if (body == null) return false;

                bool isNpc = IsNpcBody(body);
                if (isNpc)
                {
                    _skipped++;
                    if (_sampleSkip == null) _sampleSkip = Describe(body);
                }
                else
                {
                    _passed++;
                    if (_samplePass == null) _samplePass = Describe(body);
                }

                // 每 10 秒报一次，窗口内重置
                float now = Time.unscaledTime;
                if (now >= _nextReport)
                {
                    _nextReport = now + 10f;
                    Plugin.Log?.LogInfo("[守卫追踪] 放行 " + _passed + " 次 / 跳过 " + _skipped
                        + " 次 ｜ 放行样本 " + (_samplePass ?? "-")
                        + " ｜ 跳过样本 " + (_sampleSkip ?? "-"));
                    _passed = _skipped = 0;
                    _samplePass = _sampleSkip = null;
                }

                return !isNpc;
            }
            catch { return true; }
        }

        /// <summary>把 body 描述成可辨认的字符串，用于确认放行/跳过的到底是谁</summary>
        private static string Describe(Body b)
        {
            try
            {
                bool isLocal = PlayerCamera.main != null && PlayerCamera.main.body == b;
                return b.name + "#" + b.GetInstanceID() + (isLocal ? "(本地玩家)" : "");
            }
            catch { return "?"; }
        }

        private static bool IsNpcBody(Body body)
        {
            if (!_probed)
            {
                _probed = true;
                try
                {
                    var t = AccessTools.TypeByName("CUMoreNpcMod.Core.NpcBodyRegistry");
                    var m = t?.GetMethod("IsNpcBody", BindingFlags.Public | BindingFlags.Static);
                    // 缓存成委托，比每次 Invoke 快一个数量级
                    if (m != null) _isNpcBody = (Func<Body, bool>)Delegate.CreateDelegate(typeof(Func<Body, bool>), m);
                }
                catch { }
            }
            if (_isNpcBody == null) return false;
            try { return _isNpcBody(body); } catch { return false; }
        }
    }

    internal static class LimbNreGuard
    {
        internal static bool TryInstall(Harmony h)
        {
            try
            {
                var t = AccessTools.TypeByName("Limb");
                if (t == null) return false;
                var m = t.GetMethod("Update",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (m == null) return false;

                var fin = new HarmonyMethod(AccessTools.Method(typeof(LimbNreGuard), nameof(Finalizer)));
                h.Patch(m, finalizer: fin);
                Plugin.Log?.LogInfo("[守卫] 已接管 Limb.Update 的空引用（来自 CasualtiesCraft.LimbPatch）");
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("[守卫] Limb.Update 挂载失败: " + e.Message);
                return true;
            }
        }

        private static int _nreCount;
        private static float _nextNreReport;

        private static Exception Finalizer(Exception __exception)
        {
            if (__exception is NullReferenceException)
            {
                _nreCount++;
                float now = Time.unscaledTime;
                if (now >= _nextNreReport)
                {
                    _nextNreReport = now + 10f;
                    Plugin.Log?.LogInfo("[守卫追踪] 10 秒内仍有 " + _nreCount + " 次空引用被吞（应接近 0）");
                    _nreCount = 0;
                }
                return null;
            }
            return __exception;
        }
    }

    internal static class SlingDiagPatch
    {
        /// <summary>
        /// GunHolsters 可能比我们晚加载，所以不能在 TargetMethod 里按名字找类型。
        /// 由 Plugin 在协程里反复重试，直到类型出现再挂补丁。
        /// </summary>
        internal static bool TryInstall(Harmony h)
        {
            try
            {
                var t = AccessTools.TypeByName("GunHolster.Game.StorageInspection");
                if (t == null) return false;

                MethodInfo target = null;
                foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
                {
                    if (m.Name != "CanInsert") continue;
                    if (m.GetParameters().Length == 3) { target = m; break; }
                }
                if (target == null) return false;

                var post = new HarmonyMethod(AccessTools.Method(typeof(SlingDiagPatch), nameof(Postfix)));
                h.Patch(target, postfix: post);
                Plugin.Log?.LogInfo("[枪袋诊断] 已挂载到 " + target.DeclaringType?.Name + "." + target.Name);
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("[枪袋诊断] 挂载失败: " + e.Message);
                return true;   // 不再重试
            }
        }

        private static void Postfix(object __0, object __1, string __2, ref bool __result)
        {
            try
            {
                var container = __0;
                var candidate = __1 as Item;
                if (candidate == null) return;

                var sb = new System.Text.StringBuilder();
                sb.Append("[枪袋诊断] gearId=").Append(__2)
                  .Append(" item=").Append(candidate.id)
                  .Append(" 结果=").Append(__result);

                // 物品标签
                try
                {
                    var tags = candidate.Stats != null ? candidate.Stats.GetTags() : null;
                    sb.Append(" ｜ tags=").Append(tags == null ? "(null)" : string.Join(",", tags));
                }
                catch (Exception e) { sb.Append(" ｜ tags读取失败:").Append(e.GetType().Name); }

                // 重量
                try
                {
                    sb.Append(" ｜ weight=").Append(candidate.totalWeight.ToString("F2"));
                    var c = container;
                    var mwi = c?.GetType().GetField("maxWeightPerItem", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (mwi != null) sb.Append("/上限").Append(Convert.ToSingle(mwi.GetValue(c)).ToString("F2"));
                }
                catch { }

                // 容器标签限制
                try
                {
                    var c = container;
                    var tr = c?.GetType().GetField("tagRestriction", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    var arr = tr?.GetValue(c) as string[];
                    sb.Append(" ｜ 容器标签=").Append(arr == null ? "(null)" : string.Join(",", arr));
                }
                catch { }

                // 是否有 GunScript
                try
                {
                    sb.Append(" ｜ GunScript=").Append(candidate.GetComponent("GunScript") != null);
                }
                catch { }

                Plugin.Log?.LogWarning(sb.ToString());
            }
            catch { }
        }
    }

    /// <summary>
    /// 枪袋装不下 mod 枪的真正原因：原版 Container.CanHoldItem 先卡单件重量。
    ///
    ///     if (item.totalWeight <= maxWeightPerItem && ...)
    ///         return tagRestriction.Intersect(item.Stats.GetTags()).Count() > 0;
    ///
    /// 枪袋的 maxWeightPerItem 是 0.25u，原版两把枪刚好在这个范围内，
    /// 我们注册的枪更重，第一关就返回 false —— 根本走不到 IsSlingGun 那条白名单。
    ///
    /// 这里对「容器标签含 gun 且物品带 GunScript」的情况跳过单件重量检查，
    /// 标签限制仍然生效，所以只影响枪袋装枪这一条路径。
    /// </summary>
    [HarmonyPatch]
    internal static class SlingIgnoresGunWeight
    {
        private static FieldInfo _tagField;

        [HarmonyTargetMethod]
        private static MethodBase TargetMethod()
        {
            try
            {
                var t = AccessTools.TypeByName("Container");
                return t?.GetMethod("CanHoldItem", BindingFlags.Public | BindingFlags.Instance,
                                    null, new[] { AccessTools.TypeByName("Item") }, null);
            }
            catch { return null; }
        }

        [HarmonyPrefix]
        private static bool Prefix(Container __instance, Item item, ref bool __result)
        {
            try
            {
                if (__instance == null || item == null) return true;

                // 物品必须是枪
                if (item.GetComponent("GunScript") == null) return true;

                // 容器必须按标签限枪（枪袋就是这种）
                // FieldInfo 只取一次并缓存：CanHoldItem 是热路径，每次反射取字段会很贵
                if (_tagField == null)
                {
                    _tagField = __instance.GetType().GetField("tagRestriction",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                }
                var tags = _tagField?.GetValue(__instance) as string[];
                if (tags == null || tags.Length == 0) return true;

                bool gunTag = false;
                foreach (var t in tags)
                    if (t != null && t.IndexOf("gun", StringComparison.OrdinalIgnoreCase) >= 0) { gunTag = true; break; }
                if (!gunTag) return true;

                // 只放行重量这一关，标签仍然要匹配
                __result = true;
                return false;
            }
            catch { return true; }
        }
    }

    /// <summary>
    /// 让枪袋（Gun Sling）能装我们注册的枪。
    ///
    /// GunHolster.StorageRules.IsSlingGun(string id, bool hasGun) 只认原版两把枪：
    ///     if (hasGun) return id == "shotgun" || id == "rifle";
    /// 我们注册的枪 id 是 krammer5001 之类，不在名单里；
    /// 联机时 id 还会被 Together 换成数字网络 ID，更不可能匹配。
    ///
    /// 改成只看组件：物品身上有 GunScript 就算可装袋的枪。
    /// 这样单机和联机行为一致，也不依赖任何 id 字符串。
    /// </summary>
    [HarmonyPatch]
    internal static class GunSlingAcceptsModGuns
    {
        [HarmonyTargetMethod]
        private static MethodBase TargetMethod()
        {
            try
            {
                var t = AccessTools.TypeByName("GunHolster.Core.StorageRules");
                if (t == null) return null;

                foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
                {
                    if (m.Name != "IsSlingGun") continue;
                    var ps = m.GetParameters();
                    if (ps.Length == 2 && ps[0].ParameterType == typeof(string) && ps[1].ParameterType == typeof(bool))
                        return m;
                }
            }
            catch { }
            return null;
        }

        [HarmonyPostfix]
        private static void Postfix(bool __1, ref bool __result)
        {
            if (__1 && !__result) __result = true;
        }
    }

    /// <summary>
    /// Together 的 Body.UseItem 前置里有未判空访问：
    ///     if (ItemSync.TryGetSyncInfo(item, out var si2)) { if (item.Stats.usable) ... }
    /// 当物品的 Stats 为空（某些模组物品）时抛 NullReferenceException，
    /// 经 PlayerCamera.HandleDragging → TryPerformRadialAction 每帧刷屏。
    ///
    /// 只吞 NullReferenceException，其它异常照抛。
    /// </summary>
    [HarmonyPatch]
    internal static class BodyUseItemNreGuard
    {
        private static float _lastLog;

        [HarmonyTargetMethod]
        private static MethodBase TargetMethod()
        {
            try
            {
                var t = AccessTools.TypeByName("Body");
                if (t == null) return null;

                foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (m.Name != "UseItem") continue;
                    var ps = m.GetParameters();
                    if (ps.Length == 1 && ps[0].ParameterType.Name == "Item") return m;
                }
            }
            catch { }
            return null;
        }

        [HarmonyFinalizer]
        private static Exception Finalizer(Exception __exception)
        {
            if (__exception is NullReferenceException)
            {
                if (Time.unscaledTime - _lastLog > 30f)
                {
                    _lastLog = Time.unscaledTime;
                    Plugin.Log?.LogWarning("[RshLib] 已拦截一次 Body.UseItem 空引用（Together 判定缺失，30 秒内只记一次）");
                }
                return null;
            }
            return __exception;
        }
    }

    /// <summary>
    /// 让 CUQuickPickup 在联机客户端也能用。
    ///
    /// Together 的物品同步：
    ///   Body.PickUpItem  → Postfix 里对客户端调 MoveCommit.SubmitLive(item)  ✓ 会同步
    ///   Container.LoadItem → 只在 is_inside_TryPerformInventoryAction 为 true 时登记同步
    ///
    /// CUQuickPickup.SmartPickup 优先走容器（bestContainer.LoadItem），标志为 false，
    /// 所以客户端拾取完全不通知主机，表现就是"按了没反应"。
    ///
    /// 这里在客户端改成优先 body.PickUpItem（进背包），背包满才退回原逻辑。
    /// </summary>
    [HarmonyPatch]
    internal static class QuickPickupClientFix
    {
        /// <summary>
        /// CUQuickPickup 比我们晚加载，不能在 TargetMethod 里按名字找类型。
        /// 由 Plugin 的协程重试，直到类型出现再挂补丁。
        /// </summary>
        internal static bool TryInstall(Harmony h)
        {
            try
            {
                var t = AccessTools.TypeByName("CUQuickPickup.Plugin");
                if (t == null) return false;

                var m = t.GetMethod("SmartPickup", BindingFlags.NonPublic | BindingFlags.Static);
                if (m == null) { Plugin.Log?.LogWarning("[快速拾取] 找到类型但没有 SmartPickup 方法"); return true; }

                var pre = new HarmonyMethod(AccessTools.Method(typeof(QuickPickupClientFix), nameof(Prefix)));
                h.Patch(m, prefix: pre);
                _mounted = true;
                Plugin.Log?.LogInfo("[快速拾取] 补丁已挂载: " + m.DeclaringType?.Name + "." + m.Name);
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("[快速拾取] 挂载失败: " + e.Message);
                return true;
            }
        }

        private static float _lastDiag;
        private static bool _loggedOnce;
        private static bool _mounted;

        [HarmonyPostfix]
        private static void PostfixInstalled() { }

        private static void DiagLog(string msg)
        {
            // 限流：每秒最多一条，避免刷屏
            if (Time.unscaledTime - _lastDiag < 1f) return;
            _lastDiag = Time.unscaledTime;
            Plugin.Log?.LogInfo("[快速拾取] " + msg);
        }

        private static bool IsClientOnly()
        {
            try
            {
                var net = AccessTools.TypeByName("Together.Net");
                if (net == null) return false;

                // 字段与属性都试，取不到就当作「不是客户端」，走原逻辑更安全
                bool ReadBool(string name)
                {
                    var f = net.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    if (f != null) return (bool)f.GetValue(null);
                    var pr = net.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    if (pr != null) return (bool)pr.GetValue(null);
                    throw new MissingMemberException(name);
                }

                bool running = ReadBool("IsRunning");
                bool server = ReadBool("IsServer");
                if (running && !_loggedOnce)
                {
                    _loggedOnce = true;
                    Plugin.Log?.LogInfo("[快速拾取] 联机状态 IsRunning=" + running + " IsServer=" + server);
                }
                return running && !server;
            }
            catch { return false; }
        }

        private static bool Prefix(object __0, object __1, ref bool __result)
        {
            try
            {
                bool clientOnly = IsClientOnly();
                if (!clientOnly)
                {
                    if (!_loggedOnce) { _loggedOnce = true; DiagLog("非客户端（单人/主机），走原逻辑"); }
                    return true;
                }

                var body = __0 as Body;
                var item = __1 as Item;
                if (body == null || item == null) return true;

                // 背包有空位就正常拾取：Together 会 SubmitLive 通知主机
                var slot = body.FirstEmptySlot();
                if (slot.HasValue)
                {
                    body.PickUpItem(item, slot.Value, false);
                    __result = true;

                    // 关键：Body.PickUpItem 只有服务端会注册同步，
                    // 客户端必须在拾取后主动提交一次，否则主机不知道，下次同步会把物品刷回地面。
                    try
                    {
                        var mc = AccessTools.TypeByName("Together.MoveCommit");
                        var m = mc?.GetMethod("SubmitLive",
                            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                        if (m != null) { m.Invoke(null, new object[] { item }); DiagLog("已提交主机 item=" + item.id); }
                        else DiagLog("找不到 MoveCommit.SubmitLive");
                    }
                    catch (Exception e) { DiagLog("提交失败: " + e.Message); }

                    DiagLog("客户端拾取 item=" + item.id + " slot=" + slot.Value);
                    return false;
                }

                DiagLog("客户端拾取失败：背包无空位 item=" + item.id);
            }
            catch { }
            return true;    // 背包满或无 Body，退回原逻辑
        }
    }

    /// <summary>
    /// 修 EnhancedTools.AutoChargerStatus 的 bug：
    /// 它在 Awake 里给物品挂了一个 Talker，只复制了 textPrefab / talkSoundCustom / talkTimeMult，
    /// 唯独没设 body。之后 TalkElectronic(text, item) 看到物品自带 Talker 就直接用，
    /// Talk 里访问 body 就是空引用（新版 CUCoreLib 不再兜底）。
    ///
    /// 这里在 Awake 之后补上 body（用玩家自己的），提示就能正常显示，不需要改它的 dll。
    /// </summary>
    [HarmonyPatch]
    internal static class AutoChargerTalkerBodyFix
    {
        [HarmonyTargetMethod]
        private static MethodBase TargetMethod()
        {
            try
            {
                var t = AccessTools.TypeByName("EnhancedTools.AutoChargerStatus");
                return t?.GetMethod("Awake", BindingFlags.NonPublic | BindingFlags.Instance);
            }
            catch { return null; }
        }

        [HarmonyPostfix]
        private static void Postfix(MonoBehaviour __instance)
        {
            try
            {
                if (__instance == null) return;

                var talker = __instance.GetComponent("Talker");
                if (talker == null) return;

                var bodyF = talker.GetType().GetField("body",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (bodyF == null) return;
                if (bodyF.GetValue(talker) != null) return;      // 已有就不动

                var cam = PlayerCamera.main;
                var body = cam != null ? cam.body : null;
                if (body == null) return;

                bodyF.SetValue(talker, body);
                Plugin.Log?.LogInfo("[RshLib] 已为自动充电器提示补上 body");
            }
            catch { }
        }
    }

    /// <summary>
    /// EnhancedTools 的自动充电器提示会经 CUCoreUtils.TalkElectronic 走代理 Talker，
    /// 那个代理没有 Body，新版 CUCoreLib 的 Talker.Talk 里直接抛 NullReferenceException，
    /// 每帧刷一次控制台。
    ///
    /// 这里在 Talker.Talk(List&lt;string&gt;, Limb, bool, bool) 上挂 Finalizer：
    /// 只吞掉 NullReferenceException，其它异常照常抛出，不影响真正的问题排查。
    /// </summary>
    [HarmonyPatch]
    internal static class TalkerNreGuard
    {
        private static float _lastLog;

        [HarmonyTargetMethod]
        private static MethodBase TargetMethod()
        {
            try
            {
                var t = AccessTools.TypeByName("Talker");
                if (t == null) return null;

                foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (m.Name != "Talk") continue;
                    var ps = m.GetParameters();
                    if (ps.Length == 4
                        && ps[0].ParameterType == typeof(List<string>)
                        && ps[1].ParameterType.Name == "Limb")
                        return m;
                }
            }
            catch { }
            return null;
        }

        [HarmonyFinalizer]
        private static Exception Finalizer(Exception __exception)
        {
            if (__exception is NullReferenceException)
            {
                if (Time.unscaledTime - _lastLog > 30f)
                {
                    _lastLog = Time.unscaledTime;
                    Plugin.Log?.LogWarning("[RshLib] 已拦截一次 Talker 空引用（第三方提示，30 秒内只记一次）");
                }
                return null;      // 吞掉，不让它刷控制台
            }
            return __exception;
        }
    }

    /// <summary>
    /// 存档管理器删存档时（SaveStore.DeleteSlot），顺手把它那个时间点的地形快照也删掉。
    /// 用户的存档列表就是世界数据的存在依据：存档没了，地形也不必留。
    /// </summary>
    [HarmonyPatch]
    internal static class SlotDeleteCleanupPatch
    {
        [HarmonyTargetMethod]
        private static MethodBase TargetMethod()
        {
            try
            {
                var t = AccessTools.TypeByName("SaveStore");
                return t?.GetMethod("DeleteSlot", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            }
            catch { return null; }
        }

        [HarmonyPrefix]
        private static void Prefix(string slotFullPath)
        {
            try
            {
                // 文件还在时读 runTime，按「时长」精确删除（存档与数据一一对应）
                float rt = WorldSnapshotTick.RunTimeFromSlot(slotFullPath);
                if (rt > 0f) WorldSnapshotTick.DeleteByRunTime(rt, slotFullPath);
            }
            catch (Exception e) { Plugin.Log?.LogWarning("[世界快照] 联动删除失败: " + e.Message); }
        }

        [HarmonyPostfix]
        private static void Postfix(string slotFullPath)
        {
            try { WorldSnapshotTick.DeleteSnapshotsFor(slotFullPath); }   // 时间戳兜底
            catch { }
        }
    }

    /// <summary>
    /// 帧时间探针：每 5 秒输出平均/最差帧时间与内存变化，
    /// 用来定位卡顿是持续的（渲染/每帧逻辑）还是间歇的（某次重建/GC）。
    /// </summary>
    internal class FrameTimeProbe : MonoBehaviour
    {
        private float _acc;
        private int _n;
        private float _max;
        private float _next;
        private long _lastMem;
        private int _worstAt;

        private void Start() { _next = Time.unscaledTime + 5f; }

        private void Update()
        {
            try
            {
                float dt = Time.unscaledDeltaTime;
                _acc += dt; _n++;
                if (dt > _max) { _max = dt; _worstAt = Time.frameCount; }

                if (Time.unscaledTime < _next) return;
                _next = Time.unscaledTime + 5f;

                float avg = _acc / Mathf.Max(1, _n);
                long mem = GC.GetTotalMemory(false);
                long dm = _lastMem == 0 ? 0 : (mem - _lastMem) / 1024;
                _lastMem = mem;

                Plugin.Log?.LogWarning("[性能] FPS " + Mathf.RoundToInt(1f / Mathf.Max(0.0001f, avg))
                    + " | 平均帧 " + (avg * 1000f).ToString("F1") + "ms"
                    + " | 最差 " + (_max * 1000f).ToString("F0") + "ms(帧" + _worstAt + ")"
                    + " | " + _n + " 帧/5s"
                    + " | 内存 " + (mem / 1048576) + "MB (" + dm + "KB/5s)");

                _acc = 0f; _n = 0; _max = 0f;
            }
            catch { }
        }
    }

    internal class ItemTrackerTick : MonoBehaviour
    {
        private float _next;

        private void Update()
        {
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 0.25f;
            ItemTracker.Tick();
        }
    }
}
