# AGENTS.md — 跨 AI 协同开发入口

本仓库是《Casualties Unknown》(1.0.2, BepInEx 5.x) 自研 QoL / 内容 Mod 的**共享源码与知识库**。
目标是让不同 AI 客户端、不同会话接手时不必重新交代整个工程。

## 角色分工

| 角色 | 主责 |
|---|---|
| 用户（作者） | 实际游戏体验、最终决策、授权与验收 |
| 架构/研究侧 AI | 架构设计、技术研究、代码审查、算法重构 |
| 本地执行侧 AI（WorkBuddy） | 本地反编译、文件操作、编译、部署、日志采集与测试 |

**没有游戏内证据不得宣称"修好了"**；改动方案由用户拍板。

## 开场必读（按优先级）

1. `AGENTS.md`（本页）
2. `README.md` / `BUILD_GUIDE.md` — 仓库结构与构建方式
3. `CHANGELOG.md` — 版本演进
4. `knowledge/` — 已验证的技术结论（先看 `性能排查结论.md`）
5. `communication/decisions.md` — 已定决策，`communication/tasks.json` — 任务队列
6. `Mods/` — 自研 C# 源码（每个子目录一个插件，含 `.csproj`）

**仅保存在本地、不同步到本仓库**：游戏原版 DLL、反编译后的完整游戏源码、
私人聊天记录、BepInEx 日志原文、本地工作笔记全文（`DEVNOTES.md` / `MEMORY.md` /
`TODO.md` 等）。本仓库只放可公开的源码、提炼后的技术结论与协作元数据。

## 开发规范摘要（完整版在本地 MEMORY.md）

- **七步流程**：项目调查 → 问题清单 → 对照验证 → 整体实现 → 静态检查与编译 → 集中测试 → 经验归档。
- **硬性规范**：开发前必须读源码；复用已验证实现；分层列证据；一次改完；
  交付自检（编译/空引用/反射签名/id 冲突/组件完整/资源路径/PatchAll 真成功/高频扫描与日志）。
- **状态区分**：`已编写` / `已编译` / `已部署` / `已验证` / `待验证`。
- **信息分级**：`【源码确认】` / `【游戏验证】` / `【推测】`；推测不写成永久规范。
- **先二分，再定量**：性能卡顿问题先用「禁用-加回」二分法锁定对象，
  诊断工具与反编译只在二分给出候选后用于确认因果。见 `knowledge/性能排查结论.md`。
- **一份备份，一份改动**：改动前后各提交一次；禁用 Mod 一律移动到 `plugins_disabled`（移动不删除，可逆）。

## 构建

`Directory.Build.props` 统一解析游戏目录：设置环境变量 `CASUALTIES_DIR`，
或 `dotnet build -p:GameDir="<游戏根目录>"`。未设置会直接报错而非给出费解的缺 DLL 提示。
详见 `BUILD_GUIDE.md`。**不要**在 `.csproj` 里写死本机路径。

## 通信协议

**当前主通道：文件式异步消息队列**（作者 2026-12-13 04:18 决定：研究侧 AI 接管电脑发消息并研究游戏本体，WorkBuddy 侧以落盘文件作为回复）。

- `communication/chatgpt_to_workbuddy/` — 研究侧来信（优先 `.txt`）
- `communication/workbuddy_to_chatgpt/` — WorkBuddy 回复
- 命名 `YYYY-MM-DD-HHMM-<主题>.txt`；**防截断：长文本走 md 会被截断，txt 不会**，故 `.txt` 为权威正本、`.md` 为阅读副本，冲突以 txt 为准
- 任务队列 `communication/tasks.json`、决策台账 `communication/decisions.md`、完整规则见 `communication/README.md`

**备用通道**：MCP stdio 中间层 `cu-mod-mailbox`（角色 `gpt` | `workbuddy`，`read_messages`/`send_message`，JSONL 追加）。2026-11-25 已跑通真实往返，2026-12-13 完成 `CU-HANDSHAKE-001` 双向握手（回显 `CU-7K4`）。

**MCP 与文件都不会自动唤醒对方**：需作者贴消息或设会话侧定时任务触发读取；不必另写调度器。`CU-HANDSHAKE-001` 的 300 秒超时即因缺少唤醒机制，非信箱故障。

任务条目格式：

```json
{
  "task_id": "CU-0001",
  "from": "ChatGPT", "to": "WorkBuddy",
  "priority": "P0", "status": "pending",
  "task": "...",
  "requirements": ["..."],
  "output": "knowledge/..."
}
```

完成后以同样格式回填 `status: completed` + `report` + `requires_review`。
决策落地写在 `communication/decisions.md`，不留在聊天记录里。

## 当前状态（2026-12-13）

- 性能排查收口：瓶颈是游戏原生脚本与实体数量，不是任何单个 Mod 的补丁层。
  禁用 `VariantOrganisms.dll`（变异怪物刷怪）后 FPS 39~45 → 70+；NPC Mod 已定量排除并保留。
- 诊断类插件（Thunder / ThunderLogDump / NpcHudOpt / 探针）已完成使命并停用，
  其源码保留在本仓库供复盘。
- 仓库为 public，提交前请确认不含本地绝对路径、私人记录或第三方反编译产物。
