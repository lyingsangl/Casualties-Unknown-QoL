using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace GunHolstersCN
{
    /// <summary>
    /// Gun Holsters 的简体中文补丁。
    ///
    /// 该模组把物品名与描述硬编码在代码里（CustomItemInfo 的 fullName / description），
    /// 没有走游戏的本地化表，所以只能在注册时改。
    /// 这里挂 ItemRegistry.Register 的前置：按 id 把这两项换成中文，其余字段一律不动。
    /// </summary>
    [BepInPlugin(Guid, "Gun Holsters 中文化", "1.0.3")]
    [BepInDependency("org.gunholsters", BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        internal const string Guid = "com.local.gunholsterscn";
        internal static ManualLogSource Log;

        private void Awake()
        {
            Log = Logger;
            try
            {
                Harmony.CreateAndPatchAll(typeof(ItemNamePatch), null);
                Log.LogInfo("汉化补丁已加载");
            }
            catch (Exception e) { Log.LogWarning("汉化补丁加载失败: " + e.Message); }
        }

        /// <summary>
        /// Gun Holsters 的 Awake 早于本插件，物品已经注册完了，前面那个前置拦不到。
        /// 这里在 Start（晚于所有 Awake）再遍历一遍已注册物品直接改名。
        /// </summary>
        private void Start()
        {
            try
            {
                int n = ApplyAll();
                Log.LogInfo("补充汉化 " + n + " 个已注册物品");
            }
            catch (Exception e) { Log.LogWarning("补充汉化失败: " + e.Message); }
        }

        /// <summary>
        /// 遍历 CUCoreLib 的注册表（Gun Holsters 走的就是这条），逐条改名。
        /// 不依赖 Item.GlobalItems —— 它在 Start 阶段可能还没被填好，之前就是在这里空引用。
        /// </summary>
        private static int ApplyAll()
        {
            int n = 0;

            try
            {
                var regType = AccessTools.TypeByName("ItemRegistry");

                // RegisteredItems 是 internal static 字段（不是属性），用 GetField 才拿得到
                var fld = regType?.GetField("RegisteredItems",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (fld != null)
                {
                    if (fld.GetValue(null) is System.Collections.IDictionary dict)
                    {
                        var keys = new List<object>();
                        foreach (var k in dict.Keys) keys.Add(k);

                        foreach (var k in keys)
                        {
                            var id = k as string;
                            if (id == null) continue;
                            if (!ItemNamePatch.Table.TryGetValue(id, out var cn)) continue;
                            if (ItemNamePatch.Rename(dict[k], cn.name, cn.desc)) n++;
                        }
                    }
                }
            }
            catch (Exception e) { Plugin.Log?.LogWarning("注册表汉化失败: " + e.Message); }

            // 兜底：两处都查，因为游戏渲染与注册表可能是两个对象；
            // 万一注册表名变了，再试游戏自己的物品表
            try
            {
                var itemType = AccessTools.TypeByName("Item");
                var f = itemType?.GetField("GlobalItems", BindingFlags.Public | BindingFlags.Static);
                if (f?.GetValue(null) is System.Collections.IDictionary dict2)
                {
                    var keys = new List<object>();
                    foreach (var k in dict2.Keys) keys.Add(k);

                    foreach (var k in keys)
                    {
                        var id = k as string;
                        if (id == null) continue;
                        if (!ItemNamePatch.Table.TryGetValue(id, out var cn)) continue;
                        if (ItemNamePatch.Rename(dict2[k], cn.name, cn.desc)) n++;
                    }
                }
            }
            catch (Exception e) { Plugin.Log?.LogWarning("物品表汉化失败: " + e.Message); }

            return n;
        }
    }

    [HarmonyPatch]
    internal static class ItemNamePatch
    {
        /// <summary>Register 有多个重载（3 参 / 4 参），全部挂上，免得漏</summary>
        [HarmonyTargetMethods]
        private static IEnumerable<MethodBase> TargetMethods()
        {
            var list = new List<MethodBase>();
            try
            {
                var t = AccessTools.TypeByName("ItemRegistry");
                if (t == null) return list;

                foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (m.Name != "Register") continue;
                    var ps = m.GetParameters();
                    if (ps.Length >= 2 && ps[0].ParameterType == typeof(string)) list.Add(m);
                }
            }
            catch { }
            return list;
        }

        /// <summary>id → (中文名, 中文描述)</summary>
        internal static readonly Dictionary<string, (string name, string desc)> Table =
            new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
            {
                ["thighholster_black"] = (
                    "手枪枪套（黑）",
                    "加固的大腿枪套，带两个备用弹匣袋。可挂在腰带或创伤挂具上。\n" +
                    "降低内部物品负重 40%。"),

                ["thighholster_desert"] = (
                    "手枪枪套（沙）",
                    "加固的大腿枪套，带两个备用弹匣袋。可挂在腰带或创伤挂具上。\n" +
                    "降低内部物品负重 40%。"),

                ["thighholster_green"] = (
                    "手枪枪套（橄榄绿）",
                    "加固的大腿枪套，带两个备用弹匣袋。可挂在腰带或创伤挂具上。\n" +
                    "降低内部物品负重 40%。"),

                ["thighholster_strapped_black"] = (
                    "手枪枪套·绑带款（黑）",
                    "加固的大腿枪套，带两个备用弹匣袋。直接绑在大腿上，无需腰带。\n" +
                    "降低内部物品负重 30%。"),

                ["thighholster_strapped_desert"] = (
                    "手枪枪套·绑带款（沙）",
                    "加固的大腿枪套，带两个备用弹匣袋。直接绑在大腿上，无需腰带。\n" +
                    "降低内部物品负重 30%。"),

                ["thighholster_strapped_green"] = (
                    "手枪枪套·绑带款（橄榄绿）",
                    "加固的大腿枪套，带两个备用弹匣袋。直接绑在大腿上，无需腰带。\n" +
                    "降低内部物品负重 30%。"),

                ["gun_sling"] = (
                    "枪带",
                    "可背一支霰弹枪或步枪的肩带。\n" +
                    "降低所携武器负重 15%。"),

                ["machete_sheath"] = (
                    "砍刀刀鞘",
                    "加固帆布刀鞘，带腰带悬挂环。可收纳一把砍刀，并降低其负重 10%。"),
            };

        /// <summary>
        /// 沿继承链找字段/属性。
        /// CustomItemInfo : LiquidItemInfo : ItemInfo，fullName 和 description 都定义在基类，
        /// GetField 默认只查当前类型，所以之前永远拿不到 → 汉化 0 个。
        /// </summary>
        private static FieldInfo FindField(Type t, string name)
        {
            for (var x = t; x != null; x = x.BaseType)
            {
                var f = x.GetField(name, BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (f != null) return f;
            }
            return null;
        }

        private static PropertyInfo FindProp(Type t, string name)
        {
            for (var x = t; x != null; x = x.BaseType)
            {
                var p = x.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (p != null && p.CanWrite) return p;
            }
            return null;
        }

        /// <summary>把某个物品的 fullName / description 换成中文，成功返回 true</summary>
        internal static bool Rename(object info, string name, string desc)
        {
            try
            {
                if (info == null) return false;

                var t = info.GetType();
                bool ok = false;

                var nameF = FindField(t, "fullName");
                if (nameF != null) { nameF.SetValue(info, name); ok = true; }
                else
                {
                    var nameP = FindProp(t, "fullName");
                    if (nameP != null) { nameP.SetValue(info, name); ok = true; }
                }

                var descF = FindField(t, "description");
                if (descF != null) { descF.SetValue(info, desc); ok = true; }
                else
                {
                    var descP = FindProp(t, "description");
                    if (descP != null) { descP.SetValue(info, desc); ok = true; }
                }

                return ok;
            }
            catch { return false; }
        }

        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static void Prefix(string id, object __1)
        {
            try
            {
                if (string.IsNullOrEmpty(id) || __1 == null) return;
                if (!Table.TryGetValue(id, out var cn)) return;

                if (Rename(__1, cn.name, cn.desc))
                    Plugin.Log?.LogInfo("已汉化: " + id + " → " + cn.name);
            }
            catch (Exception e) { Plugin.Log?.LogWarning("汉化 " + id + " 失败: " + e.Message); }
        }
    }
}
