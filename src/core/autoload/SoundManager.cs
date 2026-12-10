using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using Godot.Collections;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 音效播放 + 音量（autoload: SoundManager）
///
/// 移植自 `src/core/autoload/sound_manager.gd`：多路音效池、Foley 限流、循环音效句柄、
/// 音乐 / 音效两条 0~1 线性增益（写 `user://settings.cfg` 的 [audio] 段）。
/// </summary>
public partial class SoundManager : Node
{
    public const int POOL_SIZE = 8;
    public const string SAVE_PATH = "user://settings.cfg";
    public const string SECTION = "audio";

    /// <summary>同一个 FoleyType 在 0.1 秒内不重复播放（非循环音效不许叠）</summary>
    public const float FOLEY_MIN_INTERVAL = 0.1f;

    /// <summary>
    /// 原版 `TodFoley.cpp` 的 `gLawnFoleyParamArray` 第二列 `mPitchRange`：每个 **FoleyType**
    /// 每次播放随机升 / 降 `[0, mPitchRange)` 个半音（`PlayFoley()` → `Sexy::Rand(mPitchRange)`）。
    /// 注意这一列**不是音量** —— 原版 Foley 表里没有音量字段，音量只来自样本本身。
    ///
    /// 项目按样本路径查这张表（`FoleyType` 在播放点已经散成资源常量，路径是唯一稳定的键）：
    /// 调用方显式传了 `pitchRange` 就以调用方为准，否则用表里的值。
    ///
    /// 四个样本被两个 FoleyType 共用、音高范围不同的，取主导那个（括号里是另一支）：
    /// `explosion` 0（`FOLEY_BOSS_EXPLOSION_SMALL` 2）、`throw2` 10（`FOLEY_UMBRELLA` 2）、
    /// `plant_water` 0（`FOLEY_ZOMBIESPLASH` 10）、`zombie_entering_water` 0（同前）。
    /// </summary>
    private static readonly System.Collections.Generic.Dictionary<string, float> FoleyPitchRanges = new()
    {
        ["res://pak/sounds/ballooninflate.ogg"] = 10.0f,
        ["res://pak/sounds/basketball.ogg"] = 10.0f,
        ["res://pak/sounds/bigchomp.ogg"] = -2.0f,
        ["res://pak/sounds/bonk.ogg"] = 2.0f,
        ["res://pak/sounds/bowlingimpact.ogg"] = -3.0f,
        ["res://pak/sounds/bungee_scream.ogg"] = 2.0f,
        ["res://pak/sounds/bungee_scream2.ogg"] = 2.0f,
        ["res://pak/sounds/bungee_scream3.ogg"] = 2.0f,
        ["res://pak/sounds/butter.ogg"] = 2.0f,
        ["res://pak/sounds/chompsoft.ogg"] = 4.0f,
        ["res://pak/sounds/coblaunch.ogg"] = 10.0f,
        ["res://pak/sounds/coin.ogg"] = 10.0f,
        ["res://pak/sounds/dirt_rise.ogg"] = 5.0f,
        ["res://pak/sounds/firepea.ogg"] = 10.0f,
        ["res://pak/sounds/fume.ogg"] = 10.0f,
        ["res://pak/sounds/gargantuar_thump.ogg"] = 2.0f,
        ["res://pak/sounds/gargantudeath.ogg"] = 3.0f,
        ["res://pak/sounds/grassstep.ogg"] = 2.0f,
        ["res://pak/sounds/gravestone_rumble.ogg"] = 10.0f,
        ["res://pak/sounds/hydraulic_short.ogg"] = 3.0f,
        ["res://pak/sounds/ignite.ogg"] = 5.0f,
        ["res://pak/sounds/ignite2.ogg"] = 5.0f,
        ["res://pak/sounds/imp.ogg"] = 5.0f,
        ["res://pak/sounds/imp2.ogg"] = 5.0f,
        ["res://pak/sounds/jack_surprise.ogg"] = 1.0f,
        ["res://pak/sounds/jack_surprise2.ogg"] = 1.0f,
        ["res://pak/sounds/juicy.ogg"] = 2.0f,
        ["res://pak/sounds/kernelpult.ogg"] = 10.0f,
        ["res://pak/sounds/kernelpult2.ogg"] = 10.0f,
        ["res://pak/sounds/lawnmower.ogg"] = 10.0f,
        ["res://pak/sounds/limbs_pop.ogg"] = 10.0f,
        ["res://pak/sounds/lowgroan.ogg"] = 2.0f,
        ["res://pak/sounds/lowgroan2.ogg"] = 2.0f,
        ["res://pak/sounds/magnetshroom.ogg"] = 2.0f,
        ["res://pak/sounds/melonimpact.ogg"] = -5.0f,
        ["res://pak/sounds/melonimpact2.ogg"] = -5.0f,
        ["res://pak/sounds/newspaper_rarrgh.ogg"] = -2.0f,
        ["res://pak/sounds/newspaper_rarrgh2.ogg"] = -2.0f,
        ["res://pak/sounds/newspaper_rip.ogg"] = -2.0f,
        ["res://pak/sounds/plantgrow.ogg"] = -2.0f,
        ["res://pak/sounds/plastichit.ogg"] = 5.0f,
        ["res://pak/sounds/plastichit2.ogg"] = 5.0f,
        ["res://pak/sounds/pogo_zombie.ogg"] = 4.0f,
        ["res://pak/sounds/points.ogg"] = 10.0f,
        ["res://pak/sounds/polevault.ogg"] = 5.0f,
        ["res://pak/sounds/pool_cleaner.ogg"] = 2.0f,
        ["res://pak/sounds/puff.ogg"] = 10.0f,
        ["res://pak/sounds/shieldhit.ogg"] = 10.0f,
        ["res://pak/sounds/shieldhit2.ogg"] = 10.0f,
        ["res://pak/sounds/shoop.ogg"] = -5.0f,
        ["res://pak/sounds/shovel.ogg"] = 5.0f,
        ["res://pak/sounds/slurp.ogg"] = 2.0f,
        ["res://pak/sounds/snow_pea_sparkles.ogg"] = 10.0f,
        ["res://pak/sounds/splat.ogg"] = 10.0f,
        ["res://pak/sounds/splat2.ogg"] = 10.0f,
        ["res://pak/sounds/splat3.ogg"] = 10.0f,
        ["res://pak/sounds/squash_hmm.ogg"] = 2.0f,
        ["res://pak/sounds/squash_hmm2.ogg"] = 2.0f,
        ["res://pak/sounds/swing.ogg"] = 2.0f,
        ["res://pak/sounds/throw.ogg"] = 10.0f,
        ["res://pak/sounds/throw2.ogg"] = 10.0f,
        ["res://pak/sounds/thunder.ogg"] = 10.0f,
        ["res://pak/sounds/vase_breaking.ogg"] = -5.0f,
        ["res://pak/sounds/watering.ogg"] = 10.0f,
        ["res://pak/sounds/yuck.ogg"] = 1.0f,
        ["res://pak/sounds/yuck2.ogg"] = 1.0f,
        ["res://pak/sounds/zamboni.ogg"] = 5.0f,
        ["res://pak/sounds/zombie_falling_1.ogg"] = 10.0f,
        ["res://pak/sounds/zombie_falling_2.ogg"] = 10.0f,
    };

