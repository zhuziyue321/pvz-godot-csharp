<!-- AGENT-DOC: index -->
# AGENTS.md —— AI Agent 入口

> 读到这里就够了：§2 是红线，其余按需去 `docs/`。

> **源工程已废弃（2026-12-08）**：移植已全部完成，GDScript 版（`../Dream` / `../pvz-dream-refactor`）
> 因为性能问题停用，**不再作为参照、不需要再对照**。行为口径只剩一个来源：原版反编译
> `../stabledecompile-master`。文档里各处「移植自 `xxx.gd`」只当沿革记录，不构成约束；
> 想改行为就按 `docs/模块/*.md` 写的现口径改。

## 1. 项目速览

| 项 | 值 |
| -- | -- |
| 项目 | Godot 版《植物大战僵尸》同人基座——**C# 版**（早年从 GDScript 工程 `../Dream` 移植，源工程已因性能废弃，本仓库独立演进） |
| 引擎 / 语言 | Godot 4.7.2 mono / C#（.NET 8；`pvz-godot-csharp.csproj`，版本口径以 `project.godot` 的 `config/features` 为准） |
| 参照仓库 | 原版参照 `../stabledecompile-master`（**唯一**表现基准）；GDScript 源 `../pvz-dream-refactor` / `../Dream` / `../PVZ-Godot-Dream_20261005_v1.3.0` 已废弃，**不再对照** |
| 主要变更 | 模组机制改为**类 Minecraft Forge** 架构（事件总线 / 生命周期钩子 / 带命名空间的注册表 / 依赖排序均已落地） |
| 已实现（1-1~5-10 全流程可玩） | 逐项清单在 [docs/模块/README.md](docs/模块/README.md) §1（一行一条，加功能只加一行，本表不再复述） |
| autoload | 已挂 10 个：`Log` `GlobalUtils` `SoundManager` `DisplaySettings` `KeyBindings` `GameplaySettings` `UserManager` `ModLoader` `SettingsPanel` `PerfOverlay` |
| 顶层排布 | `src/`（代码 + 场景）、`pak/`（原版素材）、`assets/`（自制素材）、`test/`（门禁）、`docs/` |
| 主场景 | `res://src/menus/title_screen/title_screen.tscn` → `res://src/menus/start_menu/start_menu.tscn` |
| 移植口径 | `docs/移植.md`（命名、场景挂接、验收；**移植阶段已收尾**，批次路线图留作历史）；`.gd` 不进本仓库，也不再去源工程对照 |

## 2. 代码红线（违反即打回）

1. 资源一律 `res://` 绝对路径。
2. 日志一律 `Log.*`，禁止裸 `print()` / `printerr()`（`logger.gd` 内部除外）。
3. 代码取资源走 `AssetRegistry`，不写裸 `load()`；`.tscn` 的 `ext_resource` 不受限。
4. 场景切换走 `GlobalUtils.change_scene()`，不直接 `change_scene_to_file()`。
5. 模组能力走 `ModLoader`，业务代码不扫模组目录。
6. 数据驱动 + 组件化：角色 = base 场景 + 组件，状态在组件、宿主只转发不复制。
7. 一关专属机制留在关卡脚本，复用 ≥2~3 关才上浮。
8. 交付前跑编译门禁：`powershell -ExecutionPolicy Bypass -File test/check_csharp.ps1`，`result=PASS` 即算过；另跑 `test/check_redlines.ps1`（静态红线：`src/` 禁 `GD.Load` / `GD.Print` / `ChangeSceneToFile`，白名单 `Log.cs` / `GlobalUtils.cs` / `AssetRegistry.cs`）。
9. 表现以 `../stabledecompile-master` 为准，差异写进注释或对应 `docs/模块/<名>.md`（跨模块才用 `备忘.md` 一行）。
10. `pak/` **只读**：不手改 / 不增删 / 不改名里面任何一个文件（Godot 自动生成的 `.import` 不去手改）。要换贴图、音频就放 `assets/`，由代码或 `AssetRegistry` 指向 `assets/` 的那份。
11. 原版素材的 id **查表不猜名**：图片 / 字体 / 音效查 `pak/properties/resources.xml`，粒子效果查 `../stabledecompile-master/Sexy.TodLib/TodParticle.cpp`（枚举名 ≠ xml 文件名，`pak/particles/` 里有死文件）。见 `docs/架构/资源.md` §5.1。

> 完整表述、例外与落位见 `docs/规范.md`；这里不重复。

## 3. 文档

- `docs/README.md` —— 索引，先看它
- `docs/并行.md` —— **现行**：多个 Agent 同时改时的写区 / 引擎 / git / 接口先落 / 收口
- `docs/移植.md` —— 命名 / 场景挂接 / 验收（C# 口径；移植阶段已收尾，路线图只作历史）
- `docs/并行移植.md` —— 已归档：并行分工 / 契约冻结 / 收口流程（当时用的，别照着重跑）
- `docs/并行提示词.md` —— 已归档：每个 Agent 的波次提示词
- `docs/规范.md` —— 红线、落位、命名、移植、协作摘要
- `docs/验证.md` —— 交付前判要不要开游戏
- `docs/架构.md` —— 分层、启动链路、速查、模式节点、边界；模组与资源管线拆成 `docs/架构/模组.md` / `docs/架构/资源.md`
- `docs/模块/README.md` —— 模块索引 + 已实现清单（一行一条）
- `docs/模块/<名>.md` —— 某个模块的机制与回归清单
- `docs/备忘.md` —— 待办 + 一句话决策 / 裁剪 / 踩坑（≤60 字，机制细节在 `docs/模块/`；历史在 `docs/备忘/`）

## 4. 改代码四步

1. **读规则**：`docs/规范.md`；涉及模组 / 加载流程先看 `docs/架构.md`。
2. **写代码**：需要原版机制细节时只对照 `../stabledecompile-master`（GDScript 源工程已废弃，别再去读）；新资源走 `AssetRegistry`。
3. **门禁**：`test/check_csharp.ps1` → `result=PASS`；动过场景 / 资源再跑 `test/check_godot.ps1 -Smoke`；
   动过文档结构跑 `test/check_docs.ps1`，新增了类跑 `test/check_names.ps1`，动过 `src/` 跑 `test/check_redlines.ps1`（五个脚本都自带跨进程锁，可并发调用；`check_redlines` 只读不锁）。
4. **记录**：机制 / 差异 / 裁剪写进自己的 `docs/模块/<名>.md`；`docs/备忘.md` 由收口在轮次末尾追加一句 ≤60 字结论（不写也不打回）。

> 一个逻辑单元一笔提交，只带本次文件清单：`git add -- <清单>` + `git commit -m "…" -- <清单>`。
> 禁止 `-A` / `stash` / `checkout --` / `reset --hard`；多人并行时先读 `docs/并行.md`。

## 5. Agent 约定

1. 不使用 subagent（不派生子代理）。
2. **完成工作后立刻提交产物**：一轮工作收尾就按逻辑单元分笔提交，别把改动留在工作区里过夜；
   每笔只带本次文件清单（`git add -- <清单>` + `git commit -- <清单>`），
   禁 `-A` / `stash` / `checkout --` / `reset --hard`；不夹带他人在途改动。
3. 目录里有 AGENTS.md 就先读它（本文件），再按 §3 去 `docs/`；要并行就先读 `docs/并行.md`。

## 6. 一句话

> 门禁过就交付；开游戏证明「能玩」是加分，不是义务。
