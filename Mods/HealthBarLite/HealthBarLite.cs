// Health Bar Lite v1.4.2
//
// 规则：
//   - 默认只显示「已受伤」的实体（打过才亮）
//   - AlwaysShowTypes 中列出的类型（敌对建筑/陷阱等）无视受伤状态始终显示
//   - 首次扫描会把场景里实体的具体类型名与组件组合写入日志，便于精调
using System;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;

namespace HealthBarLite
{
    [BepInPlugin("com.local.healthbarlite", "Health Bar Lite", "1.7.1")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<float> Range;
        internal static ConfigEntry<bool> OnlyDamaged;
        internal static ConfigEntry<bool> ShowNumbers;
        internal static ConfigEntry<float> RefreshSec;
        internal static ConfigEntry<bool> UseFullScanFallback;
        internal static ConfigEntry<KeyboardShortcut> ToggleKey;
        internal static ConfigEntry<string> Exclude;
        internal static ConfigEntry<float> Opacity;
        internal static ConfigEntry<bool> TrackPlayer;
        internal static ConfigEntry<bool> PlayerBars;
        internal static ConfigEntry<int> HpSource;
        internal static ConfigEntry<string> AlwaysShow;
        internal static BepInEx.Logging.ManualLogSource Log;
        internal static bool _drawnPlayer;

        private void Awake()
        {
            Log = Logger;
            Enabled     = Config.Bind("General", "Enabled", true, "显示血条（H 键切换）");
            Range       = Config.Bind("General", "MaxDistance", 28f, "只显示该距离（格）内");
            OnlyDamaged = Config.Bind("General", "OnlyWhenDamaged", true, "只显示受过伤的实体（打过才亮血条）");
            AlwaysShow  = Config.Bind("General", "AlwaysShowTypes", "Turret,TurretBase,Trap,Mine,Bomb,Hostile",
                                      "无视受伤状态、始终显示血条的类型名（逗号分隔，匹配具体类名或物体名）");
            Exclude     = Config.Bind("General", "ExcludeComponents", "",
                                      "跳过含这些组件的实体（逗号分隔），如 SurvivorNote");
            HpSource    = Config.Bind("Player", "HealthSource", 0, "0=脑部健康（决定生死），1=血容量百分比");
            PlayerBars  = Config.Bind("Player", "ShowPlayerBars", true, "在玩家头顶显示 血量/饥饿/口渴 三条");
            TrackPlayer = Config.Bind("Debug", "TrackPlayerValues", true, "记录玩家数值变化（用于定位饥饿/口渴等字段，找完可关）");
            Opacity     = Config.Bind("Display", "Opacity", 0.5f, "血条不透明度（0.2~1.0，越小越不挡视野）");
            ShowNumbers = Config.Bind("Display", "ShowNumbers", true, "显示 当前/最大 数值");
            RefreshSec  = Config.Bind("Performance", "RefreshSeconds", 0.15f, "数值刷新间隔（秒）");
            UseFullScanFallback = Config.Bind("Performance", "FullScanFallback", true,
                "物理查询没有结果时，退回全场景扫描（兼容没有碰撞体的目标）");
            ToggleKey   = Config.Bind("General", "ToggleKey", new KeyboardShortcut(),
                "开关热键。默认不绑定（防止误触）；需要时填一个键，例如 H。留空 = 没有热键");

            MigrateOldToggleKey();

            gameObject.AddComponent<Scanner>();
            RegisterInGameOptions();
            gameObject.AddComponent<Hud>();
            Log.LogInfo("Health Bar Lite v1.7.1 已加载（热键: " +
                (ToggleKey.Value.MainKey == KeyCode.None ? "未绑定" : ToggleKey.Value.ToString()) + "）");
        }

        /// <summary>
        /// 旧版本默认把 ToggleKey 写成 H，已存在的配置文件不会跟着新默认值改变，
        /// 所以这里主动迁移一次，避免玩家继续误触。只执行一次。
        /// </summary>
        private void MigrateOldToggleKey()
        {
            try
            {
                var done = Config.Bind("Internal", "ToggleKeyMigrated", false,
                    "内部标记：是否已完成「解除默认 H 键」迁移，请勿手动修改");
                if (done.Value) return;

                done.Value = true;
                if (ToggleKey.Value.MainKey == KeyCode.H &&
                    (ToggleKey.Value.Modifiers == null || !ToggleKey.Value.Modifiers.Any()))
                {
                    ToggleKey.Value = new KeyboardShortcut();
                    Log.LogInfo("[血条] 已解除默认 H 键开关（旧配置自动迁移）；需要时可在配置里重新指定");
                }
            }
            catch { }
        }

        /// <summary>把设置注册进游戏内「游戏」页</summary>
        private void RegisterInGameOptions()
        {
            try
            {
                CuOptions.Init(Logger);
                if (!CuOptions.Available) return;

                CuOptions.Bool("healthbarlite.enabled", "显示血条",
                    "总开关。关闭后所有血条隐藏（H 键同样可切换）。", Enabled.Value,
                    v => { Enabled.Value = v; });

                CuOptions.Bool("healthbarlite.player", "玩家状态条",
                    "在玩家脚下显示 脑健康/饱食/水合 三条。", PlayerBars.Value,
                    v => { PlayerBars.Value = v; });

                CuOptions.Dropdown("healthbarlite.hpsource", "玩家血量来源",
                    "决定玩家血条读取哪个数值。脑部健康是决定生死的指标。",
                    HpSource.Value, new[] { "brain", "blood" }, new[] { "脑部健康", "血容量" },
                    v => { HpSource.Value = v; Scanner.ResetHpMember(); });

                CuOptions.Float("healthbarlite.opacity", "血条不透明度",
                    "越小越不挡视野。", Opacity.Value, 0.1f, 1f,
                    v => { Opacity.Value = v; });

                CuOptions.Float("healthbarlite.distance", "显示距离",
                    "只显示该距离（格）内的实体血条。", Range.Value, 5f, 60f,
                    v => { Range.Value = v; });

                CuOptions.Float("healthbarlite.refresh", "扫描间隔（秒）",
                    "越小越灵敏，越大越省性能。", RefreshSec.Value, 0.05f, 0.5f,
                    v => { RefreshSec.Value = v; });

                CuOptions.Bool("healthbarlite.damagedonly", "只显示受伤的实体",
                    "开启后建筑/物体要被打过才显示血条。", OnlyDamaged.Value,
                    v => { OnlyDamaged.Value = v; });

                CuOptions.Bool("healthbarlite.numbers", "显示数值",
                    "血条上方显示 当前/最大。", ShowNumbers.Value,
                    v => { ShowNumbers.Value = v; });

                Logger.LogInfo("游戏内设置已注册到「游戏」页");
            }
            catch (Exception e)
            {
                Logger.LogWarning("注册游戏内设置失败: " + e.Message);
            }
        }

        private void Update()
        {
            try
            {
                if (ToggleKey.Value.MainKey == KeyCode.None) return;   // 未绑定热键
                if (!ToggleKey.Value.IsDown()) return;

                // 控制台输入时不抢按键
                try
                {
                    var t = Type.GetType("ConsoleScript, Assembly-CSharp");
                    if (t != null)
                    {
                        var con = FindObjectOfType(t);
                        var f = t.GetField("active");
                        if (con != null && f != null && (bool)f.GetValue(con)) return;
                    }
                }
                catch { }

                Enabled.Value = !Enabled.Value;
                Log.LogInfo("血条显示: " + (Enabled.Value ? "开" : "关"));
            }
            catch { }
        }
    }

