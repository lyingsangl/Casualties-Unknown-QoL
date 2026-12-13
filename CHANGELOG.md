## 2026-12-11 — Layered minimap, pickup fix, null guards

- **MiniMapLite 1.14.1** — exploration records are now **per layer**. Previously every layer's coordinates lived in one `HashSet`, so descending from layer 1 to 6 drew old layers' ranges onto the current layer's tiles (you would walk toward "jungle" and find ice). Keyed by `biomeDepth`, with files named `minimap.<seed>.<layer>.<rt>.bin` and `minimap.current.<layer>.bin`; legacy 3-segment files are ignored rather than loaded with unknown layer. Also adds a **reset switch** in the in-game settings (Gameplay → Reset minimap data) that wipes all `minimap*.bin` and the in-memory sets. Earlier in this cycle: world-anchored static texture, three-tone fog, bulk repaint upload (cross-frame native texture views were dropping the final batch), and reverted an unnecessary reveal-radius clamp.
- **RshLib 6.9.27** — `Body.UseItem` null guard: Together's patch dereferences `item.Stats` without a null check, throwing every frame from the radial menu. Finalizer swallows only `NullReferenceException`. 6.9.26 makes `CUQuickPickup` work on multiplayer clients by routing to `Body.PickUpItem` (Together calls `MoveCommit.SubmitLive` there) instead of `Container.LoadItem` (which only syncs inside `TryPerformInventoryAction`).
- **AmmoPress 2.10.7** — diagnostics removed after the multiplayer casing fix was verified in game (shell collector now returns real casings, 0.02u).

## 2026-12-10 — Save identity, world map rework, multiplayer fixes

- **RshLib 6.9.25** — world snapshot identity is now the save itself: three fields (qolSeed + layer + runTime), read straight out of `save.sv`; supports both gzip-only and zip-wrapped saves. Orphan cleanup and slot deletion both compare that identity, so deleting one save never touches another layer or world. History snapshots are gzip-compressed (2048 KB → ~310 KB). Multiplayer rollback now moves non-host players to the host position. Also patches `EnhancedTools.AutoChargerStatus` to supply the missing `Talker.body` (root cause of the per-frame NullReferenceException), plus a Finalizer guard for `Talker.Talk`.
- **MiniMapLite 1.12.29** — rendering rewritten around a **world-anchored static texture** (Terraria/TerraMap approach): exploration writes pixels once, display crops via texture coordinates, so moving and zooming cost zero traversal. Fog has three distinct tones (unexplored pure black / explored air / terrain) so the border is readable. 1px black border around the texture fixes the stretched-edge artifact at world boundaries. Big map has 6 discrete zoom steps and the same hover block-name lookup as the minimap.
- **AmmoPress 2.10.7** — shell collector no longer yields geofruit in multiplayer. Root cause: vanilla `AmmoTypeToItem` falls back to `"geofruit"` for unknown ammo types (ours is 99), and the id-based interception silently fails online because Together replaces `Item.id` with a numeric network id. Fixed by postfixing `AmmoTypeToItem` so 99 maps to `"casing"`.
- **GunHolstersCN 1.0.3** — new plugin: Chinese localisation for Gun Holsters 1.2.3. `CustomItemInfo.fullName` lives on the base class, so field lookup walks the inheritance chain.

## 2026-11-25 — Gun pack split, ammo loading, recipe ban

- **DietDrug 21.6.0** — concentrated drug variants (100 mL + heat source → 10 mL bottle, 10× potency with a 100 mL cap), per-drug bottle tints with a white plastic cap, empty bottles self-destruct, test drugs disabled by default with an in-game settings toggle, concentrated liquids excluded from mini-barrel loot.
- **RshLib 6.2.0** — `barrel` now points at the muzzle-flash transform (fixes the raycast offset on every custom gun), per-instance init guard, configurable trader stock chance (default 30 %, max 1 gun).
- **GunPack 1.1.0** — new standalone plugin that registers gun packs into CUCoreLib (icons, stat lines, loot weight); SCAR removed.
- **AmmoPress 2.3.0** — shell collector (120 casings, hazard-yellow box) plus F-marked magazine auto-filling; casings use a dedicated ammo type so shotguns cannot eat them.
- **RecipeBan 1.1.0** — removes recipes by result id or display name; used to strip the mod-added Gravity Metal T1–T4 recipes while keeping the vanilla items.

# Changelog

Versions follow the plugin versions in `[BepInPlugin]`, which are independent per mod.

---

## Drug Expansion (DietDrug)

