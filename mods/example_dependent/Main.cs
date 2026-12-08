using Godot;
using System.Collections.Generic;

namespace Pvz.Mods.ExampleDependent;

/// <summary>
/// 依赖示例模组：`mod.json` 里声明 `"dependencies": ["example_mod@&gt;=0.1.0"]`
///
/// 移植自 `../pvz-dream-refactor/mods/example_dependent/main.gd`（源：`../Dream/mods_builtin/example_dependent`）。
/// 验证两件事：
///   1. `ModLoader` 按依赖排序 —— 本目录名（`example_dependent`）排在 `example_mod` 前面，
///      但 `on_load()` 跑的时候 `example_mod` 已经装好、它登记的 `example_mod:demo_quest` 已经读得到，
///      不需要靠 `on_all_loaded()` 抢时间；
///   2. 必需依赖不满足时本模组整体不装 —— 把上面的 id 改成不存在的名字再启动，
///      日志里会写清跳过原因（`ModLoader.get_skip_reason("example_dependent")` 也读得到）。
///
/// 复制这个目录改 id / name 就是一个「需要前置模组」的新模组。
///
/// 关联：`docs/架构.md` §模组
/// </summary>
public partial class Main : ModBase
{
    public const string UPSTREAM_MOD = "example_mod";
    public const string UPSTREAM_ENTRY = "example_mod:demo_quest";
    public static readonly StringName TABLE_QUEST = "example_mod:quest";

    public override void on_load()
    {
        Log.Info($"[{id}] on_load：必需依赖 {string.Join(", ", dependencies)} 已由加载器排在前面");

        var upstream = ModLoader.Instance.get_mod(UPSTREAM_MOD);
        if (upstream == null)
        {
            Log.Error($"[{id}] 依赖「{UPSTREAM_MOD}」没装上，说明依赖排序失效");
            return;
        }

        var table = get_registry(TABLE_QUEST);
        if (table == null)
        {
            Log.Error($"[{id}] 注册表 {TABLE_QUEST} 还没人创建");
            return;
        }
        var entry = table.get_entry(UPSTREAM_ENTRY);
        if (entry.VariantType == Variant.Type.Nil)
        {
            Log.Error($"[{id}] 读不到依赖登记的 {UPSTREAM_ENTRY}");
            return;
        }
        Log.Info($"[{id}] 前置模组 {upstream.display_name} v{upstream.version} 已就绪；"
            + $"它的内容 {UPSTREAM_ENTRY} = {entry}");
    }

    /// <summary>全部装完：这里能安全地读「还有谁在」——可选依赖是否到位就在这一步判断</summary>
    public override void on_all_loaded()
    {
        var missing = new List<string>();
        foreach (var optional_id in optional_dependencies)
        {
            if (!ModLoader.Instance.is_loaded(optional_id))
            {
                missing.Add(optional_id);
            }
        }
        var missing_text = missing.Count == 0 ? "无" : string.Join(", ", missing);
        Log.Info($"[{id}] on_all_loaded：{optional_dependencies.Count} 个可选依赖，"
            + $"其中 {missing.Count} 个不在（{missing_text}）");
    }
}
