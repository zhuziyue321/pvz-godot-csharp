using Godot;
using System.Threading.Tasks;

namespace Pvz.Mods.CustomLevel;

/// <summary>
/// 示例自制关卡：后院·浓雾，5000 阳光、50 波普通僵尸
///
/// 移植自 `../pvz-dream-refactor/mods/custom_level/levels/fog_50_waves/level.gd`
/// （源：`../Dream/mods_builtin/custom_level/levels/fog_50_waves` 的配置），
/// 用来验证「丢进目录就能玩」这条链路。
///
/// 关卡脚本的全部约束和本体关卡一样（见 `docs/模块/植物.md` / `docs/规范.md`）：
///   · `partial class 名字 : BattleLevel`，参数写在**构造函数**（对应源版 `_init()`），流程写 `run_flow()`；
///   · 自制关卡 `adventure_level` 保持 0（不占冒险存档位、不写进度）；
///   · 资源一律 `res://` 绝对路径，日志走 `Log.*`。
///
/// 想改关卡：复制 `mods/custom_level/levels/` 下的目录到 `user://custom_level/`，
/// 改目录名（= 关卡 id，只能小写 `a-z0-9_.-`）和构造函数里的参数即可。
///
/// 关联：Main.cs ｜ CustomLevelCatalog.cs ｜ `docs/模块/自制关卡.md`
/// </summary>
public partial class Level : BattleLevel
{
    public Level()
    {
        adventure_level = 0;
        display_name = "浓雾 · 50 波";
        scene_id = BattleScenes.FOG;
        wave_count = 50;
        starting_sun = 5000;
        allowed_zombies = new Godot.Collections.Array<StringName> { "pvz:normal" };
    }

    /// <summary>流程：预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算</summary>
    public override async Task run_flow(Node host)
    {
        bind_host(host);
        await preview_zombie();
        await choose_card();
        await init_lawn_mover();
        await ready_set_plant();
        await start_battle();
        await gain();
    }
}
