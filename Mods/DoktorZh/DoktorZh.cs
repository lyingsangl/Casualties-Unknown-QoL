using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace DoktorZh
{
    /// <summary>
    /// DoktorMod 汉化补丁。
    ///
    /// DoktorMod 没有本地化机制，326 条界面文字全部硬编码在 dll 里。
    /// 这里不改它的 dll，而是在 IL 层替换字符串常量（Ldstr 指令），
    /// 这样 $"{...}" 这类插值也能正确翻译。
    /// </summary>
    [BepInPlugin("com.local.doktorzh", "Doktor 汉化", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        private static Harmony _harmony;
        private bool _installed;

        private void Awake()
        {
            _harmony = new Harmony("com.local.doktorzh");
            Logger.LogInfo("[Doktor 汉化] 已加载，等待 DoktorMod 就绪");
        }

        private void Update()
        {
            if (_installed) return;
            try
            {
                var asm = FindDoktorAssembly();
                if (asm == null) return;
                _installed = Install(asm);
            }
            catch (Exception e)
            {
                Logger.LogWarning("[Doktor 汉化] 安装失败: " + e.Message);
                _installed = true;
            }
        }

        private static Assembly FindDoktorAssembly()
        {
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (a.GetName().Name == "DoktorMod") return a;
            }
            return null;
        }

        private bool Install(Assembly asm)
        {
            var transpiler = new HarmonyMethod(
                AccessTools.Method(typeof(Plugin), nameof(Transpile)));

            int ok = 0, fail = 0;
            foreach (var type in asm.GetTypes())
            {
                if (type == null) continue;
                MethodInfo[] methods;
                try
                {
                    methods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                                              BindingFlags.Instance | BindingFlags.Static |
                                              BindingFlags.DeclaredOnly);
                }
                catch { continue; }

                foreach (var m in methods)
                {
                    if (m == null || m.IsAbstract || !m.HasMethodBody()) continue;
                    try
                    {
                        _harmony.Patch(m, transpiler: transpiler);
                        ok++;
                    }
                    catch
                    {
                        // 部分方法（迭代器、异步状态机）无法处理 IL，跳过即可
                        fail++;
                    }
                }
            }

            Logger.LogInfo("[Doktor 汉化] 已处理 " + ok + " 个方法（跳过 " + fail + " 个），词典 " + Zh.Count + " 条");
            return true;
        }

        /// <summary>IL 层替换字符串常量</summary>
        private static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions)
        {
            foreach (var ins in instructions)
            {
                if (ins.opcode == OpCodes.Ldstr && ins.operand is string s)
                {
                    if (Zh.TryGetValue(s, out var cn)) ins.operand = cn;
                }
                yield return ins;
            }
        }

        // ================= 词典 =================
        private static readonly Dictionary<string, string> Zh =
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
            ["Above 10 drains blood. Above 30 can infect limbs, add internal bleeding, and damage tissue."] = "高于 10 会持续失血。高于 30 可能感染肢体、引发内出血并损伤组织。",
            ["Above 41 is dying, above 41.5 critical, and above 42 drains brain health."] = "高于 41 进入濒死，高于 41.5 为危重，高于 42 会持续损伤脑健康。",
            ["Above 80 contributes to fibrillation. Above 90 can roll embolism."] = "高于 80 会诱发心室颤动。高于 90 可能触发栓塞。",
            ["Actual"] = "实际值",
            ["Actual opiate reception: "] = "实际阿片接收量: ",
            ["Adds native side moodles for fixed-duration medical and drug effects."] = "为固定时长的医疗与药物效果添加原生状态图标。",
            ["Adjust the body doll overlay."] = "调整身体人偶浮层。",
            ["Adrenaline"] = "肾上腺素",
            ["Adrenaline mask"] = "肾上腺素遮蔽",
            ["Adrenaline support is active"] = "肾上腺素支持已生效",
            ["Advanced fibrillation"] = "重度心室颤动",
            ["Always shows the opiate candlestick meter on the health panel hidden-vitals overlay, even when no opiate amount or tolerance is present."] = "在健康面板的隐藏体征浮层上始终显示阿片蜡烛图，即使当前没有阿片量或耐受度。",
            ["Amiodarone"] = "胺碘酮",
            ["Amount"] = "数量",
            ["Anti-radiation medicine"] = "抗辐射药",
            ["Antibiotic"] = "抗生素",
            ["Antibiotic coverage"] = "抗生素覆盖",
            ["Antibiotics"] = "抗生素",
            ["Antidepressants"] = "抗抑郁药",
            ["Antirad"] = "抗辐射",
            ["Antivenom to clear reservoir: "] = "清除储量的抗毒血清: ",
            ["Arrhythmia treatment is active"] = "心律失常治疗已生效",
            ["At -75 or below, the medical cutoff is failed."] = "低于 -75 时医疗判定为失败。",
            ["Attached"] = "已附着",
            ["Awake"] = "清醒",
            ["BLOOD"] = "血液",
            ["Bandage minigame"] = "绷带小游戏",
            ["Base drain"] = "基础消耗",
            ["Base happiness"] = "基础心情",
            ["Base happiness also slowly normalizes toward 0."] = "基础心情也会缓慢回归 0。",
            ["Base normalization"] = "基础回归",
            ["Base sleep regen"] = "基础睡眠恢复",
            ["Below 35% you can normally choose to sleep. Normal wake target for "] = "低于 35% 通常可以选择入睡。正常醒来目标为 ",
            ["Below 40 lowers encumbrance cap. Below 0 thickens blood. Above 175 hurts brain and can force fibrillation."] = "低于 40 会降低负重上限。低于 0 会使血液黏稠。高于 175 会损伤大脑并可能强制心室颤动。",
            ["Best cap direction"] = "最佳上限方向",
            ["Bio-chem exposure is causing harm"] = "生化暴露正在造成伤害",
            ["Bio-chem ingestion"] = "生化摄入",
            ["Bleach ingestion"] = "漂白剂摄入",
            ["Bleed"] = "出血",
            ["Bleed drain"] = "出血消耗",
            ["Bleed multiplier"] = "出血倍率",
            ["Bleeding"] = "出血",
            ["Bleeding drain"] = "出血消耗",
            ["Blood drain"] = "血液消耗",
            ["Blood loss"] = "失血",
            ["Blood oxygen"] = "血氧",
            ["Blood oxygen ceiling: "] = "血氧上限: ",
            ["Blood pressure"] = "血压",
            ["Blood pressure lowering effect is active"] = "降压效果已生效",
            ["Blood pressure mult"] = "血压倍率",
            ["Blood pressure raising effect is active"] = "升压效果已生效",
            ["Blood regen"] = "血液再生",
            ["Blood viscosity"] = "血液黏度",
            ["Blood viscosity target: "] = "血液黏度目标: ",
            ["Blood volume"] = "血容量",
            ["Blood-pressure factor: x"] = "血压系数: x",
            ["Body doll overlay"] = "身体人偶浮层",
            ["Body infection total"] = "全身感染总量",
            ["Bottom"] = "底部",
            ["Brain damage effects can happen below 95%."] = "低于 95% 时可能出现脑损伤效果。",
            ["Brain drain"] = "脑力消耗",
            ["Brain dying"] = "脑死亡进程",
            ["Brain health"] = "脑健康",
            ["Braingrow"] = "脑部生长",
            ["Caffeine"] = "咖啡因",
            ["Caustic ingestion is causing harm"] = "腐蚀性物质摄入正在造成伤害",
            ["Chance"] = "概率",
            ["Change"] = "变化",
            ["Chart"] = "图表",
            ["Chloroform"] = "氯仿",
            ["Clearance ETA"] = "清除预计时间",
            ["Clearing"] = "清除中",
            ["Clothing"] = "衣物",
            ["Clotting"] = "凝血",
            ["Clotting speed"] = "凝血速度",
            ["Clotting support is active"] = "凝血支持已生效",
            ["Cold recovery"] = "寒冷恢复",
            ["Content"] = "内容",
            ["Current"] = "当前",
            ["Current "] = "当前 ",
            ["Current clotting rate: "] = "当前凝血速率: ",
            ["Current effects:"] = "当前效果：",
            ["Current tracking reservoir: "] = "当前追踪储量: ",
            ["Current: "] = "当前: ",
            ["Diagnostics overlay"] = "诊断浮层",
            ["Direct change"] = "直接变化",
            ["Disinfection"] = "消毒",
            ["Displayed net"] = "显示净值",
            ["Drain"] = "消耗",
            ["Drift"] = "漂移",
            ["Drink"] = "饮用",
            ["Dying check starts above 60."] = "高于 60 开始濒死判定。",
            ["Dying warning: below 80 or above 170. Critical: below 70."] = "濒死警告：低于 80 或高于 170。危重：低于 70。",
            ["EMBOLISM FOUND"] = "检出栓塞",
            ["EMBOLISM RISK"] = "栓塞风险",
            ["Emaciated"] = "极度消瘦",
            ["Embolism detected"] = "检测到栓塞",
            ["Embolism risk"] = "栓塞风险",
            ["Empty"] = "空",
            ["Encumbrance cap"] = "负重上限",
            ["Endpoint"] = "终点",
            ["Energy"] = "精力",
            ["Energy also affects immunity, stamina recovery, body heat, and consciousness."] = "精力同时影响免疫力、耐力恢复、体温与意识。",
            ["Epinephrine"] = "肾上腺素",
            ["External total"] = "外部总量",
            ["Extreme heat"] = "极热",
            ["Extreme thirst"] = "极度口渴",
            ["Fentanyl: "] = "芬太尼: ",
            ["Fibrillation"] = "心室颤动",
            ["Forced fibrillation flag"] = "强制心室颤动标记",
            ["Fracture/dislocation"] = "骨折/脱臼",
            ["Frame"] = "帧",
            ["Growing"] = "生长中",
            ["Health visibility"] = "生命体征可见性",
            ["Hearing loss"] = "听力损失",
            ["Heart rate"] = "心率",
            ["Heart-rate target: -"] = "心率目标: -",
            ["Hemothorax cap"] = "血胸上限",
            ["Heroin: "] = "海洛因: ",
            ["High-grade stimulant"] = "强效兴奋剂",
            ["High-opiate drain"] = "高阿片消耗",
            ["Horizontal offset from the native minigame item/percentage text to the syringe liquid readout."] = "从原版小游戏物品/百分比文字到注射器液体读数的水平偏移。",
            ["Horror"] = "恐惧",
            ["How much of each moodle badge the custom medicine/item sprite should fill."] = "自定义药品/物品图标应填满状态徽章的比例。",
            ["Hunger"] = "饥饿",
            ["Hunger drain"] = "饥饿消耗",
            ["Immunity"] = "免疫",
            ["Immunity effect"] = "免疫效果",
            ["Immunity factor"] = "免疫系数",
            ["Immunity penalty"] = "免疫惩罚",
            ["Infection pain target"] = "感染疼痛目标",
            ["Infection speed curve value: "] = "感染速度曲线值: ",
            ["Infinite last stand"] = "无限最后抵抗",
            ["Ingested oxyline"] = "摄入的氧林",
            ["Inject"] = "注射",
            ["Insulation"] = "保温",
            ["Internal"] = "内部",
            ["Keeps the body doll visible while the inventory/radial hover UI is open."] = "打开物品栏/环形悬停界面时保持身体人偶可见。",
            ["L/min"] = "升/分",
            ["Label"] = "标签",
            ["Last stand"] = "最后抵抗",
            ["Last stand has not rolled. It rolls when the character is alive, unconscious, and brain health reaches 15 or lower."] = "最后抵抗尚未判定。当角色存活、昏迷且脑健康降至 15 或以下时触发。",
            ["Last stand is disabled by the multiplayer server setting."] = "最后抵抗已被多人服务器设置禁用。",
            ["Last stand rolled"] = "最后抵抗已判定",
            ["Last stand rolled and failed. This character normally receives no further roll during the run."] = "最后抵抗判定失败。本局中该角色通常不会再获得判定机会。",
            ["Last stand rolled successfully earlier, but its five-minute recovery surge has ended."] = "最后抵抗此前判定成功，但五分钟的恢复激增已经结束。",
            ["Last stand rolled successfully. The recovery surge has "] = "最后抵抗判定成功。恢复激增还剩 ",
            ["Layer"] = "层",
            ["Limb force drives hand usability, leg movement contribution, and selected-limb health panel force."] = "肢体力量决定手部可用性、腿部移动贡献以及所选肢体的健康面板数值。",
            ["Limb healing"] = "肢体愈合",
            ["Limb infection"] = "肢体感染",
            ["Limb multiplier"] = "肢体倍率",
            ["Limb strength"] = "肢体力量",
            ["Low oxygen"] = "低氧",
            ["Low stamina"] = "低耐力",
            ["Low-grade stimulant"] = "弱效兴奋剂",
            ["MP authority"] = "多人权威",
            ["MP last stand allowed"] = "允许多人最后抵抗",
            ["Medical-grade stimulant"] = "医用级兴奋剂",
            ["Medicine"] = "药物",
            ["Metabolic heat"] = "代谢产热",
            ["Mindwipe"] = "洗脑",
            ["Mood drain"] = "心情消耗",
            ["Mood stabilizing effect is active"] = "情绪稳定效果已生效",
            ["Moodle tiers: 10 / 50 / 80. Lower total limb infection to 100 or less to make septic shock recede."] = "状态阈值：10 / 50 / 80。将肢体感染总量降至 100 或以下可让感染性休克消退。",
            ["Morphine: "] = "吗啡: ",
            ["Movement mult"] = "移动倍率",
            ["Muscle"] = "肌肉",
            ["Naltrexone"] = "纳曲酮",
            ["Natural decay"] = "自然衰减",
            ["Natural wound clotting: "] = "自然伤口凝血: ",
            ["Negative mood"] = "负面心情",
            ["Net change"] = "净变化",
            ["Next bucket in"] = "距下一档",
            ["Next threshold"] = "下一阈值",
            ["No limb infection data is available."] = "暂无肢体感染数据。",
            ["Normal"] = "正常",
            ["Not infected"] = "未感染",
            ["OD now"] = "当前过量",
            ["OD tiers: 5 / 20 / 50 / 80."] = "过量阈值：5 / 20 / 50 / 80。",
            ["OPIATE"] = "阿片",
            ["Obese"] = "肥胖",
            ["Opiate exposure"] = "阿片暴露",
            ["Opiate reception"] = "阿片接收量",
            ["Opiates"] = "阿片类",
            ["Opioid antagonist effect is active"] = "阿片拮抗效果已生效",
            ["Opium: "] = "鸦片: ",
            ["Oral oxyline exposure is harming the lungs"] = "口服氧林暴露正在损伤肺部",
            ["Over-encumbered"] = "超重",
            ["Overweight"] = "偏胖",
            ["Oxygen"] = "氧气",
            ["Oxygen cap"] = "氧上限",
            ["Oxygenation support is active"] = "氧合支持已生效",
            ["Oxyline"] = "氧林",
            ["PRESS"] = "按压",
            ["Pain drain"] = "疼痛消耗",
            ["Pain relief"] = "止痛",
            ["Pain shock"] = "疼痛休克",
            ["Pain/adrenaline"] = "疼痛/肾上腺素",
            ["Painkillers: "] = "止痛药: ",
            ["Positive viscosity"] = "黏度正效应",
            ["Pressure"] = "压力",
            ["Pressure actual / reference"] = "压力 实际值 / 参考值",
            ["Pressure factor"] = "压力系数",
            ["Pressure response"] = "压力响应",
            ["Procoagulant"] = "促凝剂",
            ["Progress"] = "进度",
            ["Progress rises while a factor is active and arrests at 100%."] = "因子生效期间进度上升，达到 100% 时停止。",
            ["Pulmonary embolism"] = "肺栓塞",
            ["Pulmonary embolism detected."] = "检测到肺栓塞。",
            ["Pulse"] = "脉搏",
            ["RES multiplier"] = "抗性倍率",
            ["Radiation"] = "辐射",
            ["Radiation sickness is being treated"] = "辐射病正在接受治疗",
            ["Radiation target"] = "辐射目标",
            ["Raw / clamped"] = "原始值 / 限幅值",
            ["Reception"] = "接收量",
            ["Recovery ETA"] = "恢复预计时间",
            ["Regen"] = "再生",
            ["Release"] = "释放",
            ["Reservoir recovery: -"] = "储量恢复: -",
            ["Residual infection clearing"] = "残余感染清除中",
            ["Respiration"] = "呼吸",
            ["Respiration moves toward 40 at 15/s"] = "呼吸以 15/秒 趋向 40",
            ["Respiration moves toward 70 at 15/s"] = "呼吸以 15/秒 趋向 70",
            ["Right"] = "右",
            ["Run setting"] = "本局设置",
            ["STROKE"] = "中风",
            ["Saved body doll center X position in canvas units from the top-left anchor."] = "已保存的身体人偶中心 X 位置（画布单位，以左上角为锚点）。",
            ["Saved body doll center Y position in canvas units from the top-left anchor."] = "已保存的身体人偶中心 Y 位置（画布单位，以左上角为锚点）。",
            ["Saved body doll scale."] = "已保存的身体人偶缩放。",
            ["Sedative effect is active"] = "镇静效果已生效",
            ["Select a limb for force details."] = "选择一个肢体查看力量详情。",
            ["Shows a small health-panel-style body doll while normal gameplay UI is active."] = "正常游戏界面下显示一个小型健康面板风格的身体人偶。",
            ["Shows bleed, skin, and muscle treatment progress during bandage and bruise-kit minigames."] = "在绷带与淤伤包小游戏中显示出血、皮肤与肌肉的处理进度。",
            ["Shows infection indicators immediately when infection is present instead of waiting for the vanilla 25% reveal threshold."] = "存在感染时立即显示感染指示，而不必等到原版 25% 的显示阈值。",
            ["Shows syringe liquid remaining and total injected per liquid component during the syringe minigame."] = "在注射器小游戏中按液体成分显示剩余量与已注射总量。",
            ["Sickness"] = "疾病",
            ["Sickness drain"] = "疾病消耗",
            ["Sickness target"] = "疾病目标",
            ["Size of bleed/infection/fracture/etc status icons on the body doll before doll scaling is applied."] = "应用人偶缩放前，身体人偶上出血/感染/骨折等状态图标的尺寸。",
            ["Sleep quality"] = "睡眠质量",
            ["Sleep-cycle setting"] = "睡眠周期设置",
            ["Sleeping"] = "睡眠中",
            ["Sleeping pills"] = "安眠药",
            ["Sodium nitroprusside"] = "硝普钠",
            ["Stable"] = "稳定",
            ["Stamina deficit"] = "耐力缺口",
            ["State"] = "状态",
            ["Stimulant effect is active"] = "兴奋剂效果已生效",
            ["Stroke"] = "中风",
            ["Stroke rolls begin above 180. Below 10 can cause brain failure when consciousness is under 5."] = "高于 180 开始中风判定。低于 10 且意识低于 5 时可能导致脑衰竭。",
            ["Stroke warning"] = "中风警告",
            ["Syringe minigame"] = "注射器小游戏",
            ["Target"] = "目标",
            ["Temperature"] = "体温",
            ["Temperature drain"] = "体温消耗",
            ["Thirst"] = "口渴",
            ["Thirst drain"] = "口渴消耗",
            ["Tiers: 2 / 25 / 55 / 90. Clotting reaches 0% at 20."] = "阈值：2 / 25 / 55 / 90。凝血在 20 时降至 0%。",
            ["Timed effect moodles"] = "限时效果图标",
            ["To 100%"] = "至 100%",
            ["To 95%"] = "至 95%",
            ["Tolerance"] = "耐受度",
            ["Toxin reservoir: "] = "毒素储量: ",
            ["Tracking"] = "追踪中",
            ["Trauma"] = "创伤",
            ["Trauma rises"] = "创伤上升",
            ["UNI-HEALTH "] = "统一生命监测 ",
            ["Unconscious"] = "昏迷",
            ["Underweight"] = "偏瘦",
            ["Unknown"] = "未知",
            ["Value"] = "数值",
            ["Vanilla reveal threshold: 25%. Moodle tiers: 25 / 40 / 60 / 80."] = "原版显示阈值：25%。状态阈值：25 / 40 / 60 / 80。",
            ["Vasopressin"] = "血管加压素",
            ["Vertical offset from the native minigame item/percentage text to the syringe liquid readout."] = "从原版小游戏物品/百分比文字到注射器液体读数的垂直偏移。",
            ["Very underweight"] = "严重偏瘦",
            ["Vessel tone"] = "血管张力",
            ["Viscosity cap"] = "黏度上限",
            ["Volume factor"] = "容量系数",
            ["Weight"] = "体重",
            ["Weight cap effect"] = "体重上限效果",
            ["Weight drift"] = "体重漂移",
            ["Well-fed gain"] = "饱食增益",
            ["Wet cooling"] = "湿冷降温",
            ["Wetness"] = "潮湿",
            ["While infected, body temperature rises toward 40.5C. Sepsis rises only while the attached-limb total exceeds 100."] = "感染期间体温趋向 40.5℃。仅当附着肢体感染总量超过 100 时败血症才会上升。",
            ["Widget"] = "控件",
            ["Withdrawal tiers: -5 / -15 / -25 / -34."] = "戒断阈值：-5 / -15 / -25 / -34。",
            };
    }
}
