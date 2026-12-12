using System;
using System.Collections;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using System.Collections.Generic;

namespace CuGuard;

internal static class Guards
{
	private static FieldInfo _canvasField;

	private static bool _canvasFieldTried;

	private static IDictionary _liquidRegistry;

	private static FieldInfo _panelField;

	private static FieldInfo _attachedField;

	private static bool _resetLogged;

	private static FieldInfo CanvasField
	{
		get
		{
			if (_canvasFieldTried)
			{
				return _canvasField;
			}
			_canvasFieldTried = true;
			try
			{
				Type type = AccessTools.TypeByName("UeiPanel") ?? AccessTools.TypeByName("UiPanel");
				if (type != null)
				{
					_canvasField = AccessTools.Field(type, "_canvas");
				}
			}
			catch
			{
			}
			return _canvasField;
		}
	}

	internal static void TryStep(ManualLogSource log, ref int patched, string label, Func<bool> action)
	{
		try
		{
			if (action())
			{
				patched++;
				log.LogInfo((object)("已加护栏: " + label));
			}
			else
			{
				log.LogInfo((object)("跳过（未找到目标）: " + label));
			}
		}
		catch (Exception ex)
		{
			log.LogWarning((object)("加护栏失败 " + label + ": " + ex.Message));
		}
	}

	internal static bool DescribeGuard(object __instance, ref string __result)
	{
		try
		{
			object? obj = CanvasField?.GetValue(__instance);
			if ((Object)((obj is Object) ? obj : null) == (Object)null)
			{
				__result = "";
				return false;
			}
		}
		catch
		{
		}
		return true;
	}

	internal static bool TryLiquidColor(string id, out Color color)
	{
		//IL_0001: Unknown result type (might be due to invalid IL or missing references)
		//IL_0093: Unknown result type (might be due to invalid IL or missing references)
		//IL_0098: Unknown result type (might be due to invalid IL or missing references)
		color = default(Color);
		try
		{
			if (id == null)
			{
				return false;
			}
			if (_liquidRegistry == null)
			{
				_liquidRegistry = AccessTools.Field(AccessTools.TypeByName("Liquids"), "Registry")?.GetValue(null) as IDictionary;
			}
			if (_liquidRegistry == null || !_liquidRegistry.Contains(id))
			{
				return false;
			}
			object obj = _liquidRegistry[id];
			FieldInfo fieldInfo = obj?.GetType().GetField("color");
			if (fieldInfo == null)
			{
				return false;
			}
			color = (Color)fieldInfo.GetValue(obj);
			return true;
		}
		catch
		{
			return false;
		}
	}

	internal static void LiquidSpritePostfix(Recipe recipe, ref (Sprite, Color) __result)
	{
		//IL_00e3: Unknown result type (might be due to invalid IL or missing references)
		//IL_00bc: Unknown result type (might be due to invalid IL or missing references)
		try
		{
			if (recipe?.result == null || !TryLiquidColor(recipe.result.id, out var color))
			{
				return;
			}
			string text = null;
			try
			{
				if (Item.GlobalItems != null && Item.GlobalItems.TryGetValue(recipe.result.id, out var value) && value != null)
				{
					text = value.category;
				}
			}
			catch
			{
			}
			if (!string.IsNullOrEmpty(text) && text != "liquid")
			{
				GameObject val = Resources.Load<GameObject>(recipe.result.id);
				SpriteRenderer val2 = (((Object)(object)val != (Object)null) ? val.GetComponentInChildren<SpriteRenderer>(true) : null);
				if ((Object)(object)val2 != (Object)null && (Object)(object)val2.sprite != (Object)null)
				{
					__result = (val2.sprite, Color.white);
					return;
				}
			}
			Sprite val3 = Resources.Load<Sprite>("Sprites/droplet");
			if ((Object)(object)val3 != (Object)null)
			{
				__result = (val3, color);
			}
		}
		catch
		{
		}
	}

	internal static void FavoriteLiquidPostfix(Image icon, Recipe recipe, Sprite baseSprite, Color baseColor)
	{
		//IL_0037: Unknown result type (might be due to invalid IL or missing references)
		try
		{
			if (!((Object)(object)icon == (Object)null) && recipe?.result != null && TryLiquidColor(recipe.result.id, out var _))
			{
				icon.sprite = baseSprite;
				((Graphic)icon).color = baseColor;
			}
		}
		catch
		{
		}
	}

	internal static void LiquidColorPostfix(Recipe recipe, Color baseColor, ref Color __result)
	{
		//IL_0025: Unknown result type (might be due to invalid IL or missing references)
		//IL_0026: Unknown result type (might be due to invalid IL or missing references)
		try
		{
			if (recipe?.result != null && TryLiquidColor(recipe.result.id, out var _))
			{
				__result = baseColor;
			}
		}
		catch
		{
		}
	}