    public static SoundManager Instance { get; private set; }

    /// <summary>音乐音量（0~1 线性）</summary>
    public float music_volume = 0.65f;
    /// <summary>音效音量（0~1 线性；1 = 不衰减）</summary>
    public float sfx_volume = 1.0f;

    private readonly List<AudioStreamPlayer> _players = new();
    private int _next;
    /// <summary>限流键 → 上次播放的毫秒时间（play_foley() 用）</summary>
    private readonly System.Collections.Generic.Dictionary<StringName, ulong> _foleyLastPlayed = new();
    /// <summary>命名声道 → 独占播放器（play_sfx_channel() 用）</summary>
    private readonly System.Collections.Generic.Dictionary<StringName, AudioStreamPlayer> _channels = new();
    /// <summary>背景音乐播放器（主曲；原版同时播的是同一首曲子的主 / 鼓 / 踩镲声道）</summary>
    private AudioStreamPlayer _music_player;
    /// <summary>鼓层（原版 `MUSIC_FILE_DRUMS`；只有 burst scheme 1 的曲目才有）</summary>
    private AudioStreamPlayer _drums_player;
    /// <summary>踩镲层（原版 `MUSIC_FILE_HIHATS`）</summary>
    private AudioStreamPlayer _hihats_player;
    /// <summary>当前曲目（`MusicTracks` 的键；空 = 没在播）</summary>
    private string _music_key = "";
    private MusicTracks.Track _music_track;
    private Tween _music_tween;

