using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace CuGuard;

[BepInPlugin("com.local.cuguard", "CU Guard", "1.24.0")]
public class Plugin : BaseUnityPlugin
{
	internal static ManualLogSource Log;

	internal static bool TrimOnLoad;

	private static ConfigEntry<bool> _unlockFps;

	private static ConfigEntry<int> _targetFps;

	private static ConfigEntry<int> _maxQueued;

	private static ConfigEntry<int> _fpsCap;

	private static ConfigEntry<bool> _imeGuard;

	private static ConfigEntry<bool> _prewarm;

	private static ConfigEntry<bool> _ccLocalize;

	private static ConfigEntry<bool> _dedupeRecipes;
	private static ConfigEntry<bool> _trimSave;
	private static ConfigEntry<bool> _fixStimRecipe;

	private static ConfigEntry<bool> _refreshAfterCraft;

	private static IntPtr _savedImc;

	private static IntPtr _hwnd;

	internal static readonly HashSet<string> SeenPrefabs = new HashSet<string>(StringComparer.Ordinal);

	internal static bool NeedRecipeRefresh;

	internal static bool NeedDynamicRefresh;

	private static MethodInfo _mDynamic;

	private static MethodInfo _mCancelBuild;

	private static bool _dynamicTried;

	private static readonly Dictionary<string, string> CcNames = new Dictionary<string, string>(StringComparer.Ordinal)
	{
		{ "Anti-grav coil", "反重力线圈" },
		{ "Arrow", "箭" },
		{ "Battery pack", "电池组" },
		{ "Broken arrow", "断箭" },
		{ "Broken plastic arrow", "破损塑料箭" },
		{ "Clean towel", "干净毛巾" },
		{ "Electric machete", "电动砍刀" },
		{ "Enhanced limb wraps", "强化肢体绷带" },
		{ "Fuel dispenser", "燃料加注器" },
		{ "Large gravBag", "大型重力背包" },
		{ "Liquid material pack", "液体材料包" },
		{ "Makeshift bow", "简易弓" },
		{ "Makeshift water jug", "简易水壶" },
		{ "Makeshift workbench", "简易工作台" },
		{ "Medical syringe", "医用注射器" },
		{ "Metal bow", "金属弓" },
		{ "Mind reboot device", "意识重启装置" },
		{ "Placeholder", "占位物" },
		{ "Plastic arrow", "塑料箭" },
		{ "Plastic explosive pack", "塑胶炸药包" },
		{ "Portable grill", "便携烤炉" },
		{ "Precision component", "精密部件" },
		{ "Precision workbench", "精密工作台" },
		{ "Quantitative injector", "定量注射器" },
		{ "Quiver", "箭袋" },
		{ "Recharge belt", "充电腰带" },
		{ "Small foliage bag", "小型植物袋" },
		{ "Small medicine bottle", "小药瓶" },
		{ "Titanium bow", "钛合金弓" },
		{ "Transparent spray bottle", "透明喷雾瓶" },
		{ "Wooden building pack", "木质建材包" },
		{ "Workbench", "工作台" }
	};

	private static float _lastCraftTime;

	private static float _pendingSince;

	private static string WarmListPath => Path.Combine(Paths.ConfigPath, "CuGuard_prewarm.txt");

