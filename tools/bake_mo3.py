"""把 pak/sounds/mainmusic.mo3 烘焙成游戏用的分曲 OGG。

原版 `Music.cpp` 里 BASS 播的是**整块 MO3 模块**：每个 `MusicTune` 对应模块里一段
连续的 order，靠 `BASS_POS_MUSIC_ORDER` 定位，循环靠模块内部的 `Bxx` 跳回自己的
循环点（白天曲 0..45 跳回 12，雾/屋顶/传送带带一小段前奏）。Godot 播不了 MO3，
所以这里用 libopenmpt 逐段渲染成独立 OGG：

* **主曲只留主音乐声道。** 原版 `SetupMusicFileForTune()` 按曲把鼓 / 踩镲声道
  音量压成 0，等场上僵尸够多（`UpdateMusicBurst()`）才淡入，这就是 burst（鼓点）层。
  主曲烘焙时把这些声道静音，得到的就是原版「没起鼓」的那一版。
* **burst 两路 stem（`--stems`）**：白天 / 泳池 / 浓雾 / 屋顶四首再各烘两条只留鼓、
  只留踩镲的轨道（同一 order 区间、同一时间轴），运行时三路同 timeline 起播、按
  僵尸数改音量 —— 对应原版 `MUSIC_FILE_DRUMS` / `MUSIC_FILE_HIHATS` 两支。
* **渲染到模块自己跳回循环点为止**，所以一个文件正好一遍，Godot 里 `loop = true`
  就能无缝循环；带前奏的曲子把循环点秒数一并算出来（`loop_offset`）。

用法（工作目录任意）：

    py -3 tools/bake_mo3.py              # 缺 libopenmpt / ffmpeg 会自动下载到 tools/.cache/
    py -3 tools/bake_mo3.py --dry-run    # 只打印曲目表，不落文件

依赖：
* libopenmpt 官方 Windows 开发包（`libopenmpt.dll`，支持 MO3）
* ffmpeg（走 `imageio-ffmpeg` 的静态包，带 libvorbis）
"""

from __future__ import annotations

import argparse
import ctypes
import io
import json
import os
import struct
import subprocess
import sys
import tempfile
import urllib.request
import wave
import zipfile
from array import array
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
MO3 = REPO / "pak" / "sounds" / "mainmusic.mo3"
OUT_DIR = REPO / "assets" / "sounds" / "music"
CACHE = REPO / "tools" / ".cache"

LIBOPENMPT_URL = (
    "https://lib.openmpt.org/files/libopenmpt/dev/"
    "libopenmpt-0.8.10+release.dev.windows.vs2022.zip"
)

SAMPLERATE = 44100
# 渲染粒度（帧）。循环点按「order 变化的那一块」定位，块越小切口越准；32 帧 ≈ 0.7ms。
BLOCK = 32

# 曲目表：key, 起始 order, 主音乐声道区间(含端点；None = 全部声道), 说明
# order 与说明都来自原版 `Music::PlayMusic()` / `SetupMusicFileForTune()`。
TUNES = [
    ("day", 0x00, (0, 23), "MUSIC_TUNE_DAY_GRASSWALK（白天前院）"),
    ("night", 0x30, None, "MUSIC_TUNE_NIGHT_MOONGRAINS（夜晚，原版 default 分支不静音声道）"),
    ("pool", 0x5E, (0, 17), "MUSIC_TUNE_POOL_WATERYGRAVES（泳池）"),
    ("choose_seeds", 0x7A, None, "MUSIC_TUNE_CHOOSE_YOUR_SEEDS（选卡）"),
    ("fog", 0x7D, (0, 15), "MUSIC_TUNE_FOG_RIGORMORMIST（浓雾）"),
    ("title", 0x98, None, "MUSIC_TUNE_TITLE_CRAZY_DAVE_MAIN_THEME（标题 / 主菜单）"),
    ("boss", 0x9E, None, "MUSIC_TUNE_FINAL_BOSS_BRAINIAC_MANIAC（僵王）"),
    ("minigame", 0xA6, None, "MUSIC_TUNE_MINIGAME_LOONBOON（迷你游戏）"),
    ("puzzle", 0xB1, None, "MUSIC_TUNE_PUZZLE_CEREBRAWL（砸罐子 / 我是僵尸）"),
    ("roof", 0xB8, (0, 17), "MUSIC_TUNE_ROOF_GRAZETHEROOF（屋顶）"),
    ("conveyor", 0xD4, None, "MUSIC_TUNE_CONVEYER（传送带关 / 1-10 等）"),
    ("zen", 0xDD, None, "MUSIC_TUNE_ZEN_GARDEN（禅境花园）"),
]