    // --- burst 状态机（原版 `Music::UpdateMusicBurst()`，scheme 1）---
    // 原版按 100 tick/秒 的帧计数推进；这里把 delta 累加成 tick，再逐 tick 跑同一套计数。
    private const int BURST_TICKS_PER_SECOND = 100;
    private const int BURST_ZOMBIE_START = 10;      // 僵尸 ≥ 10 起 burst
    private const int BURST_ZOMBIE_STOP = 4;        // 僵尸 < 4 收 burst
    private const int MUSIC_BURST_OFF = 0;
    private const int MUSIC_BURST_STARTING = 1;
    private const int MUSIC_BURST_ON = 2;
    private const int MUSIC_BURST_FINISHING = 3;
    private const int MUSIC_DRUMS_OFF = 0;
    private const int MUSIC_DRUMS_ON_QUEUED = 1;
    private const int MUSIC_DRUMS_ON = 2;
    private const int MUSIC_DRUMS_OFF_QUEUED = 3;
    private const int MUSIC_DRUMS_FADING = 4;

    private bool _music_paused;
    private int _burst_state = MUSIC_BURST_OFF;
    private int _burst_counter;
    private int _drums_state = MUSIC_DRUMS_OFF;
    private int _drums_counter;
    private float _hihats_gain;
    private float _drums_gain;
    private double _burst_tick_accum;
    /// <summary>场上僵尸数（`BattleScreen` 每帧喂；不在战场时 0）</summary>
    private int _burst_zombies;

    public override void _EnterTree()
    {
        Instance = this;
    }

    public override void _ExitTree()
    {
        if (Instance == this)
        {
            Instance = null;
        }
    }

    public override void _Ready()
    {
        // 战斗暂停（get_tree().paused）时按钮音效、音乐照常播
        ProcessMode = ProcessModeEnum.Always;
        for (var i = 0; i < POOL_SIZE; i++)
        {
            var player = new AudioStreamPlayer { Bus = "Master" };
            AddChild(player);
            _players.Add(player);
        }
        _music_player = new AudioStreamPlayer { Bus = "Master" };
        AddChild(_music_player);
        _drums_player = new AudioStreamPlayer { Bus = "Master" };
        AddChild(_drums_player);
        _hihats_player = new AudioStreamPlayer { Bus = "Master" };
        AddChild(_hihats_player);
        ReadAudio();
        // 音量要在读档之后再落到播放器上（否则第一首曲子用的是默认 0.65）
        _music_player.VolumeDb = VolumeDb(music_volume);
    }

    /// <summary>
    /// 用轮转的播放器播一段音效（同一帧连播多个时不会互相截断）
    ///
    /// [param pitch] 音高偏移（百分比，原版 `SoundInstance::AdjustPitch()` 的口径：
    /// 0 = 原调、6 ≈ 高 6%）。播放器是轮转复用的，所以每次都显式写回，
    /// 不传就是 1.0，免得上一发声的变调留到下一发上。
    /// </summary>
    public void play_sfx_with_pool(AudioStream stream, float volumeDb = 0.0f, float pitch = 0.0f)
    {
        if (stream == null || _players.Count == 0)
        {
            return;
        }
        var player = _players[_next];
        _next = (_next + 1) % _players.Count;
        player.PitchScale = 1.0f + pitch / 100.0f;
        player.Stream = stream;
        player.VolumeDb = volumeDb + VolumeDb(sfx_volume);
        player.Play();
        EmitSoundPlayed(player, stream);
    }

