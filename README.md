<!-- AGENT-DOC: human -->
# PVZ-Dream-Refactor（C#）

用 Godot 4.7.2 mono + C#（.NET 8）重写的《植物大战僵尸》同人基座：表现对齐原版 C++ 实现，
模组机制走类 Minecraft Forge 方向。源工程是 GDScript 版 `../pvz-dream-refactor`，逐文件一比一对照。

## 现状

已完成工程骨架、资源与场景全量迁移、核心基础设施（日志 / 全局工具 / 事件总线 / 资源管线 /
音效 / 画面比例 / 快捷键 / 玩法开关）。正在按波次移植模组框架、用户系统、设置面板，随后是启动链路。
进度与批次见 [`docs/移植.md`](docs/移植.md)。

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
| `docs/` | 移植口径、并行手册、提示词、规范、模块说明 |

## 文档

- AI Agent 入口：[`AGENTS.md`](AGENTS.md)
- 文档索引：[`docs/README.md`](docs/README.md)
- 并行移植：[`docs/并行移植.md`](docs/并行移植.md) · 提示词：[`docs/并行提示词.md`](docs/并行提示词.md)
