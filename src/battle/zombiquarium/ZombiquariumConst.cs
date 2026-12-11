using Godot;
using System;

namespace Pvz;

/// <summary>
/// 僵尸水族馆（Zombiquarium，原版迷你游戏第 8 关）的玩法常量。
///
/// 本关不是草坪防守：点鱼缸花 5 阳光造脑子喂潜水僵尸 → 僵尸定时吐 25 阳光 →
/// 攒够 1000 阳光买奖杯通关；僵尸不喂会掉血，掉到 0 就死，全死光判负。
///
/// 数值逐条来自原版反编译 `../stabledecompile-master/Lawn/`（行号标在每条后面），
/// 与 Dream `src/core/consts/const_zombiquarium.gd` 同口径。
/// </summary>
public static class ZombiquariumConst
{
    #region 阳光与购买

    /// <summary>开局阳光：原版 `Board.cpp:1358` 默认 50</summary>
    public const int SUN_START = 50;

    /// <summary>买一只潜水僵尸 100 阳光：`Plant.cpp:5004`</summary>
    public const int PET_SUN_COST = 100;

    /// <summary>买奖杯 1000 阳光：`Plant.cpp:5005`</summary>
    public const int TROPHY_SUN_COST = 1000;

    /// <summary>通关分数：`Challenge.cpp:61` `ZOMBIQUARIUM_WINNING_SCORE`</summary>
    public const int WINNING_SCORE = 1000;

    /// <summary>造一个脑子 5 阳光：`Challenge.cpp:3375`</summary>
    public const int BRAIN_SUN_COST = 5;

    /// <summary>缸里同时最多 3 个脑子：`Challenge.cpp:3375`</summary>
    public const int BRAIN_MAX_NUM = 3;

    /// <summary>场上最多 100 只宠物：`Challenge.cpp:3322`</summary>
    public const int PET_MAX_NUM = 100;

    /// <summary>一颗阳光的面值（原版 `COIN_SUN` = 25）</summary>
    public const int PET_SUN_VALUE = 25;

    #endregion

    #region 宠物（潜水僵尸）

    /// <summary>开局 2 只：`Challenge.cpp:311-312`</summary>
    public const int PET_NUM_START = 2;

    /// <summary>初始血量：`Zombie.cpp:867`</summary>
    public const int PET_HEALTH_INIT = 200;

    /// <summary>血量上限：`Zombie.cpp:896`（水族馆专用 300）</summary>
    public const int PET_HEALTH_MAX = 300;

    /// <summary>血量高于 150 就不找脑子：`Zombie.cpp:3081`</summary>
    public const int PET_SEEK_HEALTH = 150;

    /// <summary>吃到一个脑子回 200 血（封顶 300）：`Zombie.cpp:3108-3109`</summary>
    public const int PET_EAT_HEAL = 200;

    /// <summary>每 100 tick 掉 10 血：`Zombie.cpp:3251-3253`</summary>
    public const int PET_DAMAGE_INTERVAL_TICK = 100;

    /// <summary>每次掉血数值</summary>
    public const int PET_DAMAGE_VALUE = 10;

    /// <summary>血量低于 100 身上发绿：`Zombie.cpp:5712-5714`</summary>
    public const int PET_GREEN_HEALTH = 100;

    /// <summary>发绿的 colorize（原版 `Color(100,150,25)`）</summary>
    public static readonly Color PET_GREEN_COLOR = new Color(100.0f / 255.0f, 150.0f / 255.0f, 25.0f / 255.0f);

    /// <summary>第一次吐阳光的间隔（tick）：`Zombie.cpp:868`</summary>
    public static readonly Vector2I PET_SUMMON_INIT_RANGE = new Vector2I(200, 400);

    /// <summary>之后每次吐阳光的间隔（tick）：`Zombie.cpp:3247`</summary>
    public static readonly Vector2I PET_SUMMON_RANGE = new Vector2I(1000, 1500);

    /// <summary>嘴部锚点（相对 mPos）：`Zombie.cpp:3092 / 3246` 都是 `mPos + (50,40)`</summary>
    public static readonly Vector2 PET_MOUTH_OFFSET = new Vector2(50.0f, 40.0f);

    /// <summary>游动范围：`Zombie.cpp:3186-3201`（x 0~680、y 100~400）</summary>
    public static readonly Vector2 PET_AREA_X = new Vector2(0.0f, 680.0f);

    public static readonly Vector2 PET_AREA_Y = new Vector2(100.0f, 400.0f);

    /// <summary>来回游的折返点：`Zombie.cpp:3215-3223`</summary>
    public static readonly Vector2 PET_TURN_X = new Vector2(200.0f, 550.0f);

    /// <summary>生成位置：`Challenge.cpp:3310-3311`</summary>
    public static readonly Vector2 PET_SPAWN_X = new Vector2(50.0f, 650.0f);

    public static readonly Vector2 PET_SPAWN_Y = new Vector2(100.0f, 400.0f);

    #endregion

    #region 游动状态机

    /// <summary>一 tick = 1/100 秒（原版棋盘 100 次/秒；数值全是每 tick 口径）</summary>
    public const float TICK_SECONDS = 1.0f / 100.0f;

    /// <summary>每 tick 加速度：`Zombie.cpp:3232`</summary>
    public const float SPEED_STEP = 0.01f;

    /// <summary>加速游上限：`Zombie.cpp:3211`</summary>
    public const float SPEED_ACCEL = 0.5f;