    /// <summary>
    /// 播一条「同族音效 0.1 秒内不叠加」的音效（原版 TodFoley::PlayFoleyPitch()）。
    /// gate_key 是限流键：一个 FoleyType 的多个样本要传同一个 key；空 = 按音源路径。
    ///
    /// [param pitchRange] 原版 `FoleyParams::mPitchRange`：每次播放随机升
    /// `[0, pitchRange)` 个半音（`PlayFoley()` 里 `Rand(mPitchRange)` → `AdjustPitch()`）。
    /// 0 = 原调；常见档位：挥锤 / bonk 2、塑料 5、铁桶 / 掉阳光 10。
    /// </summary>
    public void play_foley(AudioStream stream, float volumeDb = 0.0f, StringName gateKey = default,
        float pitchRange = 0.0f)
    {
        if (stream == null)
        {
            return;
        }
        // 限流键：显式 gate 优先；没有就用音源路径，路径为空（运行时合成 / 无资源路径的音源）
        // 再退到实例 id —— 别直接拿可能为 null 的 ResourcePath 去构 StringName（会 NRE）
        var key = gateKey;
        if (GlobalUtils.is_empty_name(key))
        {
            var path = stream.ResourcePath;
            key = string.IsNullOrEmpty(path)
                ? new StringName(stream.GetInstanceId().ToString())
                : new StringName(path);
        }
        var now = Time.GetTicksMsec();
        var last = _foleyLastPlayed.TryGetValue(key, out var value) ? value : 0UL;
        if (now - last < (ulong)(FOLEY_MIN_INTERVAL * 1000.0f))
        {
            return;
        }
        _foleyLastPlayed[key] = now;
        // 调用方没指定就按原版 Foley 表查（`FoleyPitchRanges`：路径 → mPitchRange）
        if (pitchRange == 0.0f && FoleyPitchRanges.TryGetValue(stream.ResourcePath ?? "", out float tableRange))
        {
            pitchRange = tableRange;
        }
        // 原版 `AdjustPitch(theNumSteps)`：频率 × 2^(半音 / 12)，这里折成 play_sfx_with_pool 的百分比口径
        var pitch = 0.0f;
        if (pitchRange != 0.0f)
        {
            double low = Mathf.Min(0.0f, pitchRange);
            double high = Mathf.Max(0.0f, pitchRange);
            var steps = (float)GD.RandRange(low, high);
            pitch = (Mathf.Pow(2.0f, steps / 12.0f) - 1.0f) * 100.0f;
        }
        play_sfx_with_pool(stream, volumeDb, pitch);
    }

    /// <summary>
    /// 用一条**命名声道**播音效：同一条声道再播会顶掉上一发（原版一个 `FoleyType` 只留一路实例）。
    ///
    /// `play_sfx_with_pool()` 是轮转池，连点会叠成两条；需要「同一角色同时只一句话」的地方
    /// （戴夫的台词）走这里，`stop_sfx_channel()` 负责收尾。
    /// </summary>
    public void play_sfx_channel(StringName channel, AudioStream stream, float volumeDb = 0.0f)
    {
        if (stream == null || GlobalUtils.is_empty_name(channel))
        {
            play_sfx_with_pool(stream, volumeDb);
            return;
        }
        if (!_channels.TryGetValue(channel, out var player) || player == null || !IsInstanceValid(player))
        {
            player = new AudioStreamPlayer { Bus = "Master" };
            AddChild(player);
            _channels[channel] = player;
        }
        player.Stop();
        player.PitchScale = 1.0f;
        player.Stream = stream;
        player.VolumeDb = volumeDb + VolumeDb(sfx_volume);
        player.Play();
        EmitSoundPlayed(player, stream);
    }

    /// <summary>停掉某条命名声道上正在播的音效；这条声道没播过 / 已经停了都安全</summary>
    public void stop_sfx_channel(StringName channel)
    {
        if (GlobalUtils.is_empty_name(channel))
        {
            return;
        }
        if (_channels.TryGetValue(channel, out var player) && player != null && IsInstanceValid(player))
        {
            player.Stop();
        }
    }

    /// <summary>循环播一段音效，返回播放器句柄，调用方用 stop_sfx_looped() 停</summary>
    public AudioStreamPlayer play_sfx_looped(AudioStream stream)
    {
        if (stream == null)
        {
            return null;
        }
        var player = new AudioStreamPlayer
        {
            Bus = "Master",
            Stream = stream,
            VolumeDb = VolumeDb(sfx_volume),
        };
        AddChild(player);
        player.Play();
        EmitSoundPlayed(player, stream);
        return player;
    }

