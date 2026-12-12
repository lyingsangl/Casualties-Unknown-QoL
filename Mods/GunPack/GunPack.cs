using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using CUCoreLib.Registries;
using UnityEngine;

namespace GunPack
{
    /// <summary>
    /// 枪包注册整合：把 New Gun Loader 载入的自定义枪械接入 CUCoreLib 的物品体系。
    ///
    /// 只做四件事：
    ///   1. 用原始 ItemInfo 向 CUCoreLib 注册（补齐图标 → 商人/容器/UI 才能显示）
    ///   2. 追加原版格式的【弹药】【伤害】说明
    ///   3. 设置掉落权重（0 = 世界不刷，1 = 与原版枪械同权重）
    ///   4. 补耐久，避免 condition=0 被 destroyAtZeroCondition 销毁
    /// 枪的实体、贴图、音效、开火逻辑全部仍由 New Gun Loader + 各枪包提供。
    /// </summary>
    [BepInPlugin("com.local.gunpack", "枪包整合", "1.4.5")]
    public class Plugin : BaseUnityPlugin
    {
        internal static Plugin Instance;
        internal static ManualLogSource Log;

        internal static ConfigEntry<int> SpawnFrequency;
        internal static ConfigEntry<string> GunList;

        /// <summary>调试热键：F10 列出本模组枪械实例，Ctrl+F10 销毁散落的，Alt+F10 隐藏散落的</summary>
        internal static ConfigEntry<string> InspectKey;

        /// <summary>默认六个枪包；可在配置里改</summary>
        private const string DefaultGuns =
            "combatshotgun,krammer5001,lectertypet,mcx.rabid,mdrx.interceptor";

        private readonly List<string> _guns = new List<string>();
        private bool _done;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            SpawnFrequency = Config.Bind("枪械", "WorldSpawnFrequency", 1,
                "枪械在掉落池里的份数。0 = 世界不刷（只在商人处出售），1 = 与原版枪械同权重。");
            GunList = Config.Bind("枪械", "Guns", DefaultGuns,
                "要接入的枪械 id，用英文逗号分隔（对应 NewGun/*/config.json 里的 itemId）。");
            InspectKey = Config.Bind("调试", "InspectKey", "F10",
                "F10 列出本模组枪械实例；Ctrl+F10 销毁散落在地上的；Alt+F10 隐藏散落的。");

            StartCoroutine(Init());
        }

        private Body _lastBody;
        private Coroutine _sweep;

        private void Update()
        {
            try
            {
                // 角色换人 / 进世界 / 读档 → 开一轮扫荡，把加载期遗留的枪清干净
                var b = PlayerCamera.main != null ? PlayerCamera.main.body : null;
                if (b != null && b != _lastBody)
                {
                    _lastBody = b;
                    if (_sweep != null) StopCoroutine(_sweep);
                    _sweep = StartCoroutine(SweepLooseGuns());
                }
            }
            catch { }

            try
            {
                if (!Enum.TryParse<KeyCode>(InspectKey.Value, true, out var key)) return;
                if (!Input.GetKeyDown(key)) return;

                bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
                bool alt = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);

                var ids = new HashSet<string>(_guns);
                foreach (var s in GunList.Value.Split(','))
                {
                    var v = s.Trim();
                    if (v.Length > 0) ids.Add(v);
                }

                int total = 0, held = 0, acted = 0;
                var list = Item.allItems;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var it = list[i];
                    if (it == null || !ids.Contains(it.id)) continue;
                    total++;

                    bool onBody = it.transform.parent != null;
                    if (onBody) held++;

                    var p = it.transform.position;
                    Log.LogInfo("[枪包·清单] " + it.id + " #" + it.gameObject.GetInstanceID()
                        + " 位置=(" + p.x.ToString("F1") + "," + p.y.ToString("F1") + ")"
                        + " 在背包/手上=" + onBody + " 激活=" + it.gameObject.activeSelf
                        + " 耐久=" + it.condition.ToString("F2"));

                    if (onBody) continue;              // 玩家正在用的不动
                    if (alt) { it.gameObject.SetActive(false); acted++; }
                    else if (ctrl) { Destroy(it.gameObject); acted++; }
                }

