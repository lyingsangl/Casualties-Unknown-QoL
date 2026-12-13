# 已定决策

| 日期 | 决策 | 依据 |
|---|---|---|
| 2026-12-13 | 禁用 `VariantOrganisms.dll`（移动到 `plugins_disabled`，可逆） | 二分 A/B：FPS 39~45→70+，spider 137→68 |
| 2026-12-13 | 保留 NPC Mod，不停用、不降频弹壳收集器 | npcperf 1.5~1.8% 帧预算；用户明确要求不关 HUD |
| 2026-12-13 | 关停诊断类插件（Thunder / ThunderLogDump / NpcHudOpt / 探针） | 排查收口，去掉工具自身开销 |
| 2026-12-13 | 排查顺序改为「先二分，再定量」 | 8 轮测量未定位，2 轮二分定案 |
| 2026-12-13 | 不追 MoreCUItem / 炮塔类实体方向 | 用户明确表态 |
| 2026-12-13 | 协作主通道改为**文件式异步队列**（`communication/`），mailbox 降为备用；**`.txt` 为权威正本，`.md` 为阅读副本** | 用户决定让研究侧 AI 接管电脑发消息并研究游戏本体；澄清「我的意思是 txt 不会被截断」——md 长文本会被截断，txt 保证全文完整 |
| 2026-12-13 | `CUTrueMultithreading` 不仓促立项，先做 CU-0001 只读可行性验证（主线程 API 调用面清单） | 【游戏验证】瓶颈是主线程原生 Update 与实体数量，mod 补丁层仅约 1%，Unity API 基本要求主线程 |

新增决策请追加一行，并注明依据是 `【源码确认】` 还是 `【游戏验证】`。
| 2026-12-13 | 「多线程 8 倍」推测不成立；不直接立项 CUTrueMultithreading，先做 CU-0001 只读可行性盘点 | 【源码确认】SpiderHandler 满是 Unity API、选点几乎无计算量、生成已是协程分帧；【游戏验证】npcperf 决策 0~2ms、探针三项合计约 133ms/s、物理降幅 68% > 脚本 51% |
| 2026-12-13 | 「存档已损坏」红字是 UI 误报，不改存档、不追 mod 性能方向 | 【源码确认】CuSaveManager.ResolveContinueLabelText 按钮标签 + Together 的 HasSave MP 重定向路径不一致；【磁盘验证】7 个 .sv 全部 gzip+JSON 可解析；【排除】NPC mod 与最近 48h 各 mod 均不参与 |
| 2026-12-13 | 存档未损坏；只做纯新增根目录 save.sv 消 UI 误报，不动 mp_save 与 211 个存档位、不改第三方 mod | 【磁盘验证】42502-6-1797070287.sv 的 ZIP 内 9 文件与 mp_save 逐字节一致；【源码确认】红字为 TryReadVanillaSavePreview 写死根目录、回档中止为 PlayerCamera.main 为空；先备份 17 条目 + 一键回滚 |