    /// <summary>停掉 play_sfx_looped() 的句柄；重复停 / 已释放的句柄都安全</summary>
    public void stop_sfx_looped(AudioStreamPlayer player)
    {
        if (player == null || !IsInstanceValid(player))
        {
            return;
        }
        player.Stop();
        player.QueueFree();
    }

    private void EmitSoundPlayed(AudioStreamPlayer player, AudioStream stream)
    {
        if (CoreEvents.has_listeners(CoreEvents.SOUND_PLAYED))
        {
            CoreEvents.emit(CoreEvents.SOUND_PLAYED, new GodotDictionary
            {
                { "path", stream.ResourcePath },
                { "volume_db", player.VolumeDb },
            });
        }
    }

    //region 背景音乐

    /// <summary>当前正在播的曲目（`MusicTracks` 的键；没在播 = 空串）</summary>
    public string get_current_music()
    {
        return _music_player != null && _music_player.Playing ? _music_key : "";
    }

    /// <summary>
    /// 切一首背景音乐（原版 `Music::PlayMusic()`）：同一首正在播就什么都不做，
    /// 换曲则从头开始。曲目名用 `MusicTracks` 的 `MUSIC_TUNE_*`。
    ///
    /// 循环点靠 `AudioStreamOggVorbis.loop_offset`（烘焙时按模块 Bxx 跳回的位置算好），
    /// 所以带前奏的曲子循环时会跳过前奏（同原版 `BASS_POS_MUSIC_ORDER` 的效果）。
    /// </summary>
    public void play_music(string key, float fade_in_seconds = 0.0f)
    {
        var track = MusicTracks.find(key);
        if (track == null)
        {
            Log.Warn($"SoundManager：没有登记的音乐「{key}」");
            return;
        }
        if (_music_player == null)
        {
            return;
        }
        if (_music_key == key && _music_player.Playing)
        {
            return;
        }
        var stream = AssetRegistry.get_audio(track.path);
        if (stream == null)
        {
            Log.Warn($"SoundManager：音乐文件缺失（{track.path}）");
            return;
        }
        ApplyLoop(stream, track.loop_offset);
        _music_tween?.Kill();
        _music_tween = null;
        _music_player.Stop();
        _music_player.Stream = stream;
        _music_player.StreamPaused = false;
        _music_key = key;
        _music_track = track;
        _music_player.VolumeDb = fade_in_seconds > 0.0f ? -80.0f : VolumeDb(music_volume);
        _music_player.Play();
        _start_music_layers(track);
        Log.Info($"音乐：切到 {key}（循环点 {track.loop_offset:0.###}s / 一遍 {track.seconds:0.#}s"
                 + $"{(track.has_burst ? " / 含鼓层" : "")}）");
        if (fade_in_seconds > 0.0f)
        {
            _music_tween = CreateTween();
            _music_tween.SetPauseMode(Tween.TweenPauseMode.Process);
            _music_tween.TweenProperty(_music_player, "volume_db", VolumeDb(music_volume), fade_in_seconds);
        }
    }

    /// <summary>原版 `Music::MakeSureMusicIsPlaying()`：不是这首就换过去（同曲不打断）</summary>
    public void make_sure_music(string key, float fade_in_seconds = 0.0f)
    {
        if (_music_key != key || _music_player == null || !_music_player.Playing)
        {
            play_music(key, fade_in_seconds);
        }
    }

    /// <summary>停背景音乐（原版 `Music::StopAllMusic()`）；`fade_out_seconds` &gt; 0 时淡出后再停</summary>
    public void stop_music(float fade_out_seconds = 0.0f)
    {
        if (_music_player == null)
        {
            return;
        }
        _music_key = "";
        _music_track = null;
        _reset_burst();
        StopMusicLayers();
        _music_tween?.Kill();
        _music_tween = null;
        if (fade_out_seconds <= 0.0f || !_music_player.Playing)
        {
            _music_player.Stop();
            _music_player.Stream = null;
            return;
        }
        _music_tween = CreateTween();
        _music_tween.SetPauseMode(Tween.TweenPauseMode.Process);
        _music_tween.TweenProperty(_music_player, "volume_db", -80.0f, fade_out_seconds);
        _music_tween.TweenCallback(Callable.From(() =>
        {
            if (_music_player != null && string.IsNullOrEmpty(_music_key))
            {
                _music_player.Stop();
                _music_player.Stream = null;
            }
        }));
    }