    /// <summary>来回游上限：`Zombie.cpp:3225`</summary>
    public const float SPEED_BACK_AND_FORTH = 0.3f;

    /// <summary>慢慢飘上限：`Zombie.cpp:3229`</summary>
    public const float SPEED_DRIFT = 0.05f;

    /// <summary>出界减速：`Zombie.cpp:3206`</summary>
    public const float SPEED_OUT_OF_BOUNDS_SCALE = 0.3f;

    /// <summary>阶段计时（tick）：`Zombie.cpp:866`</summary>
    public const int PHASE_TICKS_DRIFT_INIT = 200;

    /// <summary>咬脑子的阶段计时：`Zombie.cpp:3113`</summary>
    public const int PHASE_TICKS_BITE = 200;

    /// <summary>咬完回到漂游的阶段计时：`Zombie.cpp:3147`</summary>
    public const int PHASE_TICKS_DRIFT_AFTER_BITE = 100;

    /// <summary>随机阶段计时：`Zombie.cpp:3157 / 3171 / 3178`</summary>
    public static readonly Vector2I PHASE_TICKS_RANDOM = new Vector2I(300, 1000);

    #endregion

    #region 脑子

    /// <summary>脑子投放位置 = 点击点 - (15,15)：`Challenge.cpp:3355-3356`</summary>
    public static readonly Vector2 BRAIN_OFFSET = new Vector2(15.0f, 15.0f);

    /// <summary>吃到脑子的判定距离：`Zombie.cpp:3103`</summary>
    public const float BRAIN_EAT_DISTANCE = 50.0f;

    /// <summary>下沉速度（每 tick）：`Challenge.cpp:3436`</summary>
    public const float BRAIN_SINK_PER_TICK = 0.15f;

    /// <summary>沉到缸底就死：`Challenge.cpp:3437`</summary>
    public const float BRAIN_DEATH_Y = 500.0f;

    /// <summary>落地 15 tick 之后才能被吃：`Zombie.cpp:3090`</summary>
    public const int BRAIN_EAT_DELAY_TICK = 15;

    /// <summary>脑子贴图</summary>
    public const string BRAIN_TEXTURE = "res://pak/images/brain.png";

    #endregion

    #region 点击与提示

    /// <summary>点鱼缸造脑子的范围：`Challenge.cpp` `ZombiquariumMouseDown`（80~720 / 90~430）</summary>
    public static readonly Rect2 CLICK_AREA = new Rect2(80.0f, 90.0f, 640.0f, 340.0f);

    /// <summary>
    /// 提示条停留时长：原版 `MESSAGE_STYLE_HINT_TALL_FAST` 的 `mDuration = 500` tick（5 秒），
    /// 到点自己收起；原版每 tick 重发的句子（「就要成功了」）会一直续着
    /// </summary>
    public const float ADVICE_SECONDS = 5.0f;

    public const string ADVICE_CLICK_TO_FEED = "点击鱼缸给僵尸喂食";

    /// <summary>{0} = 通关分数 1000</summary>
    public const string ADVICE_COLLECT_SUN = "需要得到{0}点阳光才能通过这关";

    /// <summary>阳光到这个数就教玩家买潜水僵尸：`Challenge.cpp:3400`</summary>
    public const int ADVICE_BUY_SNORKEL_SCORE = 110;

    public const string ADVICE_BUY_SNORKEL = "点击购买更多的潜水僵尸！";

    public const string ADVICE_CLICK_TROPHY = "点击奖杯来完成关卡！";

    public const string ADVICE_ALMOST_THERE = "就要成功了！";

    public const string ADVICE_DEATH = "你的宠物僵尸已经全部死亡了！";

    #endregion

    #region 动画

    /// <summary>仓库导出的 .tres 基准 12fps，原版速率 R → speed = R / 12</summary>
    public const float REANIM_BASE_FPS = 12.0f;

    public static readonly StringName ANIM_SWIM = "Zombie_snorkle_aquarium_swim";

    public static readonly StringName ANIM_BITE = "Zombie_snorkle_aquarium_bite";

    public static readonly StringName ANIM_DEATH = "Zombie_snorkle_aquarium_death";

    /// <summary>游泳播放速率：`Zombie.cpp:861 / 3143`</summary>
    public static readonly Vector2 ANIM_RATE_SWIM = new Vector2(8.0f, 10.0f);

    /// <summary>乱窜播放速率：`Zombie.cpp:3158 / 3172 / 3179`</summary>
    public static readonly Vector2 ANIM_RATE_FAST = new Vector2(15.0f, 20.0f);

    /// <summary>咬脑子播放速率：`Zombie.cpp:3111`</summary>
    public const float ANIM_RATE_BITE = 24.0f;

    /// <summary>死亡播放速率：`Zombie.cpp:8966`</summary>
    public const float ANIM_RATE_DEATH = 14.0f;

    #endregion

    #region 音效

    public const string SOUND_BUZZER = "res://pak/sounds/buzzer.ogg";

    public const string SOUND_TAP = "res://pak/sounds/tap.ogg";

    public const string SOUND_SLURP = "res://pak/sounds/slurp.ogg";

    public const string SOUND_SPLASH = "res://pak/sounds/zombiesplash.ogg";

    public const string SOUND_DIE = "res://pak/sounds/zombaquarium_die.ogg";

    #endregion

    /// <summary>水族馆里的僵尸类型（原版只有潜水僵尸）</summary>
    public static readonly StringName PET_ZOMBIE_ID = "pvz:snorkel";
}
