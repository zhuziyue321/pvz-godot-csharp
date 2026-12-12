using Godot;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 僵尸水族馆（Zombiquarium，原版迷你游戏第 8 关 / `ChallengeDefs` 第 22 项）。
///
/// 关卡脚本只负责「搭台」：
///   1. 不弹选卡界面，直接落下两张卡 —— 购买潜水僵尸（100）/ 购买奖杯（1000）；
///   2. 开一场没有波次的战斗（僵尸是养在缸里的宠物，不是刷出来的敌人）；
///   3. 胜负由水族馆自己判：买下奖杯 = 胜，宠物死光 = 负。
///
/// 具体玩法在 `ZombiquariumMode`（挂在 `BattleScreen` 的 `MapSlot` 下）。
/// </summary>
public partial class MinigameZombiquarium : BattleLevel
{
    private BattleScreen _screen = null;

    public MinigameZombiquarium()
    {
        level_id = "pvz:minigame_zombiquarium";
        display_name = "僵尸水族馆";
        scene_id = BattleScenes.ZOMBIQUARIUM;
        // 没有波次；这个 1 只用来让 HUD / 流程有个合法计数
        wave_count = 1;
        can_choose_cards = false;
        show_shovel = false;
        has_lawn_mowers = false;
        drop_sky_sun = false;
        // 非滚动过场：一进关镜头就停在棋盘上（原版水族馆没有拍房子 / 看僵尸那两段，
        // 否则镜头会停在 ENTRY 把整口缸推到画面外）
        camera_init_x = BattleCamera.CAM_POS_ORI;
        starting_sun = ZombiquariumConst.SUN_START;
        is_zombiquarium = true;
        starting_cards = new Godot.Collections.Array<StringName> { "pvz:snorkel" };
    }

    /// <summary>
    /// 两格卡槽：潜水僵尸（注册表里的普通僵尸卡）+ 本地现拼的奖杯卡（只有本关用）
    /// </summary>
    public override Godot.Collections.Array<CardDef> get_starting_cards(ModRegistries registries)
    {
        var cards = base.get_starting_cards(registries);
        var snorkel_def = ZombieRegistry.find(registries, ZombiquariumConst.PET_ZOMBIE_ID);
        if (snorkel_def == null)
        {
            Log.Error("僵尸水族馆：找不到潜水僵尸定义，奖杯卡建不起来");
            return cards;
        }
        var trophy = CardDef.from_zombie_def(snorkel_def, ZombiquariumConst.TROPHY_SUN_COST, 0.35f, new Vector2(-3.0f, -7.0f));
        trophy.id = "pvz:zombiquarium_trophy";
        trophy.display_name = "购买奖杯";
        trophy.refresh_seconds = 0.0f;
        // 原版 `SEED_ZOMBIQUARIUM_TROPHY`：`seeds.png` 第 8 帧蓝色底板，自带奖杯图
        trophy.packet_style_override = 8;
        trophy.hide_thumbnail = true;
        cards.Add(trophy);
        return cards;
    }

    public override async Task run_flow(Node host)
    {
        bind_host(host);
        var screen = host as BattleScreen;
        if (screen == null)
        {
            Log.Error("僵尸水族馆：宿主不是 BattleScreen，流程跳过");
            return;
        }
        _screen = screen;
        // 卡槽在场景 `_ready` 时已按 `get_starting_cards()` 填好，这里只让它落下
        await show_seed_bank();
        if (screen.get_seed_bank() != null)
        {
            screen.get_seed_bank().set_sun(ZombiquariumConst.SUN_START);
        }
        await start_battle(1);
        await gain();
    }

    public override bool has_custom_victory()
    {
        return true;
    }

    public override bool is_custom_victory_met()
    {
        return zombiquarium_award_ready;
    }

    /// <summary>进度条：当前阳光 / 1000（原版 `Challenge::GetChallengeProgress`）</summary>
    public override float get_progress_ratio_override()
    {
        var mode = _screen != null && GodotObject.IsInstanceValid(_screen) ? _screen.get_zombiquarium() : null;
        if (mode == null || !GodotObject.IsInstanceValid(mode))
        {
            return 0.0f;
        }
        return Mathf.Clamp((float)mode.get_sun_value() / ZombiquariumConst.WINNING_SCORE, 0.0f, 1.0f);
    }

    /// <summary>
    /// 进度条正中写「阳光/1000 太阳」（原版 `DrawProgressMeter()` 的 ZOMBIQUARIUM 分支：
    /// `%d/%d [SUN]`、`ClampInt(mSunMoney, 0, 1000)`），和条长取同一个数
    /// </summary>
    public override string get_progress_meter_text()
    {
        var mode = _screen != null && GodotObject.IsInstanceValid(_screen) ? _screen.get_zombiquarium() : null;
        if (mode == null || !GodotObject.IsInstanceValid(mode))
        {
            return "";
        }
        int score = Mathf.Clamp(mode.get_sun_value(), 0, ZombiquariumConst.WINNING_SCORE);
        return $"{score}/{ZombiquariumConst.WINNING_SCORE} {LawnStrings.get("SUN", "太阳")}";
    }

    public override bool uses_zombies_won_cutscene()
    {
        return false;
    }

    /// <summary>
    /// 僵尸水族馆：没有波次（僵尸是养在缸里的宠物），胜负由水族馆自己判
    /// </summary>
    protected override void configure_mode_flow(BattleFlow flow)
    {
        base.configure_mode_flow(flow);
        if (!is_zombiquarium)
            return;
        flow.spawn_waves = false;
        flow.use_flag_waves = false;
        flow.use_final_wave_banner = false;
        flow.meter_flags_enabled = false;
    }
}