    /// <summary>战斗暂停 / 恢复（原版 `Music::GameMusicPause()`）：暂停期间不推进播放位置</summary>
    public void pause_music(bool paused)
    {
        _music_paused = paused;
        if (_music_player != null)
        {
            _music_player.StreamPaused = paused;
        }
        if (_drums_player != null && _drums_player.Playing)
        {
            _drums_player.StreamPaused = paused;
        }
        if (_hihats_player != null && _hihats_player.Playing)
        {
            _hihats_player.StreamPaused = paused;
        }
    }

    /// <summary>
    /// 喂给 burst 状态机的「场上僵尸数」（原版 `Board::CountZombiesOnScreen()`）。
    /// 只有 burst scheme 1 的曲目会用到；不在战场时由 `stop_music()` 复位。
    /// </summary>
    public void set_music_burst_zombies(int count)
    {
        _burst_zombies = Mathf.Max(count, 0);
    }

    /// <summary>鼓层当前增益（0~1；`test/music_probe` 的断言用）</summary>
    public float get_drums_gain()
    {
        return _drums_gain;
    }

    /// <summary>踩镲层当前增益（0~1；`test/music_probe` 的断言用）</summary>
    public float get_hihats_gain()
    {
        return _hihats_gain;
    }

    /// <summary>鼓 / 踩镲两路是否已经挂在当前曲上（回归探针用）</summary>
    public bool is_music_layers_active()
    {
        return _drums_player != null && _drums_player.Stream != null;
    }

    //region burst 分层

    /// <summary>
    /// 起两路 stem（原版 `PlayFromOffset(DRUMS/HIHATS, ..., 0.0)`）：和主曲同一时间轴、音量 0，
    /// 等 `UpdateMusicBurst()` 把音量抬起来。
    /// </summary>
    private void _start_music_layers(MusicTracks.Track track)
    {
        _reset_burst();
        if (!track.has_burst)
        {
            StopMusicLayers();
            return;
        }
        var drums = AssetRegistry.get_audio(track.drums_path);
        var hihats = AssetRegistry.get_audio(track.hihats_path);
        if (drums == null || hihats == null)
        {
            Log.Warn($"SoundManager：鼓层缺失（{track.drums_path} / {track.hihats_path}），这首按单层播");
            StopMusicLayers();
            return;
        }
        ApplyLoop(drums, track.loop_offset);
        ApplyLoop(hihats, track.loop_offset);
        foreach (var (player, stream) in new[]
                 {
                     (_drums_player, drums), (_hihats_player, hihats),
                 })
        {
            player.Stop();
            player.Stream = stream;
            player.StreamPaused = false;
            player.VolumeDb = -80.0f;
            player.Play();
        }
    }

    private void StopMusicLayers()
    {
        foreach (var player in new[] { _drums_player, _hihats_player })
        {
            if (player == null)
            {
                continue;
            }
            player.Stop();
            player.Stream = null;
        }
        _drums_gain = 0.0f;
        _hihats_gain = 0.0f;
    }

    private void _reset_burst()
    {
        _burst_state = MUSIC_BURST_OFF;
        _burst_counter = 0;
        _drums_state = MUSIC_DRUMS_OFF;
        _drums_counter = 0;
        _burst_tick_accum = 0.0;
        _drums_gain = 0.0f;
        _hihats_gain = 0.0f;
    }

