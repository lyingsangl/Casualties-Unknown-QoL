// Item Browser 3.0 —— 图标网格 + 配方窗口（内容撑开高度）
//
// Tab / F9 开关；控制台输入时 Tab 不响应
// 网格：5 列 × 8 行 = 40/页，搜索框过滤，A-Z 按 id 排序
// 配方窗口：「源」= 材料槽位；「用」= 产物大格 + 分割线 + 材料槽位
// 每个配方块的高度由实际行数决定，不再留空或重叠
// 面板透明度可调，默认 25%

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Configuration;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ItemBrowser
{
    [BepInPlugin("com.local.itembrowser", "Item Browser", "4.5.0")]
    public class Plugin : BaseUnityPlugin
    {
        internal static Plugin Instance;
        internal static BepInEx.Logging.ManualLogSource Log;

        private const int Cols = 5;
        private const int Rows = 8;
        private const int PerPage = Cols * Rows;
        private const float Cell = 54f;

        private const int MatsPerRow = 6;
        private const float SlotSize = 34f;
        private const float SlotGap = 5f;
        private const float ResultSlot = 46f;

        private GameObject _root;
        private Canvas _canvas;
        private TMP_FontAsset _font;

        private RectTransform _gridRoot, _detailWindow, _blocksRoot;
        private Image _frameImg, _detailImg, _resultImg;
        private TextMeshProUGUI _pageText, _countText, _detailTitle, _hoverText, _recipePageText;
        private TextMeshProUGUI _modeSrc, _modeUse;
        private TMP_InputField _search;
        private readonly List<Image> _cells = new List<Image>();

        private int _page, _mode;
        private float _recipeScroll;
        private string _selected, _query = "";
        private bool _followInventory = true, _openedByInventory;
        private bool _userClosed;
        private GameObject _toggleBtn;
        private bool _prevCursorVisible;
        private CursorLockMode _prevLock;
        private float _nextPoll;

        private readonly List<Entry> _all = new List<Entry>();
        private readonly List<Entry> _view = new List<Entry>();
        private readonly Dictionary<string, List<Recipe>> _produced = new Dictionary<string, List<Recipe>>();
        private readonly Dictionary<string, List<Recipe>> _used = new Dictionary<string, List<Recipe>>();
        private int _cachedCount = -1;

        private ConfigEntry<float> _cfgOpacity;
        private readonly List<KeyValuePair<Image, float>> _bgImages = new List<KeyValuePair<Image, float>>();

        private static readonly Color Slot = new Color(0.133f, 0.133f, 0.165f, 1f);   // #22222A
        private static readonly Color SlotSel = new Color(0.267f, 0.427f, 0.702f, 1f);  // #446DB3
        private static readonly Color Accent = new Color(0.55f, 0.75f, 1f, 1f);
        private static readonly Color Dim = new Color(0.78f, 0.82f, 0.88f, 0.78f);

        private class Entry
        {
            public string id;
            public string name;
            public Sprite sprite;
            public Color color = Color.white;
            public bool resolved;
        }

        private static readonly Dictionary<string, string> QualityZh = new Dictionary<string, string>
        {
            { "blood", "血液" }, { "casualtiescraft_crafting", "工艺" },
            { "casualtiescraft_precisioncrafting", "精密工艺" }, { "condiment", "调味料" },
            { "disinfectant", "消毒剂" }, { "dressing", "敷料" }, { "engineering", "工程" },
            { "fat", "脂肪" }, { "firestarter", "引火物" }, { "flammable", "易燃物" },
            { "flour", "面粉" }, { "modification", "改造" }, { "nails", "钉子" },
            { "opiate", "阿片类" }, { "rippable", "可撕扯" }, { "water", "水" },
            { "cutting", "切割" }, { "hammering", "锤打" }, { "heatsource", "热源" },
            { "produce", "果蔬" }, { "meat", "肉类" }, { "foliage", "枝叶" },
            { "cloth", "布料" }, { "plastic", "塑料" }, { "metal", "金属" },
            { "wood", "木材" }, { "electronics", "电子" }, { "liquid", "液体" },
            { "glass", "玻璃" }, { "rubber", "橡胶" }, { "ceramic", "陶瓷" },
            { "chemical", "化学品" }, { "tool", "工具" }, { "container", "容器" },
            { "medicine", "药品" }, { "bandage", "绷带" }, { "sewing", "缝纫" },
        };

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            _cfgOpacity = Config.Bind("界面", "Opacity", 0.25f, "背景不透明度（0~1），默认 0.25；文字不受影响");
        }

        private void Update()
        {
            // Tab 完全交还给游戏（打开背包），本模组只在背包打开时跟随显示
            if (Input.GetKeyDown(KeyCode.Tab)) { if (_root != null && _openedByInventory) Close(); return; }

            if (Input.GetKeyDown(KeyCode.F9) && !ConsoleActive())
            {
                if (_root == null) { _openedByInventory = false; _userClosed = false; Open(); }
                else Close();
                return;
            }

            if (_root == null)
            {
                if (_followInventory && Time.unscaledTime >= _nextPoll)
                {
                    _nextPoll = Time.unscaledTime + 0.15f;
                    if (!_userClosed && InventoryOpen()) { _openedByInventory = true; Open(); }
                }
                return;
            }

            if (Input.GetKeyDown(KeyCode.Escape)) { Close(); return; }
            if (_canvas == null) { Close(); return; }

            if (Input.mouseScrollDelta.y > 0.1f || Input.GetKeyDown(KeyCode.LeftArrow)) Turn(-1);
            if (Input.mouseScrollDelta.y < -0.1f || Input.GetKeyDown(KeyCode.RightArrow)) Turn(1);

            if (_openedByInventory && !InventoryOpen()) Close();
        }

        private static void EnsureEventSystem()
        {
            try
            {
                if (FindObjectOfType<EventSystem>() != null) return;
                var go = new GameObject("ItemBrowser.EventSystem");
                go.AddComponent<EventSystem>();
                go.AddComponent<StandaloneInputModule>();
            }
            catch { }
        }

        private static ConsoleScript _console;
        private static System.Reflection.FieldInfo _bindField;
        private static bool _attackSaved;
        private static KeyCode _attackKey;

        /// <summary>面板打开时把 attack 键改掉，避免点击 UI 同时触发游戏内攻击</summary>
        private static void SuppressAttack(bool on)
        {
            try
            {
                if (_bindField == null)
                {
                    var t = typeof(KeyBinds);
                    _bindField = t.GetField("cachedBinds",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                }
                var dict = _bindField?.GetValue(null) as Dictionary<string, KeyCode>;
                if (dict == null) return;

                if (on)
                {
                    if (dict.TryGetValue("attack", out var k)) { _attackKey = k; _attackSaved = true; }
                    dict["attack"] = KeyCode.None;
                }
                else if (_attackSaved)
                {
                    dict["attack"] = _attackKey;
                    _attackSaved = false;
                }
            }
            catch { }
        }

        private static bool ConsoleActive()
        {
            try
            {
                if (_console == null) _console = FindObjectOfType<ConsoleScript>();
                return _console != null && _console.active;
            }
            catch { return false; }
        }

        private static bool InventoryOpen()
        {
            try
            {
                var cam = PlayerCamera.main;
                if (cam == null || !cam.radialOpen) return false;
                // 商人交易/容器界面也会把 radialOpen 设为 true，这里排除
                if (cam.tradeMenu != null && cam.tradeMenu.activeSelf) return false;
                if (cam.containerMenu != null && cam.containerMenu.activeSelf) return false;
                return true;
            }
            catch { return false; }
        }

        // ---------------- 开关 ----------------

        private void Open()
        {
            try
            {
                if (!BuildData()) return;
                LoadQualityTranslations();
                DumpQualities();
                BuildUi();
                ApplyQuery();
            }
            catch (Exception e) { Log.LogError("打开失败: " + e); Close(); }
        }

        private void Close()
        {
            bool wasAuto = _openedByInventory;
            if (_root != null) Destroy(_root);
            _root = null; _canvas = null;
            _gridRoot = _detailWindow = _blocksRoot = null;
            _frameImg = _detailImg = _resultImg = null;
            _pageText = _countText = _detailTitle = _hoverText = _recipePageText = null;
            _modeSrc = _modeUse = null; _search = null;
            _cells.Clear(); _view.Clear();
            _toggleBtn = null;
            _userClosed = false;
            _openedByInventory = false;
            SuppressAttack(false);

            if (!wasAuto)
            {
                Cursor.visible = _prevCursorVisible;
                Cursor.lockState = _prevLock;
            }
        }

        // ---------------- 数据 ----------------

        private bool BuildData()
        {
            int current = 0;
            try { current = Item.GlobalItems != null ? Item.GlobalItems.Count : 0; } catch { }
            if (_all.Count > 0 && current == _cachedCount) return true;

            _all.Clear(); _produced.Clear(); _used.Clear();
            var dict = Item.GlobalItems;
            if (dict == null || dict.Count == 0) return false;

            foreach (var kv in dict)
            {
                var info = kv.Value;
                if (info == null) continue;
                var e = new Entry { id = kv.Key, name = NameOf(kv.Key) };
                _all.Add(e);
            }

            // A–Z：按 id 排序（英文 id 稳定，中文名只作显示）
            _all.Sort((a, b) => string.Compare(a.id, b.id, StringComparison.OrdinalIgnoreCase));

            try
            {
                var recipes = Recipes.recipes;
                if (recipes != null)
                {
                    foreach (var r in recipes)
                    {
                        if (r?.result == null) continue;
                        if (!_produced.TryGetValue(r.result.id, out var pl)) _produced[r.result.id] = pl = new List<Recipe>();
                        pl.Add(r);
                        if (r.items == null) continue;
                        foreach (var ri in r.items)
                        {
                            if (ri == null || !ri.specific || string.IsNullOrEmpty(ri.specificId)) continue;
                            if (!_used.TryGetValue(ri.specificId, out var ul)) _used[ri.specificId] = ul = new List<Recipe>();
                            if (!ul.Contains(r)) ul.Add(r);
                        }
                    }
                }
            }
            catch (Exception e) { Log.LogWarning("配方索引失败: " + e.Message); }

            _cachedCount = current;
            return _all.Count > 0;
        }

        private void ApplyQuery()
        {
            _view.Clear();
            if (string.IsNullOrEmpty(_query)) _view.AddRange(_all);
            else
            {
                foreach (var e in _all)
                {
                    if (e.id.IndexOf(_query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        (e.name != null && e.name.IndexOf(_query, StringComparison.OrdinalIgnoreCase) >= 0))
                        _view.Add(e);
                }
            }
            _page = 0;
            RenderPage();
        }

        private static string QualityFile =>
            System.IO.Path.Combine(Paths.PluginPath, "ItemBrowser", "qualities_zh.txt");

        /// <summary>读取外挂翻译表（每行 id=中文），不用重新编译即可汉化模组性质</summary>
        private void LoadQualityTranslations()
        {
            try
            {
                if (!System.IO.File.Exists(QualityFile)) return;
                foreach (var line in System.IO.File.ReadAllLines(QualityFile))
                {
                    var t = line.Trim();
                    if (t.Length == 0 || t.StartsWith("#")) continue;
                    int eq = t.IndexOf('=');
                    if (eq <= 0) continue;
                    string id = t.Substring(0, eq).Trim();
                    string zh = t.Substring(eq + 1).Trim();
                    if (id.Length > 0 && zh.Length > 0) QualityZh[id] = zh;
                }
            }
            catch (Exception e) { Log.LogWarning("读取性质翻译失败: " + e.Message); }
        }

        private static bool _qualitiesDumped;

        /// <summary>把所有"性质"需求整理成表：日志一份、文件一份，方便后续汉化</summary>
        private void DumpQualities()
        {
            if (_qualitiesDumped) return;
            _qualitiesDumped = true;

            try
            {
                var counts = new Dictionary<string, int>();
                var samples = new Dictionary<string, List<string>>();

                var recipes = Recipes.recipes;
                if (recipes != null)
                {
                    foreach (var r in recipes)
                    {
                        if (r?.items == null) continue;
                        foreach (var ri in r.items)
                        {
                            if (ri == null) continue;
                            string q = ri.specific ? null : (ri.quality != null ? ri.quality.id : null);
                            if (string.IsNullOrEmpty(q)) continue;

                            counts.TryGetValue(q, out int c);
                            counts[q] = c + 1;

                            if (!samples.TryGetValue(q, out var list)) samples[q] = list = new List<string>();
                            if (list.Count < 3 && r.result != null) list.Add(r.result.id);
                        }
                    }
                }

                var sb = new System.Text.StringBuilder();
                sb.AppendLine("# 配方中出现的「性质」ID 表（自动生成）");
                sb.AppendLine("# 格式: 性质ID | 中文(如有) | 使用次数 | 示例产物");
                sb.AppendLine();

                var keys = new List<string>(counts.Keys);
                keys.Sort(StringComparer.OrdinalIgnoreCase);

                Log.LogInfo("===== 性质 ID 表（" + keys.Count + " 种）=====");
                foreach (var k in keys)
                {
                    QualityZh.TryGetValue(k, out var zh);
                    string sample = samples.TryGetValue(k, out var l) ? string.Join(", ", l) : "";
                    string line = k + " | " + (zh ?? "?") + " | " + counts[k] + " | " + sample;
                    sb.AppendLine(line);
                    Log.LogInfo("性质: " + line);
                }
                Log.LogInfo("===== 性质 ID 表结束 =====");

                // 未汉化物品（名称里没有中文字符）
                sb.AppendLine();
                sb.AppendLine("# 名称仍是英文的物品（可直接照此翻译）");
                sb.AppendLine("# 格式: 物品ID | 当前名称");
                sb.AppendLine();

                int en = 0;
                foreach (var e in _all)
                {
                    if (string.IsNullOrEmpty(e.name)) continue;
                    bool hasCjk = false, hasAscii = false;
                    foreach (char ch in e.name)
                    {
                        if (ch >= 0x4E00 && ch <= 0x9FFF) hasCjk = true;
                        else if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z')) hasAscii = true;
                    }
                    if (hasAscii && !hasCjk)
                    {
                        sb.AppendLine(e.id + " | " + e.name);
                        en++;
                    }
                }
                Log.LogInfo("名称仍为英文的物品: " + en + " 个（见 quality_ids.txt）");

                try
                {
                    string dir = System.IO.Path.Combine(Paths.PluginPath, "ItemBrowser");
                    System.IO.Directory.CreateDirectory(dir);
                    System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "quality_ids.txt"),
                        sb.ToString(), System.Text.Encoding.UTF8);
                    Log.LogInfo("性质表已写入 " + System.IO.Path.Combine(dir, "quality_ids.txt"));

                    // 生成/补全可直接编辑的翻译模板
                    if (!System.IO.File.Exists(QualityFile))
                    {
                        var tpl = new System.Text.StringBuilder();
                        tpl.AppendLine("# 性质 ID 汉化表：每行 id=中文，填好后重启游戏生效");
                        tpl.AppendLine("# 未填写的会在界面显示原始 id");
                        tpl.AppendLine();
                        foreach (var k in keys)
                        {
                            QualityZh.TryGetValue(k, out var zh);
                            bool known = !string.IsNullOrEmpty(zh) && zh != "?";
                            tpl.AppendLine(k + "=" + (known ? zh : ""));
                        }
                        System.IO.File.WriteAllText(QualityFile, tpl.ToString(), System.Text.Encoding.UTF8);
                        Log.LogInfo("已生成性质翻译模板: " + QualityFile);
                    }
                }
                catch (Exception e) { Log.LogWarning("写性质表失败: " + e.Message); }
            }
            catch (Exception e) { Log.LogWarning("性质统计失败: " + e.Message); }
        }

        private void EnsureSprite(Entry e)
        {
            if (e == null || e.resolved) return;
            e.resolved = true;
            ItemInfo info = null;
            try { Item.GlobalItems.TryGetValue(e.id, out info); } catch { }
            ResolveSprite(e, info);
        }

        private void ResolveSprite(Entry e, ItemInfo info)
        {
            try
            {
                var droplet = Resources.Load<Sprite>("Sprites/droplet");

                // ① 注册图标，但如果它只是"水滴"占位，就让位给真实预制体
                var cu = CuIcon(e.id);
                if (cu != null && cu != droplet) { e.sprite = cu; return; }

                // ② 预制体（输液袋这类容器靠这里拿到袋子图标）
                var prefab = Resources.Load<GameObject>(e.id);
                if (prefab != null)
                {
                    var sr = prefab.GetComponentInChildren<SpriteRenderer>(true);
                    if (sr != null && sr.sprite != null && sr.sprite != droplet) { e.sprite = sr.sprite; return; }
                }

                // ③ 真正的液体
                if (Liquids.Registry != null && Liquids.Registry.TryGetValue(e.id, out var lt) && lt != null)
                {
                    e.sprite = droplet;
                    e.color = lt.color;
                    return;
                }

                // ④ 兜底：注册图标即使是水滴也用
                if (cu != null) { e.sprite = cu; return; }

                if (_produced.TryGetValue(e.id, out var list) && list.Count > 0)
                {
                    foreach (var r in list)
                    {
                        var sp = r.resultSprite;
                        if (sp.Item1 != null) { e.sprite = sp.Item1; e.color = sp.Item2; break; }
                    }
                }
            }
            catch { }
        }

        private static Type _registryType;
        private static System.Reflection.MethodInfo _tryInfo, _getIcon;

        private static void ResolveRegistry()
        {
            if (_tryInfo != null) return;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    foreach (var t in asm.GetTypes())
                        if (t != null && t.Name == "ItemRegistry" && t.Namespace != null && t.Namespace.StartsWith("CUCoreLib"))
                        { _registryType = t; break; }
                }
                catch { }
                if (_registryType != null) break;
            }
            if (_registryType == null) return;

            foreach (var m in _registryType.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
            {
                if (m.Name != "TryGetCustomInfo") continue;
                var ps = m.GetParameters();
                if (ps.Length == 2 && ps[0].ParameterType == typeof(string)) { _tryInfo = m; break; }
            }
            if (_tryInfo != null)
            {
                var infoType = _tryInfo.GetParameters()[1].ParameterType.GetElementType();
                _getIcon = _registryType.GetMethod("GetIcon",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static, null, new[] { infoType }, null);
            }
        }

        private static Sprite CuIcon(string id)
        {
            try
            {
                ResolveRegistry();
                if (_tryInfo == null || _getIcon == null) return null;
                var args = new object[] { id, null };
                if (!(bool)_tryInfo.Invoke(null, args) || args[1] == null) return null;
                return _getIcon.Invoke(null, new[] { args[1] }) as Sprite;
            }
            catch { return null; }
        }

        private static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return Regex.Replace(s, "<[^>]+>", "").Trim();
        }

        // ---------------- 主界面 ----------------

        private void BuildUi()
        {
            _font = FindFont();
            _prevCursorVisible = Cursor.visible;
            _prevLock = Cursor.lockState;
            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;

            _root = new GameObject("ItemBrowser");
            _canvas = _root.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 32000;
            var scaler = _root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            _root.AddComponent<GraphicRaycaster>();
            EnsureEventSystem();
            SuppressAttack(true);

            _frameImg = NewBg("Frame", _root.transform);
            var fr = _frameImg.rectTransform;
            fr.anchorMin = fr.anchorMax = new Vector2(0, 0.5f);
            fr.pivot = new Vector2(0, 0.5f);
            fr.anchoredPosition = Vector2.zero;
            fr.sizeDelta = new Vector2(310, 640);

            var title = NewText("Title", fr, "物品", 17, TextAlignmentOptions.Left, Color.white);
            Place(title.rectTransform, new Vector2(0, 1), new Vector2(1, 1), 10, -32, -70, -4);

            // 关闭：收起整个面板，左侧留一个展开按钮
            var closeBtn = NewBg("CloseGrid", fr, 1.0f);
            var cbr = closeBtn.rectTransform;
            cbr.anchorMin = cbr.anchorMax = new Vector2(0, 1);
            cbr.pivot = new Vector2(0, 1);
            cbr.anchoredPosition = new Vector2(276, -6);
            cbr.sizeDelta = new Vector2(24, 24);
            var cbt = NewText("X", closeBtn.transform, "×", 15, TextAlignmentOptions.Center, Color.white);
            Stretch(cbt.rectTransform, 0, 0, 0, 0);
            var cbtn = closeBtn.gameObject.AddComponent<Button>();
            cbtn.targetGraphic = closeBtn;
            cbtn.onClick.AddListener(CollapsePanel);

            // 透明度
            SmallBtn(fr, "透明-", new Vector2(1, 1), new Vector2(-64, -30), 34, 22, () => ChangeOpacity(-0.1f));
            SmallBtn(fr, "透明+", new Vector2(1, 1), new Vector2(-32, -30), 32, 22, () => ChangeOpacity(0.1f));

            _pageText = NewText("Page", fr, "", 14, TextAlignmentOptions.Center, Accent);
            Place(_pageText.rectTransform, new Vector2(0, 1), new Vector2(0, 1), 40, -60, 262, -32);
            SmallBtn(fr, "‹", new Vector2(0, 1), new Vector2(8, -60), 26, 24, () => Turn(-1));
            SmallBtn(fr, "›", new Vector2(0, 1), new Vector2(268, -60), 26, 24, () => Turn(1));

            var grid = new GameObject("Grid", typeof(RectTransform));
            grid.transform.SetParent(fr, false);
            _gridRoot = grid.GetComponent<RectTransform>();
            _gridRoot.anchorMin = _gridRoot.anchorMax = new Vector2(0, 1);
            _gridRoot.pivot = new Vector2(0, 1);
            _gridRoot.anchoredPosition = new Vector2(12, -68);
            _gridRoot.sizeDelta = new Vector2(Cols * Cell + (Cols - 1) * 4, Rows * Cell + (Rows - 1) * 4);

            for (int i = 0; i < PerPage; i++)
            {
                int col = i % Cols, row = i / Cols;
                var slot = NewBg("C" + i, _gridRoot, 0.6f, new Color(0.133f, 0.133f, 0.165f, 1f));
                var rt = slot.rectTransform;
                rt.anchorMin = rt.anchorMax = new Vector2(0, 1);
                rt.pivot = new Vector2(0, 1);
                rt.anchoredPosition = new Vector2(col * (Cell + 4), -row * (Cell + 4));
                rt.sizeDelta = new Vector2(Cell, Cell);

                var iconGo = new GameObject("I", typeof(RectTransform), typeof(Image));
                iconGo.transform.SetParent(slot.transform, false);
                var icon = iconGo.GetComponent<Image>();
                icon.preserveAspect = true; icon.raycastTarget = false;
                Stretch(iconGo.GetComponent<RectTransform>(), 6, 6, -6, -6);

                var btn = slot.gameObject.AddComponent<Button>();
                btn.targetGraphic = slot;
                int idx = i;
                btn.onClick.AddListener(() => ClickCell(idx));
                _cells.Add(slot);
            }

            _countText = NewText("Count", fr, "", 11, TextAlignmentOptions.Left, Dim);
            Place(_countText.rectTransform, new Vector2(0, 0), new Vector2(1, 0), 12, 34, -12, 52);

            BuildSearch(fr);
        }

        private void BuildSearch(Transform parent)
        {
            var bg = NewBg("Search", parent, 1.0f);
            var rt = bg.rectTransform;
            rt.anchorMin = new Vector2(0, 0);
            rt.anchorMax = new Vector2(1, 0);
            rt.offsetMin = new Vector2(10, 6);
            rt.offsetMax = new Vector2(-10, 32);

            var placeholder = NewText("PH", bg.transform, "搜索…", 12, TextAlignmentOptions.Left, Dim);
            Stretch(placeholder.rectTransform, 8, 0, -8, 0);

            var textGo = new GameObject("Text", typeof(RectTransform));
            textGo.transform.SetParent(bg.transform, false);
            var text = textGo.AddComponent<TextMeshProUGUI>();
            if (_font != null) text.font = _font;
            text.fontSize = 12;
            text.color = Color.white;
            text.enableWordWrapping = false;
            Stretch(text.rectTransform, 8, 0, -8, 0);

            _search = bg.gameObject.AddComponent<TMP_InputField>();
            _search.textViewport = bg.rectTransform;
            _search.textComponent = text;
            _search.placeholder = placeholder;
            _search.fontAsset = _font;
            _search.lineType = TMP_InputField.LineType.SingleLine;
            _search.characterLimit = 40;
            _search.caretWidth = 2;
            _search.customCaretColor = true;
            _search.caretColor = Color.white;
            _search.selectionColor = new Color(0.4f, 0.6f, 1f, 0.4f);
            _search.onValueChanged.AddListener(v => { _query = v; ApplyQuery(); });

            // 聚焦时变色，点击是否生效一目了然
            _search.onSelect.AddListener(_ =>
            {
                var c = bg.color; c = new Color(0.20f, 0.26f, 0.36f, Mathf.Max(0.5f, _cfgOpacity.Value * 2.2f)); bg.color = c;
                placeholder.color = new Color(0.75f, 0.82f, 0.95f, 1f);
            });
            _search.onDeselect.AddListener(_ =>
            {
                var c = bg.color; c = new Color(0.07f, 0.08f, 0.10f, _cfgOpacity.Value * 2.0f); bg.color = c;
                placeholder.color = Dim;
            });
            _search.onEndEdit.AddListener(v =>
            {
                // 回车后保持过滤结果，光标交回去
            });
        }

        private void ChangeOpacity(float delta)
        {
            float v = Mathf.Clamp(_cfgOpacity.Value + delta, 0.05f, 0.95f);
            _cfgOpacity.Value = v;
            SetOpacity(v);
        }

        private void SetOpacity(float a)
        {
            foreach (var kv in _bgImages)
            {
                var img = kv.Key;
                if (img == null) continue;
                var c = img.color;
                c.a = Mathf.Clamp(a * kv.Value, 0.02f, 1f);
                img.color = c;
            }
            _lastOpacity = a;
            Highlight();
        }

        private float _lastOpacity = 0.25f;

        private void RenderPage()
        {
            int total = Mathf.Max(1, Mathf.CeilToInt(_view.Count / (float)PerPage));
            _page = Mathf.Clamp(_page, 0, total - 1);

            for (int i = 0; i < _cells.Count; i++)
            {
                int idx = _page * PerPage + i;
                var slot = _cells[i];
                var icon = slot.transform.GetChild(0).GetComponent<Image>();
                if (idx < _view.Count)
                {
                    var e = _view[idx];
                    EnsureSprite(e);
                    slot.gameObject.SetActive(true);
                    icon.sprite = e.sprite; icon.color = e.color; icon.enabled = e.sprite != null;
                }
                else slot.gameObject.SetActive(false);
            }

            if (_pageText != null) _pageText.text = (_page + 1) + " / " + total;
            if (_countText != null) _countText.text = _view.Count + " / " + _all.Count + " 项";
            Highlight();
        }

        private void Turn(int dir)
        {
            int total = Mathf.Max(1, Mathf.CeilToInt(_view.Count / (float)PerPage));
            _page = (_page + dir + total) % total;
            RenderPage();
        }

        private void ClickCell(int cellIndex)
        {
            int idx = _page * PerPage + cellIndex;
            if (idx >= _view.Count) return;
            Select(_view[idx].id);
        }

        private void Highlight()
        {
            for (int i = 0; i < _cells.Count; i++)
            {
                int idx = _page * PerPage + i;
                bool sel = idx < _view.Count && _view[idx].id == _selected;
                var baseColor = sel ? SlotSel : Slot;
                baseColor.a = Mathf.Clamp(_lastOpacity * (sel ? 1.0f : 0.6f), 0.02f, 1f);
                _cells[i].color = baseColor;
            }
        }

        // ---------------- 配方窗口 ----------------

        private void Select(string id)
        {
            var e = _all.Find(x => x.id == id);
            if (e == null) return;

            _selected = id;
            if (_frameImg != null && !_frameImg.gameObject.activeSelf) ExpandPanel();
            EnsureSprite(e);
            EnsureDetail();
            _detailTitle.text = e.name;
            _resultImg.sprite = e.sprite;
            _resultImg.color = e.color;
            _resultImg.enabled = e.sprite != null;
            if (_hoverText != null) _hoverText.text = "";
            ShowRecipes();
            Highlight();
        }

        private void EnsureDetail()
        {
            if (_detailWindow != null) return;

            _detailImg = NewBg("Detail", _root.transform);
            _detailWindow = _detailImg.rectTransform;
            _detailWindow.anchorMin = _detailWindow.anchorMax = new Vector2(0, 0.5f);
            _detailWindow.pivot = new Vector2(0, 0.5f);
            _detailWindow.anchoredPosition = new Vector2(314, 0);
            _detailWindow.sizeDelta = new Vector2(260, 470);

            var big = new GameObject("Big", typeof(RectTransform), typeof(Image));
            big.transform.SetParent(_detailWindow, false);
            _resultImg = big.GetComponent<Image>();
            _resultImg.preserveAspect = true; _resultImg.raycastTarget = false;
            var brt = big.GetComponent<RectTransform>();
            brt.anchorMin = brt.anchorMax = new Vector2(0, 1);
            brt.pivot = new Vector2(0, 1);
            brt.anchoredPosition = new Vector2(10, -8);
            brt.sizeDelta = new Vector2(34, 34);

            _detailTitle = NewText("T", _detailWindow, "", 15, TextAlignmentOptions.TopLeft, Accent);
            Place(_detailTitle.rectTransform, new Vector2(0, 1), new Vector2(1, 1), 50, -38, -8, -6);

            var close = NewBg("Close", _detailWindow, 1.0f);
            var crt = close.rectTransform;
            crt.anchorMin = crt.anchorMax = new Vector2(1, 1);
            crt.pivot = new Vector2(1, 1);
            crt.anchoredPosition = new Vector2(-8, -6);
            crt.sizeDelta = new Vector2(22, 22);
            var ct = NewText("X", close.transform, "×", 15, TextAlignmentOptions.Center, Color.white);
            Stretch(ct.rectTransform, 0, 0, 0, 0);
            var cbtn = close.gameObject.AddComponent<Button>();
            cbtn.targetGraphic = close;
            cbtn.onClick.AddListener(CloseDetail);

            _modeSrc = MakeTab(_detailWindow, "源", 0);
            _modeUse = MakeTab(_detailWindow, "用", 1);

            var blocks = new GameObject("Blocks", typeof(RectTransform));
            blocks.transform.SetParent(_detailWindow, false);
            _blocksRoot = blocks.GetComponent<RectTransform>();
            _blocksRoot.anchorMin = new Vector2(0, 1);
            _blocksRoot.anchorMax = new Vector2(1, 1);
            _blocksRoot.pivot = new Vector2(0.5f, 1f);
            _blocksRoot.anchoredPosition = new Vector2(0, -70);
            _blocksRoot.sizeDelta = new Vector2(0, 350);

            _recipePageText = NewText("RP", _detailWindow, "", 11, TextAlignmentOptions.Center, Dim);
            Place(_recipePageText.rectTransform, new Vector2(0, 0), new Vector2(1, 0), 40, 20, -40, 38);
            SmallBtn(_detailWindow, "‹", new Vector2(0, 0), new Vector2(10, 20), 26, 20, () => ScrollRecipes(-1));
            SmallBtn(_detailWindow, "›", new Vector2(1, 0), new Vector2(-36, 20), 26, 20, () => ScrollRecipes(1));

            _hoverText = NewText("H", _detailWindow, "", 11, TextAlignmentOptions.Left, Dim);
            Place(_hoverText.rectTransform, new Vector2(0, 0), new Vector2(1, 0), 10, 4, -10, 20);

            SetOpacity(_cfgOpacity.Value);
        }

        /// <summary>收起面板：关掉配方窗口，只留左侧展开按钮</summary>
        private void CollapsePanel()
        {
            CloseDetail();
            if (_frameImg != null) _frameImg.gameObject.SetActive(false);
            _userClosed = true;
            ShowToggleButton();
        }

        private void ShowToggleButton()
        {
            if (_toggleBtn != null || _root == null) return;

            // 收起条：高度为物品表的 4/5，颜色更深一些
            var bg = NewBg("Toggle", _root.transform, 1.8f, new Color(0.133f, 0.133f, 0.165f, 1f));
            _toggleBtn = bg.gameObject;
            var rt = bg.rectTransform;
            rt.anchorMin = rt.anchorMax = new Vector2(0, 0.5f);
            rt.pivot = new Vector2(0, 0.5f);
            rt.anchoredPosition = new Vector2(6, 0);
            rt.sizeDelta = new Vector2(30, 620f * 0.8f);

            var t = NewText("T", rt, "›", 20, TextAlignmentOptions.Center, Color.white);
            Stretch(t.rectTransform, 0, 0, 0, 0);

            var btn = bg.gameObject.AddComponent<Button>();
            btn.targetGraphic = bg;
            btn.onClick.AddListener(ExpandPanel);
        }

        private void ExpandPanel()
        {
            if (_toggleBtn != null) Destroy(_toggleBtn);
            _toggleBtn = null;
            if (_frameImg != null) _frameImg.gameObject.SetActive(true);
            _userClosed = false;
        }

        private void CloseDetail()
        {
            if (_detailWindow != null) Destroy(_detailWindow.gameObject);
            _detailWindow = null; _blocksRoot = null; _resultImg = null;
            _detailTitle = _hoverText = _recipePageText = _modeSrc = _modeUse = null;
            _detailImg = null; _selected = null;
            Highlight();
        }

        private TextMeshProUGUI MakeTab(Transform parent, string label, int mode)
        {
            var bg = NewBg("Tab" + mode, parent, 1.0f);
            var rt = bg.rectTransform;
            rt.anchorMin = rt.anchorMax = new Vector2(0, 1);
            rt.pivot = new Vector2(0, 1);
            rt.anchoredPosition = new Vector2(10 + mode * 56, -42);
            rt.sizeDelta = new Vector2(50, 22);

            var t = NewText("T", bg.transform, label, 12, TextAlignmentOptions.Center, mode == 0 ? Accent : Dim);
            Stretch(t.rectTransform, 0, 0, 0, 0);

            var btn = bg.gameObject.AddComponent<Button>();
            btn.targetGraphic = bg;
            int m = mode;
            btn.onClick.AddListener(() => { _mode = m; _recipeScroll = 0; ShowRecipes(); });
            return t;
        }

        private void ScrollRecipes(int dir)
        {
            _recipeScroll = Mathf.Max(0, _recipeScroll + dir);
            ShowRecipes();
        }

        private void ShowRecipes()
        {
            if (_blocksRoot == null) return;

            for (int i = _blocksRoot.childCount - 1; i >= 0; i--)
                Destroy(_blocksRoot.GetChild(i).gameObject);

            if (_modeSrc != null) _modeSrc.color = _mode == 0 ? Accent : Dim;
            if (_modeUse != null) _modeUse.color = _mode == 1 ? Accent : Dim;

            List<Recipe> raw;
            if (_mode == 0) _produced.TryGetValue(_selected, out raw);
            else _used.TryGetValue(_selected, out raw);

            // 过滤：智力需求 >= 30 的配方不显示
            List<Recipe> list = null;
            if (raw != null)
            {
                list = new List<Recipe>();
                foreach (var rr in raw) if (rr != null && rr.INT < 30) list.Add(rr);
            }

            if (list == null || list.Count == 0)
            {
                var t = NewText("Empty", _blocksRoot, _mode == 0 ? "没有配方能产出它" : "没有配方用到它",
                    12, TextAlignmentOptions.Center, new Color(0.80f, 0.84f, 0.90f, 1f));
                t.enableWordWrapping = true;
                Stretch(t.rectTransform, 8, -40, -8, -8);
                if (_recipePageText != null) _recipePageText.text = "";
                return;
            }

            // 逐个堆叠，高度由内容决定；超出 340 就翻页
            float y = 0f;
            int first = Mathf.Clamp(Mathf.FloorToInt(_recipeScroll), 0, Mathf.Max(0, list.Count - 1));
            int drawn = 0;

            for (int i = first; i < list.Count; i++)
            {
                float h = BlockHeight(list[i]);
                if (y - h < -344f) break;
                BuildBlock(list[i], y);
                y -= h + 6f;
                drawn++;
            }

            if (_recipePageText != null)
                _recipePageText.text = (first + 1) + " / " + list.Count;
        }

        private float BlockHeight(Recipe r)
        {
            int mats = 0;
            if (r.items != null) foreach (var ri in r.items) if (ri != null) mats++;
            int rows = Mathf.Max(1, Mathf.CeilToInt(mats / (float)MatsPerRow));

            // 顶部：源 = 智力行；用 = 产物 + 智力（同一行）
            float top = _mode == 1 ? ResultSlot + 8f : 20f;
            return 8 + top + 6 + rows * (SlotSize + SlotGap);
        }

        private void BuildBlock(Recipe r, float y)
        {
            const float w = 240f;
            float h = BlockHeight(r);

            var bg = new GameObject("Block", typeof(RectTransform));
            bg.transform.SetParent(_blocksRoot, false);
            var rt = bg.GetComponent<RectTransform>();
            rt.anchorMin = rt.anchorMax = new Vector2(0, 1);
            rt.pivot = new Vector2(0, 1);
            rt.anchoredPosition = new Vector2(10, y);
            rt.sizeDelta = new Vector2(w, h);

            float cursor = -6f;
            string intText = "智力 " + r.INT;

            if (_mode == 1)
            {
                // 产物大格，智力显示在格子右侧
                BuildSlot(bg.transform, 8, cursor, r.result.id, null, r.result.amount, ResultSlot);

                var it = NewText("INT", bg.transform, intText, 12, TextAlignmentOptions.MidlineLeft, Accent);
                Place(it.rectTransform, new Vector2(0, 1), new Vector2(0, 1),
                    8 + ResultSlot + 8, cursor - ResultSlot, 8 + ResultSlot + 150, cursor);

                cursor -= ResultSlot + 6f;
            }
            else
            {
                // 源：智力行在分割线上方
                var it = NewText("INT", bg.transform, intText, 12, TextAlignmentOptions.MidlineLeft, Accent);
                Place(it.rectTransform, new Vector2(0, 1), new Vector2(1, 1), 8, cursor - 18, -8, cursor);
                cursor -= 20f;
            }

            var line = NewImage("Line", bg.transform, new Color(1f, 1f, 1f, 0.18f));
            var lr = line.rectTransform;
            lr.anchorMin = new Vector2(0, 1); lr.anchorMax = new Vector2(1, 1);
            lr.pivot = new Vector2(0.5f, 1f);
            lr.anchoredPosition = new Vector2(0, cursor);
            lr.sizeDelta = new Vector2(-16, 1);
            cursor -= 6f;

            // 材料
            int i2 = 0;
            if (r.items != null)
            {
                foreach (var ri in r.items)
                {
                    if (ri == null) continue;
                    int col = i2 % MatsPerRow, row = i2 / MatsPerRow;
                    string itemId = (ri.specific && !string.IsNullOrEmpty(ri.specificId)) ? ri.specificId : null;
                    string quality = itemId == null ? QualityName(ri) : null;
                    BuildSlot(bg.transform, 6 + col * (SlotSize + SlotGap), cursor - row * (SlotSize + SlotGap),
                        itemId, quality, 0, SlotSize);
                    i2++;
                }
            }
        }

        private static string QualityName(RecipeItem ri)
        {
            string qid = ri.quality != null ? ri.quality.id : "any";
            if (QualityZh.TryGetValue(qid, out var zh) && !string.IsNullOrEmpty(zh)) return zh;
            return qid;
        }

        private void BuildSlot(Transform parent, float x, float y, string itemId, string fallbackText, int amount, float size)
        {
            var slot = NewBg("S", parent, 0.6f, new Color(0.133f, 0.133f, 0.165f, 1f));
            var outline = slot.gameObject.AddComponent<Outline>();
            outline.effectColor = new Color(1f, 1f, 1f, 0.35f);
            outline.effectDistance = new Vector2(1, -1);

            var rt = slot.rectTransform;
            rt.anchorMin = rt.anchorMax = new Vector2(0, 1);
            rt.pivot = new Vector2(0, 1);
            rt.anchoredPosition = new Vector2(x, y);
            rt.sizeDelta = new Vector2(size, size);

            if (itemId != null)
            {
                var sp = GetIcon(itemId, out var col);
                var go = new GameObject("I", typeof(RectTransform), typeof(Image));
                go.transform.SetParent(slot.transform, false);
                var im = go.GetComponent<Image>();
                im.sprite = sp; im.color = col; im.preserveAspect = true; im.raycastTarget = false;
                im.enabled = sp != null;
                Stretch(go.GetComponent<RectTransform>(), 4, 4, -4, -4);

                if (amount > 1)
                {
                    var a = NewText("N", slot.transform, "×" + amount, 9, TextAlignmentOptions.BottomRight, Color.white);
                    Stretch(a.rectTransform, 1, 0, -2, -1);
                }
            }
            else
            {
                var t = NewText("Q", slot.transform, fallbackText ?? "任意", 9, TextAlignmentOptions.Center, Dim);
                t.enableWordWrapping = true;
                Stretch(t.rectTransform, 1, 1, -1, -1);
            }

            var trig = slot.gameObject.AddComponent<EventTrigger>();
            string nm = itemId != null ? RNameOf(itemId) : (fallbackText ?? "任意");
            var enter = new EventTrigger.Entry { eventID = EventTriggerType.PointerEnter };
            enter.callback.AddListener(_ => { if (_hoverText != null) _hoverText.text = nm; });
            trig.triggers.Add(enter);
            var exit = new EventTrigger.Entry { eventID = EventTriggerType.PointerExit };
            exit.callback.AddListener(_ => { if (_hoverText != null) _hoverText.text = ""; });
            trig.triggers.Add(exit);
        }

        private Sprite GetIcon(string id, out Color color)
        {
            color = Color.white;
            var e = _all.Find(x => x.id == id);
            if (e != null) { EnsureSprite(e); color = e.color; return e.sprite; }

            var droplet = Resources.Load<Sprite>("Sprites/droplet");
            var cu = CuIcon(id);
            if (cu != null && cu != droplet) return cu;

            try
            {
                var prefab = Resources.Load<GameObject>(id);
                if (prefab != null)
                {
                    var sr = prefab.GetComponentInChildren<SpriteRenderer>(true);
                    if (sr != null && sr.sprite != null && sr.sprite != droplet) return sr.sprite;
                }

                if (Liquids.Registry != null && Liquids.Registry.TryGetValue(id, out var lt) && lt != null)
                { color = lt.color; return droplet; }
            }
            catch { }
            return cu;
        }

        /// <summary>名称解析：物品表 → 物品本地化 → 通用本地化（液体等）→ id</summary>
        internal static string NameOf(string id)
        {
            if (string.IsNullOrEmpty(id)) return "?";

            try
            {
                if (Item.GlobalItems != null && Item.GlobalItems.TryGetValue(id, out var info) && info != null)
                {
                    var n = Clean(info.fullName);
                    if (!string.IsNullOrEmpty(n) && n != id) return n;
                }
            }
            catch { }

            try
            {
                var loc = Locale.GetItem(id);
                if (!string.IsNullOrEmpty(loc) && loc != id) return Clean(loc);
            }
            catch { }

            try
            {
                if (Liquids.Registry != null && Liquids.Registry.TryGetValue(id, out var lt) && lt != null &&
                    !string.IsNullOrEmpty(lt.localeName))
                {
                    var ln = Locale.GetOther(lt.localeName);
                    if (!string.IsNullOrEmpty(ln) && ln != lt.localeName) return Clean(ln);
                }
            }
            catch { }

            try
            {
                var loc2 = Locale.GetOther(id);
                if (!string.IsNullOrEmpty(loc2) && loc2 != id) return Clean(loc2);
            }
            catch { }

            return id;
        }

        private string RNameOf(string id) => NameOf(id);

        // ---------------- 基础 ----------------

        private TMP_FontAsset FindFont()
        {
            try
            {
                var cam = PlayerCamera.main;
                if (cam != null && cam.statusText != null && cam.statusText.font != null) return cam.statusText.font;
            }
            catch { }
            var all = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
            return all != null && all.Length > 0 ? all[0] : null;
        }

        private Image NewImage(string name, Transform parent, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            img.color = color;
            return img;
        }

        /// <summary>背景类图片：透明度随设置走</summary>
        /// <summary>背景图：透明度 = 设置值 × 系数，系数越小叠得越浅</summary>
        private Image NewBg(string name, Transform parent, float mult = 1f, Color? baseColor = null)
        {
            var c = baseColor ?? new Color(0.07f, 0.08f, 0.10f, 1f);
            c.a = Mathf.Clamp(_cfgOpacity.Value * mult, 0.02f, 1f);
            var img = NewImage(name, parent, c);
            _bgImages.Add(new KeyValuePair<Image, float>(img, mult));
            return img;
        }

        private TextMeshProUGUI NewText(string name, Transform parent, string text, float size,
            TextAlignmentOptions align, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var t = go.AddComponent<TextMeshProUGUI>();
            if (_font != null) t.font = _font;
            var c = color; c.a = Mathf.Max(c.a, 0.78f);
            t.text = text; t.fontSize = size; t.alignment = align; t.color = c;
            t.raycastTarget = false; t.enableWordWrapping = false;

            var outline = go.AddComponent<Outline>();
            outline.effectColor = new Color(0f, 0f, 0f, 0.9f);
            outline.effectDistance = new Vector2(1f, -1f);
            return t;
        }

        private void SmallBtn(Transform parent, string label, Vector2 anchor, Vector2 pos,
            float w, float h, Action act)
        {
            var bg = NewBg("B" + label, parent, 1.0f);
            var rt = bg.rectTransform;
            rt.anchorMin = rt.anchorMax = anchor;
            rt.pivot = new Vector2(anchor.x, anchor.y);
            rt.anchoredPosition = pos;
            rt.sizeDelta = new Vector2(w, h);

            var t = NewText("T", bg.transform, label, 11, TextAlignmentOptions.Center, Color.white);
            Stretch(t.rectTransform, 0, 0, 0, 0);

            var btn = bg.gameObject.AddComponent<Button>();
            btn.targetGraphic = bg;
            btn.onClick.AddListener(() => act());
        }

        private static void Stretch(RectTransform rt, float l, float b, float r, float t)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(l, b);
            rt.offsetMax = new Vector2(r, t);
        }

        private static void Place(RectTransform rt, Vector2 aMin, Vector2 aMax,
            float left, float bottom, float right, float top)
        {
            rt.anchorMin = aMin;
            rt.anchorMax = aMax;
            rt.offsetMin = new Vector2(left, bottom);
            rt.offsetMax = new Vector2(right, top);
        }
    }
}
