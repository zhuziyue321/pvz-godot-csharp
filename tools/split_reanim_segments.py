"""Split a PVZ .reanim into chunks that keep every part track but only a slice of
the animation tracks.

R2Ga allocates MAX_ANIM_NUM (=50) animation slots and a file with N animations needs
N+1 slots (slot 0 is the implicit "all" animation), so files with more than 49
`anim_*` tracks write past the end of `PvzAnimation* pvz_animations[50]` and die with
0xC0000005.  treeofWisdom.reanim carries 52 animations, which is why it could never be
baked.

A chunk must keep *all* non-`anim_*` tracks: the converter builds one Godot Animation
per `anim_*` track by slicing every part track over that animation's frame window, so a
chunk without the part tracks bakes into an empty, texture-less scene.
"""
import argparse
import re
from pathlib import Path

TRACK_RE = re.compile(r"<track>.*?</track>", re.DOTALL)
NAME_RE = re.compile(r"<name>(.*?)</name>", re.DOTALL)


def read_tracks(text):
    header_end = text.index("<track>")
    header = text[:header_end]
    blocks = [m.group(0) for m in TRACK_RE.finditer(text)]
    named = [(NAME_RE.search(b).group(1).strip(), b) for b in blocks]
    return header, named


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("src")
    ap.add_argument("out_dir")
    ap.add_argument("--chunk", type=int, default=26, help="animation tracks per chunk (<=49)")
    args = ap.parse_args()

    header, tracks = read_tracks(Path(args.src).read_text(encoding="utf-8", errors="replace"))
    anims = [(n, b) for n, b in tracks if n.startswith("anim_")]
    parts = [b for n, b in tracks if not n.startswith("anim_")]
    if args.chunk > 49:
        raise SystemExit("chunk must stay <= 49 animation tracks")

    out = Path(args.out_dir)
    out.mkdir(parents=True, exist_ok=True)

    written = []
    for index in range(0, len(anims), args.chunk):
        slice_ = anims[index : index + args.chunk]
        body = header + "".join(b for _, b in slice_) + "".join(parts)
        name = f"chunk{index // args.chunk:02d}"
        path = out / f"{name}.reanim"
        path.write_text(body, encoding="utf-8", newline="")
        written.append((name, len(slice_), slice_[0][0], slice_[-1][0], path))

    print(f"animations={len(anims)} part_tracks={len(parts)} chunks={len(written)}")
    for name, count, first, last, path in written:
        print(f"  {name}: {count} anims ({first}..{last}) -> {path}")


if __name__ == "__main__":
    main()