    /// <summary>
    /// 每帧推进 burst：原版 `Music::UpdateMusicBurst()` 的 scheme 1（白天 / 泳池 / 浓雾 / 屋顶）。
    ///
    /// 与原版的两处差异（写进 `docs/模块/音乐.md`）：
    /// 1. 鼓层「排队等 order 变化」省掉 —— 本作三路 stem 是同一 order 区间烘的，天然等相位，
    ///    直接抬音量不会错拍（原版靠 `BASS_POS_MUSIC_ORDER` 对齐）。
    /// 2. 层音量按「主曲当前音量 × 层增益」算，主曲的淡入淡出、音量滑条会自动带上层。
    /// </summary>
    private void _update_music_burst(double delta)
    {
        if (_music_player == null || _music_player.Stream == null || _music_track == null || !_music_track.has_burst)
        {
            return;
        }
        if (_music_paused)
        {
            return;
        }
        _burst_tick_accum += delta * BURST_TICKS_PER_SECOND;
        var ticks = (int)_burst_tick_accum;
        if (ticks <= 0)
        {
            return;
        }
        _burst_tick_accum -= ticks;
        for (var i = 0; i < ticks; i++)
        {
            _step_burst_tick();
        }
        _drums_player.VolumeDb = VolumeDb(_layer_base_linear() * _drums_gain);
        _hihats_player.VolumeDb = VolumeDb(_layer_base_linear() * _hihats_gain);
        _sync_music_layers();
    }

    private void _step_burst_tick()
    {
        if (_burst_counter > 0)
        {
            _burst_counter--;
        }
        if (_drums_counter > 0)
        {
            _drums_counter--;
        }
        switch (_burst_state)
        {
            case MUSIC_BURST_OFF:
                _hihats_gain = 0.0f;
                _drums_gain = 0.0f;
                if (_burst_zombies >= BURST_ZOMBIE_START)
                {
                    _burst_state = MUSIC_BURST_STARTING;
                    _burst_counter = 400;
                }
                break;
            case MUSIC_BURST_STARTING:
                // 踩镲 4 秒线性淡入；第 1 秒鼓点进来（原版 400→100 排队 → order 变化起鼓）
                _hihats_gain = 1.0f - _burst_counter / 400.0f;
                _drums_gain = 0.0f;
                if (_drums_state == MUSIC_DRUMS_OFF && _burst_counter <= 100)
                {
                    _drums_state = MUSIC_DRUMS_ON;
                }
                _drums_gain = _drums_state == MUSIC_DRUMS_ON ? 1.0f : 0.0f;
                if (_burst_counter == 0)
                {
                    _burst_state = MUSIC_BURST_ON;
                    _burst_counter = 800;
                }
                break;
            case MUSIC_BURST_ON:
                _hihats_gain = 1.0f;
                _drums_gain = 1.0f;
                if (_burst_counter == 0 && _burst_zombies < BURST_ZOMBIE_STOP)
                {
                    _burst_state = MUSIC_BURST_FINISHING;
                    _burst_counter = 800;
                    _drums_state = MUSIC_DRUMS_FADING;
                    _drums_counter = 50;
                }
                break;
            case MUSIC_BURST_FINISHING:
                _hihats_gain = _burst_counter / 800.0f;
                if (_drums_state == MUSIC_DRUMS_FADING)
                {
                    _drums_gain = _drums_counter / 50.0f;
                    if (_drums_counter == 0)
                    {
                        _drums_state = MUSIC_DRUMS_OFF;
                        _drums_gain = 0.0f;
                    }
                }
                if (_burst_counter == 0 && _drums_state == MUSIC_DRUMS_OFF)
                {
                    _burst_state = MUSIC_BURST_OFF;
                    _hihats_gain = 0.0f;
                    _drums_gain = 0.0f;
                }
                break;
        }
    }

    /// <summary>层音量的基准 = 主曲此刻的线性音量（已含音乐音量滑条与淡入淡出）</summary>
    private float _layer_base_linear()
    {
        return _music_player != null ? Mathf.DbToLinear(_music_player.VolumeDb) : music_volume;
    }

