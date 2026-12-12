// ThunderLogDump —— 把 Thunder 已经采好的 profiler 数据直接写进 BepInEx/LogOutput.log
//
// 【源码确认】Thunder v1.2.0（plugins/Thunder.dll，ilspycmd 反编译）
//   Thunder.ThunderProfiler : public static class
//     - public static IEnumerable<Section> Sections => _sectionList
//     - Section : public sealed class
//         public readonly string Name;
//         public readonly double[] History;      // 300 槽，每槽 = 一个采样帧内该 section 的累计 ms
//         public readonly int[]   CallsHistory;
//         private int _head;                    // 下一个写入位置
//         public double AverageMs() / MaxMs() / AverageCalls()
//     - EndFrame()：DownsampleSections=true 时只有 SamplingFrame（每 0.5s 一帧）才 Commit
//       => History 300 槽 ≈ 150 秒窗口；控制台 "Other mods (top 15 by avg ms)" 就是 AverageMs()
//   Thunder.ThunderModProfiler.PatchAll：
//     给 19 个插件的 139 个 MonoBehaviour.Update/LateUpdate/FixedUpdate 打 Prefix/Postfix，
//     _methodTag[method] = "mod:" + pluginGUID，Post 里 ThunderProfiler.Get(tag).Add(ms)
//     => 每个 "mod:<GUID>" section 就是一个模组的 Update 系列耗时，无需再自己挂补丁。
//
// 【设计】不新增任何 Harmony 补丁、不改 Thunder、不碰控制台：
//   每 10 秒反射读一次 Sections，按 150s 平均 / 150s 峰值 / 近 10 秒(20 槽) 排序写日志。
//   走 K10 的 LogOutput.log，用户照常"打印日志"即可，不用截图 F5 控制台。
//
// 【单位说明】数值是「每个采样帧内该段的耗时 ms」，不是 ms/s。
//   采样帧每 0.5 秒一次，所以 150s 平均 = 300 槽均值；非采样帧 Thunder 本身不计时（欠采样会低估）。
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;

namespace ThunderLogDump
{
    [BepInPlugin("com.local.thunderlogdump", "ThunderLogDump", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<float> ReportInterval;
        internal static ConfigEntry<int> TopN;
        internal static ConfigEntry<bool> IncludeSystems;

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true,
                "是否把 Thunder profiler 数据写进 LogOutput.log");
            ReportInterval = Config.Bind("General", "ReportInterval", 10f,
                "报告间隔（秒），最小 1");
            TopN = Config.Bind("General", "TopN", 25,
                "按 150 秒平均耗时输出前 N 个段");
            IncludeSystems = Config.Bind("General", "IncludeSystems", true,
                "是否同时输出非 mod: 的系统段（PlayerCamera.Handle* 等）");

            StartCoroutine(InstallLoop());
            Logger.LogInfo("[ThunderDump] 已启动，间隔=" + ReportInterval.Value.ToString("F0")
                + "s，TopN=" + TopN.Value + "，配置在 BepInEx/config/com.local.thunderlogdump.cfg");
        }

        // 跨模组反射必须延迟重试（K21），失败要打日志，不能静默
        private IEnumerator InstallLoop()
        {
            float deadline = Time.unscaledTime + 90f;
            while (Time.unscaledTime < deadline)
            {
                if (Dumper.TryBind()) break;
                yield return new WaitForSecondsRealtime(1f);
            }
            if (!Dumper.Ready)
            {
                Log.LogWarning("[ThunderDump] 90 秒内未找到 Thunder.ThunderProfiler，本插件不生效");
                yield break;
            }
            Log.LogInfo("[ThunderDump] 已绑定 Thunder.ThunderProfiler.Sections（零新增补丁）");
            StartCoroutine(ReportLoop());
        }

