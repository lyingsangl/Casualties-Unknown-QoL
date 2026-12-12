// MiniMapLite v1.1.1 —— 轻量小地图
//
// 相比原 WorldMap：
//   · 只在「玩家跨过一格」或「缩放变化」时重建，最快 5Hz
//   · 颜色查表 O(1)
//   · 战争迷雾只按「探索半径」记录，能看出走过的轨迹
//   · 支持鼠标拖动摆放位置
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace MiniMapLite
{
    [BepInPlugin("com.local.minimaplite", "MiniMap Lite", "1.17.2")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<KeyboardShortcut> ToggleKey;
        internal static ConfigEntry<int> SizePx;
        internal static ConfigEntry<int> ViewCells;
        internal static ConfigEntry<int> MaxCells;
        internal static ConfigEntry<int> ZoomStepCells;
        internal static ConfigEntry<float> Margin;
        internal static ConfigEntry<bool> FogOfWar;
        internal static ConfigEntry<int> ExploreRadius;
        internal static ConfigEntry<bool> ExploreFromScreen;
        internal static ConfigEntry<float> ExploreScale;
        internal static ConfigEntry<int> ExploreLevel;

        /// <summary>优先用设置菜单里的值</summary>
        internal static float ScaleNow
        {
            get
            {
                try
                {
                    if (_scaleSetting is SettingFloat sf) return sf.value;
                }
                catch { }
                return ExploreScale.Value;
            }
        }
        internal static ConfigEntry<float> Alpha;
        internal static ConfigEntry<float> HoverAlpha;
        internal static ConfigEntry<float> StillInterval;
        internal static ConfigEntry<float> MoveInterval;
        internal static ConfigEntry<bool> PlayerMarker;
        internal static ConfigEntry<KeyboardShortcut> BigMapKey;
        internal static ConfigEntry<int> BigMapCover;
        internal static ConfigEntry<int> BigMapTex;
        internal static ConfigEntry<float> BigMapRefresh;
        internal static ConfigEntry<bool> DrawPlayer;
        internal static ConfigEntry<float> PosX;
        internal static ConfigEntry<float> PosY;
        internal static BepInEx.Logging.ManualLogSource Log;

        private void Awake()
        {
            Log = Logger;


            // 存档时留档探索记录的补丁（挂在 SaveSystem.SaveGame 后置）。
            // 只定义 [HarmonyPatch] 不调用 PatchAll 是不会生效的，之前就漏了这一步。
            try
            {
                Harmony.CreateAndPatchAll(typeof(MapRenderer.SaveSnapshotOnSavePatch), null);
                Log.LogInfo("存档留档补丁已挂载");
            }
            catch (Exception e) { Log.LogWarning("存档留档补丁挂载失败: " + e.Message); }
            Enabled    = Config.Bind("General", "Enabled", true, "显示小地图（默认 N 键切换）");
            ToggleKey  = Config.Bind("General", "ToggleKey", new KeyboardShortcut(KeyCode.N), "开关热键");
            FogOfWar   = Config.Bind("General", "FogOfWar", true, "只显示探索过的地方");
            ExploreRadius = Config.Bind("General", "ExploreRadius", 9,
                "固定半径（格）——仅在 ExploreFromScreen=false 时生效");
            ExploreFromScreen = Config.Bind("General", "ExploreFromScreen", true,
                "按玩家屏幕实际可见范围点亮迷雾（推荐）");
            ExploreScale = Config.Bind("General", "ExploreScale", 1.0f,
                new ConfigDescription("点亮范围倍率：1.0 = 屏幕可见范围，0.6 更保守，1.5 更大",
                    new AcceptableValueRange<float>(0.3f, 3f)));

            SizePx     = Config.Bind("Display", "SizePixels", 190, "小地图边长（1080p 基准，自动按分辨率缩放）");
            ZoomStepCells = Config.Bind("Display", "ZoomStepCells", 35,
                "每档增加的格数；档位 = 35/70/105/140/175（默认第 2 档 = 70 格）");
            MaxCells   = Config.Bind("Display", "MaxCells", 240,
                "最大覆盖格数上限（缩到最小时生效），240 = 整张贴图 1 格 1 像素");
            Margin     = Config.Bind("Display", "Margin", 16f, "初始距右上角的边距");
            Alpha      = Config.Bind("Display", "Opacity", 0.75f, "静止时的不透明度");
            HoverAlpha = Config.Bind("Display", "HoverOpacity", 0.25f,
                "鼠标移到小地图上时的不透明度（便于看清下面的场景）");
            StillInterval = Config.Bind("Performance", "StationaryInterval", 1.2f,
                "站立不动时的重建间隔（秒）。越大越省，但地形变化刷新更慢。");
            MoveInterval = Config.Bind("Performance", "MovingInterval", 0.35f,
                "移动时的最小重建间隔（秒）。跨格才会真正重建。默认 0.35："
                + "单次重建约 15ms，间隔再小会明显掉帧。");
            BigMapKey = Config.Bind("大地图", "Key", new KeyboardShortcut(KeyCode.M), "打开/关闭大地图");
            BigMapCover = Config.Bind("大地图", "CoverCells", 320, "大地图覆盖的格数（单边）");
            BigMapTex = Config.Bind("大地图", "TextureSize", 320, "大地图纹理分辨率（越高越清晰也越慢）");
            BigMapRefresh = Config.Bind("大地图", "RefreshSeconds", 0.5f, "打开时重建间隔（秒）");

            PlayerMarker = Config.Bind("Display", "PlayerMarker", true,
                "在小地图中心画红点，便于确认位置对齐");
            DrawPlayer = Config.Bind("Display", "ShowPlayerMarker", true, "中心显示玩家点");

            PosX = Config.Bind("Display", "PositionX", -1f, "左上角 X（-1 = 自动贴在右上角）");
            PosY = Config.Bind("Display", "PositionY", -1f, "左上角 Y（-1 = 自动贴在右上角）");

            StartCoroutine(RegisterGameSetting());
            gameObject.AddComponent<MapRenderer>();
            Log.LogInfo("MiniMap Lite v1.1.1 已加载（N 开关 / 滚轮缩放 / 拖动移动）");
        }

        private static object _scaleSetting;

        /// <summary>把「点亮范围倍率」注册进游戏设置菜单（游戏页）</summary>
        private System.Collections.IEnumerator RegisterGameSetting()
        {
            for (int i = 0; i < 60; i++)
            {
                yield return new WaitForSecondsRealtime(1f);
                try
                {
                    var list = Settings.GetAllSettings();
                    if (list == null) continue;

                    foreach (var st in list)
                        if (st != null && st.name == "minimap_scale") { _scaleSetting = st; yield break; }

                    var sf = new SettingFloat
                    {
                        name = "minimap_scale",
                        category = Setting.SettingCategory.Game,
                        value = ExploreScale.Value,
                        min = 0.3f,
                        max = 3.0f,
                        formatValue = v => v.ToString("0.0") + " ×"
                    };
                    sf.apply = () =>
                    {
                        try { ExploreScale.Value = sf.value; } catch { }
                    };
                    list.Add(sf);
                    _scaleSetting = sf;

                    try
                    {
                        Locale.GetOther("gamesetminimap_scale");      // 触发语言加载
                        var dict2 = Locale.currentLang?.other;
                        if (dict2 != null)
                        {
                            bool en = (Locale.currentLang.name ?? "").IndexOf("english", StringComparison.OrdinalIgnoreCase) >= 0;
                            dict2["gamesetminimap_scale"] = en ? "Minimap reveal scale" : "小地图点亮范围倍率";
                        }
                    }
                    catch { }

                    // 「重置小地图数据」按钮（用开关模拟，勾一次执行一次）
                    try
                    {
                        var sb = new SettingBool
                        {
                            name = "minimap_reset",
                            category = Setting.SettingCategory.Game,
                            value = false
                        };
                        sb.apply = () =>
                        {
                            if (sb.value)
                            {
                                MapRenderer.ResetAllMapData();
                                sb.value = false;      // 执行后自动弹回
                            }
                        };
                        list.Add(sb);

                        try
                        {
                            var d = Locale.currentLang?.other;
                            if (d != null)
                            {
                                bool en = (Locale.currentLang.name ?? "").IndexOf("english", StringComparison.OrdinalIgnoreCase) >= 0;
                                d["gamesetminimap_reset"] = en ? "Reset minimap data" : "重置小地图数据";
                            }
                        }
                        catch { }
                    }
                    catch (Exception e) { Log.LogWarning("注册重置开关失败: " + e.Message); }

                    Log.LogInfo("小地图设置已注册到「游戏」页（minimap_scale / minimap_reset）");
                    yield break;
                }
                catch { }
            }
        }

        private static float _lastToggle;

        // 小地图常显：M 键负责「小地图→大地图→关闭」循环，额外的 N 键切换多余，已移除。
        private void Update()
        {
        }
    }

    internal class MapRenderer : MonoBehaviour
    {
        internal static MapRenderer Instance;

        private void Awake() { Instance = this; }
        private Type _wgType;
        private FieldInfo _fWorld, _fWidth, _fHeight;
        private MethodInfo _mToBlock, _mGetBlock;
        private Component _world;

        private Texture2D _tex;
        private Color32[] _pixels;
        private int _texSize = -1, _cellsWidth = -1, _cellPx;
        private float _sinceRebuild;
        private bool _wasMoving;

        private Vector2Int _lastPlayerBlock = new Vector2Int(int.MinValue, int.MinValue);
        private float _rebuildTimer;
        private float _zoomMul = 1f;
        private int _zoomIndex = 1;      // 默认第 2 档
        private float _lastZoomTime;

        // 显示范围 5 档：1 档最小，步长 = 1 档的 0.5 倍
        private const int ZoomLevels = 5;

        private readonly Dictionary<ushort, Color32> _colorCache = new Dictionary<ushort, Color32>();
        private readonly HashSet<long> _explored = new HashSet<long>();

        // 探索记录必须按层分开：从 1 层走到 6 层时，之前所有层的坐标会堆在同一个集合里，
        // 地图就会把旧层的探索范围画到当前层的方块上（看起来像"上一层的接过来了"）。
        private int _curLayer = int.MinValue;

        private string _mapFile;
        private bool _mapLoaded;

        // 世界静态贴图：锚定世界坐标，一次画好，之后显示只是裁剪+缩放。
        // 玩家移动/缩放都不触发重绘，只有「视野内格子变化」才更新对应像素。
        private Texture2D _worldTex;
        private Color32[] _worldPix;
        private bool _worldDirty;
        private int _worldW, _worldH;
        private Unity.Collections.NativeArray<Color32> _worldNative;   // 直接写贴图内存，避免 SetPixels32 的 4MB 分配

        // 读档后要把「已探索但这次没走过」的格子补画进世界贴图，
        // 分批处理避免一次遍历十几万格造成卡顿。
        private readonly Queue<long> _paintQueue = new Queue<long>();
        private int _painted;
        private Vector2Int _lastCenter;     // 世界贴图当前锚点
        private int _viewCover = 100;       // 小地图当前覆盖格数

        // 世界坐标 → 颜色缓存。已探索但不在当前视野的格子直接取这里，
        // 不再每次重建都回读 worldBlocks（这是卡顿的主因）。
        private Color32[] _worldColor;
        private bool[] _worldColorValid;
        private int _cacheW, _cacheH;
        private bool _mapDirty;
        private Color32[] _cellColors;
        private bool _cellValid;
        private int _worldFingerprint;
        private float _nextFlush;

        // 未探索必须是纯黑：之前用深蓝灰(26,28,36)，和已探索区域的暗色岩石几乎分不开，
        // 玩家看不出迷雾边界。
        private static readonly Color32 Unknown = new Color32(0, 0, 0, 255);

        private Vector2 _pos = new Vector2(-1f, -1f);
        private bool _dragging;

        private int _mapMode;          // 0=小地图 1=大地图 2=关闭
        private Texture2D _bigTex;
        private Color32[] _bigPix;
        private int _bigCover;          // 运行时覆盖格数（滚轮可缩放）

        // 大地图固定档位，避免连续缩放导致档位过多
        private static readonly int[] BigCoverSteps = { 128, 256, 384, 512, 768, 1024 };
        private int _bigStep = 2;       // 默认 384
        private int _bigTexSize;
        private float _bigNextBuild;
        private Vector2Int _bigCenter;
        private GUIStyle _bigStyle;
        private float _alphaNow = 0.75f;
        private float _lastBigToggle;
        private Vector2 _grabOffset;
        private Rect _rect;

        private void Start() { Instance = this; Resolve(); }

        private void Resolve()
        {
            if (_wgType != null) return;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try { types = asm.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types; }
                catch { continue; }
                if (types == null) continue;
                foreach (var t in types)
                    if (t != null && t.Name == "WorldGeneration") { _wgType = t; break; }
                if (_wgType != null) break;
            }
            if (_wgType == null) return;

            const BindingFlags S = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            const BindingFlags I = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

            _fWorld = _wgType.GetField("world", S);
            _fWidth = _wgType.GetField("width", I);
            _fHeight = _wgType.GetField("height", I);
            _mToBlock = _wgType.GetMethod("WorldToBlockPos", I, null, new[] { typeof(Vector2) }, null);
            _mGetBlock = _wgType.GetMethod("GetBlock", I, null, new[] { typeof(Vector2Int) }, null);

            if (_fWorld == null || _mGetBlock == null || _mToBlock == null)
            {
                Plugin.Log.LogError("WorldGeneration 接口不匹配，小地图不可用");
                enabled = false;
                return;
            }
            Plugin.Log.LogInfo("小地图接口就绪");
        }

        private string _lastWorldKey;

        private bool WorldChanged(Transform w)
        {
            string key = w == null ? "" : w.GetInstanceID() + "@" + w.position.ToString();
            if (key == _lastWorldKey) return false;
            _lastWorldKey = key;
            return true;
        }

        private bool EnsureWorld()
        {
            if (_world != null && _world) return true;
            _world = _fWorld?.GetValue(null) as Component;
            if (_world != null)
            {
                // 换了世界（读档/新局）→ 重新绑定地图文件
                _mapLoaded = false;
                _explored.Clear();
                _cellColors = null;
                _cellValid = false;
                _blocksArray = null;
                _worldFingerprint = 0;
            }
            return _world != null;
        }

        private Vector2Int PlayerBlock()
        {
            Vector3 pos;
            try
            {
                var go = GameObject.FindGameObjectWithTag("Player");
                if (go == null) return _lastPlayerBlock;
                pos = go.transform.position;
            }
            catch { return _lastPlayerBlock; }

            return (Vector2Int)_mToBlock.Invoke(_world, new object[] { new Vector2(pos.x, pos.y) });
        }

        private Array _blocksArray;
        private FieldInfo _fBlocks;

        /// <summary>区块数组可能因换层/换世界被替换，引用变了就重新绑定</summary>
        private void EnsureBlocks()
        {
            try
            {
                if (_world == null) return;
                if (_fBlocks == null)
                    _fBlocks = _world.GetType().GetField("worldBlocks",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

                var cur = _fBlocks?.GetValue(_world) as Array;
                if (!ReferenceEquals(cur, _blocksArray))
                {
                    _blocksArray = cur;
                    _orientationChecked = false;
                    _cellColors = null;
                    _cellValid = false;
                    _worldFingerprint = 0;
                    Plugin.Log.LogInfo("[小地图] 区块数组已重新绑定（换层或换世界）");
                }
            }
            catch { }
        }

        /// <summary>直接拿 worldBlocks 二维数组，比逐格反射快两个数量级</summary>
        private ushort GetBlockFast(int x, int y)
        {
            if (_blocksArray == null) EnsureBlocks();

            if (_blocksArray is ushort[,] arr)
            {
                try
                {
                    if (!_orientationChecked) CheckOrientation(arr);
                    if (_swapAxes)
                    {
                        if (x >= 0 && y >= 0 && x < arr.GetLength(1) && y < arr.GetLength(0))
                            return arr[y, x];
                        return 0;
                    }
                    if (x >= 0 && y >= 0 && x < arr.GetLength(0) && y < arr.GetLength(1))
                        return arr[x, y];
                }
                catch { }
                return 0;
            }

            return GetBlock(x, y);
        }

        private bool _orientationChecked;
        private bool _swapAxes;

        /// <summary>
        /// worldBlocks 可能是 [x,y] 也可能是 [y,x]。用 GetBlock 抽样对比，
        /// 选命中率更高的那个顺序，避免小地图整体转置。
        /// </summary>
        private void CheckOrientation(Array arr)
        {
            _orientationChecked = true;
            try
            {
                int w = arr.GetLength(0), h = arr.GetLength(1);
                var a = (ushort[,])arr;
                int okDirect = 0, okSwap = 0, tested = 0;

                for (int i = 0; i < 12; i++)
                {
                    int x = UnityEngine.Random.Range(0, Mathf.Max(1, w));
                    int y = UnityEngine.Random.Range(0, Mathf.Max(1, h));
                    ushort expect;
                    try { expect = GetBlock(x, y); } catch { continue; }
                    if (expect == 0) continue;      // 0 区分不出方向
                    tested++;

                    try { if (a[x, y] == expect) okDirect++; } catch { }
                    try { if (y < w && x < h && a[y, x] == expect) okSwap++; } catch { }
                }

                _swapAxes = okSwap > okDirect;
                Plugin.Log.LogInfo("[小地图] 方块表方向: " + (_swapAxes ? "[y,x]" : "[x,y]") +
                                   "（抽样 " + tested + "，命中 " + (_swapAxes ? okSwap : okDirect) + "）");
            }
            catch { }
        }

        private ushort GetBlock(int x, int y)
        {
            try { return (ushort)_mGetBlock.Invoke(_world, new object[] { new Vector2Int(x, y) }); }
            catch { return 0; }
        }

        // 与原版 GetBlockInfo 的 43 种方块一一对应（索引 = 方块 id）
        private static readonly Color32[] Palette =
        {
            new Color32(48, 50, 60, 255),      // 0  air（已探索的空气：与纯黑拉开距离，避免看成"没地形"）
            new Color32(128, 128, 138, 255),   // 1  lightrock
            new Color32(112, 106, 100, 255),   // 2  gravel
            new Color32(112, 100, 92, 255),    // 3  scrappile
            new Color32(96, 92, 82, 255),      // 4  trashpile
            new Color32(150, 150, 156, 255),   // 5  concretetile
            new Color32(120, 130, 146, 255),   // 6  steeltile
            new Color32(180, 210, 230, 170),   // 7  glass
            new Color32(62, 62, 68, 255),      // 8  rubber
            new Color32(198, 200, 210, 255),   // 9  plastic
            new Color32(170, 122, 92, 255),    // 10 heatresistantalloy
            new Color32(150, 110, 70, 255),    // 11 wood
            new Color32(214, 196, 140, 255),   // 12 sand
            new Color32(190, 166, 122, 255),   // 13 sandstone
            new Color32(92, 92, 102, 255),     // 14 infinirock
            new Color32(168, 122, 96, 255),    // 15 clay
            new Color32(110, 86, 62, 255),     // 16 soil
            new Color32(150, 130, 130, 255),   // 17 granite
            new Color32(214, 214, 220, 255),   // 18 marble
            new Color32(200, 194, 170, 255),   // 19 limestone
            new Color32(160, 92, 82, 255),     // 20 bricks
            new Color32(150, 140, 120, 255),   // 21 scaffolding
            new Color32(112, 150, 92, 255),    // 22 toxirock
            new Color32(80, 140, 72, 255),     // 23 grass
            new Color32(122, 86, 56, 255),     // 24 log
            new Color32(60, 120, 62, 255),     // 25 leaves
            new Color32(236, 240, 246, 255),   // 26 snow
            new Color32(170, 216, 240, 255),   // 27 ice
            new Color32(192, 226, 246, 255),   // 28 thinice
            new Color32(226, 232, 236, 255),   // 29 powdersnow
            new Color32(80, 86, 96, 255),      // 30 heavyrock
            new Color32(122, 92, 142, 255),    // 31 fungus
            new Color32(200, 180, 170, 255),   // 32 mushroombody
            new Color32(170, 92, 92, 255),     // 33 mushroomcap
            new Color32(190, 120, 70, 255),    // 34 copper
            new Color32(92, 96, 112, 255),     // 35 ilmenite
            new Color32(190, 82, 62, 255),     // 36 heatedrock
            new Color32(52, 46, 66, 255),      // 37 obsidian
            new Color32(92, 92, 98, 255),      // 38 gabbro
            new Color32(150, 72, 62, 255),     // 39 mantle
            new Color32(150, 52, 62, 255),     // 40 crimsongrass
            new Color32(142, 122, 92, 255),    // 41 mush
            new Color32(200, 200, 216, 255),   // 42 indestructiblealloy
        };

        // 液体色板：FluidManager.fluid 存的是类型（1~7），不是水位。
        // 游戏自带 liquidColors 在预制体上未赋值，取出来是纯白，所以用自己的。
        private static readonly Color32[] LiquidPalette =
        {
            new Color32(0, 0, 0, 0),          // 0 空
            new Color32(58, 132, 226, 255),   // 1 水
            new Color32(120, 60, 30, 255),    // 2
            new Color32(150, 200, 60, 255),   // 3
            new Color32(200, 120, 40, 255),   // 4
            new Color32(90, 160, 220, 255),   // 5
            new Color32(180, 60, 80, 255),    // 6
            new Color32(120, 90, 200, 255),   // 7
        };

        private byte[,] _fluid;
        private bool _fluidProbed;

        /// <summary>
        /// 供其他模组复用世界数据（反射访问），避免重复反射读取 2MB 的 worldBlocks。
        /// 返回的是同一个引用，调用方不要修改内容。
        /// </summary>
        internal static ushort[,] SharedBlocks
        {
            get
            {
                try
                {
                    var all = FindObjectsOfType<MapRenderer>();
                    for (int i = 0; i < all.Length; i++)
                    {
                        var r = all[i];
                        if (r == null) continue;
                        if (r._blocksArray == null) { try { r.EnsureBlocks(); } catch { } }
                        if (r._blocksArray is ushort[,] arr) return arr;
                    }
                }
                catch { }
                return null;
            }
        }

        /// <summary>同上，流体数组</summary>
        internal static byte[,] SharedFluid
        {
            get
            {
                try
                {
                    var all = FindObjectsOfType<MapRenderer>();
                    for (int i = 0; i < all.Length; i++)
                    {
                        if (all[i] != null) return all[i].FluidArray();
                    }
                }
                catch { }
                return null;
            }
        }

        private byte[,] FluidArray()
        {
            if (_fluidProbed) return _fluid;
            _fluidProbed = true;
            try
            {
                var t = AccessTools.TypeByName("FluidManager");
                if (t == null) return null;
                var mainF = t.GetField("main", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                var main = mainF?.GetValue(null);
                if (main == null) return null;
                var fF = t.GetField("fluid", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                _fluid = fF?.GetValue(main) as byte[,];
            }
            catch { }
            return _fluid;
        }

        private Color32 ColorAt(int x, int y, ushort block)
        {
            var fluid = FluidArray();
            if (fluid != null && x >= 0 && y >= 0 &&
                x < fluid.GetLength(0) && y < fluid.GetLength(1))
            {
                int t = fluid[x, y];
                if (t > 0)
                {
                    if (t < LiquidPalette.Length) return LiquidPalette[t];
                    return LiquidPalette[1];
                }
            }
            return ColorOf(block);
        }

        private Color32 ColorOf(ushort b)
        {
            if (_colorCache.TryGetValue(b, out var c)) return c;
            c = b < Palette.Length ? Palette[b] : new Color32(70, 70, 80, 255);
            _colorCache[b] = c;
            return c;
        }

        /// <summary>在中心画一个红点，便于确认地图与本人位置对齐</summary>
        private void DrawPlayerMarker()
        {
            if (!Plugin.PlayerMarker.Value || _pixels == null) return;
            int size = _texSize, cells = _cellsWidth;
            if (size <= 0 || cells <= 0) return;

            int px = size / 2 + _cellPx / 2;
            int py = size / 2 + _cellPx / 2;
            int r = Mathf.Max(1, _cellPx / 2);
            var red = new Color32(235, 60, 60, 255);

            for (int dy = -r; dy <= r; dy++)
                for (int dx = -r; dx <= r; dx++)
                {
                    int x = px + dx, y = py + dy;
                    if (x < 0 || y < 0 || x >= size || y >= size) continue;
                    if (dx * dx + dy * dy > r * r) continue;
                    _pixels[y * size + x] = red;
                }
        }

        /// <summary>驱动重建：跨格立即、格内移动跳过、静止慢刷</summary>
        private void Update()
        {
            try
            {
                if (!Plugin.Enabled.Value) return;

                // M 键三态循环（小地图 → 大地图 → 关闭）
                if (Plugin.BigMapKey.Value.IsDown() && Time.unscaledTime - _lastBigToggle > 0.25f)
                {
                    _lastBigToggle = Time.unscaledTime;
                    if (!ConsoleOpen()) CycleMapMode();
                }

                if (_wgType == null) { Resolve(); return; }
                if (!EnsureWorld()) return;

                if (!_mapLoaded)
                {
                    // 区块数组还没绑定就加载，指纹会算成 0 而被当成"另一个世界"丢弃。
                    // 这里等它就绪后再消费这一次加载机会。
                    EnsureBlocks();
                    if (_blocksArray == null) return;

                    _mapLoaded = true;
                    _curLayer = CurrentLayer();
                    CleanOrphanMaps();
                    LoadMap();
                }

                // 换层：探索记录按层隔离，否则旧层坐标会画到当前层上
                int layerNow = CurrentLayer();
                if (layerNow != _curLayer)
                {
                    _curLayer = layerNow;
                    _explored.Clear();
                    _paintQueue.Clear();
                    _painted = 0;
                    if (_worldTex != null) { Destroy(_worldTex); _worldTex = null; _worldNative = default; _worldPix = null; }
                    LoadMap();
                }

                if (_paintQueue.Count > 0) PaintQueued();

                if (_mapDirty && Time.unscaledTime >= _nextFlush) SaveMap();

                Vector2Int pb = PlayerBlock();
                if (pb == _lastPlayerBlock && _tex == null)
                {
                    // 首次进入：无论是否跨格都先画一次
                }
                if (pb.x == int.MinValue) return;

                _sinceRebuild += Time.unscaledDeltaTime;

                bool moved = pb.x != _lastPlayerBlock.x || pb.y != _lastPlayerBlock.y;
                bool moving = moved || IsMoving();

                if (moved)
                {
                    if (_sinceRebuild < Plugin.MoveInterval.Value) return;
                }
                else if (moving)
                {
                    return;                       // 同一格内移动，无需重建
                }
                else
                {
                    if (_sinceRebuild < Plugin.StillInterval.Value) return;
                }

                _lastPlayerBlock = pb;
                _sinceRebuild = 0f;
                _wasMoving = moving;

                var sw = System.Diagnostics.Stopwatch.StartNew();
                Rebuild(pb);
                sw.Stop();
                // 单次超过 15ms 就会明显掉帧，记录下来便于定位
                if (sw.ElapsedMilliseconds >= 25)
                    Plugin.Log.LogWarning("[小地图] 视野更新 " + sw.ElapsedMilliseconds + "ms（覆盖 "
                        + _viewCover + " 格）");
            }
            catch (Exception e)
            {
                if (Time.unscaledTime - _lastErr > 10f)
                {
                    _lastErr = Time.unscaledTime;
                    Plugin.Log.LogWarning("[小地图] 更新异常: " + e.Message);
                }
            }
        }

        private float _lastErr;

        private Vector3 _lastPos;
        private bool _hasPos;

        private bool IsMoving()
        {
            try
            {
                var go = GameObject.FindGameObjectWithTag("Player");
                if (go == null) return false;

                var pos = go.transform.position;
                if (!_hasPos) { _lastPos = pos; _hasPos = true; return false; }

                float d = (pos - _lastPos).sqrMagnitude;
                _lastPos = pos;
                return d > 0.0025f;
            }
            catch { return false; }
        }

        // ---------- 每存档一份地图数据 ----------

        /// <summary>
        /// 当前游玩时长 ×10，取整到 0.1 秒。
        /// 这个值读档后会恢复成存档里记的 runTime，可以作为精确 ID：
        /// 地形快照用的是同一个值，两份数据因此能一一对应。
        /// </summary>
        private int RunTime10()
        {
            try
            {
                var w = WorldGeneration.world;
                if (w == null) return 0;
                return Mathf.RoundToInt((SaveSystem.savedRunTime + w.realTimeElapsed) * 10f);
            }
            catch { return 0; }
        }

        /// <summary>
        /// 小地图统一存在 persistentDataPath 根目录。
        /// 之前按「save.sv 同级」定位，联机时根目录和 mp_save\STEAM_xxx 两处都有 save.sv，
        /// 写的时候落在 mp_save，读的时候却去 STEAM 子目录找，结果整份探索记录读不到。
        /// </summary>
        private string MapDir()
        {
            try { return Application.persistentDataPath; }
            catch { return null; }
        }

        /// <summary>按游玩时长挑最接近的那份地图（相差 ≤0.5 秒），没有就用最新的</summary>
        private string FindMapFile()
        {
            try
            {
                var dir = MapDir();
                if (string.IsNullOrEmpty(dir) || !System.IO.Directory.Exists(dir)) return null;

                int want = RunTime10();
                int wantSeed = WorldSeed();
                string best = null;
                int bestDelta = int.MaxValue;
                string latest = null;
                long latestMt = 0;

                int wantLayer = _curLayer == int.MinValue ? CurrentLayer() : _curLayer;

                foreach (var f in System.IO.Directory.GetFiles(dir, "minimap.*.bin"))
                {
                    var name = System.IO.Path.GetFileNameWithoutExtension(f);
                    // 新格式 minimap.<种子>.<层>.<时长>；旧格式 minimap.<种子>.<时长>
                    var seg = name.Split('.');
                    if (seg.Length < 3) continue;

                    bool hasLayer = seg.Length >= 4 && int.TryParse(seg[2], out _);
                    int layer = 0;
                    int rt = 0;
                    int seed = 0;

                    if (hasLayer)
                    {
                        if (!int.TryParse(seg[1], out seed)) continue;
                        int.TryParse(seg[2], out layer);
                        if (!int.TryParse(seg[3], out rt)) continue;
                    }
                    else
                    {
                        if (!int.TryParse(seg[1], out seed)) continue;
                        if (!int.TryParse(seg[2], out rt)) continue;
                        layer = -1;      // 旧格式没有层信息
                    }

                    long mt = System.IO.File.GetLastWriteTimeUtc(f).Ticks;
                    if (mt > latestMt) { latestMt = mt; latest = f; }

                    if (want <= 0 || wantSeed <= 0) continue;
                    if (seed != wantSeed) continue;              // 种子不同 = 另一个世界，绝不使用
                    if (layer < 0) continue;                     // 旧格式不含层信息，用它必然串层，直接跳过
                    if (layer != wantLayer) continue;            // 层不同 = 本地图用不上

                    int d = Math.Abs(rt - want);
                    if (d < bestDelta) { bestDelta = d; best = f; }
                }

                if (best != null && bestDelta <= 5) return best;

                // 兼容旧版单一文件
                var legacy = System.IO.Path.Combine(dir, "minimap.bin");
                if (System.IO.File.Exists(legacy)) return legacy;

                return latest;
            }
            catch { return null; }
        }

        private int WorldSeed()
        {
            try
            {
                // 单人和联机的 sidecar 不在同一处：
                //   联机 → mp_save\STEAM_xxx\save.sv.json
                //   单人 → 根目录 save.sv.json
                // 两处都要扫，否则单人拿不到种子，指纹会退回方块采样，和联机算出来的对不上。
                var candidates = new List<string>();
                var rootMeta = System.IO.Path.Combine(Application.persistentDataPath, "save.sv.json");
                if (System.IO.File.Exists(rootMeta)) candidates.Add(rootMeta);

                var dir = System.IO.Path.Combine(Application.persistentDataPath, "mp_save");
                if (System.IO.Directory.Exists(dir))
                    candidates.AddRange(System.IO.Directory.GetFiles(dir, "save.sv.json", System.IO.SearchOption.AllDirectories));

                foreach (var f in candidates)
                {
                    string txt;
                    try { txt = System.IO.File.ReadAllText(f); } catch { continue; }

                    int i = txt.IndexOf("\"qolSeed\"", StringComparison.Ordinal);
                    if (i < 0) continue;
                    i = txt.IndexOf(':', i);
                    if (i < 0) continue;

                    int j = i + 1;
                    while (j < txt.Length && (txt[j] == ' ' || txt[j] == '\t')) j++;
                    int start = j;
                    if (j < txt.Length && txt[j] == '-') j++;
                    while (j < txt.Length && char.IsDigit(txt[j])) j++;
                    if (j > start && int.TryParse(txt.Substring(start, j - start), out var v) && v != 0) return v;
                }
            }
            catch { }
            return 0;
        }

        private int ComputeFingerprint()
        {
            // 优先用世界种子：同一世界无论重建多少次、改了多少方块，指纹都不变
            int ws = WorldSeed();
            if (ws != 0)
            {
                unchecked { return ws * 31 + 7919; }
            }

            try
            {
                if (!(_blocksArray is ushort[,] arr)) return 0;
                int w = arr.GetLength(0), h = arr.GetLength(1);
                unchecked
                {
                    int hash = 17;
                    hash = hash * 31 + w;
                    hash = hash * 31 + h;

                    uint seed = 12345u;
                    for (int i = 0; i < 64; i++)
                    {
                        seed = seed * 1664525u + 1013904223u;
                        int x = (int)(seed % (uint)Mathf.Max(1, w));
                        seed = seed * 1664525u + 1013904223u;
                        int y = (int)(seed % (uint)Mathf.Max(1, h));
                        hash = hash * 31 + arr[x, y];
                    }
                    return hash;
                }
            }
            catch { return 0; }
        }

        private void LoadMap()
        {
            _explored.Clear();
            _mapFile = FindMapFile();
            if (string.IsNullOrEmpty(_mapFile) || !System.IO.File.Exists(_mapFile)) return;

            try
            {
                using (var fs = System.IO.File.OpenRead(_mapFile))
                using (var br = new System.IO.BinaryReader(fs))
                {
                    int ver = br.ReadInt32();
                    int fp = br.ReadInt32();

                    // 不再做指纹校验。
                    // 世界身份已经由「文件名里的种子」保证（minimap.<种子>.<时长>.bin），
                    // current.bin 本身就是当前世界在用的那份。
                    // 保留 fp 的读取只为兼容旧文件格式；校验反而会让单人和联机互相判成"另一个世界"——
                    // 单人没有 qolSeed，指纹会退回方块采样算法，与种子指纹天然不同。
                    if (_worldFingerprint == 0) _worldFingerprint = ComputeFingerprint();
                    int n = br.ReadInt32();
                    if (n < 0 || n > 8_000_000) return;
                    for (int i = 0; i < n; i++) _explored.Add(Key(br.ReadInt32(), br.ReadInt32()));
                }
                Plugin.Log.LogInfo("[小地图] 已载入探索记录 " + _explored.Count + " 格");

                // 探索记录读进来了，但世界贴图里只有「这次走过的范围」有颜色。
                // 把全部已探索格排进队列，分帧补画，否则读档后除玩家附近全是黑的。
                _paintQueue.Clear();
                foreach (var k in _explored) _paintQueue.Enqueue(k);

                if (_tex != null) { Destroy(_tex); _tex = null; }
                _mapDirty = true;
            }
            catch (Exception e) { Plugin.Log.LogWarning("[小地图] 载入失败: " + e.Message); }
        }

        private void SaveMap()
        {
            if (!_mapDirty) return;

            // 每次保存都写入「当前游玩时长」对应的文件，和地形快照用同一个 ID。
            // 这样回滚到哪个存档，读到就是那个时刻的探索范围。
            var dir = MapDir();
            if (string.IsNullOrEmpty(dir)) return;
            if (_curLayer == int.MinValue) _curLayer = CurrentLayer();
            _mapFile = System.IO.Path.Combine(dir, "minimap.current." + _curLayer + ".bin");
            try
            {
                var fileDir = System.IO.Path.GetDirectoryName(_mapFile);
                if (!string.IsNullOrEmpty(fileDir)) System.IO.Directory.CreateDirectory(fileDir);

                // 先在内存里拼好整块，再一次性写盘：
                // 原来每条坐标两次 bw.Write，几十万条就是上百万次调用，实测 45ms/次。
                if (_worldFingerprint == 0) _worldFingerprint = ComputeFingerprint();
                int count = _explored.Count;
                var buf = new byte[12 + count * 8];
                int off = 0;
                // 版本号是 int（4 字节），和读取端的 ReadInt32 对应
                Buffer.BlockCopy(BitConverter.GetBytes(1), 0, buf, off, 4); off += 4;
                Buffer.BlockCopy(BitConverter.GetBytes(_worldFingerprint), 0, buf, off, 4); off += 4;
                Buffer.BlockCopy(BitConverter.GetBytes(count), 0, buf, off, 4); off += 4;
                foreach (var k in _explored)
                {
                    Buffer.BlockCopy(BitConverter.GetBytes(k), 0, buf, off, 8);
                    off += 8;
                }
                System.IO.File.WriteAllBytes(_mapFile, buf);

                _mapDirty = false;
                // 10 秒太频繁：每次都要重写整张表，玩家能明显感到顿一下。
                // 退出/切出时还有 SaveMap 兜底，这里放宽到 60 秒。
                _nextFlush = Time.unscaledTime + 60f;
            }
            catch (Exception e) { Plugin.Log.LogWarning("[小地图] 保存失败: " + e.Message); }
        }

        /// <summary>
        /// 按当前游玩时长留一份探索记录，文件名与地形快照用同一个 ID。
        /// 只在退出 / 切出游戏时调用，日常刷新仍写 current，避免文件爆炸。
        /// </summary>
        /// <summary>
        /// 直接从游戏存档文件里取 runTime（gzip 里的 JSON），取不到再退回现算。
        /// 和地形快照用的是同一份数据，保证两边 ID 完全一致。
        /// </summary>
        private float RunTimeFromSave()
        {
            try
            {
                // 取「最新的 save.sv」，与地形快照用的是同一个文件
                var root = Application.persistentDataPath;
                string path = null;
                long bestT = 0;

                var single = System.IO.Path.Combine(root, "save.sv");
                if (System.IO.File.Exists(single))
                {
                    path = single;
                    bestT = System.IO.File.GetLastWriteTimeUtc(single).Ticks;
                }

                var mp = System.IO.Path.Combine(root, "mp_save");
                if (System.IO.Directory.Exists(mp))
                {
                    foreach (var f in System.IO.Directory.GetFiles(mp, "save.sv", System.IO.SearchOption.AllDirectories))
                    {
                        long t = System.IO.File.GetLastWriteTimeUtc(f).Ticks;
                        if (t > bestT) { bestT = t; path = f; }
                    }
                }
                if (path == null) return -1f;

                var raw = System.IO.File.ReadAllBytes(path);
                if (raw.Length < 4) return -1f;

                byte[] json;
                if (raw[0] == 0x1f && raw[1] == 0x8b)
                {
                    using (var ms = new System.IO.MemoryStream(raw))
                    using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionMode.Decompress))
                    using (var outMs = new System.IO.MemoryStream()) { gz.CopyTo(outMs); json = outMs.ToArray(); }
                }
                else if (raw[0] == (byte)'P' && raw[1] == (byte)'K')
                {
                    // 打包格式：zip 内层可能还是 gzip
                    using (var ms = new System.IO.MemoryStream(raw))
                    using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Read))
                    {
                        var entry = System.Linq.Enumerable.FirstOrDefault(zip.Entries,
                            e => e.Name.EndsWith("save.sv", StringComparison.OrdinalIgnoreCase));
                        if (entry == null) return -1f;

                        using (var st = entry.Open())
                        using (var outMs = new System.IO.MemoryStream()) { st.CopyTo(outMs); json = outMs.ToArray(); }

                        if (json.Length > 2 && json[0] == 0x1f && json[1] == 0x8b)
                        {
                            using (var ms2 = new System.IO.MemoryStream(json))
                            using (var gz2 = new System.IO.Compression.GZipStream(ms2, System.IO.Compression.CompressionMode.Decompress))
                            using (var out2 = new System.IO.MemoryStream()) { gz2.CopyTo(out2); json = out2.ToArray(); }
                        }
                    }
                }
                else json = raw;

                var text = System.Text.Encoding.UTF8.GetString(json);
                int i = text.IndexOf("\"runTime\"", StringComparison.Ordinal);
                if (i < 0) return -1f;
                i = text.IndexOf(':', i);
                if (i < 0) return -1f;

                int j = i + 1;
                while (j < text.Length && (text[j] == ' ' || text[j] == '\t')) j++;
                int start = j;
                while (j < text.Length && (char.IsDigit(text[j]) || text[j] == '.' || text[j] == '-' || text[j] == 'E' || text[j] == 'e' || text[j] == '+')) j++;
                if (j <= start) return -1f;

                return float.Parse(text.Substring(start, j - start),
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture);
            }
            catch { return -1f; }
        }

        private void SaveMapSnapshot()
        {
            try
            {
                var dir = MapDir();
                float srcRt = RunTimeFromSave();
                int rt = srcRt >= 0f ? Mathf.RoundToInt(srcRt * 10f) : RunTime10();
                if (string.IsNullOrEmpty(dir) || rt <= 0) return;

                SaveMap();     // 先保证 current 是最新的

                if (_curLayer == int.MinValue) _curLayer = CurrentLayer();
                var cur = System.IO.Path.Combine(dir, "minimap.current." + _curLayer + ".bin");
                if (!System.IO.File.Exists(cur)) return;

                int seed = WorldSeed();
                var snap = System.IO.Path.Combine(dir,
                    "minimap." + seed + "." + _curLayer + "." + rt + ".bin");
                if (System.IO.File.Exists(snap))
                {
                    // 同一时刻可能被 SaveGame / Pause / Focus 连续触发，已存在就不再重复写
                    return;
                }
                System.IO.File.Copy(cur, snap, true);
                Plugin.Log.LogInfo("[小地图] 留档 minimap." + seed + "." + _curLayer + "." + rt
                    + ".bin（种子 " + seed + "，第 " + _curLayer + " 层，游玩时长 "
                    + (rt / 10f).ToString("F1") + " 秒）");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[小地图] 留档失败: " + e.Message); }
        }

        private void OnApplicationQuit() { SaveMap(); }

        /// <summary>游戏每次存档（含「存档并退出」）都按当前时长留一份，和地形快照对齐</summary>
        [HarmonyPatch(typeof(SaveSystem), "SaveGame")]
        internal static class SaveSnapshotOnSavePatch
        {
            [HarmonyPostfix]
            private static void Postfix()
            {
                try
                {
                    if (MapRenderer.Instance != null) MapRenderer.Instance.SaveMapSnapshot();
                }
                catch { }
            }
        }

        // 退出/切出只刷新 current；分档文件只跟着「游戏存档」产生，与地形快照一致
        private void OnApplicationPause(bool paused) { SaveMap(); }

        private void OnApplicationFocus(bool focused) { if (!focused) SaveMap(); }

        private void OnDestroy() { SaveMap(); }

        private static void CleanOrphanMaps()
        {
            try
            {
                string root = Application.persistentDataPath;
                string directMap = System.IO.Path.Combine(root, "minimap.bin");
                bool hasSave = System.IO.File.Exists(System.IO.Path.Combine(root, "save.sv"));
                bool hasMeta = System.IO.File.Exists(System.IO.Path.Combine(root, "save.sv.json"));
                if (System.IO.File.Exists(directMap) && !hasSave && !hasMeta)
                {
                    System.IO.File.Delete(directMap);
                    Plugin.Log.LogInfo("[小地图] 存档已删除，同步删除地图数据");
                }
            }
            catch { }
        }

        /// <summary>
        /// 把视野范围内的格子画进世界贴图。
        /// 只遍历 (2R)² 个格子，玩家移动时也只有这一小块重算，其余像素保持不动。
        /// </summary>
        private void UpdateWorldTex(Vector2Int center, int radius)
        {
            try
            {
                if (!(_blocksArray is ushort[,] arr)) return;
                int w = arr.GetLength(0), h = arr.GetLength(1);
                if (w <= 0 || h <= 0) return;

                if (_worldTex == null || _worldW != w || _worldH != h)
                {
                    if (_worldTex != null) Destroy(_worldTex);

                    // 四周各留 1 像素黑边：覆盖范围超出世界时，Clamp 采样会落到黑边，
                    // 而不是把边缘那一列地形拉伸成一条竖条（之前贴世界边界时就是这样）。
                    _worldTex = new Texture2D(w + 2, h + 2, TextureFormat.RGBA32, false)
                    {
                        filterMode = FilterMode.Point,
                        wrapMode = TextureWrapMode.Clamp
                    };
                    _worldPix = new Color32[(w + 2) * (h + 2)];
                    for (int i = 0; i < _worldPix.Length; i++) _worldPix[i] = Unknown;
                    _worldNative = _worldTex.GetRawTextureData<Color32>();
                    for (int i = 0; i < _worldNative.Length; i++) _worldNative[i] = Unknown;
                    _worldW = w; _worldH = h;
                    _worldDirty = true;
                    Plugin.Log.LogInfo("[小地图] 世界贴图已创建 " + w + "×" + h);
                }

                bool fog = Plugin.FogOfWar.Value;
                int x0 = Mathf.Max(0, center.x - radius), x1 = Mathf.Min(w - 1, center.x + radius);
                int y0 = Mathf.Max(0, center.y - radius), y1 = Mathf.Min(h - 1, center.y + radius);

                if (!_worldNative.IsCreated && _worldTex != null)
                    _worldNative = _worldTex.GetRawTextureData<Color32>();

                int stride = w + 2;
                bool nativeOk = _worldNative.IsCreated && _worldNative.Length == (w + 2) * (h + 2);

                for (int y = y0; y <= y1; y++)
                {
                    int outRow = (y + 1) * stride;
                    for (int x = x0; x <= x1; x++)
                    {
                        var c = (fog && !_explored.Contains(Key(x, y)))
                            ? Unknown
                            : ColorAt(x, y, GetBlockFast(x, y));

                        int idx = outRow + (x + 1);
                        _worldPix[idx] = c;
                        if (nativeOk) _worldNative[idx] = c;
                    }
                }
                _worldDirty = true;
            }
            catch (Exception e) { Plugin.Log?.LogWarning("[小地图] 更新世界贴图失败: " + e.Message); }
        }

        /// <summary>
        /// 分帧补画队列里的探索格。每帧最多 4000 格，十万级记录约 30 帧画完，
        /// 期间玩家看到的是一点点被填亮的地图，而不是一次卡顿。
        /// </summary>
        private void PaintQueued()
        {
            try
            {
                if (!(_blocksArray is ushort[,] arr)) return;
                int w = arr.GetLength(0), h = arr.GetLength(1);
                if (w <= 0 || h <= 0 || _worldTex == null) return;

                int budget = Mathf.Min(4000, _paintQueue.Count);
                _painted += budget;
                int stride = w + 2;

                // 只写托管数组。之前每帧写原生视图再 Apply，Apply 会让视图失效，
                // 反复"取视图-写-Apply"最后一批像素没真正进贴图，表现就是只有视野内那一块有颜色。
                for (int i = 0; i < budget; i++)
                {
                    long k = _paintQueue.Dequeue();
                    int x = (int)(k >> 32);
                    int y = (int)(k & 0xFFFFFFFF);
                    if (x < 0 || y < 0 || x >= w || y >= h) continue;

                    _worldPix[(y + 1) * stride + (x + 1)] = ColorAt(x, y, GetBlockFast(x, y));
                }

                if (_paintQueue.Count == 0)
                {
                    // 全部画完后一次性上传，只分配一次，显示上就是"一秒内地图整体亮起"
                    _worldTex.SetPixels32(_worldPix);
                    _worldTex.Apply(false, false);
                    _worldNative = default;
                    _worldDirty = false;
                    Plugin.Log.LogInfo("[小地图] 探索区域补画完成，共 " + _painted + " 格");
                    _painted = 0;
                }
            }
            catch (Exception e)
            {
                if (Time.unscaledTime - _lastErr > 10f)
                {
                    _lastErr = Time.unscaledTime;
                    Plugin.Log?.LogWarning("[小地图] 补画失败: " + e.Message);
                }
            }
        }

        /// <summary>
        /// 清空全部小地图数据：只删 persistentDataPath 下的 minimap*.bin，
        /// 不动存档、不动地形快照。清完把内存状态一起复位，下次进图从零记录。
        /// </summary>
        internal static void ResetAllMapData()
        {
            try
            {
                int removed = 0;
                var root = Application.persistentDataPath;
                foreach (var f in System.IO.Directory.GetFiles(root, "minimap*.bin"))
                {
                    try { System.IO.File.Delete(f); removed++; } catch { }
                }

                // 内存态复位（下次 Update 会重新建贴图与集合）
                if (Instance != null)
                {
                    Instance._explored.Clear();
                    Instance._paintQueue.Clear();
                    Instance._painted = 0;
                    if (Instance._worldTex != null) { Destroy(Instance._worldTex); Instance._worldTex = null; }
                    Instance._worldNative = default;
                    Instance._worldPix = null;
                    Instance._curLayer = int.MinValue;
                    Instance._mapLoaded = false;
                }
                Plugin.Log?.LogWarning("[小地图] 已清空 " + removed + " 份小地图数据，重新开始记录");
            }
            catch (Exception e) { Plugin.Log?.LogWarning("[小地图] 清空失败: " + e.Message); }
        }

        /// <summary>当前世界层级（biomeDepth）。取不到时返回 0。</summary>
        private int CurrentLayer()
        {
            try
            {
                var w = _fWorld?.GetValue(null);
                if (w == null) return 0;
                var f = _wgType.GetField("biomeDepth",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                return f != null ? (int)f.GetValue(w) : 0;
            }
            catch { return 0; }
        }

        /// <summary>把改动的像素上传到 GPU（Unity 只能整体上传，约 3~5ms）</summary>
        private void FlushWorldTex()
        {
            if (!_worldDirty || _worldTex == null) return;

            if (_worldNative.IsCreated && _worldNative.Length == _worldW * _worldH)
            {
                // 直接写原生内存，不分配；Apply 之后这个视图失效，下次更新时重新获取
                _worldTex.Apply(false, false);
                _worldNative = default;
            }
            else
            {
                _worldTex.SetPixels32(_worldPix);
                _worldTex.Apply(false, false);
            }
            _worldDirty = false;
        }

        /// <summary>把屏幕坐标换算成世界格坐标（与 UvFor 用的是同一套裁剪参数）</summary>
        private Vector2Int ScreenToWorld(Vector2 mouse, Rect rect, Vector2Int center, float cover)
        {
            float fx = (mouse.x - rect.x) / Mathf.Max(1f, rect.width);
            float fy = (mouse.y - rect.y) / Mathf.Max(1f, rect.height);
            int wx = center.x + Mathf.RoundToInt((fx - 0.5f) * cover);
            int wy = center.y + Mathf.RoundToInt((fy - 0.5f) * cover);
            return new Vector2Int(wx, wy);
        }

        /// <summary>取某格的方块中文名（泰拉瑞亚那种"鼠标指上去显示方块"）</summary>
        private string BlockNameAt(int wx, int wy)
        {
            try
            {
                if (wx < 0 || wy < 0) return null;
                ushort b = GetBlockFast(wx, wy);
                var info = WorldGeneration.world != null ? WorldGeneration.world.GetBlockInfo(b) : null;
                return string.IsNullOrEmpty(info?.name) ? ("方块 #" + b) : info.name;
            }
            catch { return null; }
        }

        /// <summary>显式给出一段世界范围对应的纹理坐标</summary>
        private Rect UvFor(Vector2Int center, float cover)
        {
            // 贴图比世界大 2 像素（四周各 1 像素黑边），所以分母和坐标都要带上这个偏移
            float pw = Mathf.Max(1, _worldW + 2), ph = Mathf.Max(1, _worldH + 2);
            float x0 = center.x - cover * 0.5f + 1f;
            float y0 = center.y - cover * 0.5f + 1f;
            return new Rect(x0 / pw, y0 / ph, cover / pw, cover / ph);
        }

        /// <summary>
        /// 取某格的颜色。视野内实时计算并写入缓存；视野外若已有缓存直接复用并压暗。
        /// 这样每次重建只需实时读约 (2R)² 个格子，而不是整块面板。
        /// </summary>
        private Color32 ViewColor(int wx, int wy, Vector2Int center, int viewR, bool dim = true)
        {
            try
            {
                int w = _blocksArray is ushort[,] arr ? arr.GetLength(0) : 0;
                int h = _blocksArray is ushort[,] arr2 ? arr2.GetLength(1) : 0;
                if (w <= 0 || h <= 0) return ColorAt(wx, wy, GetBlockFast(wx, wy));

                if (_worldColor == null || _cacheW != w || _cacheH != h)
                {
                    _worldColor = new Color32[w * h];
                    _worldColorValid = new bool[w * h];
                    _cacheW = w; _cacheH = h;
                }
                if (wx < 0 || wy < 0 || wx >= w || wy >= h) return ColorAt(wx, wy, GetBlockFast(wx, wy));

                bool inView = Mathf.Abs(wx - center.x) <= viewR && Mathf.Abs(wy - center.y) <= viewR;
                int idx = wy * w + wx;

                Color32 c;
                if (!inView && _worldColorValid[idx])
                {
                    c = _worldColor[idx];
                }
                else
                {
                    c = ColorAt(wx, wy, GetBlockFast(wx, wy));
                    _worldColor[idx] = c;
                    _worldColorValid[idx] = true;
                }

                // 记忆区域：压暗成阴影，表示"去过但现在看不见"
                if (!inView && dim) c = new Color32(c.r, c.g, c.b, (byte)(c.a * 0.55f));
                return c;
            }
            catch { return ColorAt(wx, wy, GetBlockFast(wx, wy)); }
        }

        /// <summary>
        /// 重建：只更新视野范围内的世界贴图像素，然后上传。
        /// 不再遍历整块面板——显示时用纹理坐标裁剪，移动/缩放都不触发重绘。
        /// </summary>
        private void Rebuild(Vector2Int center)
        {
            try
            {
                int step = Mathf.Clamp(Plugin.ZoomStepCells.Value, 5, 200);
                int cover = step * (_zoomIndex + 1);
                if (cover <= 0) cover = 100;

                // 视野半径（世界格）：覆盖范围的一半多一点，上限 64
                int viewR = Mathf.Clamp((int)(cover * 0.55f), 16, 64);

                bool fog = Plugin.FogOfWar.Value;
                if (fog)
                {
                    if (Plugin.ExploreFromScreen.Value) MarkVisibleArea(center);
                    else
                    {
                        int r = Mathf.Clamp(Plugin.ExploreRadius.Value, 1, 40);
                        for (int dy = -r; dy <= r; dy++)
                            for (int dx = -r; dx <= r; dx++)
                                if (_explored.Add(Key(center.x + dx, center.y + dy))) _mapDirty = true;
                    }
                }

                UpdateWorldTex(center, viewR);
                FlushWorldTex();

                _lastCenter = center;
                _viewCover = Mathf.Max(8, cover);
            }
            catch (Exception e)
            {
                if (Time.unscaledTime - _lastErr > 10f)
                {
                    _lastErr = Time.unscaledTime;
                    Plugin.Log?.LogWarning("[小地图] 重建失败: " + e.Message);
                }
            }
        }

        /// <summary>当前屏幕横向覆盖多少格</summary>
        private int ScreenWidthCells()
        {
            try
            {
                var cam = Camera.main;
                if (cam == null || _mToBlock == null) return 0;

                Vector2 a = cam.ScreenToWorldPoint(new Vector3(0, Screen.height * 0.5f, 0));
                Vector2 b = cam.ScreenToWorldPoint(new Vector3(Screen.width, Screen.height * 0.5f, 0));

                var ba = (Vector2Int)_mToBlock.Invoke(_world, new object[] { a });
                var bb = (Vector2Int)_mToBlock.Invoke(_world, new object[] { b });
                return Mathf.Abs(bb.x - ba.x);
            }
            catch { return 0; }
        }

        /// <summary>把摄像机可见范围换算成格坐标，整块矩形标记为已探索</summary>
        private void MarkVisibleArea(Vector2Int center)
        {
            try
            {
                var cam = Camera.main;
                if (cam == null || _mToBlock == null) return;

                Vector2 p0 = cam.ScreenToWorldPoint(new Vector3(0, 0, 0));
                Vector2 p1 = cam.ScreenToWorldPoint(new Vector3(Screen.width, 0, 0));
                Vector2 p2 = cam.ScreenToWorldPoint(new Vector3(0, Screen.height, 0));
                Vector2 p3 = cam.ScreenToWorldPoint(new Vector3(Screen.width, Screen.height, 0));

                var b0 = (Vector2Int)_mToBlock.Invoke(_world, new object[] { p0 });
                var b1 = (Vector2Int)_mToBlock.Invoke(_world, new object[] { p1 });
                var b2 = (Vector2Int)_mToBlock.Invoke(_world, new object[] { p2 });
                var b3 = (Vector2Int)_mToBlock.Invoke(_world, new object[] { p3 });

                int minX = Mathf.Min(Mathf.Min(b0.x, b1.x), Mathf.Min(b2.x, b3.x));
                int maxX = Mathf.Max(Mathf.Max(b0.x, b1.x), Mathf.Max(b2.x, b3.x));
                int minY = Mathf.Min(Mathf.Min(b0.y, b1.y), Mathf.Min(b2.y, b3.y));
                int maxY = Mathf.Max(Mathf.Max(b0.y, b1.y), Mathf.Max(b2.y, b3.y));

                // 倍率：以玩家格为中心缩放
                float scale = Mathf.Clamp(Plugin.ScaleNow, 0.3f, 3f);
                if (Mathf.Abs(scale - 1f) > 0.01f)
                {
                    int cx = center.x, cy = center.y;
                    minX = Mathf.RoundToInt(cx + (minX - cx) * scale);
                    maxX = Mathf.RoundToInt(cx + (maxX - cx) * scale);
                    minY = Mathf.RoundToInt(cy + (minY - cy) * scale);
                    maxY = Mathf.RoundToInt(cy + (maxY - cy) * scale);
                }

                // 保险：视野异常时不要一次点亮上万格
                if (maxX - minX > 600 || maxY - minY > 600) return;

                for (int y = minY; y <= maxY; y++)
                    for (int x = minX; x <= maxX; x++)
                        if (_explored.Add(Key(x, y))) _mapDirty = true;
            }
            catch { }
        }

        private static long Key(int x, int y) => ((long)x << 32) ^ (uint)y;

        private static bool Same(Color32 a, Color32 b)
        {
            return a.r == b.r && a.g == b.g && a.b == b.b && a.a == b.a;
        }

        private void OnGUI()
        {
            try
            {
                if (!Plugin.Enabled.Value) return;
                if (_mapMode == 2) return;                      // 关闭
                if (_mapMode == 1) { DrawBigMap(); return; }     // 大地图
                if (_worldTex == null) return;                    // 小地图

                float ui = Mathf.Max(1f, Screen.height / 1080f);
                float side = Plugin.SizePx.Value * ui;

                // 悬停变透明：静止 0.75，鼠标移上去 0.25，平滑过渡
                var m = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
                bool hovering = _rect.width > 0f && _rect.Contains(m);
                float target = Mathf.Clamp01(hovering ? Plugin.HoverAlpha.Value : Plugin.Alpha.Value);
                _alphaNow = Mathf.MoveTowards(_alphaNow, target, Time.unscaledDeltaTime * 4f);
                float margin = Plugin.Margin.Value * ui;

                // 首次或配置为 -1 时贴在右上角
                if (_pos.x < 0f || _pos.y < 0f)
                {
                    float cfgX = Plugin.PosX.Value, cfgY = Plugin.PosY.Value;
                    _pos = (cfgX >= 0f && cfgY >= 0f)
                        ? new Vector2(cfgX * ui, cfgY * ui)
                        : new Vector2(Screen.width - side - margin, margin);
                }

                var rect = new Rect(_pos.x, _pos.y, side, side);
                _rect = rect;

                // 拖动
                var e = Event.current;
                if (e != null)
                {
                    if (e.type == EventType.MouseDown && e.button == 0 && rect.Contains(e.mousePosition))
                    {
                        _dragging = true;
                        _grabOffset = e.mousePosition - _pos;
                        e.Use();
                    }
                    else if (_dragging && e.type == EventType.MouseDrag)
                    {
                        _pos = e.mousePosition - _grabOffset;
                        _pos.x = Mathf.Clamp(_pos.x, 0f, Screen.width - side);
                        _pos.y = Mathf.Clamp(_pos.y, 0f, Screen.height - side);
                        rect = new Rect(_pos.x, _pos.y, side, side);
                        _rect = rect;
                        e.Use();
                    }
                    else if (_dragging && e.type == EventType.MouseUp)
                    {
                        _dragging = false;
                        Plugin.PosX.Value = _pos.x / ui;
                        Plugin.PosY.Value = _pos.y / ui;
                        e.Use();
                    }
                }

                // 底衬
                GUI.color = new Color(0f, 0f, 0f, 0.5f * _alphaNow);
                GUI.DrawTexture(new Rect(rect.x - 2, rect.y - 2, rect.width + 4, rect.height + 4), Texture2D.whiteTexture);

                // 地图本体
                GUI.color = new Color(1f, 1f, 1f, Mathf.Clamp01(_alphaNow * 0.35f));
                GUI.DrawTexture(new Rect(rect.x - 1, rect.y - 1, rect.width + 2, rect.height + 2), Texture2D.whiteTexture);
                GUI.color = new Color(1f, 1f, 1f, Mathf.Clamp01(_alphaNow));
                // 直接裁剪世界贴图：移动和缩放都只改纹理坐标，不再重绘
                GUI.DrawTextureWithTexCoords(rect, _worldTex, UvFor(_lastCenter, _viewCover));

                // 悬停提示：鼠标在小地图内时显示该格方块名
                if (hovering)
                {
                    var wpt = ScreenToWorld(m, rect, _lastCenter, _viewCover);
                    var nm = BlockNameAt(wpt.x, wpt.y);
                    if (!string.IsNullOrEmpty(nm))
                    {
                        var tipStyle = _bigStyle ?? (_bigStyle = new GUIStyle(GUI.skin.label) { fontSize = 14 });
                        var tipRect = new Rect(rect.x, rect.yMax + 2, rect.width + 120, 20);
                        GUI.color = new Color(0f, 0f, 0f, 0.55f);
                        GUI.DrawTexture(tipRect, Texture2D.whiteTexture);
                        GUI.color = new Color(1f, 1f, 1f, _alphaNow);
                        GUI.Label(new Rect(tipRect.x + 4, tipRect.y + 1, tipRect.width, 20),
                                  nm + "  " + wpt.x + "," + wpt.y, tipStyle);
                        GUI.color = new Color(1f, 1f, 1f, 1f);
                    }
                }

                // 玩家点
                if (Plugin.DrawPlayer.Value)
                {
                    float cx = rect.x + rect.width * 0.5f;
                    float cy = rect.y + rect.height * 0.5f;
                    float d = Mathf.Max(4f, 5f * ui);
                    GUI.color = new Color(1f, 0.3f, 0.35f, 1f);
                    GUI.DrawTexture(new Rect(cx - d * 0.5f, cy - d * 0.5f, d, d), Texture2D.whiteTexture);
                }

                GUI.color = Color.white;

                if (_mapMode == 1) DrawBigMap();
            }
            catch { }
        }

        // ------------- 大地图 -------------

        /// <summary>M 键三态循环：小地图 → 大地图 → 关闭 → 小地图</summary>
        private static bool ConsoleOpen()
        {
            try
            {
                var t = Type.GetType("ConsoleScript, Assembly-CSharp");
                if (t == null) return false;
                var con = FindObjectOfType(t);
                var f = t.GetField("active");
                return con != null && f != null && (bool)f.GetValue(con);
            }
            catch { return false; }
        }

        private void CycleMapMode()
        {
            _mapMode = (_mapMode + 1) % 3;
            _bigNextBuild = 0f;
            if (_mapMode != 1) { if (_bigTex != null) { Destroy(_bigTex); _bigTex = null; } }
            Plugin.Log.LogInfo(_mapMode == 0 ? "[地图] 小地图" : _mapMode == 1 ? "[地图] 大地图" : "[地图] 关闭");
        }

        private void DrawBigMap()
        {
            if (_mapMode != 1) return;

            _bigCover = BigCoverSteps[Mathf.Clamp(_bigStep, 0, BigCoverSteps.Length - 1)];

            Vector2Int pb = PlayerBlock();
            if (pb.x != int.MinValue)
            {
                var center = pb;
                bool moved = Mathf.Abs(center.x - _bigCenter.x) > 4 || Mathf.Abs(center.y - _bigCenter.y) > 4;
                if (moved || Time.unscaledTime >= _bigNextBuild)
                {
                    _bigCenter = center;
                    _bigNextBuild = Time.unscaledTime + Mathf.Max(0.15f, Plugin.BigMapRefresh.Value);

                    // 大地图看的是同一张世界贴图，只需把当前覆盖范围内的格子补齐
                    int r = Mathf.Clamp(_bigCover / 2, 32, 128);
                    UpdateWorldTex(center, r);
                    FlushWorldTex();
                }
            }

            if (_worldTex == null) return;

            float side = Mathf.Min(Screen.width, Screen.height) * 0.88f;
            var box = new Rect((Screen.width - side) * 0.5f, (Screen.height - side) * 0.5f, side, side);

            GUI.color = new Color(0f, 0f, 0f, 0.75f);
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);

            GUI.color = new Color(1f, 1f, 1f, 1f);
            // 与小地图共用同一张世界贴图，只是覆盖范围不同
            GUI.DrawTextureWithTexCoords(box, _worldTex, UvFor(_bigCenter, _bigCover));

            // 中心红点
            float d = 8f;
            GUI.color = new Color(1f, 0.3f, 0.35f, 1f);
            GUI.DrawTexture(new Rect(box.center.x - d * 0.5f, box.center.y - d * 0.5f, d, d), Texture2D.whiteTexture);

            GUI.color = new Color(1f, 1f, 1f, 1f);
            if (_bigStyle == null)
                _bigStyle = new GUIStyle(GUI.skin.label) { fontSize = 16 };
            var style = _bigStyle;
            GUI.Label(new Rect(box.x + 8, box.y + 4, 600, 24),
                      "大地图 · " + _bigCover + " 格（" + (_bigStep + 1) + "/" + BigCoverSteps.Length
                      + "）· 滚轮切换 · " + Plugin.BigMapKey.Value + " 关闭", style);
            string bigTip = "位置 " + _bigCenter.x + ", " + _bigCenter.y;
            var bm = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            if (box.Contains(bm))
            {
                var wpt = ScreenToWorld(bm, box, _bigCenter, _bigCover);
                var nm = BlockNameAt(wpt.x, wpt.y);
                if (!string.IsNullOrEmpty(nm)) bigTip += " · " + nm + " (" + wpt.x + "," + wpt.y + ")";
            }
            GUI.Label(new Rect(box.x + 8, box.yMax - 26, 900, 24), bigTip, style);
        }

        private void BuildBigTexture(Vector2Int center)
        {
            int n = Mathf.Clamp(Plugin.BigMapTex.Value, 96, 512);
            if (_bigTex == null || _bigTexSize != n)
            {
                if (_bigTex != null) Destroy(_bigTex);
                _bigTex = new Texture2D(n, n, TextureFormat.RGBA32, false)
                {
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp
                };
                _bigPix = new Color32[n * n];
                _bigTexSize = n;
            }

            int cover = Mathf.Max(32, _bigCover > 0 ? _bigCover : Plugin.BigMapCover.Value);
            int half = cover / 2;
            bool fog = Plugin.FogOfWar.Value;

            for (int py = 0; py < n; py++)
            {
                int wy = center.y - half + (py * cover / n);
                int rowBase = py * n;
                for (int px = 0; px < n; px++)
                {
                    int wx = center.x - half + (px * cover / n);
                    // 走同一套颜色缓存：视野内实时算，其余直接取缓存，不再每次重读 worldBlocks
                    _bigPix[rowBase + px] = (fog && !_explored.Contains(Key(wx, wy)))
                        ? Unknown
                        : ViewColor(wx, wy, center, 48, false);
                }
            }

            _bigTex.SetPixels32(_bigPix);
            _bigTex.Apply(false, false);
        }

        /// <summary>滚轮缩放：仅当光标位于小地图内</summary>
        private void LateUpdate()
        {
            try
            {
                if (!Plugin.Enabled.Value) return;

                // 大地图：滚轮按固定档位切换（6 档，避免连续缩放）
                if (_mapMode == 1)
                {
                    float bigScroll = Input.mouseScrollDelta.y;
                    if (Mathf.Abs(bigScroll) > 0.01f)
                    {
                        int next = Mathf.Clamp(_bigStep + (bigScroll > 0f ? -1 : 1), 0, BigCoverSteps.Length - 1);
                        if (next != _bigStep)
                        {
                            _bigStep = next;
                            _bigCover = BigCoverSteps[_bigStep];
                            _bigNextBuild = 0f;
                        }
                    }
                    return;
                }

                if (_rect.width <= 0f) return;

                var mouse = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
                if (!_rect.Contains(mouse)) return;

                float scroll = Input.mouseScrollDelta.y;
                if (Mathf.Abs(scroll) < 0.01f) return;

                // 防抖 + 一格一档，避免"调密位"式的连续微调
                if (Time.unscaledTime - _lastZoomTime < 0.12f) return;
                _lastZoomTime = Time.unscaledTime;

                int dir = scroll > 0f ? 1 : -1;                 // 上滚 = 放大
                int idx = Mathf.Clamp(_zoomIndex + dir, 0, ZoomLevels - 1);
                if (idx == _zoomIndex) return;

                _zoomIndex = idx;
                _lastPlayerBlock = new Vector2Int(int.MinValue, int.MinValue);   // 强制重建

                int cov = Mathf.Clamp(Plugin.ZoomStepCells.Value, 5, 200) * (_zoomIndex + 1);
                Plugin.Log.LogInfo("[小地图] 范围 " + cov + " 格（第 " + (_zoomIndex + 1) + "/" + ZoomLevels + " 档）");
            }
            catch { }
        }
    }
}
