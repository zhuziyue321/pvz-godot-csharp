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
    /// <summary>背景音乐播放器（只有一路：原版同时播的是同一首曲子的主 / 鼓 / 踩镲声道）</summary>
    private AudioStreamPlayer _music_player;
    /// <summary>当前曲目（`MusicTracks` 的键；空 = 没在播）</summary>
    private string _music_key = "";
    private Tween _music_tween;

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
    /// </summary>
    public void play_foley(AudioStream stream, float volumeDb = 0.0f, StringName gateKey = default)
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
        play_sfx_with_pool(stream, volumeDb);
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
        _music_player.VolumeDb = fade_in_seconds > 0.0f ? -80.0f : VolumeDb(music_volume);
        _music_player.Play();
        Log.Info($"音乐：切到 {key}（循环点 {track.loop_offset:0.###}s / 一遍 {track.seconds:0.#}s）");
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
        if (_music_player != null)
        {
            _music_player.StreamPaused = paused;
        }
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
