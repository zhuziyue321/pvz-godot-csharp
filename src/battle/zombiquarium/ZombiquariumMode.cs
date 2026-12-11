using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 僵尸水族馆（Zombiquarium，原版迷你游戏第 8 关）玩法总控。
///
/// 玩法闭环（逐条照 `../stabledecompile-master/Lawn/Challenge.cpp` 的
/// `ZombiquariumMouseDown / ZombiquariumDropBrain / ZombiquariumPacketClicked /
/// ZombiquariumUpdate`）：
///   点鱼缸花 5 阳光造脑子 → 脑子下沉，僵尸游过来吃掉（回血）→ 僵尸定时吐 25 阳光 →
///   110 阳光开始教买潜水僵尸、1000 阳光买奖杯 → 买下奖杯即通关；
///   僵尸不喂会掉血，掉到 0 就死，全死光判负。
///
/// 买东西的入口是卡槽里的两张卡（购买潜水僵尸 / 购买奖杯），由 `BattleScreen` 的
/// `_on_packet_selected` 转给本类的 `try_buy_packet(index)`。
/// 阳光走主战斗的 `SeedBank`（收阳光、结算都复用现成的一套）。
///
/// 本节点挂在 `BattleScreen` 下（与 `MapSlot` 同原点），`Position` 每帧对齐棋盘原点，
/// 所以局部坐标 = 原版棋盘坐标，原版那些绝对坐标（点击 80~720 / 90~430、游动 0~680 / 100~400…）
/// 可以原样用。底图是 16:9 整屏图，中央 800x600 原版画面压在这块坐标上（见 `zombiquarium.tscn`）。
/// </summary>
public partial class ZombiquariumMode : Node2D
{
    /// <summary>原版教学步骤（`Board::mTutorialState` 的水族馆四态）</summary>
    public enum TutorialState
    {
        Off,
        BuySnorkel,
        BoughtSnorkel,
        ClickTrophy,
    }

    /// <summary>
    /// 当前提示条挂的是哪一句：原版 `Board::ClearAdvice(theHelpIndex)` 只清自己那一句，
    /// 这里用同一套「按 key 清」，不会误伤后一句。
    /// </summary>
    private enum AdviceKind
    {
        None,
        ClickToFeed,
        CollectSun,
        AlmostThere,
        BuySnorkel,
        ClickTrophy,
    }

    private BattleScreen _screen = null;
    private BattleLevel _level_def = null;
    private BattleMap _map = null;
    private SeedBank _bank = null;
    private Node2D _pets_root = null;
    private Node2D _brains_root = null;

    private readonly List<ZombiquariumPet> _pets = new();
    private readonly List<ZombiquariumBrain> _brains = new();

    private bool _is_finished = false;
    private bool _is_award_dropped = false;
    private TutorialState _tutorial_state = TutorialState.Off;
    private AdviceKind _advice_kind = AdviceKind.None;
    private float _advice_time_left = 0.0f;
    // 原版 `Board::mHelpDisplayed[]`：同一句一辈子只 DisplayAdvice 一次，
    // 之后 ClearAdvice 收起也不会再放（只有题目 / 重开关卡才重置）
    private readonly HashSet<AdviceKind> _advice_shown = new();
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
        _map = _screen.get_battle_map();
        _sync_to_board();

        _pets_root = new Node2D { Name = "Pets" };
        _brains_root = new Node2D { Name = "Brains" };
        // 脑子原版 render order 400000（在最上层，压着僵尸），宠物在下
        _brains_root.ZIndex = 1;
        AddChild(_pets_root);
        AddChild(_brains_root);

