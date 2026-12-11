using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 僵尸水族馆（Zombiquarium，原版迷你游戏第 8 关）玩法总控。
///
/// 玩法闭环（逐条照 `../stabledecompile-master/Lawn/Challenge.cpp:3322-3438`）：
///   点鱼缸花 5 阳光造脑子 → 脑子下沉，僵尸游过来吃掉（回血）→ 僵尸定时吐 25 阳光 →
///   100 阳光买潜水僵尸、1000 阳光买奖杯 → 买下奖杯即通关；
///   僵尸不喂会掉血，掉到 0 就死，全死光判负。
///
/// 买东西的入口是卡槽里的两张卡（购买潜水僵尸 / 购买奖杯），由 `BattleScreen` 的
/// `_on_packet_selected` 转给本类的 `try_buy_packet(index)`。
/// 阳光走主战斗的 `SeedBank`（收阳光、结算都复用现成的一套）。
///
/// 本节点挂在 `BattleScreen` 下（与 `MapSlot` 同原点），`Position = 棋盘原点`，
/// 所以局部坐标 = 原版棋盘坐标，原版那些绝对坐标（点击 80~720 / 90~430、游动 0~680 / 100~400…）可以原样用。
/// </summary>
public partial class ZombiquariumMode : Node2D
{
    /// <summary>原版教学步骤（`Challenge.cpp:3396-3427` 的 mTutorialState）</summary>
    public enum TutorialState
    {
        Off,
        BuySnorkel,
        BoughtSnorkel,
        ClickTrophy,
    }

    private BattleScreen _screen = null;
    private BattleLevel _level_def = null;
    private SeedBank _bank = null;
    private Node2D _pets_root = null;
    private Node2D _brains_root = null;

    private readonly List<ZombiquariumPet> _pets = new();
    private readonly List<ZombiquariumBrain> _brains = new();

    private bool _is_finished = false;
    private bool _is_award_dropped = false;
    private bool _is_collect_sun_advised = false;
    private TutorialState _tutorial_state = TutorialState.Off;
    private string _advice_text = "";
    private RandomNumberGenerator _rng = new RandomNumberGenerator();

    /// <summary>
    /// 装配玩法（宿主已建好卡槽 / 地图之后调）
    /// </summary>
    public bool setup_mode(BattleScreen screen, BattleLevel level_def)
    {
        _screen = screen;
        _level_def = level_def;
        if (_screen == null || _level_def == null)
        {
            Log.Error("僵尸水族馆：宿主或关卡定义为空，玩法装配失败");
            return false;
        }
        _bank = _screen.get_seed_bank();
        if (_bank == null)
        {
            Log.Error("僵尸水族馆：取不到卡槽，阳光经济不可用");
            return false;
        }
        _rng.Randomize();
        var map = _screen.get_battle_map();
        if (map != null)
        {
            Position = map.get_battle_origin();
        }

        _pets_root = new Node2D { Name = "Pets" };
        _brains_root = new Node2D { Name = "Brains" };
        AddChild(_pets_root);
        AddChild(_brains_root);

        // 两张卡的蓝色底板（seeds.png 7/8 帧）自带图案，不再叠居中图标
        for (int index = 0; index < ZombiquariumConst.PET_NUM_START; index++)
        {
            _create_pet(_random_pet_pos());
        }
        // 原版 `Challenge.cpp:556`：开局先喊「点击鱼缸给僵尸喂食」，第一颗脑子落下就撤
        _set_advice(ZombiquariumConst.ADVICE_CLICK_TO_FEED);
        return true;
    }

    public override void _Process(double delta)
    {
        if (_is_finished)
        {
            return;
        }
        _update_advice();
    }