                Log.LogInfo("[枪包] 本模组枪械 " + total + " 个（在背包/手上 " + held + " 个）"
                    + (alt ? "，已隐藏散落的 " + acted + " 个"
                        : ctrl ? "，已销毁散落的 " + acted + " 个"
                        : "，F10 清单 / Ctrl+F10 销毁 / Alt+F10 隐藏"));
            }
            catch (Exception e) { Log?.LogWarning("枪械清单失败: " + e.Message); }
        }

        /// <summary>本模组枪械 id 集合</summary>
        private static HashSet<string> GunIds()
        {
            var ids = new HashSet<string>();
            foreach (var s in GunList.Value.Split(','))
            {
                var v = s.Trim();
                if (v.Length > 0) ids.Add(v);
            }
            return ids;
        }

        /// <summary>
        /// 加载期扫荡：进世界后 60 秒内，凡是本模组枪械、不在背包/手上、没被收藏、
        /// 且位于世界原点 40 格内的，耐久清零让它按 destroyAtZeroCondition 自毁。
        /// 连续 10 秒找不到目标就结束——一次进世界只跑一轮，不做长期轮询。
        /// </summary>
        private IEnumerator SweepLooseGuns()
        {
            var ids = GunIds();
            int quiet = 0, total = 0;
            float end = Time.realtimeSinceStartup + 60f;

            while (Time.realtimeSinceStartup < end && quiet < 20)
            {
                int hit = 0;
                try
                {
                    var list = Item.allItems;
                    for (int i = list.Count - 1; i >= 0; i--)
                    {
                        var it = list[i];
                        if (it == null || !ids.Contains(it.id)) continue;
                        if (it.transform.parent != null) continue;    // 背包/手上不动
                        if (it.favourited) continue;                   // 玩家标记过的不动
                        if (Vector3.Distance(it.transform.position, Vector3.zero) > 40f) continue;

                        var p = it.transform.position;
                        Log.LogInfo("[枪包·扫荡] 清理加载期残留 " + it.id + " #"
                            + it.gameObject.GetInstanceID()
                            + " @" + p.x.ToString("F1") + "," + p.y.ToString("F1"));
                        it.SetCondition(0f);                           // 耐久清零（枪的 ItemInfo 带 destroyAtZeroCondition）
                        UnityEngine.Object.Destroy(it.gameObject);     // 兜底：自毁条件没触发也强制移除
                        hit++; total++;
                    }
                }
                catch { }

                quiet = hit > 0 ? 0 : quiet + 1;
                yield return new WaitForSecondsRealtime(0.5f);
            }

            Log.LogInfo("[枪包·扫荡] 结束，共清理 " + total + " 把");
        }

        private IEnumerator Init()
        {
            float waited = 0f;
            while (!Ready())
            {
                waited += 1f;
                if (Mathf.Abs(waited % 60f) < 0.01f)
                    Log.LogInfo("仍在等待物品表（已 " + Mathf.RoundToInt(waited) + " 秒）");
                yield return new WaitForSecondsRealtime(1f);
            }

            foreach (var s in GunList.Value.Split(','))
            {
                var id = s.Trim();
                if (id.Length > 0) _guns.Add(id);
            }
            Log.LogInfo("物品表就绪（等待 " + Mathf.RoundToInt(waited) + " 秒），开始接入 " + _guns.Count + " 把枪");

            RegisterAll();
        }

        private void RegisterAll()
        {
            if (_done) return;
            int ok = 0;
            foreach (var id in _guns) { Register(id); if (Item.GlobalItems.ContainsKey(id)) ok++; }
            _done = true;
            Log.LogInfo("[注册完成] 枪械 " + ok + "/" + _guns.Count + " 把（联机双方必须一致）");
        }

        /// <summary>
        /// 读档前强制立即注册（存档里含有本模组的枪，否则 CUCoreLib 解析不到 id）。
        /// 由 CuGuard 在读档前缀里通过反射调用。
        /// </summary>
        internal static void EnsureRegisteredNow()
        {
            try
            {
                var inst = UnityEngine.Object.FindObjectOfType<Plugin>();
                if (inst == null || inst._done) return;
                if (!Ready()) return;

                if (inst._guns.Count == 0)
                    foreach (var s in Plugin.GunList.Value.Split(','))
                    {
                        var id = s.Trim();
                        if (id.Length > 0) inst._guns.Add(id);
                    }

                inst.RegisterAll();
                Plugin.Log.LogInfo("[读档前] 已提前注册枪械，供存档解析");
            }
            catch { }
        }

        private static bool Ready()
        {
            try { return Item.GlobalItems != null && Item.GlobalItems.Count > 0; }
            catch { return false; }
        }

        private void Register(string id)
        {
            try
            {
                if (!Item.GlobalItems.ContainsKey(id))
                {
                    Log.LogWarning("找不到枪械: " + id + "（New Gun Loader 是否加载了该枪包？）");
                    return;
                }

                var info = Item.GlobalItems[id];

                Sprite icon = null;
                string stats = "";
                try
                {
                    // 只为读取图标与枪械数值，不需要它在世界里存在。
                    // 以前用「创建 → 帧末 Destroy」，Destroy 落地前的那一帧里，
                    // 这 5 把枪会在世界原点被当成真实物品（教程关的原点就在训练场中央），
                    // 于是第一次进教程会看到地上铺了一地枪。现在先关掉、挪走，再同步销毁。
                    var go = Utils.Create(id, Vector3.zero, 0f);
                    if (go != null)
                    {
                        try
                        {
                            // 读取必须在关掉之前：GetComponentInChildren 默认不搜 inactive 对象
                            // （RshLib 会把原点兜底实例直接关掉，所以这里要带 includeInactive）
                            var sr = go.GetComponentInChildren<SpriteRenderer>(true);
                            if (sr != null) icon = sr.sprite;

                            var gun = go.GetComponent("GunScript");
                            if (gun != null) stats = BuildStats(gun);

                            var it = go.GetComponent<Item>();
                            if (it != null && it.condition <= 0.001f) it.SetCondition(1f);
                        }
                        finally
                        {
                            go.SetActive(false);
                            go.transform.position = new Vector3(0f, -10000f, 0f);
                            UnityEngine.Object.DestroyImmediate(go);
                        }
                    }
                }
                catch (Exception e) { Log.LogWarning("读取枪械数据失败 " + id + ": " + e.Message); }

                // 原版枪都带 "gun" 标签（rifle: tags = "cangetwet,gun"）。
                // 枪袋靠 tagRestriction 和物品标签求交集来判定能否装，
                // 我们的枪没有这个标签，所以永远装不进去。
                try
                {
                    var tagField = info.GetType().GetField("tags",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance);
                    if (tagField != null)
                    {
                        var cur = tagField.GetValue(info) as string;
                        if (string.IsNullOrEmpty(cur)) cur = "cangetwet,gun";
                        else if (!cur.Contains("gun")) cur = cur + ",gun";
                        tagField.SetValue(info, cur);
                    }
                }
                catch { }

                if (!string.IsNullOrEmpty(stats) && !string.IsNullOrEmpty(info.description)
                    && info.description.IndexOf("【弹药】", StringComparison.Ordinal) < 0)
                {
                    info.description += "\n" + stats;
                }

                ItemRegistry.Register(id, info, icon, SpawnFrequency.Value);

                string tagNow = "?";
                try
                {
                    var tf = info.GetType().GetField("tags",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    tagNow = tf?.GetValue(info) as string ?? "(null)";
                }
                catch { }

                Log.LogInfo("已接入: " + id + " ｜ 图标 " + (icon != null ? icon.name : "无")
                    + " ｜ 权重 " + SpawnFrequency.Value + " ｜ 价值 " + info.value
                    + " ｜ tags=" + tagNow);
            }
            catch (Exception e) { Log.LogError("接入失败 " + id + ": " + e); }
        }

        /// <summary>从 GunScript 读真实数值，生成与原版一致的两行说明</summary>
        private static string BuildStats(object gun)
        {
            try
            {
                var t = gun.GetType();
                object V(string n) => t.GetField(n)?.GetValue(gun);

                float sd = 0f, ad = 0f;
                int mag = 0, shots = 1;
                string ammo = "?", feed = "?";
                try { sd = Convert.ToSingle(V("structureDamage")); } catch { }
                try { ad = Convert.ToSingle(V("animalDamage")); } catch { }
                try { mag = Convert.ToInt32(V("magCapacity")); } catch { }
                try { shots = Convert.ToInt32(V("shotsPerFire")); } catch { }
                try
                {
                    var at = V("ammoType");
                    string an = at != null ? at.ToString() : "?";
                    ammo = an == "Pistol" ? "手枪弹" : an == "Rifle" ? "步枪弹"
                         : an == "Shotgun" ? "霰弹" : an;
                }
                catch { }
                try
                {
                    var ft = V("feedType");
                    string fn = ft != null ? ft.ToString() : "?";
                    feed = fn == "Mag" ? "弹匣供弹" : fn == "Direct" ? "直接装填" : fn;
                }
                catch { }

                return "<color=#a5d6a7>【弹药】" + ammo + " ｜ " + feed
                    + (mag > 0 ? " ｜ 容量 " + mag : "")
                    + (shots > 1 ? " ｜ 每次 " + shots + " 发" : "") + "</color>\n"
                    + "<color=#ffcc80>【伤害】结构 " + sd.ToString("F0") + " ｜ 生物 " + ad.ToString("F0") + "</color>";
            }
            catch { return ""; }
        }
    }
}