# burst 分层：key → {stem: [(lo, hi), ...]}，声道区间照抄原版 `SetupMusicFileForTune()`
# （day / pool / fog / roof 四首走 burst scheme 1；night 走 scheme 2，段落不同，暂不烘）。
BURST_STEMS = {
    "day": {"drums": [(24, 26)], "hihats": [(27, 27)]},
    "pool": {"drums": [(25, 28)], "hihats": [(18, 24), (29, 29)]},
    "fog": {"drums": [(16, 22)], "hihats": [(23, 23)]},
    "roof": {"drums": [(18, 20)], "hihats": [(21, 21)]},
}


# region libopenmpt 绑定

class _Interactive(ctypes.Structure):
    """`openmpt_module_ext_interface_interactive` 的函数指针表（按头文件顺序）。"""

    _fields_ = [(name, ctypes.c_void_p) for name in (
        "set_current_speed",
        "set_current_tempo",
        "set_tempo_factor",
        "get_tempo_factor",
        "set_pitch_factor",
        "get_pitch_factor",
        "set_global_volume",
        "get_global_volume",
        "set_channel_volume",
        "get_channel_volume",
        "set_channel_mute_status",
        "get_channel_mute_status",
        "set_instrument_mute_status",
        "get_instrument_mute_status",
        "play_note",
        "stop_note",
    )]


class OpenMpt:
    def __init__(self, dll_dir: Path):
        if hasattr(os, "add_dll_directory"):
            os.add_dll_directory(str(dll_dir))
        self.lib = ctypes.CDLL(str(dll_dir / "libopenmpt.dll"))
        lib = self.lib
        lib.openmpt_module_ext_create_from_memory.restype = ctypes.c_void_p
        # filedata, filesize, logfunc, loguser, errfunc, erruser, error, error_message, ctls
        lib.openmpt_module_ext_create_from_memory.argtypes = [
            ctypes.c_void_p, ctypes.c_size_t, ctypes.c_void_p, ctypes.c_void_p,
            ctypes.c_void_p, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_void_p,
            ctypes.c_void_p,
        ]
        lib.openmpt_module_ext_get_module.restype = ctypes.c_void_p
        lib.openmpt_module_ext_get_module.argtypes = [ctypes.c_void_p]
        lib.openmpt_module_ext_get_interface.restype = ctypes.c_int
        lib.openmpt_module_ext_get_interface.argtypes = [
            ctypes.c_void_p, ctypes.c_char_p, ctypes.c_void_p, ctypes.c_size_t]
        lib.openmpt_module_set_repeat_count.argtypes = [ctypes.c_void_p, ctypes.c_int32]
        lib.openmpt_module_get_num_orders.argtypes = [ctypes.c_void_p]
        lib.openmpt_module_get_num_orders.restype = ctypes.c_int32
        lib.openmpt_module_set_position_order_row.argtypes = [
            ctypes.c_void_p, ctypes.c_int32, ctypes.c_int32]
        lib.openmpt_module_set_position_order_row.restype = ctypes.c_double
        lib.openmpt_module_get_position_seconds.argtypes = [ctypes.c_void_p]
        lib.openmpt_module_get_position_seconds.restype = ctypes.c_double
        lib.openmpt_module_get_current_order.argtypes = [ctypes.c_void_p]
        lib.openmpt_module_get_current_order.restype = ctypes.c_int32
        lib.openmpt_module_read_interleaved_stereo.argtypes = [
            ctypes.c_void_p, ctypes.c_int32, ctypes.c_size_t, ctypes.POINTER(ctypes.c_int16)]
        lib.openmpt_module_read_interleaved_stereo.restype = ctypes.c_size_t
        lib.openmpt_module_get_num_channels.argtypes = [ctypes.c_void_p]
        lib.openmpt_module_get_num_channels.restype = ctypes.c_int32
        self._ext = None

    def open(self, path: Path):
        data = path.read_bytes()
        keep = ctypes.create_string_buffer(data, len(data))  # 必须活到 module 销毁
        mod_ext = self.lib.openmpt_module_ext_create_from_memory(
            ctypes.cast(keep, ctypes.c_void_p), len(data), None, None, None, None, None, None, None)
        if not mod_ext:
            raise RuntimeError("libopenmpt 打不开 " + str(path))
        mod = self.lib.openmpt_module_ext_get_module(mod_ext)
        self.lib.openmpt_module_set_repeat_count(mod, 0)
        self._ext = mod_ext
        self._keep = keep
        self.mod = mod
        return mod

    def interactive(self, mod_ext) -> _Interactive:
        iface = _Interactive()
        ok = self.lib.openmpt_module_ext_get_interface(
            mod_ext, b"interactive", ctypes.byref(iface), ctypes.sizeof(_Interactive))
        if not ok:
            raise RuntimeError("libopenmpt 没有 interactive 接口（版本太老？）")
        return iface

    def mute_outside(self, mod_ext, keep_range):
        """把 keep_range 之外的声道静音（= 原版 BASS_ATTRIB_MUSIC_VOL_CHAN 置 0）。

        [param keep_range] 单个 `(lo, hi)` 或若干区间组成的列表；None = 全开。
        """
        if keep_range is None:
            return 0
        ranges = [keep_range] if (isinstance(keep_range, tuple) and len(keep_range) == 2
                                  and isinstance(keep_range[0], int)) else list(keep_range)
        iface = self.interactive(mod_ext)
        set_mute = ctypes.CFUNCTYPE(ctypes.c_int, ctypes.c_void_p, ctypes.c_int32, ctypes.c_int)(
            iface.set_channel_mute_status)
        n = self.lib.openmpt_module_get_num_channels(self.mod)
        muted = 0
        for ch in range(n):
            if any(lo <= ch <= hi for lo, hi in ranges):
                continue
            set_mute(mod_ext, ch, 1)
            muted += 1
        return muted

    # endregion


