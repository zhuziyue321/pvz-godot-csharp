using Godot;

namespace Pvz;

/// <summary>
/// `--scenario=` 探针链路的入口（原 Dream `test/inject/scenario.gd` + autopilot 的 C# 简化版）
///
/// 原版那套是「GDScript 场景脚本 + 模拟鼠标点 UI」，依赖 GDScript 的节点路径与
/// `MainGame` 场景树；本仓库换成 C# 后没有对应树，所以这里只保留**能脱离 UI 的**那一半：
/// 直接按名字起一局、跑固定帧数、导出结构化状态（JSON 行），给无人值守跑批用。
///
/// 支持的写法（写在 `--scenario=` 后面，冒号分段）：
///   · `menu`                      —— 只落到主菜单，导出一次状态
///   · `menu:120`                  —— 同上，跑 120 帧后导出
///   · `battle:3`                  —— 直接进冒险第 3 关（默认 600 帧）
///   · `battle:3:900`              —— 同上，跑 900 帧后再导出
///   · `challenge:17`              —— 进挑战表下标 17（拉霸）；生存页下标同样可用
///   · `challenge:45:300:plant`    —— 进关后第 30 帧走一次落地动作：普通关是「种一株 + 放一只」，
///     我是僵尸是「红线右侧放一只 + 左侧试放（应被拒）」，状态里带 `action`
///
/// 退出码：0 = 正常导出；2 = 参数写错；3 = 进关参数拼不出来（没用户 / 关卡没登记）。
/// 状态同时写 `user://scenario_state.jsonl`（一行一个 JSON，追加）。
/// </summary>
public static class ScenarioRunner
{
    /// <summary>命令行前缀</summary>
    public const string ARG_PREFIX = "--scenario=";

    /// <summary>本进程这次要跑的场景名（没有就返回空串）</summary>
    public static string requested()
    {
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            if (arg.StartsWith(ARG_PREFIX))
            {
                return arg.Substring(ARG_PREFIX.Length).Trim();
            }
        }
        foreach (var arg in OS.GetCmdlineArgs())
        {
            if (arg.StartsWith(ARG_PREFIX))
            {
                return arg.Substring(ARG_PREFIX.Length).Trim();
            }
        }
        return "";
    }

    /// <summary>命令行里有没有 `--scenario=`（标题画面据此跳过启动动画）</summary>
    public static bool is_requested()
    {
        return requested() != "";
    }

    /// <summary>
    /// 接管本次启动：有 `--scenario=` 就挂一个 [ScenarioDriver] 到根节点并返回 true
    ///
    /// 由标题画面在「该进主菜单」那一刻调用；返回 false 时调用方走正常切主菜单。
    /// </summary>
    public static bool try_run(Node host)
    {
        var spec = requested();
        if (spec == "")
        {
            return false;
        }
        if (host == null)
        {
            Log.Error($"SCENARIO 无法启动（宿主为空）：{spec}");
            return true;
        }
        var driver = new ScenarioDriver { Name = "ScenarioDriver", Spec = spec };
        // 这里还在标题画面的 `_Ready()` 里，根节点正在装配子节点，直接 AddChild 会被引擎拒绝
        host.GetTree().Root.CallDeferred(Node.MethodName.AddChild, driver);
        return true;
    }
}