	internal static void ResetDeadPanel(object __instance)
	{
		try
		{
			if (__instance == null)
			{
				return;
			}
			Type type = __instance.GetType();
			if (_panelField == null)
			{
				_panelField = AccessTools.Field(type, "_panel");
				_attachedField = AccessTools.Field(type, "_attachedCanvas");
			}
			object? obj = _attachedField?.GetValue(__instance);
			Object val = (Object)((obj is Object) ? obj : null);
			if (!(val != (Object)null) && (!(val == (Object)null) || _attachedField?.GetValue(__instance) != null))
			{
				_panelField?.SetValue(__instance, null);
				_attachedField?.SetValue(__instance, null);
				if (!_resetLogged)
				{
					_resetLogged = true;
					Plugin.Log.LogInfo((object)"UEI 面板画布已失效，引用已重置（后续会自动重建）");
				}
			}
		}
		catch
		{
		}
	}

	/// <summary>显示层去重：同产物 + 同数量 + 同液体 + 同 INT 只保留第一条</summary>
	internal static void VisibleRecipesPost(ref List<Recipe> __result)
	{
		try
		{
			if (__result == null || __result.Count < 2) return;

			var seen = new HashSet<string>(StringComparer.Ordinal);
			var keep = new List<Recipe>(__result.Count);
			foreach (var r in __result)
			{
				if (r == null || r.result == null) { keep.Add(r); continue; }
				string key = r.result.id + "|" + r.result.amount + "|" + (r.result.isLiquid ? "L" : "S") + "|" + r.INT;
				if (seen.Add(key)) keep.Add(r);
			}
			if (keep.Count != __result.Count)
			{
				if (!_dedupeLogged)
				{
					_dedupeLogged = true;
					Plugin.Log?.LogInfo("[配方] 显示层过滤重复 " + (__result.Count - keep.Count) + " 条");
				}
				__result = keep;
			}
		}
		catch { }
	}

	private static bool _dedupeLogged;

	internal static void BeforeLoad()
	{
		try { Plugin.EnsureGunPackRegistered(); } catch { }
		try { if (Plugin.TrimOnLoad) Plugin.TrimSavedRecipeData(); } catch { }
	}

	internal static void TrimBeforeLoad()
	{
		try { Plugin.TrimSavedRecipeData(); } catch { }
	}

	internal static void TryMakePost()
	{
		try
		{
			Plugin.NeedDynamicRefresh = true;
			Plugin.NeedRecipeRefresh = true;
		}
		catch
		{
		}
	}

	internal static void CreateRecorderPost(object[] __args)
	{
		try
		{
			string text = ((__args != null && __args.Length != 0) ? (__args[0] as string) : null);
			if (!string.IsNullOrEmpty(text) && Plugin.SeenPrefabs.Count < 800)
			{
				Plugin.SeenPrefabs.Add(text);
			}
		}
		catch
		{
		}
	}

	internal static void ResultSpritePostfix(Recipe __instance, ref (Sprite, Color) __result)
	{
		//IL_00b7: Unknown result type (might be due to invalid IL or missing references)
		try
		{
			if (__instance?.result == null || !__instance.result.isLiquid)
			{
				return;
			}
			string id = __instance.result.id;
			if (string.IsNullOrEmpty(id))
			{
				return;
			}
			// 关键：id 本身是一个液体（Liquids.Registry 里有），就用原版液滴图标。
			// 生理盐水/止痛药这类既是液体又有同名容器物品，绝不能拿容器贴图。
			try
			{
				if (Liquids.Registry != null && Liquids.Registry.ContainsKey(id))
				{
					return;
				}
			}
			catch
			{
			}

			string text = null;
			try
			{
				if (Item.GlobalItems != null && Item.GlobalItems.TryGetValue(id, out var value) && value != null)
				{
					text = value.category;
				}
			}
			catch
			{
			}
			if (!string.IsNullOrEmpty(text) && !(text == "liquid"))
			{
				GameObject val = Resources.Load<GameObject>(id);
				SpriteRenderer val2 = (((Object)(object)val != (Object)null) ? val.GetComponentInChildren<SpriteRenderer>(true) : null);
				if ((Object)(object)val2 != (Object)null && (Object)(object)val2.sprite != (Object)null)
				{
					__result = (val2.sprite, Color.white);
				}
			}
		}
		catch
		{
		}
	}

	internal static bool CanvasAlive(object __instance)
	{
		try
		{
			object? obj = CanvasField?.GetValue(__instance);
			return (Object)((obj is Object) ? obj : null) != (Object)null;
		}
		catch
		{
			return true;
		}
	}

	internal static bool KeepColor(object[] __args, ref Color __result)
	{
		//IL_0003: Unknown result type (might be due to invalid IL or missing references)
		//IL_0008: Unknown result type (might be due to invalid IL or missing references)
		//IL_0019: Unknown result type (might be due to invalid IL or missing references)
		//IL_001a: Unknown result type (might be due to invalid IL or missing references)
		try
		{
			Color val = (Color)__args[0];
			val.a = (float)__args[2];
			__result = val;
			return false;
		}
		catch
		{
			return true;
		}
	}

	internal static bool SkipLog()
	{
		return false;
	}

	public static bool TalkElectronicPrefix(Item item)
	{
		return (Object)(object)item != (Object)null;
	}
}