# endregion


# region 依赖下载

def ensure_libopenmpt() -> Path:
    dll_dir = CACHE / "libopenmpt" / "amd64"
    if (dll_dir / "libopenmpt.dll").exists():
        return dll_dir
    print(f"[deps] 下载 libopenmpt → {CACHE}")
    CACHE.mkdir(parents=True, exist_ok=True)
    raw = urllib.request.urlopen(LIBOPENMPT_URL, timeout=600).read()
    with zipfile.ZipFile(io.BytesIO(raw)) as zf:
        members = [m for m in zf.namelist()
                   if m.startswith("bin/amd64/") and m.lower().endswith(".dll")]
        if not members:
            raise RuntimeError("libopenmpt 包里没有 bin/amd64/*.dll")
        dll_dir.mkdir(parents=True, exist_ok=True)
        for m in members:
            (dll_dir / Path(m).name).write_bytes(zf.read(m))
    return dll_dir


def ensure_ffmpeg() -> str:
    try:
        import imageio_ffmpeg  # noqa: WPS433 —— 可选依赖，装了就用
        return imageio_ffmpeg.get_ffmpeg_exe()
    except Exception:
        pass
    for name in ("ffmpeg", "ffmpeg.exe"):
        from shutil import which
        found = which(name)
        if found:
            return found
    raise RuntimeError("找不到 ffmpeg：py -3 -m pip install imageio-ffmpeg")


# endregion


# region 渲染

def render(mod: "OpenMpt", start_order: int, guard_order: int):
    """从 start_order 渲染到模块跳回循环点（或越界）为止。

    返回 (pcm 字节, 总帧数, 循环目标 order, 循环点秒数)。
    """
    lib = mod.lib
    lib.openmpt_module_set_position_order_row(mod.mod, start_order, 0)
    buf = (ctypes.c_int16 * (BLOCK * 2))()
    out = bytearray()
    order_enter = {}          # order → 首次进入的帧下标
    prev = start_order
    total = 0
    loop_order = None
    loop_seconds = 0.0
    while True:
        got = lib.openmpt_module_read_interleaved_stereo(mod.mod, SAMPLERATE, BLOCK, buf)
        if got == 0:
            break
        order = lib.openmpt_module_get_current_order(mod.mod)
        if order != prev:
            if order >= guard_order:
                break                       # 串到下一首（正常不会发生，防御用）
            if order < prev:
                # Bxx 跳回：这一曲自己的一遍到此为止，跳过去的那个 order 就是循环点
                loop_order = order
                loop_seconds = order_enter.get(order, 0) / SAMPLERATE
                break
            order_enter[order] = total
        total += got
        out += bytes(buf)[: got * 4]
        prev = order
    return bytes(out), total, loop_order, loop_seconds


def write_wav(path: Path, pcm: bytes):
    with wave.open(str(path), "wb") as wf:
        wf.setnchannels(2)
        wf.setsampwidth(2)
        wf.setframerate(SAMPLERATE)
        wf.writeframes(pcm)


