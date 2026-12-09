using Godot;

namespace Pvz;

/// <summary>
/// 背景音乐探针（免开画面）：`godot --headless --path . res://test/music_probe.tscn`
///
/// 盖住 `docs/模块/音乐.md` 里不靠耳朵也能判的部分：
/// 12 首曲目 + 4 首的鼓 / 镲 stem 都能取到、循环点非负；`play_music` / `make_sure_music` /
/// `stop_music` 的切曲与同曲不打断；`UpdateMusicBurst()` 的 scheme 1 在僵尸数跨过 10 / 4
/// 门槛时把两路层增益抬到 1、再收回 0；非 burst 曲不挂层。
///
/// 输出 `music_probe failures=N`，N &gt; 0 时退出码为 1（可接门禁）。
/// 探针要真等 4.5 + 9 秒（状态机按 100 tick/秒 走），总共约 14 秒。
/// </summary>
public partial class MusicProbe : Node
{
    private int _failures;
    private SoundManager _sound;

    public override async void _Ready()
    {
        _sound = SoundManager.Instance;
        if (_sound == null)
        {
            Log.Error("music_probe：SoundManager 没有挂成 autoload");
            GetTree().Quit(1);
            return;
        }

        CheckTracks();
        CheckPlayAndSwitch();
        await CheckBurst();
        CheckNonBurstTune();

        Log.Info($"music_probe failures={_failures}");
        GetTree().Quit(_failures > 0 ? 1 : 0);
    }

    /// <summary>12 首曲目 + 4 首的鼓 / 镲 stem 都在，循环点落在曲子长度内</summary>
    private void CheckTracks()
    {
        string[] keys =
        {
            MusicTracks.MUSIC_TUNE_DAY_GRASSWALK, MusicTracks.MUSIC_TUNE_NIGHT_MOONGRAINS,
            MusicTracks.MUSIC_TUNE_POOL_WATERYGRAVES, MusicTracks.MUSIC_TUNE_CHOOSE_YOUR_SEEDS,
            MusicTracks.MUSIC_TUNE_FOG_RIGORMORMIST, MusicTracks.MUSIC_TUNE_TITLE_CRAZY_DAVE_MAIN_THEME,
            MusicTracks.MUSIC_TUNE_FINAL_BOSS_BRAINIAC_MANIAC, MusicTracks.MUSIC_TUNE_MINIGAME_LOONBOON,
            MusicTracks.MUSIC_TUNE_PUZZLE_CEREBRAWL, MusicTracks.MUSIC_TUNE_ROOF_GRAZETHEROOF,
            MusicTracks.MUSIC_TUNE_CONVEYER, MusicTracks.MUSIC_TUNE_ZEN_GARDEN,
        };
        foreach (var key in keys)
        {
            var track = MusicTracks.find(key);
            if (track == null)
            {
                Expect(false, $"曲目表缺 {key}");
                continue;
            }
            Expect(AssetRegistry.get_audio(track.path) != null, $"{key} 的主曲 OGG 能取到");
            Expect(track.seconds > 0.0 && track.loop_offset >= 0.0 && track.loop_offset < track.seconds,
                $"{key} 的循环点落在曲内（{track.loop_offset:0.###}s / {track.seconds:0.#}s）");
            if (!track.has_burst)
            {
                continue;
            }
            Expect(AssetRegistry.get_audio(track.drums_path) != null, $"{key} 的鼓层能取到");
            Expect(AssetRegistry.get_audio(track.hihats_path) != null, $"{key} 的踩镲层能取到");
        }
    }

    /// <summary>切曲 / 同曲不打断 / 停曲</summary>
    private void CheckPlayAndSwitch()
    {
        _sound.stop_music();
        Expect(_sound.get_current_music() == "", "停曲后当前曲为空");

        _sound.play_music(MusicTracks.MUSIC_TUNE_DAY_GRASSWALK);
        Expect(_sound.get_current_music() == MusicTracks.MUSIC_TUNE_DAY_GRASSWALK, "play_music 切到白天曲");
        Expect(_sound.is_music_layers_active(), "白天曲挂上了鼓 / 镲两路");

        _sound.make_sure_music(MusicTracks.MUSIC_TUNE_DAY_GRASSWALK);
        Expect(_sound.get_current_music() == MusicTracks.MUSIC_TUNE_DAY_GRASSWALK, "make_sure_music 同曲不打断");

        _sound.stop_music();
        Expect(_sound.get_current_music() == "", "再次停曲清空");
        Expect(!_sound.is_music_layers_active(), "停曲把鼓 / 镲两路一起摘掉");
    }

    /// <summary>
    /// burst scheme 1：≥10 只抬到 1，掉到 &lt;4 只之后收回去。
    ///
    /// 时长照原版 tick 数算：STARTING 400t（4s，第 100t 起鼓）→ ON 800t（8s，**至少**要播满
    /// 这 8 秒才看僵尸数）→ FINISHING 800t（8s，鼓 50t 先收）。所以「抬满」约 4.6s、
    /// 「收干净」要 4+8+8 = 20s，探针各留余量。
    /// </summary>
    private async System.Threading.Tasks.Task CheckBurst()
    {
        _sound.play_music(MusicTracks.MUSIC_TUNE_DAY_GRASSWALK);
        _sound.set_music_burst_zombies(20);
        // STARTING 4 秒（第 1 秒起鼓）→ ON，留 0.6 秒余量
        await ToSignal(GetTree().CreateTimer(4.6), SceneTreeTimer.SignalName.Timeout);
        Expect(Mathf.IsEqualApprox(_sound.get_drums_gain(), 1.0f), "僵尸 ≥10：鼓层抬到 1");
        Expect(Mathf.IsEqualApprox(_sound.get_hihats_gain(), 1.0f), "僵尸 ≥10：踩镲抬到 1");

        _sound.set_music_burst_zombies(0);
        // 已过 4.6s：ON 还差 7.4s 才到 0，再 FINISHING 8s，合计约 15.4s；给到 17s
        await ToSignal(GetTree().CreateTimer(17.0), SceneTreeTimer.SignalName.Timeout);
        Expect(Mathf.IsEqualApprox(_sound.get_drums_gain(), 0.0f), "僵尸 <4：鼓层收回 0");
        Expect(Mathf.IsEqualApprox(_sound.get_hihats_gain(), 0.0f), "僵尸 <4：踩镲收回 0");
        Expect(_sound.get_current_music() == MusicTracks.MUSIC_TUNE_DAY_GRASSWALK, "burst 全程不换曲");
    }

    /// <summary>没有 stem 的曲子（标题曲）不挂层，残留的层增益保持 0</summary>
    private void CheckNonBurstTune()
    {
        _sound.play_music(MusicTracks.MUSIC_TUNE_TITLE_CRAZY_DAVE_MAIN_THEME);
        Expect(_sound.get_current_music() == MusicTracks.MUSIC_TUNE_TITLE_CRAZY_DAVE_MAIN_THEME, "切到标题曲");
        Expect(!_sound.is_music_layers_active(), "标题曲不挂鼓 / 镲两路");
        Expect(Mathf.IsEqualApprox(_sound.get_drums_gain(), 0.0f), "标题曲鼓层增益为 0");
        _sound.stop_music();
    }

    private void Expect(bool ok, string what)
    {
        if (ok)
        {
            Log.Info($"music_probe ok：{what}");
            return;
        }
        _failures += 1;
        Log.Error($"music_probe FAIL：{what}");
    }
}