    internal class Entry
    {
        public Component comp;
        public Transform tr;
        public float cur;
        public float max;

        // 数值文本缓存：只有整数部分变化时才重建字符串
        public int shownCur = int.MinValue;
        public int shownMax = int.MinValue;
        public string label;
    }

    internal class Scanner : MonoBehaviour
    {
        internal static readonly List<Entry> Items = new List<Entry>();

        private Type _type;
        private MemberInfo _mCur;
        private MemberInfo _mMax;
        private bool _ready;
        private bool _gaveUp;
        private bool _dumped;
        private float _timer;
        private float _pruneTimer;
        private float _fullScanTimer;

        private readonly Dictionary<int, float> _observedMax = new Dictionary<int, float>();
        private Transform _pRoot;
        private Dictionary<string, float> _snap;
        private float _trackTimer;
        private Component _body;
        private Type _bodyType;
        private MemberInfo _mHunger, _mThirst, _mHp;
        internal static float PHunger, PThirst, PHp;
        internal static Transform PRoot;
        internal static SpriteRenderer PSprite;
        private readonly Dictionary<int, bool> _excludeCache = new Dictionary<int, bool>();

        private void Start() { Resolve(); }

        private void Resolve()
        {
            if (_ready || _gaveUp) return;

            Type t = FindType("BuildingEntity");
            if (t == null)
            {
                if (Time.frameCount > 900)
                {
                    Plugin.Log.LogError("找不到类型 BuildingEntity，血条不工作");
                    _gaveUp = true;
                }
                return;
            }

            _type = t;
            _mCur = FindNumberMember(t, "health", "hp", "currenthealth");
            _mMax = FindNumberMember(t, "maxhealth", "healthmax", "maxhp", "hpmax");

            if (_mCur == null)
            {
                Plugin.Log.LogError("BuildingEntity 上找不到 health，血条不工作");
                _gaveUp = true;
                return;
            }
            if (_mMax == null)
                Plugin.Log.LogWarning("没有 maxHealth，改用「首次出现血量」作为上限");

            _ready = true;
            Plugin.Log.LogInfo("血条就绪: " + t.FullName + " | 当前=" + Describe(_mCur) +
                               " | 上限=" + (_mMax == null ? "(降级)" : Describe(_mMax)));
        }