def peak_of(pcm: bytes) -> float:
    samples = array("h")
    samples.frombytes(pcm[: len(pcm) // 2 * 2])
    if not samples:
        return 0.0
    return max(max(samples), -min(samples)) / 32768.0


# endregion


def main() -> int:
    parser = argparse.ArgumentParser(description="烘焙 mainmusic.mo3 → assets/sounds/music/*.ogg")
    parser.add_argument("--mo3", type=Path, default=MO3)
    parser.add_argument("--out", type=Path, default=OUT_DIR)
    parser.add_argument("--quality", type=int, default=4, help="Vorbis q（0~10，默认 4≈128kbps）")
    parser.add_argument("--dry-run", action="store_true", help="只渲染并打印曲目表，不写文件")
    parser.add_argument("--no-stems", dest="stems", action="store_false",
                        help="不烘 burst 的鼓 / 踩镲分层（只出 12 首主曲）")
    parser.set_defaults(stems=True)
    args = parser.parse_args()

    if not args.mo3.exists():
        print(f"[err] 找不到 {args.mo3}", file=sys.stderr)
        return 1

    dll_dir = ensure_libopenmpt()
    ffmpeg = ensure_ffmpeg()
    omp = OpenMpt(dll_dir)

    starts = [t[1] for t in TUNES]
    rows = []
    tmpdir = Path(tempfile.mkdtemp(prefix="pvz_music_"))
    print(f"[render] {args.mo3.name} → {tmpdir}")
    jobs = []          # (文件名, 起始 order, guard, keep 区间, 归属曲)
    for idx, (key, start, keep, note) in enumerate(TUNES):
        guard = starts[idx + 1] if idx + 1 < len(starts) else 9999
        jobs.append((key, start, guard, keep, key))
        if args.stems:
            for stem, ranges in BURST_STEMS.get(key, {}).items():
                jobs.append((f"{key}_{stem}", start, guard, ranges, key))

    rendered = {}
    for name, start, guard, keep, key in jobs:
        omp.open(args.mo3)
        muted = omp.mute_outside(omp._ext, keep)
        pcm, frames, loop_order, loop_seconds = render(omp, start, guard)
        peak = peak_of(pcm)
        write_wav(tmpdir / f"{name}.wav", pcm)
        rendered[name] = {"pcm": pcm, "frames": frames, "peak": peak,
                          "loop_offset": round(loop_seconds, 3), "muted": muted}
        print(f"  {name:14s} order 0x{start:02X} → {frames / SAMPLERATE:7.3f}s "
              f"loop→0x{(loop_order if loop_order is not None else start):02X} "
              f"offset {loop_seconds:6.3f}s peak {peak:.3f} muted {muted}")
        if name == key:
            rows.append({
                "key": key,
                "order": start,
                "loop_order": loop_order,
                "loop_offset": round(loop_seconds, 3),
                "seconds": round(frames / SAMPLERATE, 3),
                "peak": round(peak, 3),
                "muted_channels": muted,
                "note": note,
            })
        else:
            stem = name[len(key) + 1:]
            for r in rows:
                if r["key"] == key:
                    r.setdefault("stems", {})[stem] = {
                        "file": name + ".ogg",
                        "seconds": round(frames / SAMPLERATE, 3),
                        "peak": round(peak, 3),
                        "muted_channels": muted,
                    }

    global_peak = max(r["peak"] for r in rows)
    if not args.dry_run:
        # 统一增益：原版 BASS 没有额外归一化，这里只在会削波时整体压一点，
        # 所有曲（含 stem）用同一个系数，避免各曲响度不一致。
        gain = 1.0 if global_peak <= 0.98 else 0.98 / global_peak
        args.out.mkdir(parents=True, exist_ok=True)
        for row in rows:
            names = [row["key"]] + [s["file"][:-4] for s in row.get("stems", {}).values()]
            for name in names:
                wav_path = tmpdir / f"{name}.wav"
                ogg_path = args.out / f"{name}.ogg"
                cmd = [ffmpeg, "-y", "-hide_banner", "-loglevel", "error", "-i", str(wav_path)]
                if gain < 1.0:
                    cmd += ["-af", f"volume={gain:.4f}"]
                cmd += ["-c:a", "libvorbis", "-q:a", str(args.quality), str(ogg_path)]
                subprocess.run(cmd, check=True)
                if name == row["key"]:
                    row["bytes"] = ogg_path.stat().st_size
                else:
                    row["stems"][name[len(row["key"]) + 1:]]["bytes"] = ogg_path.stat().st_size
        print(f"[encode] {len(jobs)} 个文件 → {args.out}（增益 ×{gain:.4f}）")
        table = {
            "source": "pak/sounds/mainmusic.mo3",
            "samplerate": SAMPLERATE,
            "gain": round(gain, 4),
            "tunes": rows,
        }
        (args.out / "music_table.json").write_text(
            json.dumps(table, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")

    total_seconds = sum(r["seconds"] for r in rows)
    print(f"[done] 共 {len(rows)} 首 / {total_seconds / 60:.1f} 分钟")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