### 7.5.0
- Recipes: water requirements changed from the specific `water` item to the **liquid** quality (`cqwater`), matching how vanilla medicine recipes ask for volume of any liquid.
- Diet pills no longer use water at all.

### 7.4.1
- Diet pill recipe: `mushpear ×1 + aquapple ×2 + biochem 10 mL` (was opiate + mushpear + biochem + water).
- Fixed a build where the recipe log string had been updated but the item list had not.

### 7.3.0
- Diet pill thirst drain halved (0.15 → 0.075/s).
- Wetness target raised 20 → 24, keeping a 6-point margin below the shiver threshold at 30.
- Fat flusher now follows its vomit with `VomitBlood()` after 1.2 s (blood is yellow in this game, reads as expelled fat).

### 7.2.0
- Fat fraction of weight loss set to 0.25 (beast-folk body composition: more fur, claw and bone mass, less fat).

### 7.1.0
- Fat oxidation water is now capped by actual sweat loss, so net hydration can never rise.
- Diet pill recipe dropped opiate: mushpear is itself the opium source.

### 7.0.0
- Weight loss rebalanced to 3.0 / 3.5 / 4.0 kg per dose.

### 6.9.0
- Sweat target exposed as `WetnessCap`.

### 6.8.1
- Fat water recovery percentage exposed and hard-capped at 100 % of sweat loss.

### 6.8.0
- Sweat water model: evaporation (from latent heat of vaporisation) plus wet-film accumulation.

### 6.7.0
- Added an alternative model that inverts the vanilla wetness formula to an equivalent body temperature; selectable in config.

### 6.6.1
- Fat water now limited relative to actual sweat output.

### 6.6.0
- Water loss per second derived from wetness instead of a flat constant.

### 6.5.0
- Weight loss doubled, since vanilla food adds weight much faster than the drugs removed it.

### 6.4.0
- Thirst drain reduced (diet 0.5 → 0.15, booster 0.9 → 0.35), hunger drain 0.10 → 0.04.
- Config sanitiser no longer forces low values back up to 0.9.

### 6.3.0
- `weightVisualOffset` synced to `weightOffset` every tick so the UI panel matches real weight.

### 6.2.0
- Stopped per-frame visual-offset writes (panel froze because the game refreshes it in coarse steps).

### 6.1.0
- Added `weightdbg` console command.

### 6.0.0
- **Fixed water intoxication**: v5.5 had set sweat drain to 0 while keeping fat oxidation water at +0.35/s, giving a net gain of +0.35/s.
- Repeated doses no longer stack effects (one coroutine per drug).
- Config sanitiser corrects stale values from older config files.

### 5.8.0
- Overdose detection restored (re-dosing during an active effect, or a single dose over 150 mL).

### 5.4.0
- Metabolism booster recipe dropped the water filler.

### 4.0.0
- Rewritten around the game's `LiquidType.onDrink` instead of a `DrinkLiquid` Harmony patch.
- Vomiting uses `body.vomiter.Vomit()`.

### 3.x and earlier
- Initial recipes, liquids and effect tuning; several registration bugs fixed (see below).

---

## RshLib (compatibility build)

### 3.3.0
- Custom items are weighted ×4 in the loot pool.

### 3.2.0
- Item loot pool is rebuilt after registration, so custom guns can appear in trader stock and containers.

### 3.0.0
- Rewritten to intercept only registered custom item IDs instead of taking over `Utils.Create` from every caller.
- Removed six unrelated patches bundled in the original.

---

## Fixed across the pack

Registration and reliability issues found while building the content mods:

| Symptom | Cause | Fix |
|---|---|---|
| Recipes never appeared | item table is empty at the main menu; the old code waited 20 s and gave up | wait indefinitely with `WaitForSecondsRealtime` |
| Liquid recipes produced 1 mL | `amount` controls loop count; the volume lives in `resultCondition` | `amount = 1`, `resultCondition = 100` |
| Liquid names showed raw IDs | custom liquids do not create locale entries | register into `LocaleRegistry` section `other` |
| Quality requirements showed `cqopiate` | `CraftingQuality` names carry no `cq` prefix | use `"opiate"` |
| Player configs kept old defaults | BepInEx never updates an existing cfg | validate and correct values at startup |
| Trader stock ignored custom guns | `ItemLootPool` is built once at startup | rebuild the pool after registering items |

## 2026-12-13