        // 原版 `Challenge::StartLevel`：开局两只潜水僵尸 + 「点击鱼缸给僵尸喂食」
        for (int index = 0; index < ZombiquariumConst.PET_NUM_START; index++)
        {
            _create_pet(_random_pet_pos());
        }
        _show_advice(AdviceKind.ClickToFeed, ZombiquariumConst.ADVICE_CLICK_TO_FEED,
            ZombiquariumConst.ADVICE_SECONDS);
        return true;
    }

    public override void _Process(double delta)
    {
        if (_is_finished)
        {
            return;
        }
        // 换窗口比例 / 全屏后棋盘原点会变，玩法节点跟着走，局部坐标才一直等于原版棋盘坐标
        _sync_to_board();
        _tick_advice((float)delta);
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
    /// 造一个脑子：先看缸里是否已有 3 个，再扣 5 阳光（原版 `ZombiquariumMouseDown` 的顺序）
    /// </summary>
    public bool create_brain(Vector2 local_pos)
    {
        if (_is_finished || _brains.Count >= ZombiquariumConst.BRAIN_MAX_NUM)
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
        // 原版 `ZombiquariumDropBrain` 第一件事就是 ClearAdvice(CLICK_TO_FEED)
        _clear_advice(AdviceKind.ClickToFeed);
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

    private void _on_pet_produce_sun(ZombiquariumPet pet, Vector2 _global_pos)
    {
        if (_is_finished || _is_award_dropped || pet == null || !GodotObject.IsInstanceValid(pet))
        {
            return;
        }
        // 原版 `mBoard->AddCoin(mX + 50, mY + 40, COIN_SUN, COIN_MOTION_FROM_PLANT)`：
        // 与向日葵同一条「从嘴里冒一颗」的路，位置是棋盘坐标，值 25
        CoreEvents.emit(CoreEvents.BATTLE_SUN_SPAWN_REQUESTED, new GodotDictionary
        {
            { "position", pet.Position + ZombiquariumConst.PET_MOUTH_OFFSET },
            { "value", ZombiquariumConst.PET_SUN_VALUE },
            { "scale", 1.0f },
        });
    }

    private void _on_pet_death(ZombiquariumPet pet)
    {
        _pets.Remove(pet);
        if (_is_finished || _is_award_dropped || _pets.Count > 0)
        {
            return;
        }
        // 原版 `ZombiquariumUpdate`：`mZombies.mSize == 0 && !HasLevelAwardDropped()` → 判负
        Log.Info("僵尸水族馆：宠物僵尸全部死亡，判负");
        _finish(false);
        var flow = _screen != null && GodotObject.IsInstanceValid(_screen)
            ? _screen.get_battle_flow()
            : null;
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
        // 原版 `ZombiquariumPacketClicked`：`CanTakeSunMoney` → `CountZombiesOnScreen() > 100` 直接返回
        if (_bank.get_available_sun() < ZombiquariumConst.PET_SUN_COST)
        {
            return false;
        }
        if (_pets.Count > ZombiquariumConst.PET_MAX_NUM)
        {
            return false;
        }
        _spend_sun(ZombiquariumConst.PET_SUN_COST);
        // 原版水族馆的购买不走卡片冷却（卡槽不转），只扣阳光
        var pet = _create_pet(_random_pet_pos());
        // 原版：入水点 + (60,20) 撒一把 `PARTICLE_PLANTING_POOL` 水花
        PlantingEffect.spawn(_pets_root, pet.Position + new Vector2(60.0f, 20.0f),
            new StringName(""), true, false, false);
        if (_tutorial_state == TutorialState.BuySnorkel)
        {
            _tutorial_state = TutorialState.BoughtSnorkel;
            _clear_arrow();
            _clear_advice(AdviceKind.BuySnorkel);
        }
        _play_sfx(ZombiquariumConst.SOUND_SPLASH);
        return true;
    }

    private bool _try_buy_trophy()
    {
        if (_bank.get_available_sun() < ZombiquariumConst.TROPHY_SUN_COST)
        {
            return false;
        }
        _spend_sun(ZombiquariumConst.TROPHY_SUN_COST);
        // 原版 `SpawnLevelAward(2, 0)` —— 水族馆的奖杯币立刻 `Collect()`（`Board.cpp` 的
        // `GAMEMODE_CHALLENGE_ZOMBIQUARIUM` 分支），所以买下即通关
        _is_award_dropped = true;
        // 原版 `SpawnLevelAward()` 里的 `ClearAdvice(ADVICE_NONE)`：奖杯出现时收掉所有提示
        _hide_advice();
        _clear_arrow();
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

    /// <summary>
    /// 逐帧照原版 `ZombiquariumUpdate` 的顺序走：
    ///   1. 没有提示条在播时，补一次「收阳光」（`mHelpDisplayed` 保证只补一次）；
    ///   2. ≥ 900 放一次「就要成功了」；
    ///   3. ≥ 110 且 TUTORIAL_OFF → 开始教买潜水僵尸（切换那一拍放一次提示，箭头留到买卡）；
    ///   4. ≥ 1000 且已买过潜水僵尸 → 开始教点奖杯。
    /// 每一句都走 `DisplayAdvice` 的「放过就不再放」规则（`Board::mHelpDisplayed[]`），
    /// 掉回阈值以下只撤箭头 / 清当前那句，不会把用过的提示再放一遍。
    /// </summary>
    private void _update_advice()
    {
        int score = Mathf.Clamp(get_sun_value(), 0, ZombiquariumConst.WINNING_SCORE);

        // 1. 原版：`!mAdvice->IsBeingDisplayed() && !mHelpDisplayed[COLLECT_SUN]`
        if (_advice_kind == AdviceKind.None)
        {
            _show_advice(AdviceKind.CollectSun,
                string.Format(ZombiquariumConst.ADVICE_COLLECT_SUN, ZombiquariumConst.WINNING_SCORE),
                ZombiquariumConst.ADVICE_SECONDS);
        }

        // 2. 原版每 tick 都调 DisplayAdvice，靠 mHelpDisplayed 只生效第一次
        if (score >= ZombiquariumConst.WINNING_SCORE - 100)
        {
            _show_advice(AdviceKind.AlmostThere, ZombiquariumConst.ADVICE_ALMOST_THERE,
                ZombiquariumConst.ADVICE_SECONDS);
        }

        // 3. 买潜水僵尸：OFF → BUY_SNORKEL 只在切换那一拍喊一次
        if (score >= ZombiquariumConst.ADVICE_BUY_SNORKEL_SCORE && _tutorial_state == TutorialState.Off)
        {
            _tutorial_state = TutorialState.BuySnorkel;
            _point_at_card("pvz:snorkel");
            _show_advice(AdviceKind.BuySnorkel, ZombiquariumConst.ADVICE_BUY_SNORKEL,
                ZombiquariumConst.ADVICE_SECONDS);
        }
        else if (score < 100 && _tutorial_state == TutorialState.BuySnorkel)
        {
            _tutorial_state = TutorialState.Off;
            _clear_arrow();
            _clear_advice(AdviceKind.BuySnorkel);
        }

        // 4. 点奖杯：BOUGHT_SNORKEL → CLICK_TROPHY 同样只喊一次
        if (score >= ZombiquariumConst.WINNING_SCORE && _tutorial_state == TutorialState.BoughtSnorkel)
        {
            _tutorial_state = TutorialState.ClickTrophy;
            _point_at_card("pvz:zombiquarium_trophy");
            _show_advice(AdviceKind.ClickTrophy, ZombiquariumConst.ADVICE_CLICK_TROPHY,
                ZombiquariumConst.ADVICE_SECONDS);
        }
        else if (score < ZombiquariumConst.WINNING_SCORE && _tutorial_state == TutorialState.ClickTrophy)
        {
            _tutorial_state = TutorialState.BoughtSnorkel;
            _clear_arrow();
            _clear_advice(AdviceKind.ClickTrophy);
        }
    }

    /// <summary>提示条计时（原版 `MessageWidget::IsBeingDisplayed()` 的替身）</summary>
    private void _tick_advice(float delta)
    {
        if (_advice_kind == AdviceKind.None || _advice_time_left <= 0.0f)
        {
            return;
        }
        _advice_time_left -= delta;
        if (_advice_time_left <= 0.0f)
        {
            _hide_advice();
        }
    }

    /// <summary>
    /// 显示提示，等价 `Board::DisplayAdvice`：同一句（`mHelpDisplayed`）只放一次，
    /// 播过之后即使被 ClearAdvice 收掉也不再出现。已在播别的句子时直接换上并重新计时。
    /// </summary>
    private void _show_advice(AdviceKind kind, string text, float seconds)
    {
        if (kind == AdviceKind.None)
        {
            _hide_advice();
            return;
        }
        if (_advice_shown.Contains(kind))
        {
            return;
        }
        _advice_shown.Add(kind);
        _advice_kind = kind;
        _advice_time_left = seconds;
        if (_screen != null && GodotObject.IsInstanceValid(_screen))
        {
            _screen.show_tutorial_hint(text);
        }
    }

    /// <summary>按 key 清提示（原版 `ClearAdvice(theHelpIndex)` 只清自己那一句）</summary>
    private void _clear_advice(AdviceKind kind)
    {
        if (kind == AdviceKind.None || _advice_kind != kind)
        {
            return;
        }
        _hide_advice();
    }

    private void _hide_advice()
    {
        _advice_kind = AdviceKind.None;
        _advice_time_left = 0.0f;
        if (_screen != null && GodotObject.IsInstanceValid(_screen))
        {
            _screen.show_tutorial_hint("");
        }
    }

    private void _point_at_card(StringName card_id)
    {
        if (_screen != null && GodotObject.IsInstanceValid(_screen))
        {
            // 原版 `TutorialArrowShow(mSeedBank->mX + packet.mX, ...)`：指到卡槽里对应的卡
            _screen.point_tutorial_arrow(1, card_id);
        }
    }

    private void _clear_arrow()
    {
        if (_screen != null && GodotObject.IsInstanceValid(_screen))
        {
            _screen.point_tutorial_arrow(0, "");
        }
    }

    #endregion

    #region 内部工具

    private void _sync_to_board()
    {
        if (_map == null || !GodotObject.IsInstanceValid(_map))
        {
            return;
        }
        Position = _map.get_battle_origin();
    }

    private void _finish(bool is_win)
    {
        if (_is_finished)
        {
            return;
        }
        _is_finished = true;
        SetProcess(false);
        _clear_arrow();
        _hide_advice();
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
