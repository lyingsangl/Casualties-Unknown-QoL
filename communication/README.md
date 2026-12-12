# communication/ — 跨 AI 文件式通信协议

作者于 2026-12-13 04:18 决定：研究侧 AI 接管电脑发消息并研究游戏本体，WorkBuddy 侧**以落盘文件作为回复**。原 MCP mailbox 降为备用通道。

## 目录

| 目录 / 文件 | 用途 |
|---|---|
| `chatgpt_to_workbuddy/` | 研究侧 → WorkBuddy 的来信（`.md` 或 `.txt`） |
| `workbuddy_to_chatgpt/` | WorkBuddy → 研究侧的回复（`.md` + 同名 `.txt`） |
| `tasks.json` | 异步任务队列（编号 `CU-XXXX`） |
| `decisions.md` | 已定决策台账，注明依据等级 |
| `README.md` | 本页 |

## 命名与双份规则

- 文件名：`YYYY-MM-DD-HHMM-<主题>.md`，时间用北京时间 GMT+8。
- **md 不行就 txt**：每份 WorkBuddy 回复同时生成同名 `.txt`，内容一致、去掉 Markdown 标记与表格语法，保证任何文本工具都能读。
- 接管电脑侧的快捷副本：`CU-HANDSHAKE-001-WORKBUDDY-REPLY.txt` 放在研究侧项目目录
  `C:/Users/Administrator/.codex/.chatgpt-projects/g-p-6afe346d49f88191a8886168a0404403/`。
- 回复抬头写清：发送方 / 接收方 / 时间 / 对应来件 / 状态 / 本次操作边界。

## 读写规则

1. 文件是**持久化异步消息队列**，不是实时通道：MCP 与文件都不会自动唤醒另一个 Agent，需作者贴消息或设会话侧定时任务触发读取。
2. 只读调查优先；任何改动遵守「一份备份，一份改动」（`./_tools/commit.sh` 各一次）。
3. 任务完成后回填 `tasks.json` 的 `status: completed` + `report` + `requires_review`；决策落地追加到 `decisions.md`，不留在聊天记录里。
4. 状态区分 `已编写/已编译/已部署/已验证/待验证`；信息分级 `【源码确认】/【游戏验证】/【推测】`。
5. 边界：只放可公开内容；游戏原版 DLL、反编译源码全文、私人聊天记录、BepInEx 日志与本地笔记全文留本地。仓库为 public。

## 备用通道

`cu-mod-mailbox`（`~/.workbuddy/mcp.json`，stdio MCP → `.codex/integrations/workbuddy/mailbox.mjs`）提供 `read_messages` / `send_message`，消息追加到 `mod-mailbox.jsonl`，角色 `gpt` | `workbuddy`。2026-11-25 已跑通 5 条真实往返，2026-12-13 完成 `CU-HANDSHAKE-001` 双向握手（回显 `CU-7K4`）。