        private static string Describe(MemberInfo m)
        {
            if (m is PropertyInfo p) return "属性 " + p.Name;
            if (m is FieldInfo f) return "字段 " + f.Name + "(" + f.DeclaringType.Name + ")";
            return m == null ? "null" : m.Name;
        }

        private static Type FindType(string name)
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try { types = asm.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types; }
                catch { continue; }
                if (types == null) continue;
                for (int i = 0; i < types.Length; i++)
                {
                    var x = types[i];
                    if (x != null && x.Name == name) return x;
                }
            }
            return null;
        }

        private static MemberInfo FindNumberMember(Type t, params string[] names)
        {
            const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;

            for (Type cur = t; cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                foreach (var n in names)
                {
                    var p = cur.GetProperty(n, F);
                    if (p != null && IsNumber(p.PropertyType)) return p;
                    var f = cur.GetField(n, F);
                    if (f != null && IsNumber(f.FieldType)) return f;
                }
            }
            return null;
        }

        /// <summary>切换血量来源后调用，强制重新解析成员</summary>
        internal static void ResetHpMember()
        {
            var scanner = FindObjectOfType<Scanner>();
            if (scanner != null) scanner._mHp = null;
        }

        /// <summary>调用 CUCoreLib 的 CUCoreUtils.TryGetBody(ref Body)，失败返回 null</summary>
        private static Component TryGetBodyViaCUCore()
        {
            try
            {
                var t = FindType("CUCoreUtils");
                if (t == null) return null;
                var m = t.GetMethod("TryGetBody", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (m == null) return null;
                var args = new object[] { null };
                bool ok = (bool)m.Invoke(null, args);
                if (!ok) return null;
                return args[0] as Component;
            }
            catch { return null; }
        }

        private static MemberInfo Pick(Type t, BindingFlags F, params string[] names)
        {
            foreach (var n in names)
            {
                var f = t.GetField(n, F);
                if (f != null && IsNumber(f.FieldType)) return f;
                var p = t.GetProperty(n, F);
                if (p != null && IsNumber(p.PropertyType) && p.GetIndexParameters().Length == 0) return p;
            }
            return null;
        }

        private static bool IsNumber(Type t)
        {
            return t == typeof(float) || t == typeof(int) || t == typeof(double) || t == typeof(long);
        }

        private static float Read(MemberInfo m, object o)
        {
            try
            {
                object v = null;
                if (m is PropertyInfo p) v = p.GetValue(o);
                else if (m is FieldInfo f) v = f.GetValue(o);
                return v == null ? float.NaN : Convert.ToSingle(v);
            }
            catch { }
            return float.NaN;
        }

        private static bool MatchesList(string csv, string name)
        {
            if (string.IsNullOrEmpty(csv) || string.IsNullOrEmpty(name)) return false;
            foreach (var part in csv.Split(','))
            {
                var p = part.Trim();
                if (p.Length > 0 && string.Equals(p, name, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private bool IsExcluded(Component c)
        {
            string cfg = Plugin.Exclude.Value;
            if (string.IsNullOrEmpty(cfg)) return false;

            int id = c.GetInstanceID();
            if (_excludeCache.TryGetValue(id, out var v)) return v;

            bool skip = false;
            try
            {
                foreach (var comp in c.gameObject.GetComponents<Component>())
                {
                    if (comp == null) continue;
                    if (cfg.IndexOf(comp.GetType().Name, StringComparison.OrdinalIgnoreCase) >= 0) { skip = true; break; }
                }
            }
            catch { }

            if (_excludeCache.Count > 2000) _excludeCache.Clear();
            _excludeCache[id] = skip;
            return skip;
        }

        private void Update()
        {
            if (!_ready) { Resolve(); return; }

            _timer -= Time.deltaTime;
            if (_timer > 0f) return;
            _timer = Mathf.Max(0.1f, Plugin.RefreshSec.Value);

            TrackPlayerValues();

            if (!Plugin.Enabled.Value) { Items.Clear(); return; }

            _fullScanTimer -= Plugin.RefreshSec.Value;
            bool fullScan = _fullScanTimer <= 0f || Items.Count == 0;
            if (fullScan) _fullScanTimer = Mathf.Max(1f, Plugin.RefreshSec.Value * 4f);

            if (!fullScan)
            {
                // 轻量刷新：只更新已有目标的数值，不再遍历场景
                for (int i = Items.Count - 1; i >= 0; i--)
                {
                    var e = Items[i];
                    if (e.comp == null || e.tr == null) { Items.RemoveAt(i); continue; }

                    float c = Read(_mCur, e.comp);
                    if (!float.IsNaN(c) && c >= 0f) e.cur = c;
                    if (_mMax != null)
                    {
                        float m = Read(_mMax, e.comp);
                        if (!float.IsNaN(m) && m > 0f) e.max = m;
                    }
                    else if (e.cur > e.max) e.max = e.cur;
                }
                return;
            }

            Items.Clear();

            Camera cam = Camera.main;
            if (cam == null) return;

            // 只在摄像机周围半径内查询，避免遍历整个世界
            int hits = ScanNearby(cam);
            if (hits == 0) return;

            if (!_dumped && _nearby.Count > 0) { _dumped = true; DumpTypes(_nearby.ToArray()); }

            Vector3 cp = cam.transform.position;
            float r2 = Plugin.Range.Value * Plugin.Range.Value;

            foreach (var c in _nearby)
            {
                if (c == null) continue;

                Vector3 p = c.transform.position;
                if ((p - cp).sqrMagnitude > r2) continue;
                if (IsExcluded(c)) continue;

                float cur = Read(_mCur, c);
                if (float.IsNaN(cur) || cur < 0f) continue;

                float max;
                if (_mMax != null)
                {
                    max = Read(_mMax, c);
                    if (float.IsNaN(max) || max <= 0f) continue;
                }
                else
                {
                    int id = c.GetInstanceID();
                    if (_observedMax.TryGetValue(id, out var known))
                    {
                        if (cur > known) { known = cur; _observedMax[id] = known; }
                        max = known;
                    }
                    else
                    {
                        max = cur;
                        _observedMax[id] = max;
                    }
                    if (max <= 0f) continue;
                }

                bool damaged = cur < max - 0.01f;
                string typeName = c.GetType().Name;
                bool always = MatchesList(Plugin.AlwaysShow.Value, typeName) ||
                              MatchesList(Plugin.AlwaysShow.Value, c.gameObject.name);

                if (!always && Plugin.OnlyDamaged.Value && !damaged) continue;

                Items.Add(new Entry { comp = c, tr = c.transform, cur = cur, max = max });
            }

            _pruneTimer += Plugin.RefreshSec.Value;
            if (_pruneTimer > 60f) { _pruneTimer = 0f; if (_observedMax.Count > 800) _observedMax.Clear(); }
        }

        private readonly List<Component> _nearby = new List<Component>();
        private Collider2D[] _cols;
        private float _fallbackWarn;

        /// <summary>
        /// 半径查询：先用物理重叠（只遍历附近碰撞体），
        /// 若连续几次都没有结果（可能没有碰撞体），退回全场景扫描。
        /// </summary>
        private int ScanNearby(Camera cam)
        {
            _nearby.Clear();
            Vector3 cp = cam.transform.position;
            // 查询半径比绘制半径大 25%+，避免屏幕边缘的目标漏掉
            float range = Mathf.Max(4f, Plugin.Range.Value * 1.35f + 6f);

            try
            {
                int need = 256;
                if (_cols == null || _cols.Length != need) _cols = new Collider2D[need];

                int n = Physics2D.OverlapCircleNonAlloc(new Vector2(cp.x, cp.y), range, _cols);
                var seen = new HashSet<int>();

                for (int i = 0; i < n; i++)
                {
                    var col = _cols[i];
                    if (col == null) continue;

                    Component c = col.GetComponent(_type);
                    if (c == null) c = col.GetComponentInParent(_type);
                    if (c == null) continue;
                    if (!seen.Add(c.GetInstanceID())) continue;
                    _nearby.Add(c);
                }

                if (_nearby.Count == 0 && Time.unscaledTime - _fallbackWarn > 30f)
                {
                    _fallbackWarn = Time.unscaledTime;
                    Plugin.Log.LogInfo("附近没有带碰撞体的目标，退回全场景扫描（每 2 秒一次）");
                }

                if (_nearby.Count == 0 && !Plugin.UseFullScanFallback.Value)
                    return 0;

                if (_nearby.Count == 0)
                {
                    var all = FindObjectsOfType(_type);
                    if (all != null)
                        foreach (var o in all)
                            if (o is Component cc) _nearby.Add(cc);
                }
            }
            catch (Exception e)
            {
                if (Time.unscaledTime - _fallbackWarn > 30f)
                {
                    _fallbackWarn = Time.unscaledTime;
                    Plugin.Log.LogWarning("物理查询失败，改成全场景扫描: " + e.Message);
                }
                try
                {
                    var all = FindObjectsOfType(_type);
                    if (all != null)
                        foreach (var o in all)
                            if (o is Component cc) _nearby.Add(cc);
                }
                catch { }
            }

            return _nearby.Count;
        }

        /// <summary>每 2 秒给玩家层级做数值快照，把变化打印出来（用于定位 hunger/thirst/brainHealth 等字段）</summary>
        private void TrackPlayerValues()
        {
            // 快照（重负载）仍然 2 秒一次；数值本身每次调用都刷新
            _trackTimer -= Time.deltaTime;
            bool doSnap = Plugin.TrackPlayer.Value && _trackTimer <= 0f;
            if (doSnap) _trackTimer = 2f;

            // 校验缓存：换场景/重生后旧 Transform 会被销毁
            if (_pRoot != null && !_pRoot) { _pRoot = null; _body = null; _mHunger = _mThirst = _mHp = null; }
            if (_pRoot == null) { _body = null; _mHunger = _mThirst = _mHp = null; }

            if (_pRoot == null)
            {
                try
                {
                    var go = GameObject.FindGameObjectWithTag("Player");
                    if (go != null) _pRoot = go.transform.root;
                }
                catch { }

                // 退回：按类型名找 Body 组件，取离相机最近的那个（即玩家）
                if (_pRoot == null && _bodyType != null)
                {
                    var bodies = FindObjectsOfType(_bodyType);
                    Camera cam0 = Camera.main;
                    Vector3 c0 = cam0 != null ? cam0.transform.position : Vector3.zero;
                    float best = float.MaxValue;
                    foreach (var o in bodies)
                    {
                        var c = o as Component;
                        if (c == null) continue;
                        float d = (c.transform.position - c0).sqrMagnitude;
                        if (d < best) { best = d; _pRoot = c.transform.root; }
                    }
                }
                if (_pRoot == null) return;
            }

            const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            var now = doSnap ? new Dictionary<string, float>(512) : null;

            if (doSnap)
            try
            {
                foreach (var comp in _pRoot.GetComponentsInChildren<Component>(true))
                {
                    if (comp == null) continue;
                    var ct = comp.GetType();
                    var tn = ct.Name;
                    if (tn == "Transform" || tn == "SpriteRenderer" || tn == "Rigidbody2D" ||
                        tn == "Animator" || tn == "AudioSource" || tn.Contains("Collider2D") ||
                        tn == "Light2D" || tn == "ParticleSystem") continue;

                    foreach (var p in ct.GetProperties(F))
                    {
                        if (!IsNumber(p.PropertyType) || p.GetIndexParameters().Length > 0) continue;
                        try { now[tn + "." + p.Name] = Convert.ToSingle(p.GetValue(comp)); } catch { }
                    }
                    foreach (var f in ct.GetFields(F))
                    {
                        if (!IsNumber(f.FieldType)) continue;
                        try { now[tn + "." + f.Name] = Convert.ToSingle(f.GetValue(comp)); } catch { }
                    }
                    if (now.Count > 900) break;
                }
            }
            catch { now = null; }

            // 解析玩家 Body 组件上的三条数值
            if (_body != null && !_body) { _body = null; _mHunger = _mThirst = _mHp = null; }
            if (_body == null && _bodyType == null) _bodyType = FindType("Body");
            if (_body == null)
            {
                // 首选 CUCoreLib 官方接口（原 mod 用的就是这个）
                _body = TryGetBodyViaCUCore();
                if (_body == null && _pRoot != null)
                {
                    foreach (var comp in _pRoot.GetComponentsInChildren<Component>(true))
                    {
                        if (comp != null && comp.GetType().Name == "Body") { _body = comp; break; }
                    }
                }
                if (_body != null)
                {
                    var bt = _body.GetType();
                    const BindingFlags BF = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                    // 优先脑健康（wiki: 唯一决定生死的指标），其次血量百分比，最后血容量
                    _mHp = Plugin.HpSource.Value == 1
                        ? Pick(bt, BF, "bloodVolumePercentage", "bloodVolume")
                        : Pick(bt, BF, "brainHealth", "brainHealthPercentage", "brainIntegrity", "bloodVolumePercentage");
                    // 饱食度 / 水合度：wiki 里叫 Saturation / Hydration
                    _mHunger = Pick(bt, BF, "saturation", "hunger");
                    _mThirst = Pick(bt, BF, "hydration", "thirst");
                    Plugin.Log.LogInfo("玩家状态条字段: hunger=" + (_mHunger == null ? "缺失" : _mHunger.Name) +
                                       ", thirst=" + (_mThirst == null ? "缺失" : _mThirst.Name) +
                                       ", hp=" + (_mHp == null ? "缺失" : _mHp.Name) +
                                       " | 当前值 hp=" + (_mHp == null ? "-" : Read(_mHp, _body).ToString("F1")) +
                                       " hunger=" + (_mHunger == null ? "-" : Read(_mHunger, _body).ToString("F1")) +
                                       " thirst=" + (_mThirst == null ? "-" : Read(_mThirst, _body).ToString("F1")));
                }
            }
            if (_body != null && _mHunger == null && _mThirst == null && _mHp == null)
            {
                var bt0 = _body.GetType();
                const BindingFlags BF0 = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                _mHp = Plugin.HpSource.Value == 1
                    ? Pick(bt0, BF0, "bloodVolumePercentage", "bloodVolume")
                    : Pick(bt0, BF0, "brainHealth", "brainHealthPercentage", "brainVolumePercentage");
                _mHunger = Pick(bt0, BF0, "hunger", "saturation");
                _mThirst = Pick(bt0, BF0, "thirst", "hydration");
                Plugin.Log.LogInfo("玩家字段(重解析): hp=" + (_mHp == null ? "无" : _mHp.Name) +
                                   " hunger=" + (_mHunger == null ? "无" : _mHunger.Name) +
                                   " thirst=" + (_mThirst == null ? "无" : _mThirst.Name));
            }

            if (_body == null)
            {
                PHp = PHunger = PThirst = float.NaN;
                PRoot = null;
            }
            else
            {
                PRoot = _body.transform;
                // 找角色本体精灵（面积最大的那个），用于精确定位到脚下
                if (PSprite == null || !PSprite)
                {
                    PSprite = null;
                    float bestArea = 0f;
                    foreach (var sr in _pRoot.GetComponentsInChildren<SpriteRenderer>(true))
                    {
                        if (sr == null || !sr.enabled) continue;
                        var b = sr.bounds;
                        float area = b.size.x * b.size.y;
                        if (area > bestArea) { bestArea = area; PSprite = sr; }
                    }
                }
                PHunger = _mHunger == null ? float.NaN : Read(_mHunger, _body);
                PThirst = _mThirst == null ? float.NaN : Read(_mThirst, _body);
                PHp     = _mHp == null ? float.NaN : Read(_mHp, _body);
            }

            if (doSnap && now != null && _snap != null)
            {
                var diffs = new List<string>();
                foreach (var kv in now)
                {
                    float old;
                    if (_snap.TryGetValue(kv.Key, out old) && Mathf.Abs(old - kv.Value) > 0.05f)
                        diffs.Add(kv.Key + " " + old.ToString("F1") + "→" + kv.Value.ToString("F1"));
                }
                if (diffs.Count > 0)
                {
                    var line = "[TRACK] " + string.Join(", ", diffs.ToArray());
                    if (line.Length > 1000) line = line.Substring(0, 1000) + "...";
                    Plugin.Log.LogInfo(line);
                }
            }
            if (doSnap && now != null) _snap = now;
        }

        /// <summary>一次性普查：组件名统计 + 样本物体名 + 玩家对象字段</summary>
        private void DumpTypes(UnityEngine.Object[] found)
        {
            try
            {
                var compCount = new Dictionary<string, int>();
                var names = new List<string>();
                for (int i = 0; i < found.Length; i++)
                {
                    var c = found[i] as Component;
                    if (c == null) continue;
                    if (names.Count < 15) names.Add(c.gameObject.name);
                    foreach (var comp in c.gameObject.GetComponents<Component>())
                    {
                        if (comp == null) continue;
                        var n = comp.GetType().Name;
                        compCount.TryGetValue(n, out var k);
                        compCount[n] = k + 1;
                    }
                }

                var parts = new List<string>();
                foreach (var kv in compCount) parts.Add(kv.Key + "×" + kv.Value);
                parts.Sort();
                var line = "[DIAG] 组件普查: " + string.Join(", ", parts.ToArray());
                if (line.Length > 1800) line = line.Substring(0, 1800) + "...";
                Plugin.Log.LogInfo(line);

                Plugin.Log.LogInfo("[DIAG] 样本物体名: " + string.Join(" | ", names.ToArray()));

                // 高血量实体专项：找出不可选中但血很厚的结构物
                var big = new List<string>();
                for (int i = 0; i < found.Length; i++)
                {
                    var c = found[i] as Component;
                    if (c == null) continue;
                    float hp = Read(_mCur, c);
                    if (float.IsNaN(hp) || hp < 1000f) continue;
                    var cs = new List<string>();
                    foreach (var comp in c.gameObject.GetComponents<Component>())
                        if (comp != null) cs.Add(comp.GetType().Name);
                    big.Add(c.gameObject.name + " [hp=" + hp.ToString("F0") + "] <" + string.Join("+", cs.ToArray()) + ">");
                    if (big.Count >= 6) break;
                }
                if (big.Count > 0)
                    Plugin.Log.LogInfo("[DIAG] 高血量实体: " + string.Join(" || ", big.ToArray()));
                else
                    Plugin.Log.LogInfo("[DIAG] 高血量实体: 无");

                DumpPlayer();
            }
            catch (Exception e) { Plugin.Log.LogWarning("[DIAG] 失败: " + e.Message); }
        }

        /// <summary>找玩家对象，打印其组件上所有数值成员（用于实现玩家状态条）</summary>
        private void DumpPlayer()
        {
            try
            {
                Component best = null;

                // 1) 优先用 Player 标签
                try
                {
                    var go = GameObject.FindGameObjectWithTag("Player");
                    if (go != null) best = go.transform;
                }
                catch { }

                // 2) 退回：类型名以 Player 开头
                if (best == null)
                {
                    var all = FindObjectsOfType<MonoBehaviour>();
                    for (int i = 0; i < all.Length; i++)
                    {
                        var mb = all[i];
                        if (mb == null) continue;
                        var tn = mb.GetType().Name;
                        if (tn.StartsWith("Player", StringComparison.OrdinalIgnoreCase)) { best = mb; break; }
                    }
                }

                if (best == null) { Plugin.Log.LogWarning("[DIAG] 没找到玩家候选组件"); return; }

                var root = best.transform.root;
                Plugin.Log.LogInfo("[DIAG] 玩家候选: " + best.GetType().Name + " @ " + best.gameObject.name +
                                   " | 根对象: " + root.name);

                // 遍历整棵层级，按组件类型各取一个样本打印数值成员
                var seenTypes = new HashSet<string>();
                var comps = root.GetComponentsInChildren<Component>(true);
                int dumped = 0;
                foreach (var comp in comps)
                {
                    if (comp == null) continue;
                    var ct = comp.GetType();
                    if (!seenTypes.Add(ct.Name)) continue;
                    if (dumped++ >= 6) break;

                    var list2 = new List<string>();
                    const BindingFlags FF = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                    foreach (var p2 in ct.GetProperties(FF))
                        if (IsNumber(p2.PropertyType) && p2.GetIndexParameters().Length == 0) list2.Add(p2.Name);
                    foreach (var f2 in ct.GetFields(FF))
                        if (IsNumber(f2.FieldType)) list2.Add(f2.Name);
                    var tline = "[DIAG] 层级组件 " + ct.Name + ": " + string.Join(",", list2.ToArray());
                    if (tline.Length > 700) tline = tline.Substring(0, 700) + "...";
                    Plugin.Log.LogInfo(tline);
                }

                const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                for (int i = 0; i < 6 && i < best.gameObject.transform.childCount + 1; i++) { }

                var members = new List<string>();
                foreach (var comp in best.gameObject.GetComponents<Component>())
                {
                    if (comp == null) continue;
                    var ct = comp.GetType();
                    foreach (var p in ct.GetProperties(F))
                    {
                        if (!IsNumber(p.PropertyType) || p.GetIndexParameters().Length > 0) continue;
                        members.Add(p.Name + ":" + p.PropertyType.Name + "@" + ct.Name);
                    }
                    foreach (var f in ct.GetFields(F))
                    {
                        if (!IsNumber(f.FieldType)) continue;
                        members.Add(f.Name + ":" + f.FieldType.Name + "@" + ct.Name);
                    }
                }

                var mm = "[DIAG] 玩家数值成员: " + string.Join(", ", members.ToArray());
                if (mm.Length > 1800) mm = mm.Substring(0, 1800) + "...";
                Plugin.Log.LogInfo(mm);
            }
            catch (Exception e) { Plugin.Log.LogWarning("[DIAG] 玩家普查失败: " + e.Message); }
        }

    }

    internal class Hud : MonoBehaviour
    {
        private GUIStyle _style;

        /// <summary>
        /// normalMax（100）对应「满格宽度」；超出部分用 overCol 向右延伸，最多延伸到 overMax 对应的比例。
        /// 例如水合 125 / 100 → 满格 + 额外 25% 宽度。
        /// </summary>
        private void DrawOverfill(float cx, float cy, float w, float h, float value, float normalMax, float overMax, Color col, Color overCol, float op)
        {
            if (overMax < normalMax) overMax = normalMax;

            float ratio = value / Mathf.Max(1f, normalMax);
            float cap = overMax / Mathf.Max(1f, normalMax);
            ratio = Mathf.Clamp(ratio, 0f, cap);

            // 背景 = 满值(100)的基准宽度
            GUI.color = new Color(0f, 0f, 0f, 0.65f * op);
            GUI.DrawTexture(new Rect(cx - w * 0.5f - 1f, cy - h * 0.5f - 1f, w + 2f, h + 2f), Texture2D.whiteTexture);

            float normalPart = Mathf.Min(ratio, 1f);
            var c1 = col; c1.a = op;
            GUI.color = c1;
            GUI.DrawTexture(new Rect(cx - w * 0.5f, cy - h * 0.5f, w * normalPart, h), Texture2D.whiteTexture);

            if (ratio > 1f)
            {
                var c2 = overCol; c2.a = op;
                GUI.color = c2;
                GUI.DrawTexture(new Rect(cx - w * 0.5f + w, cy - h * 0.5f, w * (ratio - 1f), h), Texture2D.whiteTexture);
            }
        }

        private void DrawStat(float cx, float cy, float w, float h, float pct, Color col, float op)
        {
            pct = Mathf.Clamp01(pct);
            GUI.color = new Color(0f, 0f, 0f, 0.65f * op);
            GUI.DrawTexture(new Rect(cx - w * 0.5f - 1f, cy - h * 0.5f - 1f, w + 2f, h + 2f), Texture2D.whiteTexture);
            var c2 = col; c2.a = op;
            GUI.color = c2;
            GUI.DrawTexture(new Rect(cx - w * 0.5f, cy - h * 0.5f, w * pct, h), Texture2D.whiteTexture);
        }

        private void OnGUI()
        {
            try
            {
                if (!Plugin.Enabled.Value) return;
                if (Event.current == null || Event.current.type != EventType.Repaint) return;

                Camera cam = Camera.main;
                if (cam == null) return;

                if (_style == null)
                {
                    _style = new GUIStyle(GUI.skin.label)
                    {
                        fontSize = 15,
                        alignment = TextAnchor.MiddleCenter,
                        richText = false
                    };
                }

                // 玩家三条：完全照抄原 mod 的定位与布局
                if (Plugin.PlayerBars.Value && Scanner.PRoot != null && !float.IsNaN(Scanner.PHp))
                {
                    float op2 = Mathf.Clamp(Plugin.Opacity.Value, 0.1f, 1f);
                    Vector3 anchor = Scanner.PRoot.position + Vector3.up * -3.2f;
                    Vector3 pp = cam.WorldToScreenPoint(anchor);
                    if (pp.z > 0f)
                    {
                        float ui = Mathf.Max(1f, Screen.height / 1080f);
                        float bw = 90f * ui, bh = 5f * ui, gap = 2f * ui;
                        float bx = pp.x;
                        float top = Screen.height - pp.y;

                        if (!Plugin._drawnPlayer)
                        {
                            Plugin._drawnPlayer = true;
                            Plugin.Log.LogInfo("玩家条已绘制 @屏幕(" + bx.ToString("F0") + "," + top.ToString("F0") + ") hp=" + Scanner.PHp.ToString("F1"));
                        }

                        // 三条自上而下
                        DrawOverfill(bx, top, bw, bh,
                            Scanner.PHp, 100f, 100f,
                            new Color(0.95f, 0.55f, 0.66f), new Color(0.95f, 0.55f, 0.66f), op2);

                        if (!float.IsNaN(Scanner.PHunger))
                            DrawOverfill(bx, top + (bh + gap), bw, bh,
                                Scanner.PHunger, 100f, 125f,
                                new Color(1f, 0.78f, 0.55f), new Color(1f, 0.88f, 0.72f), op2);

                        if (!float.IsNaN(Scanner.PThirst))
                            DrawOverfill(bx, top + (bh + gap) * 2f, bw, bh,
                                Scanner.PThirst, 100f, 250f,
                                new Color(0.55f, 0.75f, 0.95f), new Color(0.72f, 0.85f, 0.98f), op2);
                    }
                }

                var list = Scanner.Items;
                for (int i = 0; i < list.Count; i++)
                {
                    var e = list[i];
                    if (e.tr == null) continue;

                    Vector3 sp = cam.WorldToScreenPoint(e.tr.position + Vector3.up * 0.9f);
                    if (sp.z < 0f) continue;

                    float x = sp.x;
                    float y = Screen.height - sp.y;
                    float ui = Mathf.Max(1f, Screen.height / 1080f);
                    float w = 96f * ui, h = 5f * ui;
                    float pct = Mathf.Clamp01(e.cur / e.max);

                    float op = Mathf.Clamp(Plugin.Opacity.Value, 0.1f, 1f);
                    GUI.color = new Color(0f, 0f, 0f, 0.65f * op);
                    GUI.DrawTexture(new Rect(x - w * 0.5f - 1f, y - h * 0.5f - 1f, w + 2f, h + 2f), Texture2D.whiteTexture);

                    var fill = Color.Lerp(Color.red, new Color(0.2f, 0.9f, 0.3f), pct);
                    fill.a = op;
                    GUI.color = fill;
                    GUI.DrawTexture(new Rect(x - w * 0.5f, y - h * 0.5f, w * pct, h), Texture2D.whiteTexture);

                    if (Plugin.ShowNumbers.Value)
                    {
                        int ic = Mathf.CeilToInt(e.cur), im = Mathf.CeilToInt(e.max);
                        if (ic != e.shownCur || im != e.shownMax || e.label == null)
                        {
                            e.shownCur = ic; e.shownMax = im;
                            e.label = ic + "/" + im;
                        }
                        GUI.color = new Color(1f, 1f, 1f, op);
                        GUI.Label(new Rect(x - 70f, y - h * 0.5f - 24f, 140f, 22f), e.label, _style);
                    }
                }

                GUI.color = Color.white;
            }
            catch { }
        }
    }
}
