<!-- AGENT-DOC: human -->
# PVZ-Dream-Refactor（C#）

用 Godot 4.7.2 mono + C#（.NET 8）重写的《植物大战僵尸》同人基座：表现对齐原版 C++ 实现，
模组机制走类 Minecraft Forge 方向。早年从 GDScript 版 `../pvz-dream-refactor` 一比一移植而来，
**移植已全部完成，源工程因性能问题废弃，不再对照**——本仓库自此独立演进。

## 现状

全流程可玩：加载界面 → 主菜单 → 选关 → 战斗（冒险 1-1~5-10 / 二周目 / 生存 / 迷你游戏 / 解谜）→ 结算与禅境花园。
模块清单见 [`docs/README.md`](docs/README.md)，历史进度见 [`docs/移植.md`](docs/移植.md)（归档）。

## 怎么跑

需要 Godot 4.7.2 **mono** 版与 .NET SDK 8。

```powershell
# 打开游戏
"…\Godot_v4.7.2-stable_mono_win64.exe" --path .

# 编译门禁（交付必过）
powershell -ExecutionPolicy Bypass -File test/check_csharp.ps1

# 资源导入 / 启动冒烟（动过场景或资源时跑）
powershell -ExecutionPolicy Bypass -File test/check_godot.ps1 -Smoke
```

两个门禁脚本自带跨进程锁（`Local\pvz-godot-gate`），多个 Agent 并发调用会排队，不会同时写 `.godot/`。

## 目录

| 位置 | 内容 |
| ---- | ---- |
| `src/` | C# 代码与场景（`core/` 框架、`menus/` 界面） |
| `pak/` | 原版解包素材（图片 / 音效 / reanim），**只读** |
| `assets/` | `pak/` 之外的自制素材 |
| `test/` | 门禁脚本 |
| `docs/` | 规范、架构、模块说明；`移植.md` / `并行移植.md` / `并行提示词.md` 已归档（移植阶段结束） |

## 文档

- AI Agent 入口：[`AGENTS.md`](AGENTS.md)
- 文档索引：[`docs/README.md`](docs/README.md)
- 模块机制：[`docs/模块/`](docs/模块/)（改功能先看对应那份）