    /// <summary>
    /// 三路纠偏：同一 order 区间烘出来的 stem 长度一致，只需按循环周期算相位差，
    /// 差超过 80ms 就把层 seek 回主曲的位置（原版 `MusicResync()` 的等价物）。
    /// </summary>
    private void _sync_music_layers()
    {
        if (_music_track == null || !_drums_player.Playing || !_hihats_player.Playing)
        {
            return;
        }
        var loop_offset = _music_track.loop_offset;
        var period = _music_track.seconds - loop_offset;
        if (period <= 0.0)
        {
            return;
        }
        var main_pos = _music_player.GetPlaybackPosition();
        foreach (var player in new[] { _drums_player, _hihats_player })
        {
            var diff = (main_pos - loop_offset) - (player.GetPlaybackPosition() - loop_offset);
            diff %= period;
            if (diff > period * 0.5)
            {
                diff -= period;
            }
            else if (diff < -period * 0.5)
            {
                diff += period;
            }
            if (System.Math.Abs(diff) > 0.08)
            {
                player.Seek(main_pos);
            }
        }
    }

    //endregion

    public override void _Process(double delta)
    {
        _update_music_burst(delta);
    }

    /// <summary>给流挂上循环（OGG / MP3 两种都用得上；别的格式原样）</summary>
    private static void ApplyLoop(AudioStream stream, double loop_offset)
    {
        switch (stream)
        {
            case AudioStreamOggVorbis ogg:
                ogg.Loop = true;
                ogg.LoopOffset = loop_offset;
                break;
            case AudioStreamMP3 mp3:
                mp3.Loop = true;
                mp3.LoopOffset = loop_offset;
                break;
        }
    }

    //endregion

    //region 音量

    public float get_music_volume()
    {
        return music_volume;
    }

    public void set_music_volume(float value)
    {
        var next = Mathf.Clamp(value, 0.0f, 1.0f);
        if (Mathf.IsEqualApprox(next, music_volume))
        {
            return;
        }
        music_volume = next;
        if (_music_player != null)
        {
            _music_tween?.Kill();
            _music_tween = null;
            _music_player.VolumeDb = VolumeDb(music_volume);
            // 层音量按主曲线性音量换算，这里跟着重算一次
            if (_drums_player != null && _drums_player.Playing)
            {
                _drums_player.VolumeDb = VolumeDb(_layer_base_linear() * _drums_gain);
            }
            if (_hihats_player != null && _hihats_player.Playing)
            {
                _hihats_player.VolumeDb = VolumeDb(_layer_base_linear() * _hihats_gain);
            }
        }
        SaveAudio();
        CoreEvents.emit(CoreEvents.SETTINGS_VOLUME_CHANGED, new GodotDictionary
        {
            { "music", music_volume },
            { "sfx", sfx_volume },
        });
    }

    public float get_sfx_volume()
    {
        return sfx_volume;
    }

    public void set_sfx_volume(float value)
    {
        var next = Mathf.Clamp(value, 0.0f, 1.0f);
        if (Mathf.IsEqualApprox(next, sfx_volume))
        {
            return;
        }
        sfx_volume = next;
        SaveAudio();
        CoreEvents.emit(CoreEvents.SETTINGS_VOLUME_CHANGED, new GodotDictionary
        {
            { "music", music_volume },
            { "sfx", sfx_volume },
        });
    }

    /// <summary>线性增益 → dB；0 走静音而不是 -inf</summary>
    private static float VolumeDb(float linear)
    {
        return linear <= 0.0001f ? -80.0f : Mathf.LinearToDb(linear);
    }

    private void SaveAudio()
    {
        var cfg = new ConfigFile();
        // 先读回原有内容（同文件里还有 KeyBindings 的 [keybindings] 段）
        cfg.Load(SAVE_PATH);
        cfg.SetValue(SECTION, "music", music_volume);
        cfg.SetValue(SECTION, "sfx", sfx_volume);
        var err = cfg.Save(SAVE_PATH);
        if (err != Error.Ok)
        {
            Log.Warn($"SoundManager：写入 {SAVE_PATH} 失败({(int)err})");
        }
    }

    private void ReadAudio()
    {
        var cfg = new ConfigFile();
        if (cfg.Load(SAVE_PATH) != Error.Ok || !cfg.HasSection(SECTION))
        {
            return;
        }
        music_volume = Mathf.Clamp((float)cfg.GetValue(SECTION, "music", music_volume).AsDouble(), 0.0f, 1.0f);
        sfx_volume = Mathf.Clamp((float)cfg.GetValue(SECTION, "sfx", sfx_volume).AsDouble(), 0.0f, 1.0f);
    }

    //endregion
}
