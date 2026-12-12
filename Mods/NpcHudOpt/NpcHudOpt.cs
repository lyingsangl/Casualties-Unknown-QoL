// NpcHudOpt —— 给 CUMoreNpcMod 的 NPC 头顶 HUD 加最小刷新间隔
//
// 【源码确认】CUMoreNpcMod.Controller.NpcOverheadHud 是静态类。
// CUMoreNpcMod.Plugin.Update()（private instance）每帧无条件调用
//     SafeTick("NpcOverheadHud", _tickOverheadHud, ...) -> NpcOverheadHud.Tick()
// Tick() 末尾调用 UpdateHudVisuals()（1735 字节 IL / 845 行），
// 内部遍历所有 NpcController + NetworkNpcProxy，CollectPendingTag、
// ResolvePendingTagOverlaps（可能 O(n^2)），并逐个更新 World Space Canvas 上的
// TextMeshPro 文本与位置 -> TMP mesh 重建。这是随 NPC 数量线性/超线性增长的部分。
//
// 【设计】只拦截 UpdateHudVisuals，不拦 Tick：
//   - Tick 里的 toast / ping 计时器、热键、场景切换、世界重生重置全部保留
//   - toast / ping 激活时强制放行，保证提示不延迟
//   - 默认间隔 0.05s（20Hz），0 = 每帧（等于关闭本补丁）
//   - Postfix 计时，每 10 秒打一条日志，用数据确认 HUD 到底吃多少 ms
//
// 【注意】RefreshAssetsIfUpgraded() 内有 _appliedAssetGeneration 等守卫，
// 只在资源代次变化时执行，不是每帧 ApplyFont×12，不需要单独拦截。
using System;
using System.Collections;
using System.Diagnostics;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace NpcHudOpt
{
    [BepInPlugin("com.local.npchudopt", "NpcHudOpt", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<float> RefreshInterval;

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true,
                "是否启用头顶 HUD 频率控制（不改 HUD 显示，只降刷新频率）");
            RefreshInterval = Config.Bind("General", "RefreshInterval", 0.05f,
                new ConfigDescription("头顶 HUD 最小刷新间隔（秒）；0 = 每帧（等于关闭）",
                    new AcceptableValueRange<float>(0f, 0.5f)));

            StartCoroutine(InstallLoop());
            Logger.LogInfo("[NpcHudOpt] 已启动，间隔=" + RefreshInterval.Value.ToString("F3") + "s，配置在 BepInEx/config/com.local.npchudopt.cfg");
        }

        // 跨模组反射必须延迟重试：CUMoreNpcMod 可能比我们晚加载（K21）
        private IEnumerator InstallLoop()
        {
            float deadline = Time.unscaledTime + 90f;
            var h = new Harmony("com.local.npchudopt");
            while (Time.unscaledTime < deadline)
            {
                if (HudThrottle.TryInstall(h)) yield break;
                yield return new WaitForSeconds(1f);
            }
            Log?.LogWarning("[NpcHudOpt] 90 秒内没等到 CUMoreNpcMod，补丁未挂载");
        }
    }

    internal static class HudThrottle
    {
        private const string TypeName = "CUMoreNpcMod.Controller.NpcOverheadHud";
        private const string MethodName = "UpdateHudVisuals";

        private static FieldInfo _toastTimer;
        private static FieldInfo _pingMarkerTimer;

        private static float _lastRun = -999f;
        private static int _runs;
        private static int _skips;
        private static long _ticks;
        private static long _maxTicks;
        private static float _nextReport;

        internal static bool TryInstall(Harmony h)
        {
            try
            {
                var t = AccessTools.TypeByName(TypeName);
                if (t == null)
                {
                    Plugin.Log?.LogWarning("[NpcHudOpt] 未找到 " + TypeName + "，等待加载");
                    return false;
                }

                var m = t.GetMethod(MethodName,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (m == null)
                {
                    Plugin.Log?.LogWarning("[NpcHudOpt] " + TypeName + " 里没有 " + MethodName + "，补丁未挂载（版本可能不同）");
                    return true; // 避免每 1 秒刷同一条警告
                }

                _toastTimer = AccessTools.Field(t, "_toastTimer");
                _pingMarkerTimer = AccessTools.Field(t, "_pingMarkerTimer");

                h.Patch(m,
                    prefix: new HarmonyMethod(AccessTools.Method(typeof(HudThrottle), nameof(Pre))),
                    postfix: new HarmonyMethod(AccessTools.Method(typeof(HudThrottle), nameof(Post))));

                Plugin.Log?.LogInfo("[NpcHudOpt] 已挂载 " + TypeName + "." + MethodName
                    + "（toast 强制放行=" + (_toastTimer != null)
                    + ", ping 强制放行=" + (_pingMarkerTimer != null) + "）");
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("[NpcHudOpt] 挂载失败: " + e.Message);
                return false;
            }
        }

        // toast / ping 激活时不节流，保证提示与 whistle 立刻显示
        private static bool Force()
        {
            try
            {
                if (_toastTimer != null && (float)_toastTimer.GetValue(null) > 0f) return true;
                if (_pingMarkerTimer != null && (float)_pingMarkerTimer.GetValue(null) > 0f) return true;
            }
            catch { }
            return false;
        }

        private static bool Pre(out long __state)
        {
            __state = 0;
            if (!Plugin.Enabled.Value) return true;

            float interval = Plugin.RefreshInterval.Value;
            if (interval <= 0f) return true;

            float now = Time.unscaledTime;
            if (!Force() && now - _lastRun < interval)
            {
                _skips++;
                return false; // 跳过整个 UpdateHudVisuals
            }

            _lastRun = now;
            _runs++;
            __state = Stopwatch.GetTimestamp();
            return true;
        }

        private static void Post(long __state)
        {
            if (__state == 0) return;
            try
            {
                long d = Stopwatch.GetTimestamp() - __state;
                _ticks += d;
                if (d > _maxTicks) _maxTicks = d;

                float now = Time.unscaledTime;
                if (now < _nextReport) return;
                _nextReport = now + 10f;

                double freq = Stopwatch.Frequency;
                double totalMs = _ticks * 1000.0 / freq;
                double avgMs = _runs > 0 ? totalMs / _runs : 0;
                Plugin.Log?.LogInfo("[NpcHudOpt] 10 秒内 HUD 刷新 " + _runs + " 次，跳过 " + _skips
                    + " 次，累计 " + totalMs.ToString("F2") + "ms（" + (totalMs / 10.0).ToString("F2")
                    + "ms/s），平均 " + avgMs.ToString("F3") + "ms，最大 "
                    + (_maxTicks * 1000.0 / freq).ToString("F2") + "ms");
                _runs = 0; _skips = 0; _ticks = 0; _maxTicks = 0;
            }
            catch { }
        }
    }
}