	private void Awake()
	{
		//IL_011d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0127: Expected O, but got Unknown
		//IL_0193: Unknown result type (might be due to invalid IL or missing references)
		//IL_01a1: Expected O, but got Unknown
		Log = Logger;
		try
		{
			_unlockFps = Config.Bind<bool>("性能", "UnlockFps", true, "解除垂直同步与帧率上限，让游戏跑满硬件");
			_targetFps = Config.Bind<int>("性能", "TargetFps", 0, "目标帧率；0 = 不限制（跟随硬件能力）");
			_maxQueued = Config.Bind<int>("性能", "MaxQueuedFrames", 2, "CPU 最多提前排队的帧数；1 延迟最低但更容易顿，2~3 更平滑");
			_imeGuard = Config.Bind<bool>("输入", "DisableIme", true, "禁用窗口的输入法关联（中文输入法不再介入游戏，避免输入法引起的卡顿）");
			_refreshAfterCraft = Config.Bind<bool>("修复", "RefreshRecipeAfterCraft", true, "合成后自动刷新配方列表（修复 CraftingTweaks 合成后需手动刷新才显示新配方）");
			_fixStimRecipe = Config.Bind<bool>("修复", "FixStimRecipeDrain", true,
				"修复绝地潜兵针管合成后立即消失（原版会清空容器液体并把耐久归零）");

			_trimSave = Config.Bind<bool>("修复", "TrimSaveRecipeData", false,
				"读档前把存档里的配方状态数组裁到当前配方数量（会改写存档，谨慎开启；备份为 save.sv.cubak）");
			TrimOnLoad = _trimSave.Value;

			_dedupeRecipes = Config.Bind<bool>("修复", "DedupeRecipes", true,
				"清理重复配方（同一产物+同一材料+同一智力要求只保留一条）");

			_ccLocalize = Config.Bind<bool>("汉化", "LocalizeCasualtiesCraft", true, "补译 CasualtiesCraft 的硬编码英文物品名（该模组不读语言文件）");
			_prewarm = Config.Bind<bool>("性能", "PrewarmItemPrefabs", false, "进世界后预加载所有物品 prefab，把首次使用成本挪到加载阶段（会增加几秒加载时间）");
			_fpsCap = Config.Bind<int>("性能", "FpsCap", 0, "帧率上限；0 = 跟随 TargetFps 设置。建议略低于显示器刷新率（如 144Hz 设 140）可减少顿挫");
			ApplyFrameRate();
			Harmony h = new Harmony("com.local.cuguard");
			int patched = 0;
			Type type = AccessTools.TypeByName("CUCoreUtils");
			if (type != null)
			{
				MethodInfo method = type.GetMethod("TalkElectronic", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, new Type[2]
				{
					typeof(string),
					typeof(Item)
				}, null);
				if (method != null)
				{
					h.Patch((MethodBase)method, new HarmonyMethod(AccessTools.Method(typeof(Guards), "TalkElectronicPrefix", (Type[])null, (Type[])null)), (HarmonyMethod)null, (HarmonyMethod)null, (HarmonyMethod)null, (HarmonyMethod)null);
					patched++;
					Logger.LogInfo((object)"已加护栏: CUCoreUtils.TalkElectronic（物品为空时跳过）");
				}
			}
			Guards.TryStep(Logger, ref patched, "UeiPanel.DescribeVisualState", delegate
			{
				//IL_0055: Unknown result type (might be due to invalid IL or missing references)
				//IL_0063: Expected O, but got Unknown
				//IL_0098: Unknown result type (might be due to invalid IL or missing references)
				//IL_00a6: Expected O, but got Unknown
				Type type3 = AccessTools.TypeByName("UeiPanel") ?? AccessTools.TypeByName("UiPanel");
				MethodInfo methodInfo3 = type3?.GetMethod("DescribeVisualState", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
				if (methodInfo3 == null)
				{
					return false;
				}
				h.Patch((MethodBase)methodInfo3, new HarmonyMethod(AccessTools.Method(typeof(Guards), "DescribeGuard", (Type[])null, (Type[])null)), (HarmonyMethod)null, (HarmonyMethod)null, (HarmonyMethod)null, (HarmonyMethod)null);
				MethodInfo method2 = type3.GetMethod("Hide", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
				if (method2 != null)
				{
					h.Patch((MethodBase)method2, new HarmonyMethod(AccessTools.Method(typeof(Guards), "CanvasAlive", (Type[])null, (Type[])null)), (HarmonyMethod)null, (HarmonyMethod)null, (HarmonyMethod)null, (HarmonyMethod)null);
				}
				return true;
			});
			Guards.TryStep(Logger, ref patched, "UeiRuntime.Tick（画布失效时重置面板）", delegate
			{
				//IL_008e: Unknown result type (might be due to invalid IL or missing references)
				//IL_009c: Expected O, but got Unknown
				Type type2 = AccessTools.TypeByName("UeiRuntime") ?? AccessTools.TypeByName("UiRuntime");
				MethodInfo methodInfo2 = type2?.GetMethod("Tick", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new Type[2]
				{
					typeof(string),
					typeof(PlayerCamera)
				}, null) ?? type2?.GetMethod("Tick", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
				if (methodInfo2 == null)
				{
					return false;
				}
				h.Patch((MethodBase)methodInfo2, new HarmonyMethod(AccessTools.Method(typeof(Guards), "ResetDeadPanel", (Type[])null, (Type[])null)), (HarmonyMethod)null, (HarmonyMethod)null, (HarmonyMethod)null, (HarmonyMethod)null);
				return true;
			});
			Guards.TryStep(Logger, ref patched, "Recipe.resultSprite（容器类用袋子图标）", delegate
			{
				//IL_004c: Unknown result type (might be due to invalid IL or missing references)
				//IL_0059: Expected O, but got Unknown
				MethodInfo methodInfo = typeof(Recipe).GetProperty("resultSprite", BindingFlags.Instance | BindingFlags.Public)?.GetGetMethod();
				if (methodInfo == null)
				{
					return false;
				}
				h.Patch((MethodBase)methodInfo, (HarmonyMethod)null, new HarmonyMethod(AccessTools.Method(typeof(Guards), "ResultSpritePostfix", (Type[])null, (Type[])null)), (HarmonyMethod)null, (HarmonyMethod)null, (HarmonyMethod)null);
				return true;
			});
			if (_imeGuard.Value)
			{
				((MonoBehaviour)this).StartCoroutine(ImeGuardLoop());
			}
			if (_prewarm.Value)
			{
				((MonoBehaviour)this).StartCoroutine(PrewarmItems());
			}
			if (_ccLocalize.Value)
			{
				((MonoBehaviour)this).StartCoroutine(LocalizeCasualtiesCraft());
			}
			PatchLoadHook(h);
			if (_fixStimRecipe.Value) StartCoroutine(FixStimRecipeLoop());
			PatchRecipeRefresh(h);
			PatchCreateRecorder(h);
			if (_dedupeRecipes.Value) PatchRecipeDedupe(h);
			try
			{
				var regType = AccessTools.TypeByName("ConsoleCommandRegistry");
				var reg = regType?.GetMethod("Register",
					BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
					null, new[] { typeof(string), typeof(string), typeof(Action) }, null);
				reg?.Invoke(null, new object[]
				{
					"recipdump", "导出同产物重复配方的明细",
					new Action(() => DumpDuplicates(null))
				});
			}
			catch { }

			((MonoBehaviour)this).StartCoroutine(FixSpriteSorting());
			((MonoBehaviour)this).StartCoroutine(PatchCraftingTweaks(h));
			((MonoBehaviour)this).StartCoroutine(DumpAmmoIds());
			((MonoBehaviour)this).StartCoroutine(ScanMissingIcons());
			if (patched == 0)
			{
				Logger.LogWarning((object)"没有找到可加护栏的方法，插件空转");
			}
		}
		catch (Exception ex)
		{
			Logger.LogError((object)("加护栏失败: " + ex.Message));
		}
	}

	private static Type FindType(string simpleName)
	{
		Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
		foreach (Assembly assembly in assemblies)
		{
			try
			{
				Type[] types = assembly.GetTypes();
				foreach (Type type in types)
				{
					if (type != null && type.Name == simpleName)
					{
						return type;
					}
				}
			}
			catch
			{
			}
		}
		return null;
	}

	private IEnumerator PatchCraftingTweaks(Harmony h)
	{
		Type ui = null;
		for (int i = 0; i < 600; i++)
		{
			ui = FindType("CraftingTweaksUi");
			if (ui != null)
			{
				break;
			}
			if (i > 0 && i % 60 == 0)
			{
				Logger.LogInfo((object)("仍在等待 CraftingTweaks 加载（已 " + i + " 秒）"));
			}
			yield return (object)new WaitForSecondsRealtime(1f);
		}
		if (ui == null)
		{
			Logger.LogWarning((object)"未找到 CraftingTweaks，跳过");
			yield break;
		}
		Logger.LogInfo((object)("已找到类型: " + ui.FullName));
		MethodInfo method = ui.GetMethod("SafeRecipeResultSprite", BindingFlags.Static | BindingFlags.NonPublic);
		if (method != null)
		{
			h.Patch((MethodBase)method, (HarmonyMethod)null, new HarmonyMethod(AccessTools.Method(typeof(Guards), "LiquidSpritePostfix", (Type[])null, (Type[])null)), (HarmonyMethod)null, (HarmonyMethod)null, (HarmonyMethod)null);
			Logger.LogInfo((object)"已加护栏: SafeRecipeResultSprite（液体用彩色水滴）");
		}
		else
		{
			Logger.LogWarning((object)"未找到 SafeRecipeResultSprite");
		}
		MethodInfo method2 = ui.GetMethod("ApplyFavoriteIconStyle", BindingFlags.Static | BindingFlags.NonPublic);
		if (method2 != null)
		{
			h.Patch((MethodBase)method2, (HarmonyMethod)null, new HarmonyMethod(AccessTools.Method(typeof(Guards), "FavoriteLiquidPostfix", (Type[])null, (Type[])null)), (HarmonyMethod)null, (HarmonyMethod)null, (HarmonyMethod)null);
			Logger.LogInfo((object)"已加护栏: ApplyFavoriteIconStyle（收藏页液体原色）");
		}
		else
		{
			Logger.LogWarning((object)"未找到 ApplyFavoriteIconStyle");
		}
		MethodInfo method3 = ui.GetMethod("RecipeIconColor", BindingFlags.Static | BindingFlags.NonPublic);
		if (method3 != null)
		{
			h.Patch((MethodBase)method3, (HarmonyMethod)null, new HarmonyMethod(AccessTools.Method(typeof(Guards), "LiquidColorPostfix", (Type[])null, (Type[])null)), (HarmonyMethod)null, (HarmonyMethod)null, (HarmonyMethod)null);
			Logger.LogInfo((object)"已加护栏: RecipeIconColor（液体保留原色）");
		}
		else
		{
			Logger.LogWarning((object)"未找到 RecipeIconColor");
		}
	}

	private IEnumerator FixSpriteSorting()
	{
		for (int i = 0; i < 60; i++)
		{
			Camera val = null;
			try
			{
				val = Camera.main;
			}
			catch
			{
			}
			if ((Object)(object)val != (Object)null)
			{
				try
				{
					bool flag = (int)val.transparencySortMode != 3;
					val.transparencySortMode = (TransparencySortMode)3;
					val.transparencySortAxis = new Vector3(0f, 1f, 0f);
					if (flag)
					{
						Logger.LogInfo((object)"已设置相机排序: 按 Y 轴（消除精灵闪烁）");
					}
					break;
				}
				catch (Exception ex)
				{
					Logger.LogWarning((object)("设置排序失败: " + ex.Message));
				}
			}
			yield return (object)new WaitForSecondsRealtime(0.5f);
		}
	}

	private void ApplyFrameRate()
	{
		try
		{
			if (_unlockFps.Value)
			{
				QualitySettings.vSyncCount = 0;
				int num = ((_fpsCap.Value > 0) ? _fpsCap.Value : _targetFps.Value);
				Application.targetFrameRate = ((num <= 0) ? (-1) : num);
				QualitySettings.maxQueuedFrames = Mathf.Clamp(_maxQueued.Value, 1, 4);
				Logger.LogInfo((object)("帧率已解锁: vsync=0, target=" + ((Application.targetFrameRate < 0) ? "不限" : Application.targetFrameRate.ToString()) + ", maxQueued=" + QualitySettings.maxQueuedFrames));
			}
		}
		catch (Exception ex)
		{
			Logger.LogWarning((object)("解锁帧率失败: " + ex.Message));
		}
	}

	[DllImport("imm32.dll")]
	private static extern IntPtr ImmAssociateContext(IntPtr hWnd, IntPtr hIMC);

	[DllImport("imm32.dll")]
	private static extern IntPtr ImmGetContext(IntPtr hWnd);

	[DllImport("imm32.dll")]
	private static extern bool ImmReleaseContext(IntPtr hWnd, IntPtr hIMC);

	[DllImport("user32.dll")]
	private static extern IntPtr GetForegroundWindow();

	private IEnumerator ImeGuardLoop()
	{
		yield return (object)new WaitForSecondsRealtime(3f);
		for (int i = 0; i < 30; i++)
		{
			try
			{
				IntPtr foregroundWindow = GetForegroundWindow();
				if (foregroundWindow != IntPtr.Zero)
				{
					_hwnd = foregroundWindow;
					IntPtr intPtr = ImmGetContext(foregroundWindow);
					if (intPtr != IntPtr.Zero)
					{
						ImmReleaseContext(foregroundWindow, intPtr);
						_savedImc = ImmAssociateContext(foregroundWindow, IntPtr.Zero);
						Logger.LogInfo((object)"已隔离输入法（IME 不再介入游戏输入）");
						break;
					}
				}
			}
			catch (Exception ex)
			{
				Logger.LogWarning((object)("输入法隔离失败: " + ex.Message));
				break;
			}
			yield return (object)new WaitForSecondsRealtime(1f);
		}
	}

	private void OnApplicationQuit()
	{
		try
		{
			if (_hwnd != IntPtr.Zero && _savedImc != IntPtr.Zero)
			{
				ImmAssociateContext(_hwnd, _savedImc);
			}
		}
		catch
		{
		}
		SaveWarmList();
	}

	private static void SaveWarmList()
	{
		try
		{
			if (SeenPrefabs.Count != 0)
			{
				Directory.CreateDirectory(Paths.ConfigPath);
				File.WriteAllLines(WarmListPath, new List<string>(SeenPrefabs).ToArray());
			}
		}
		catch
		{
		}
	}

	private static List<string> LoadWarmList()
	{
		try
		{
			if (!File.Exists(WarmListPath))
			{
				return new List<string>();
			}
			return new List<string>(File.ReadAllLines(WarmListPath));
		}
		catch
		{
			return new List<string>();
		}
	}

	private static void CallDynamicRefresh()
	{
		try
		{
			if (!_dynamicTried)
			{
				_dynamicTried = true;
				Type type = AccessTools.TypeByName("CraftingTweaks.CraftingTweaksUi");
				if (type != null)
				{
					_mDynamic = type.GetMethod("RefreshDynamic", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, new Type[1] { typeof(PlayerCamera) }, null);
					_mCancelBuild = type.GetMethod("CancelRecipeRowBuild", BindingFlags.Static | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
				}
			}
			if (!(_mDynamic == null))
			{
				PlayerCamera main = PlayerCamera.main;
				if (!((Object)(object)main == (Object)null))
				{
					_mDynamic.Invoke(null, new object[1] { main });
				}
			}
		}
		catch
		{
		}
	}

	private void PatchRecipeRefresh(Harmony h)
	{
		//IL_0060: Unknown result type (might be due to invalid IL or missing references)
		//IL_006d: Expected O, but got Unknown
		if (!_refreshAfterCraft.Value)
		{
			return;
		}
		try
		{
			MethodInfo methodInfo = AccessTools.TypeByName("Recipe")?.GetMethod("TryMake", BindingFlags.Instance | BindingFlags.Public);
			if (methodInfo == null)
			{
				Logger.LogWarning((object)"未找到 Recipe.TryMake，合成刷新补丁跳过");
				return;
			}
			h.Patch((MethodBase)methodInfo, (HarmonyMethod)null, new HarmonyMethod(AccessTools.Method(typeof(Guards), "TryMakePost", (Type[])null, (Type[])null)), (HarmonyMethod)null, (HarmonyMethod)null, (HarmonyMethod)null);
			Logger.LogInfo((object)"已挂合成刷新补丁（Recipe.TryMake）");
		}
		catch (Exception ex)
		{
			Logger.LogWarning((object)("合成刷新补丁失败: " + ex.Message));
		}
	}

	private void PatchCreateRecorder(Harmony h)
	{
		//IL_006d: Unknown result type (might be due to invalid IL or missing references)
		//IL_007a: Expected O, but got Unknown
		try
		{
			int num = 0;
			MethodInfo[] methods = typeof(Utils).GetMethods();
			foreach (MethodInfo methodInfo in methods)
			{
				if (methodInfo.Name != "Create")
				{
					continue;
				}
				ParameterInfo[] parameters = methodInfo.GetParameters();
				if (parameters.Length != 0 && !(parameters[0].ParameterType != typeof(string)))
				{
					try
					{
						h.Patch((MethodBase)methodInfo, (HarmonyMethod)null, new HarmonyMethod(AccessTools.Method(typeof(Guards), "CreateRecorderPost", (Type[])null, (Type[])null)), (HarmonyMethod)null, (HarmonyMethod)null, (HarmonyMethod)null);
						num++;
					}
					catch
					{
					}
				}
			}
			if (num > 0)
			{
				Logger.LogInfo((object)("已记录世界物件生成（" + num + " 个重载）"));
			}
		}
		catch
		{
		}
	}

	private static bool IsEnglish()
	{
		try
		{
			return (Locale.currentLang?.name ?? "").IndexOf("english", StringComparison.OrdinalIgnoreCase) >= 0;
		}
		catch
		{
			return false;
		}
	}

	/// <summary>
	/// 只过滤「显示列表」，绝不删除 Recipes.recipes 里的条目：
	/// 存档 SavedRecipeData 是按数组下标存 (hasMadeBefore, INT) 的，
	/// 删除条目会让下标错位、并在数量变少时触发 IndexOutOfRange。
	/// </summary>
	private void PatchRecipeDedupe(Harmony h)
	{
		try
		{
			var m = typeof(Recipes).GetMethod("GetVisibleRecipes",
				BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Item) }, null);
			if (m == null) { Logger.LogWarning("未找到 GetVisibleRecipes，跳过去重"); return; }

			h.Patch(m, postfix: new HarmonyMethod(
				AccessTools.Method(typeof(Guards), nameof(Guards.VisibleRecipesPost))));
			Logger.LogInfo("已挂配方去重（仅显示层）");
		}
		catch (Exception e) { Logger.LogWarning("配方去重补丁失败: " + e.Message); }
	}

	/// <summary>
	/// 读档前把 savedRecipeData 裁到当前配方数量，避免游戏用存档长度索引当前列表越界。
	/// 先备份为 save.sv.cubak。
	/// </summary>
	internal static void TrimSavedRecipeData()
	{
		var lg = Log;
		try
		{
			string path = Application.persistentDataPath + "\\save.sv";
			if (!System.IO.File.Exists(path)) return;
			if (Recipes.recipes == null || Recipes.recipes.Count == 0) return;

			byte[] raw = System.IO.File.ReadAllBytes(path);
			string json = Unzip(raw);
			var obj = Newtonsoft.Json.Linq.JObject.Parse(json);
			var saved = obj["savedRecipeData"]?["saved"] as Newtonsoft.Json.Linq.JArray;
			if (saved == null) return;

			int need = Recipes.recipes.Count;
			if (saved.Count <= need) return;

			int before = saved.Count;
			lg?.LogInfo("[存档] 准备裁剪配方状态：" + before + " → " + need);
			System.IO.File.Copy(path, path + ".cubak", true);
			while (saved.Count > need) saved.RemoveAt(saved.Count - 1);
			System.IO.File.WriteAllBytes(path, Zip(obj.ToString(Newtonsoft.Json.Formatting.None)));
			lg?.LogInfo("[存档] 配方记录 " + before + " → " + need + " 条（避免读档越界）");
		}
		catch (Exception e) { lg?.LogWarning("[存档] 裁剪失败（不影响读档）: " + e.Message); }
	}

	private static string Unzip(byte[] data)
	{
		using (var input = new System.IO.MemoryStream(data))
		using (var gz = new System.IO.Compression.GZipStream(input, System.IO.Compression.CompressionMode.Decompress))
		using (var reader = new System.IO.StreamReader(gz, System.Text.Encoding.UTF8))
			return reader.ReadToEnd();
	}

	private static byte[] Zip(string text)
	{
		using (var output = new System.IO.MemoryStream())
		{
			using (var gz = new System.IO.Compression.GZipStream(output, System.IO.Compression.CompressionLevel.Optimal))
			using (var writer = new System.IO.StreamWriter(gz, System.Text.Encoding.ASCII))
				writer.Write(text);
			return output.ToArray();
		}
	}

	/// <summary>
	/// 原版 RecipeResult.SpawnResult 对「结果是容器」的配方会：
	///   component4.stack = new List&lt;LiquidStack&gt;();  component3.condition = 0f;
	/// 针管 destroyAtZeroCondition=true → 合成完立刻销毁。
	/// 原版自己的容器配方都设了 dontDrainResultLiquid=true，这里替它补上。
	/// </summary>
	private IEnumerator FixStimRecipeLoop()
	{
		string[] ids = { "stim", "stim_exp" };

		for (int round = 0; round < 8; round++)
		{
			yield return new WaitForSecondsRealtime(round == 0 ? 8f : 10f);
			int fixedCount = 0;
			try
			{
				var list = Recipes.recipes;
				if (list == null) continue;
				foreach (var r in list)
				{
					if (r?.result == null) continue;
					bool hit = false;
					foreach (var id in ids)
						if (r.result.id == id) { hit = true; break; }
					if (!hit) continue;

					if (!r.result.dontDrainResultLiquid)
					{
						r.result.dontDrainResultLiquid = true;
						fixedCount++;
					}
				}
			}
			catch { }

			if (fixedCount > 0)
				Logger.LogInfo("[修复] 针管配方已设为保留内容物 " + fixedCount + " 条");
		}
	}

	/// <summary>读档前让 GunPack 立即注册枪械，避免存档里的枪解析失败</summary>
	internal static void EnsureGunPackRegistered()
	{
		try
		{
			var t = AccessTools.TypeByName("GunPack.Plugin");
			var m = t?.GetMethod("EnsureRegisteredNow",
				BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
			m?.Invoke(null, null);
		}
		catch { }
	}

	private void PatchLoadHook(Harmony h)
	{
		try
		{
			var t = AccessTools.TypeByName("SaveSystem");
			var m = t?.GetMethod("TryLoadGame", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
			if (m == null) { Logger.LogWarning("未找到 SaveSystem.TryLoadGame"); return; }

			h.Patch(m, prefix: new HarmonyMethod(
				AccessTools.Method(typeof(Guards), nameof(Guards.BeforeLoad))));
			Logger.LogInfo("已挂读档前置补丁（确保枪械已注册）");
		}
		catch (Exception e) { Logger.LogWarning("读档前置补丁失败: " + e.Message); }
	}

	private void PatchLoadTrim(Harmony h)
	{
		try
		{
			var t = AccessTools.TypeByName("SaveSystem");
			var m = t?.GetMethod("TryLoadGame", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
			if (m == null) { Logger.LogWarning("未找到 SaveSystem.TryLoadGame，跳过存档裁剪"); return; }

			h.Patch(m, prefix: new HarmonyMethod(
				AccessTools.Method(typeof(Guards), nameof(Guards.TrimBeforeLoad))));
			Logger.LogInfo("已挂读档裁剪补丁（SaveSystem.TryLoadGame）");
		}
		catch (Exception e) { Logger.LogWarning("读档裁剪补丁失败: " + e.Message); }
	}

	/// <summary>导出同产物重复配方的明细，用于定位差异</summary>
	internal static void DumpDuplicates(string filter)
	{
		var lg = Log;
		if (lg == null) return;
		try
		{
			var list = Recipes.recipes;
			if (list == null) { lg.LogWarning("配方表为空"); return; }

			var groups = new Dictionary<string, List<Recipe>>(StringComparer.Ordinal);
			foreach (var r in list)
			{
				if (r == null || r.result == null) continue;
				if (!string.IsNullOrEmpty(filter) && r.result.id != filter) continue;
				string key = r.result.id;
				if (!groups.TryGetValue(key, out var g)) { g = new List<Recipe>(); groups[key] = g; }
				g.Add(r);
			}

			int shown = 0;
			foreach (var kv in groups)
			{
				if (kv.Value.Count < 2) continue;
				shown++;
				lg.LogInfo("=== " + kv.Key + " 共 " + kv.Value.Count + " 条 ===");
				for (int i = 0; i < kv.Value.Count; i++)
				{
					var r = kv.Value[i];
					var sb = new System.Text.StringBuilder();
					sb.Append("  #").Append(i + 1).Append(" INT=").Append(r.INT);
					sb.Append(" amount=").Append(r.result.amount);
					sb.Append(" liquid=").Append(r.result.isLiquid);
					sb.Append(" cond=").Append(r.result.resultCondition);
					sb.Append(" items=").Append(r.items != null ? r.items.Count : 0).Append(" [");
					if (r.items != null)
						foreach (var it in r.items)
						{
							if (it == null) { sb.Append("null,"); continue; }
							sb.Append(it.isLiquid ? "L:" : "S:");
							sb.Append(it.specific ? it.specificId : (it.quality != null ? "Q:" + it.quality.id + "/" + it.quality.amount : "?"));
							sb.Append("(min ").Append(it.minimumCondition.ToString("0.00"));
							if (it.destroyItem) sb.Append(",destroy");
							if (it.noMaxCondition) sb.Append(",nomax");
							sb.Append("), ");
						}
					sb.Append("]");
					lg.LogInfo(sb.ToString());
				}
			}
			if (shown == 0) lg.LogInfo("没有发现同产物重复的配方" + (string.IsNullOrEmpty(filter) ? "" : "（筛选 " + filter + "）"));
		}
		catch (Exception e) { lg.LogWarning("导出失败: " + e.Message); }
	}

	private IEnumerator LocalizeCasualtiesCraft()
	{
		yield return (object)new WaitForSecondsRealtime(8f);
		int rounds = 0;
		while (true)
		{
			if (!IsEnglish())
			{
				int num = 0;
				try
				{
					if (Item.GlobalItems != null)
					{
						foreach (KeyValuePair<string, ItemInfo> globalItem in Item.GlobalItems)
						{
							ItemInfo value = globalItem.Value;
							if (value != null)
							{
								string fullName = value.fullName;
								if (!string.IsNullOrEmpty(fullName) && CcNames.TryGetValue(fullName, out var value2))
								{
									value.fullName = value2;
									num++;
								}
							}
						}
					}
				}
				catch
				{
				}
				if (rounds == 0)
				{
					Logger.LogInfo((object)("[补充汉化] CasualtiesCraft 物品名替换 " + num + " 个"));
				}
				rounds++;
			}
			yield return (object)new WaitForSecondsRealtime(rounds < 3 ? 12f : 30f);
		}
	}

	private IEnumerator PrewarmItems()
	{
		yield return (object)new WaitForSecondsRealtime(8f);
		int num = 0;
		int num2 = 0;
		Stopwatch stopwatch = Stopwatch.StartNew();
		try
		{
			HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);
			if (Item.GlobalItems != null)
			{
				foreach (KeyValuePair<string, ItemInfo> globalItem in Item.GlobalItems)
				{
					hashSet.Add(globalItem.Key);
				}
			}
			int num3 = 0;
			foreach (string item in LoadWarmList())
			{
				if (!string.IsNullOrEmpty(item) && hashSet.Add(item))
				{
					num3++;
				}
			}
			Logger.LogInfo((object)("[预加载] 待加载 " + hashSet.Count + " 个（其中上次见过的世界物件 " + num3 + " 个）"));
			foreach (string item2 in hashSet)
			{
				num2++;
				try
				{
					if ((Object)(object)Resources.Load<GameObject>(item2) != (Object)null)
					{
						num++;
					}
				}
				catch
				{
				}
				_ = num2 & 0xF;
			}
		}
		catch
		{
		}
		Logger.LogInfo((object)("[预加载] 完成 " + num + "/" + num2 + "，耗时 " + stopwatch.ElapsedMilliseconds + "ms；本次生成的世界物件将在退出时记入缓存"));
	}

	private void Update()
	{
		if (NeedDynamicRefresh)
		{
			NeedDynamicRefresh = false;
			CallDynamicRefresh();
		}
		if (!NeedRecipeRefresh)
		{
			return;
		}
		float unscaledTime = Time.unscaledTime;
		if (_pendingSince <= 0f)
		{
			_pendingSince = unscaledTime;
		}
		if (!(unscaledTime - _pendingSince >= 0.1f))
		{
			return;
		}
		NeedRecipeRefresh = false;
		_pendingSince = 0f;
		try
		{
			PlayerCamera main = PlayerCamera.main;
			if ((Object)(object)main == (Object)null)
			{
				return;
			}
			FieldInfo fieldInfo = AccessTools.Field(typeof(PlayerCamera), "recipeObjects");
			if (!(fieldInfo != null) || fieldInfo.GetValue(main) != null)
			{
				try
				{
					_mCancelBuild?.Invoke(null, null);
				}
				catch
				{
				}
				main.RefreshRecipeList();
			}
		}
		catch
		{
		}
	}

	private IEnumerator ScanMissingIcons()
	{
		for (int i = 0; i < 12; i++)
		{
			yield return (object)new WaitForSeconds(1.5f);
		}
		try
		{
			if (!(typeof(Item).GetField("GlobalItems", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null) is IDictionary dictionary))
			{
				yield break;
			}
			List<string> list = new List<string>();
			int num = 0;
			foreach (DictionaryEntry item in dictionary)
			{
				string text = item.Key as string;
				object value = item.Value;
				if (text == null || value == null || !value.GetType().Name.Contains("Custom"))
				{
					continue;
				}
				num++;
				try
				{
					GameObject val = Utils.Create(text, (Vector2)Vector3.zero, 0f);
					if ((Object)(object)val == (Object)null)
					{
						list.Add(text + "(创建失败)");
						continue;
					}
					SpriteRenderer componentInChildren = val.GetComponentInChildren<SpriteRenderer>();
					if ((Object)(object)componentInChildren == (Object)null || (Object)(object)componentInChildren.sprite == (Object)null)
					{
						list.Add(text);
					}
					Object.Destroy((Object)(object)val);
				}
				catch (Exception ex)
				{
					list.Add(text + "(" + ex.GetType().Name + ")");
				}
			}
			if (list.Count == 0)
			{
				Logger.LogInfo((object)("图标自检: 检查 " + num + " 个模组物品，全部有图标"));
				yield break;
			}
			Logger.LogWarning((object)("图标自检: " + list.Count + "/" + num + " 个物品缺少图标 → " + string.Join(", ", list.ToArray())));
		}
		catch (Exception ex2)
		{
			Logger.LogWarning((object)("图标自检失败: " + ex2.Message));
		}
	}

	private IEnumerator DumpAmmoIds()
	{
		for (int i = 0; i < 20; i++)
		{
			yield return (object)new WaitForSeconds(1.5f);
		}
		try
		{
			if (!(typeof(Item).GetField("GlobalItems", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null) is IDictionary dictionary))
			{
				Logger.LogWarning((object)"物品表为空，无法列出弹药 ID");
				yield break;
			}
			List<string> list = new List<string>();
			foreach (object key in dictionary.Keys)
			{
				if (key is string text && Regex.IsMatch(text, "(?i)ammo|shell|round|bullet|mag|12g|556|9mm|762"))
				{
					list.Add(text);
				}
			}
			list.Sort();
			Logger.LogInfo((object)("[弹药ID] 共 " + list.Count + " 条: " + string.Join(", ", list.ToArray())));
		}
		catch (Exception ex)
		{
			Logger.LogWarning((object)("列出弹药 ID 失败: " + ex.Message));
		}
	}
}
