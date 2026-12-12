using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;

namespace RecipeFilter
{
    /// <summary>
    /// 配方裁剪：按「成品名称」或「成品 id」把指定配方从制作台移除。
    /// 用于屏蔽某些模组塞进来的多余配方（木屑、金属废料、工具箱等）。
    /// </summary>
    [BepInPlugin("com.local.recipefilter", "配方裁剪", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        internal static Plugin Instance;
        internal static ManualLogSource Log;

        internal static ConfigEntry<string> DisableNames;
        internal static ConfigEntry<bool> DisableAll;

        private const string DefaultNames =
            "木屑,金属废料,破损背包,工具箱,空谷物碗,应急手电筒,乳胶手套,防尘面罩,护目镜,空间排水器," +
            "电子数字个人助理,蓝图,扳手,砍刀,十字镐,钛刀,钛镐,简易步枪,提灯,电池包,大型重力袋," +
            "清洁毛巾,强化缠布,液体材料袋";

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            DisableAll = Config.Bind("通用", "Enable", true,
                "是否启用配方裁剪。关闭后所有配方恢复。");
            DisableNames = Config.Bind("通用", "DisableNames", DefaultNames,
                "要禁用的配方：填「成品名称」或「成品 id」，英文逗号分隔。名称支持部分匹配。");

            StartCoroutine(Apply());
        }

        private IEnumerator Apply()
        {
            // 等配方表建好（模组在启动后陆续注册配方）
            for (int i = 0; i < 40; i++)
            {
                if (Ready()) break;
                yield return new WaitForSecondsRealtime(1f);
            }
            yield return new WaitForSecondsRealtime(2f);

            if (!DisableAll.Value) { Log.LogInfo("配方裁剪已关闭"); yield break; }
            Cut();
        }

        private static bool Ready()
        {
            try
            {
                var t = FindType("Recipes");
                var f = t?.GetField("recipes", BindingFlags.Public | BindingFlags.Static);
                var list = f?.GetValue(null) as IList;
                return list != null && list.Count > 0;
            }
            catch { return false; }
        }

        internal static void Cut()
        {
            try
            {
                var t = FindType("Recipes");
                if (t == null) { Log.LogWarning("找不到 Recipes"); return; }
                var list = t.GetField("recipes", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as IList;
                if (list == null) { Log.LogWarning("配方表为空"); return; }

                var keys = new List<string>();
                foreach (var s in DisableNames.Value.Split(','))
                {
                    var k = s.Trim();
                    if (k.Length > 0) keys.Add(k);
                }

                int removed = 0;
                var removedNames = new List<string>();

                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var r = list[i];
                    if (r == null) continue;

                    string rid = GetResultId(r);
                    if (string.IsNullOrEmpty(rid)) continue;

                    string name = SafeItemName(rid);
                    if (!Match(name, rid, keys)) continue;

                    list.RemoveAt(i);
                    removed++;
                    if (removedNames.Count < 40) removedNames.Add(name + "(" + rid + ")");
                }

                Log.LogInfo("配方裁剪完成：移除 " + removed + " 条，剩余 " + list.Count + " 条");
                if (removed > 0) Log.LogInfo("已移除: " + string.Join("、", removedNames));
            }
            catch (Exception e) { Log.LogWarning("裁剪失败: " + e.Message); }
        }

        private static string GetResultId(object recipe)
        {
            try
            {
                var rf = recipe.GetType().GetField("result", BindingFlags.Public | BindingFlags.Instance);
                var res = rf?.GetValue(recipe);
                if (res == null) return null;
                var idf = res.GetType().GetField("id", BindingFlags.Public | BindingFlags.Instance);
                return idf?.GetValue(res) as string;
            }
            catch { return null; }
        }

        private static string SafeItemName(string id)
        {
            try
            {
                var n = Locale.GetItem(id);
                if (!string.IsNullOrWhiteSpace(n) && n != id) return n;
            }
            catch { }
            try
            {
                if (Item.GlobalItems.ContainsKey(id))
                {
                    var nm = Item.GlobalItems[id]?.fullName;
                    if (!string.IsNullOrWhiteSpace(nm)) return nm;
                }
            }
            catch { }
            return id;
        }

        private static bool Match(string name, string id, List<string> keys)
        {
            foreach (var k in keys)
            {
                if (string.Equals(id, k, StringComparison.OrdinalIgnoreCase)) return true;
                if (name != null && name.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private static Type FindType(string name)
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try { var t = asm.GetType(name); if (t != null) return t; } catch { }
            }
            return null;
        }
    }
}
