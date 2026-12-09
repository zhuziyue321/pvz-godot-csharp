namespace Pvz;

/// <summary>
/// 背景音乐曲目表 —— 原版 `Music.cpp` 的 `MusicTune` 与烘焙好的 OGG 一一对应。
///
/// **素材怎么来的**：原版所有曲子都在同一个 `pak/sounds/mainmusic.mo3` 里，按模块的
/// order 切段（`Music::PlayMusic()` 里的 `theOffset`），循环靠模块内部的 `Bxx` 跳回。
/// Godot 播不了 MO3，所以 `tools/bake_mo3.py` 用 libopenmpt 逐段渲染成 OGG 放进
/// `assets/sounds/music/`（`pak/` 只读，成品不能写那边），一共产出 12 首、见
/// `assets/sounds/music/music_table.json`；`loop_offset` 就是原版那段曲子跳回的 order
/// 落在文件里的秒数（带前奏的 fog / roof / conveyor 不为 0）。
///
/// **burst 分层**：原版 `UpdateMusicBurst()` 在场上僵尸够多时把鼓 / 踩镲两路淡入，僵尸少了再
/// 淡出。白天 / 泳池 / 浓雾 / 屋顶四首（`burst_scheme = 1`）各多烘了 `_drums` / `_hihats`
/// 两条 stem，三路同 timeline；夜晚那首（scheme 2）原版走的是另一段 order，暂不烘。
/// 详见 `docs/模块/音乐.md`。
///
/// 键名直接用原版的 `MusicTune` 名，取值是文件名（不带扩展名），方便对照。
/// </summary>
public static class MusicTracks
{
    public const string MUSIC_TUNE_TITLE_CRAZY_DAVE_MAIN_THEME = "title";
    public const string MUSIC_TUNE_DAY_GRASSWALK = "day";
    public const string MUSIC_TUNE_NIGHT_MOONGRAINS = "night";
    public const string MUSIC_TUNE_POOL_WATERYGRAVES = "pool";
    public const string MUSIC_TUNE_FOG_RIGORMORMIST = "fog";
    public const string MUSIC_TUNE_ROOF_GRAZETHEROOF = "roof";
    public const string MUSIC_TUNE_CHOOSE_YOUR_SEEDS = "choose_seeds";
    public const string MUSIC_TUNE_ZEN_GARDEN = "zen";
    public const string MUSIC_TUNE_PUZZLE_CEREBRAWL = "puzzle";
    public const string MUSIC_TUNE_MINIGAME_LOONBOON = "minigame";
    public const string MUSIC_TUNE_CONVEYER = "conveyor";
    public const string MUSIC_TUNE_FINAL_BOSS_BRAINIAC_MANIAC = "boss";

    /// <summary>烘焙成品目录（`tools/bake_mo3.py` 的 `--out` 默认值）</summary>
    public const string MUSIC_DIR = "res://assets/sounds/music/";

    /// <summary>一首曲子：文件、循环点、原曲长度、burst 分层</summary>
    public sealed class Track
    {
        public string key;
        public string path;
        /// <summary>循环起点（秒）；0 = 从文件头循环</summary>
        public double loop_offset;
        /// <summary>原曲一遍的长度（秒，仅作对照）</summary>
        public double seconds;
        /// <summary>鼓层 stem（空 = 这首没有 burst）</summary>
        public string drums_path = "";
        /// <summary>踩镲层 stem（空 = 这首没有 burst）</summary>
        public string hihats_path = "";
        /// <summary>原版 `UpdateMusicBurst()` 的 scheme（0 = 不参与 burst，1 = 白天 / 泳池 / 浓雾 / 屋顶）</summary>
        public int burst_scheme;

        public bool has_burst => burst_scheme != 0 && !string.IsNullOrEmpty(drums_path);
    }

    private static readonly System.Collections.Generic.Dictionary<string, Track> Table = new()
    {
        { MUSIC_TUNE_DAY_GRASSWALK, _make(MUSIC_TUNE_DAY_GRASSWALK, 50.051, 189.775, 1) },
        { MUSIC_TUNE_NIGHT_MOONGRAINS, _make(MUSIC_TUNE_NIGHT_MOONGRAINS, 0.0, 111.909, 0) },
        { MUSIC_TUNE_POOL_WATERYGRAVES, _make(MUSIC_TUNE_POOL_WATERYGRAVES, 0.0, 101.355, 1) },
        { MUSIC_TUNE_CHOOSE_YOUR_SEEDS, _make(MUSIC_TUNE_CHOOSE_YOUR_SEEDS, 0.0, 21.690, 0) },
        { MUSIC_TUNE_FOG_RIGORMORMIST, _make(MUSIC_TUNE_FOG_RIGORMORMIST, 2.184, 111.390, 1) },
        { MUSIC_TUNE_TITLE_CRAZY_DAVE_MAIN_THEME, _make(MUSIC_TUNE_TITLE_CRAZY_DAVE_MAIN_THEME, 0.0, 87.365, 0) },
        { MUSIC_TUNE_FINAL_BOSS_BRAINIAC_MANIAC, _make(MUSIC_TUNE_FINAL_BOSS_BRAINIAC_MANIAC, 0.0, 99.991, 0) },
        { MUSIC_TUNE_MINIGAME_LOONBOON, _make(MUSIC_TUNE_MINIGAME_LOONBOON, 0.0, 106.490, 0) },
        { MUSIC_TUNE_PUZZLE_CEREBRAWL, _make(MUSIC_TUNE_PUZZLE_CEREBRAWL, 0.0, 98.355, 0) },
        { MUSIC_TUNE_ROOF_GRAZETHEROOF, _make(MUSIC_TUNE_ROOF_GRAZETHEROOF, 4.000, 107.990, 1) },
        { MUSIC_TUNE_CONVEYER, _make(MUSIC_TUNE_CONVEYER, 15.999, 119.989, 0) },
        { MUSIC_TUNE_ZEN_GARDEN, _make(MUSIC_TUNE_ZEN_GARDEN, 0.0, 59.995, 0) },
    };

    private static Track _make(string key, double loop_offset, double seconds, int burst_scheme)
    {
        var track = new Track
        {
            key = key,
            path = MUSIC_DIR + key + ".ogg",
            loop_offset = loop_offset,
            seconds = seconds,
            burst_scheme = burst_scheme,
        };
        if (burst_scheme == 1)
        {
            track.drums_path = MUSIC_DIR + key + "_drums.ogg";
            track.hihats_path = MUSIC_DIR + key + "_hihats.ogg";
        }
        return track;
    }

    /// <summary>按 MusicTune 名取曲目；不认识返回 null（调用方记一次 warn 就行）</summary>
    public static Track find(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }
        return Table.TryGetValue(key, out var track) ? track : null;
    }
}