        private IEnumerator ReportLoop()
        {
            while (true)
            {
                yield return new WaitForSecondsRealtime(Mathf.Max(1f, ReportInterval.Value));
                if (!Enabled.Value) continue;
                try { Dumper.Report(TopN.Value, IncludeSystems.Value); }
                catch (Exception e) { Log.LogWarning("[ThunderDump] 报告失败: " + e.Message); }
            }
        }
    }

    internal sealed class Row
    {
        internal string Name;
        internal double Avg;
        internal double Max;
        internal double Calls;
        internal double Recent;
        internal double RecentMax;
    }

    internal static class Dumper
    {
        internal static bool Ready { get; private set; }

        private static Type _profiler;
        private static PropertyInfo _sections;
        private static FieldInfo _fName, _fHistory, _fCalls, _fHead;
        private static MethodInfo _mAvg, _mMax, _mAvgCalls;
        private static MethodInfo _mAvgFrame, _mMaxFrame, _mOnePercentLow;
        private static FieldInfo _fFrameTimes;

        private const BindingFlags Pub = BindingFlags.Public | BindingFlags.Static;
        private const BindingFlags Inst = BindingFlags.Public | BindingFlags.Instance;
        private const BindingFlags Priv = BindingFlags.NonPublic | BindingFlags.Instance;

        internal static bool TryBind()
        {
            try
            {
                Type t = null;
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    t = a.GetType("Thunder.ThunderProfiler", false);
                    if (t != null) break;
                }
                if (t == null) return false;

                var sec = t.GetNestedType("Section", BindingFlags.Public);
                if (sec == null) { Plugin.Log.LogWarning("[ThunderDump] 未找到 ThunderProfiler.Section"); return false; }

                _sections = t.GetProperty("Sections", Pub);
                _fName = sec.GetField("Name", Inst);
                _fHistory = sec.GetField("History", Inst);
                _fCalls = sec.GetField("CallsHistory", Inst);
                _fHead = sec.GetField("_head", Priv);
                _mAvg = sec.GetMethod("AverageMs", Inst);
                _mMax = sec.GetMethod("MaxMs", Inst);
                _mAvgCalls = sec.GetMethod("AverageCalls", Inst);
                _mAvgFrame = t.GetMethod("AverageFrameMs", Pub);
                _mMaxFrame = t.GetMethod("MaxFrameMs", Pub);
                _mOnePercentLow = t.GetMethod("OnePercentLowFps", Pub);
                _fFrameTimes = t.GetField("FrameTimesMs", Pub);

                if (_sections == null || _fName == null || _mAvg == null || _mMax == null)
                {
                    Plugin.Log.LogWarning("[ThunderDump] Thunder 版本不匹配（Sections/Section 成员缺失）");
                    return false;
                }
                _profiler = t;
                Ready = true;
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[ThunderDump] 绑定失败: " + e.Message);
                return false;
            }
        }

        // 读最近 slots 个采样槽（默认 20 槽 = 10 秒）
        private static void Recent(object s, int slots, out double avg, out double max)
        {
            avg = 0; max = 0;
            if (_fHistory == null || _fHead == null) return;
            var h = _fHistory.GetValue(s) as double[];
            if (h == null || h.Length == 0) return;
            int n = h.Length;
            int head = (int)_fHead.GetValue(s);
            int cnt = Math.Min(slots, n);
            double sum = 0;
            for (int i = 0; i < cnt; i++)
            {
                int idx = (head - 1 - i + n * 2) % n;
                double v = h[idx];
                sum += v;
                if (v > max) max = v;
            }
            avg = sum / cnt;
        }

        private static double RecentFrameMax(int slots)
        {
            if (_fFrameTimes == null) return 0;
            var h = _fFrameTimes.GetValue(null) as double[];
            if (h == null || h.Length == 0) return 0;
            double m = 0;
            int cnt = Math.Min(slots, h.Length);
            for (int i = 0; i < cnt; i++) if (h[i] > m) m = h[i];
            return m;
        }

        internal static void Report(int topN, bool includeSystems)
        {
            var en = _sections.GetValue(null) as IEnumerable;
            if (en == null) { Plugin.Log.LogWarning("[ThunderDump] Sections 为空"); return; }

            var rows = new List<Row>();
            foreach (object s in en)
            {
                if (s == null) continue;
                string name = _fName.GetValue(s) as string;
                if (string.IsNullOrEmpty(name)) continue;
                bool isMod = name.StartsWith("mod:", StringComparison.Ordinal);
                if (!isMod && !includeSystems) continue;

                double recent, recentMax;
                Recent(s, 20, out recent, out recentMax);
                rows.Add(new Row
                {
                    Name = name,
                    Avg = _mAvg.Invoke(s, null) is double a ? a : 0,
                    Max = _mMax.Invoke(s, null) is double b ? b : 0,
                    Calls = _mAvgCalls != null && _mAvgCalls.Invoke(s, null) is double c ? c : 0,
                    Recent = recent,
                    RecentMax = recentMax
                });
            }

            double frameAvg = _mAvgFrame != null && _mAvgFrame.Invoke(null, null) is double fa ? fa : 0;
            double frameMax = _mMaxFrame != null && _mMaxFrame.Invoke(null, null) is double fm ? fm : 0;
            double lowFps = _mOnePercentLow != null && _mOnePercentLow.Invoke(null, null) is double lo ? lo : 0;

            double modSum = 0, modRecentSum = 0, sysSum = 0;
            foreach (var r in rows)
                if (r.Name.StartsWith("mod:", StringComparison.Ordinal))
                { modSum += r.Avg; modRecentSum += r.Recent; }
                else sysSum += r.Avg;

            Plugin.Log.LogInfo("[ThunderDump] === 帧: 平均 " + frameAvg.ToString("F2")
                + "ms / 最大 " + frameMax.ToString("F2") + "ms / 1%low " + lowFps.ToString("F1")
                + "fps ｜ 段合计: mod " + modSum.ToString("F2") + " + 系统 " + sysSum.ToString("F2")
                + " ｜ 近10s mod " + modRecentSum.ToString("F2")
                + " ｜ 近300帧最大帧 " + RecentFrameMax(300).ToString("F2") + "ms");

            rows.Sort((x, y) => y.Avg.CompareTo(x.Avg));
            int take = Math.Min(Math.Max(1, topN), rows.Count);
            Emit("TOP" + take + "(150s平均 ms/采样帧)", rows.GetRange(0, take));

            var byRecent = new List<Row>(rows);
            byRecent.Sort((x, y) => y.Recent.CompareTo(x.Recent));
            Emit("近10s TOP" + Math.Min(10, byRecent.Count), byRecent.GetRange(0, Math.Min(10, byRecent.Count)));
        }

        private static void Emit(string title, List<Row> list)
        {
            var sb = new StringBuilder();
            int n = 0;
            foreach (var r in list)
            {
                if (n > 0 && n % 6 == 0)
                {
                    Plugin.Log.LogInfo("[ThunderDump] " + title + " ｜ " + sb);
                    sb.Length = 0;
                }
                if (sb.Length > 0) sb.Append(" ｜ ");
                sb.Append(r.Name).Append(' ').Append(r.Avg.ToString("F3"))
                  .Append(" (峰 ").Append(r.Max.ToString("F2"))
                  .Append(", 调用 ").Append(r.Calls.ToString("F1"))
                  .Append(", 近10s ").Append(r.Recent.ToString("F2"))
                  .Append("/峰 ").Append(r.RecentMax.ToString("F2")).Append(')');
                n++;
            }
            if (sb.Length > 0) Plugin.Log.LogInfo("[ThunderDump] " + title + " ｜ " + sb);
        }
    }
}