    #region 输入：点鱼缸造脑子

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_is_finished || _screen == null || !GodotObject.IsInstanceValid(_screen))
        {
            return;
        }
        if (!_screen.is_operation_allowed())
        {
            return;
        }
        if (@event is not InputEventMouseButton button
            || button.ButtonIndex != MouseButton.Left
            || !button.Pressed)
        {
            return;
        }
        var local_pos = GetLocalMousePosition();
        if (!ZombiquariumConst.CLICK_AREA.HasPoint(local_pos))
        {
            return;
        }
        if (create_brain(local_pos))
        {
            GetViewport().SetInputAsHandled();
        }
    }

    /// <summary>
    /// 造一个脑子：花 5 阳光；缸里最多 3 个
    /// </summary>
    public bool create_brain(Vector2 local_pos)
    {
        if (_is_finished)
        {
            return false;
        }
        if (_brains.Count >= ZombiquariumConst.BRAIN_MAX_NUM)
        {
            return false;
        }
        if (!_spend_sun(ZombiquariumConst.BRAIN_SUN_COST))
        {
            return false;
        }
        var brain = new ZombiquariumBrain
        {
            Name = "Brain",
            Position = local_pos - ZombiquariumConst.BRAIN_OFFSET,
        };
        _brains_root.AddChild(brain);
        brain.brain_gone += _on_brain_gone;
        _brains.Add(brain);
        if (_advice_text == ZombiquariumConst.ADVICE_CLICK_TO_FEED)
        {
            _set_advice("");
        }
        _play_sfx(ZombiquariumConst.SOUND_TAP);
        return true;
    }

    #endregion

    #region 宠物与脑子

    private ZombiquariumPet _create_pet(Vector2 local_pos)
    {
        var pet = new ZombiquariumPet
        {
            Name = "Snorkle",
            Position = local_pos,
        };
        _pets_root.AddChild(pet);
        pet.init_pet(get_brains);
        pet.produce_sun += _on_pet_produce_sun;
        pet.pet_death += _on_pet_death;
        _pets.Add(pet);
        return pet;
    }

    private void _on_pet_produce_sun(ZombiquariumPet _pet, Vector2 _global_pos)
    {
        // 与向日葵同一条「冒一颗」的路：位置是板坐标，值 25
        var board_at = _pet.Position + ZombiquariumConst.PET_MOUTH_OFFSET;
        CoreEvents.emit(CoreEvents.BATTLE_SUN_SPAWN_REQUESTED, new GodotDictionary
        {
            { "position", board_at },
            { "value", ZombiquariumConst.PET_SUN_VALUE },
            { "scale", 1.0f },
        });
    }

    private void _on_pet_death(ZombiquariumPet pet)
    {
        _pets.Remove(pet);
        if (_is_finished || _pets.Count > 0)
        {
            return;
        }
        Log.Info("僵尸水族馆：宠物僵尸全部死亡，判负");
        _set_advice(ZombiquariumConst.ADVICE_DEATH);
        _finish(false);
        var flow = _screen != null ? _screen.get_battle_flow() : null;
        if (flow != null && flow.is_running())
        {
            flow.notify_house_reached();
        }
    }

    private void _on_brain_gone(ZombiquariumBrain brain)
    {
        _brains.Remove(brain);
    }

    /// <summary>给宠物找脑子用的快照（遍历时脑子可能被吃掉）</summary>
    public List<ZombiquariumBrain> get_brains()
    {
        return new List<ZombiquariumBrain>(_brains);
    }

    public List<ZombiquariumPet> get_pets()
    {
        return new List<ZombiquariumPet>(_pets);
    }

    #endregion

    #region 经济

    public int get_sun_value()
    {
        return _bank != null && GodotObject.IsInstanceValid(_bank) ? _bank.get_available_sun() : 0;
    }

    private bool _spend_sun(int value)
    {
        if (_bank == null || !GodotObject.IsInstanceValid(_bank) || _bank.get_available_sun() < value)
        {
            return false;
        }
        _bank.add_sun(-value);
        return true;
    }

    #endregion

    #region 买东西（卡槽点击转进来）

    /// <summary>
    /// 点了卡槽里的一张卡：0 = 购买潜水僵尸，1 = 购买奖杯
    /// </summary>
    public bool try_buy_packet(int index)
    {
        if (_is_finished || _bank == null || !GodotObject.IsInstanceValid(_bank))
        {
            return false;
        }
        if (index == 0)
        {
            return _try_buy_pet();
        }
        if (index == 1)
        {
            return _try_buy_trophy();
        }
        return false;
    }

    private bool _try_buy_pet()
    {
        if (_pets.Count > ZombiquariumConst.PET_MAX_NUM)
        {
            return false;
        }
        // 原版水族馆的购买不走卡片冷却（卡槽不转），只扣阳光
        if (!_spend_sun(ZombiquariumConst.PET_SUN_COST))
        {
            return false;
        }
        var pet = _create_pet(_random_pet_pos());
        // 原版 `Challenge.cpp:4029`：入水点 + (60,20) 撒一把 `PARTICLE_PLANTING_POOL` 水花
        PlantingEffect.spawn(_pets_root, pet.Position + new Vector2(60.0f, 20.0f),
            new StringName(""), true, false, false);
        if (_tutorial_state == TutorialState.BuySnorkel)
        {
            _tutorial_state = TutorialState.BoughtSnorkel;
            _set_advice("");
        }
        _play_sfx(ZombiquariumConst.SOUND_SPLASH);
        return true;
    }

    private bool _try_buy_trophy()
    {
        if (!_spend_sun(ZombiquariumConst.TROPHY_SUN_COST))
        {
            return false;
        }
        // 原版 `Challenge.cpp:3338`：SpawnLevelAward —— 奖杯立刻收进结算（`Board.cpp:2443-2445`
        // 对水族馆直接 `aCoin->Collect()`），所以买下即通关
        _is_award_dropped = true;
        // 原版 `SpawnLevelAward()`：`PARTICLE_SCREEN_FLASH` 全屏闪一下
        if (_screen != null && GodotObject.IsInstanceValid(_screen))
        {
            _screen.play_pot_screen_flash();
        }
        foreach (var pet in _pets)
        {
            if (pet != null && GodotObject.IsInstanceValid(pet))
            {
                pet.is_award_dropped = true;
            }
        }
        _level_def.zombiquarium_award_ready = true;
        var spawn_sound = AssetRegistry.get_audio(PlantSunComponent.SPAWN_SUN_SOUND);
        if (spawn_sound != null)
        {
            SoundManager.Instance.play_foley(spawn_sound, 0.0f, "foley_spawn_sun");
        }
        Log.Info("僵尸水族馆：买下奖杯，通关");
        _finish(true);
        return true;
    }

    #endregion

    #region 提示与教学

    private void _update_advice()
    {
        int score = Mathf.Clamp(get_sun_value(), 0, ZombiquariumConst.WINNING_SCORE);
        if (score >= ZombiquariumConst.WINNING_SCORE)
        {
            _tutorial_state = TutorialState.ClickTrophy;
            _set_advice(ZombiquariumConst.ADVICE_CLICK_TROPHY);
            return;
        }
        if (_tutorial_state == TutorialState.ClickTrophy)
        {
            _tutorial_state = TutorialState.BoughtSnorkel;
        }
        if (score >= ZombiquariumConst.WINNING_SCORE - 100)
        {
            _set_advice(ZombiquariumConst.ADVICE_ALMOST_THERE);
            return;
        }
        if (score >= ZombiquariumConst.ADVICE_BUY_SNORKEL_SCORE)
        {
            // 原版只会在 TUTORIAL_OFF 时开始这一段；买过之后不再重复喊「买潜水僵尸」
            if (_tutorial_state == TutorialState.Off)
            {
                _tutorial_state = TutorialState.BuySnorkel;
            }
            if (_tutorial_state == TutorialState.BuySnorkel)
            {
                _set_advice(ZombiquariumConst.ADVICE_BUY_SNORKEL);
            }
            return;
        }
        if (score < 100 && _tutorial_state == TutorialState.BuySnorkel)
        {
            // 原版 `Challenge.cpp:3387`：分数掉回 100 以下就撤销这条教学
            _tutorial_state = TutorialState.Off;
            _set_advice("");
        }
        // 原版 `!mAdvice->IsBeingDisplayed()`：开局的「点鱼缸喂食」还挂着时先不抢
        if (!_is_collect_sun_advised && _advice_text.Length == 0)
        {
            _is_collect_sun_advised = true;
            _set_advice(string.Format(ZombiquariumConst.ADVICE_COLLECT_SUN, ZombiquariumConst.WINNING_SCORE));
        }
    }

    private void _set_advice(string text)
    {
        if (_advice_text == text)
        {
            return;
        }
        _advice_text = text;
        if (_screen != null && GodotObject.IsInstanceValid(_screen))
        {
            _screen.show_tutorial_hint(text);
            // 原版 `TutorialArrowShow(mSeedBank->mX + packet.mX, ...)`：指到对应的卡
            if (text == ZombiquariumConst.ADVICE_BUY_SNORKEL)
            {
                _screen.point_tutorial_arrow(1, "pvz:snorkel");
            }
            else if (text == ZombiquariumConst.ADVICE_CLICK_TROPHY)
            {
                _screen.point_tutorial_arrow(1, "pvz:zombiquarium_trophy");
            }
            else
            {
                _screen.point_tutorial_arrow(0, "");
            }
        }
    }

    #endregion

    #region 内部工具

    private void _finish(bool is_win)
    {
        if (_is_finished)
        {
            return;
        }
        _is_finished = true;
        SetProcess(false);
        _set_advice("");
    }

    private Vector2 _random_pet_pos()
    {
        return new Vector2(
            _rng.RandfRange(ZombiquariumConst.PET_SPAWN_X.X, ZombiquariumConst.PET_SPAWN_X.Y),
            _rng.RandfRange(ZombiquariumConst.PET_SPAWN_Y.X, ZombiquariumConst.PET_SPAWN_Y.Y));
    }

    private void _play_sfx(string path)
    {
        var stream = AssetRegistry.get_audio(path);
        if (stream != null)
        {
            SoundManager.Instance.play_sfx_with_pool(stream);
        }
    }

    #endregion
}