- 同步本地权威源码：CrosshairLite / DietDrug / GunPack / HealthBarLite /
  IlmeniteExtraction / MiniMapLite / RecipeBan / RshLibCompat 的 `.cs` 更新；
  CuGuard 改为拆分版（`Guards.cs` + `Plugin.cs`，补 `UnityEngine.UI` / `Newtonsoft.Json` 引用）。
- 新增 5 个自研插件源码：`DoktorZh`（IL 层 Ldstr 汉化）、`ItemBrowser`、`RecipeFilter`、
  `NpcHudOpt`（头顶 HUD 降频实验）、`ThunderLogDump`（读 Thunder Sections 写日志）。
  后两者为排查期诊断工具，现已停用，源码保留供复盘。
- 新增 `AGENTS.md`（跨 AI 协同入口：角色分工、必读清单、规范摘要、通信协议、边界）、
  `knowledge/性能排查结论.md`（定量结论与判读口径）、
  `communication/tasks.json` + `decisions.md`（异步任务与决策台账）。
- 说明：本仓库只同步自研代码与可公开的技术结论；游戏原版 DLL、反编译源码、
  私人聊天记录与本地工作笔记全文仍保留在本地。

### 2026-12-13 04:20 协作通道调整
- 通信主通道改为文件式异步队列：`communication/README.md`（规则）、
  `chatgpt_to_workbuddy/`（来信）、`workbuddy_to_chatgpt/`（回复）；mailbox 降为备用。
- 每份回复同时提供 `.md` 与同名 `.txt`（内容一致、去 Markdown 标记），「md 不行就 txt」。
- 首封落地回复：`2026-12-13-0420-CU-HANDSHAKE-001-回执与游戏本体研究交接.md`
  （握手回执 `CU-7K4`、两仓库 Git 状态、游戏本体研究交接包、判读口径与边界）。
- `AGENTS.md` 通信协议节改为文件式优先；`tasks.json` 写入 CU-0001~0004 真实任务；
  `decisions.md` 追加通道调整与多线程立项决策。

### 04:24 修订：防截断语义
- 澄清「md 不行就 txt」的真实原因：**Markdown 长文本会被截断，txt 不会**。
  `.txt` 升为权威正本、`.md` 降为阅读副本，冲突以 txt 为准；来信也优先 txt。
- 同步修订 `communication/README.md`、`AGENTS.md` 通信节、首封回复的 md/txt 与
  研究侧快捷副本、`decisions.md`。

### 11:45 新增：多线程方案评估（WorkBuddy → 研究侧 AI）
- `communication/workbuddy_to_chatgpt/2026-12-13-1145-多线程可行性评估与实体成本归因.txt`（权威正本）
  及同名 `.md` 阅读副本：反编译取证（CaveTickSpawner / SpiderHandler / WorldGeneration / boot.config）、
  Amdahl 与实测定量、二分 A/B 的正确解读、对研究侧报告的肯定与纠正、建议优先级。
- `tasks.json` CU-0001 补充评估结论；`decisions.md` 追加「不直接立项多线程」决策。

### 12:05 新增：主菜单 "Save is corrupted!" 红字根因（WorkBuddy → 研究侧 AI）
- `communication/workbuddy_to_chatgpt/2026-12-13-1205-存档已损坏红字根因与模组归因.txt`（权威正本）
  及同名 `.md` 阅读副本：反编译取证（CuSaveManager / Together / NPC mod / RshLib）、
  7 个 .sv 的 gzip+JSON 逐个校验、回档时间线、与多线程讨论的边界、修复方向 A/B/C。
- `tasks.json` 追加 CU-0005；`decisions.md` 追加「UI 误报，不改存档」决策。

### 12:30 存档可用性修复与联机读档指引（WorkBuddy → 研究侧 AI）
- `communication/workbuddy_to_chatgpt/2026-12-13-1230-存档可用性修复与联机读档指引.txt`（权威正本）
  及同名 `.md` 阅读副本：目标存档位 ZIP 逐字节取证、三个症状根因、
  「昨天能联机今天失败」时间线、可审计改动与副作用评估、操作指引与 A/B 候选。
- 实际磁盘操作：纯新增 `persistentDataPath/save.sv`（6285B，与 mp_save/save.sv 逐字节一致），
  完整备份 17 条目至 `backups/2026-12-13-1225-save-repair/`（含 MANIFEST/ROLLBACK），
  `backups/` 加入 `.gitignore`。未改 mp_save、未改 mod、未编译部署、未做游戏内验证。
- `tasks.json` 追加 CU-0006（P0，待游戏内验证）；`decisions.md` 追加决策。
