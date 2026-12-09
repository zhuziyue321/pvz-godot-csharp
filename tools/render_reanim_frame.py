"""Compose the final frame of a baked reanim animation into a PNG.

A baked R2GA animation writes every part's `visible` / `texture` / `position` / `scale` /
`rotation` / `self_modulate` as keyframe tracks, so the pose can be rebuilt offline with
Pillow — useful to eyeball a bake on a machine where Godot cannot open a window.

Draw order = node order in the .tscn; parts are top-left anchored (`centered = false`),
matching every R2Ga scene in this repo.
"""
import argparse
import math
import re
from pathlib import Path

from PIL import Image

ROOT = Path("C:/Users/zhuziyue321/Desktop/pvz-godot-csharp")
BLOCK_RE = re.compile(r'^tracks/(\d+)/type = "', re.MULTILINE)
PATH_RE = re.compile(r'path = NodePath\("([^":]+):([^"]+)"\)')
VALUES_RE = re.compile(r'"values": \[(.*?)\]', re.DOTALL)
TEX_DEF_RE = re.compile(r'\[ext_resource type="Texture2D" path="([^"]+)" id="([^"]+)"\]')
NODE_RE = re.compile(r'^\[node name="([^"]+)" type="Sprite2D"', re.MULTILINE)


def split_values(body):
    parts, depth, current = [], 0, ""
    for ch in body:
        if ch == "(":
            depth += 1
        elif ch == ")":
            depth -= 1
        if ch == "," and depth == 0:
            parts.append(current.strip())
            current = ""
        else:
            current += ch
    if current.strip():
        parts.append(current.strip())
    return parts


def parse_tracks(body):
    """Yield (node, prop, last_value) for every keyframe track of one .tres."""
    starts = [m.start() for m in BLOCK_RE.finditer(body)]
    for index, start in enumerate(starts):
        end = starts[index + 1] if index + 1 < len(starts) else len(body)
        block = body[start:end]
        path = PATH_RE.search(block)
        values = VALUES_RE.search(block)
        if not path or not values:
            continue
        keys = split_values(values.group(1))
        if not keys:
            continue
        yield path.group(1), path.group(2), keys[-1]


def parse_vec(text, default=(0.0, 0.0)):
    """Parse `Vector2(x, y)`; the numeric part inside the parentheses is what matters
    (`Vector2` itself would otherwise contribute a leading `2`)."""
    if not text:
        return default
    inner = re.search(r"\(([^)]*)\)", text)
    nums = re.findall(r"-?\d+(?:\.\d+)?", inner.group(1) if inner else text)
    if len(nums) < 2:
        return default
    return float(nums[0]), float(nums[1])


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("scene")
    ap.add_argument("anim")
    ap.add_argument("out")
    ap.add_argument("--size", default="800x600")
    ap.add_argument("--background", default="res://pak/reanim/tree_bg.jpg")
    args = ap.parse_args()

    width, height = (int(v) for v in args.size.split("x"))
    scene = Path(args.scene)
    order = NODE_RE.findall(scene.read_text(encoding="utf-8"))

    body = (scene.parent / f"{args.anim}.tres").read_text(encoding="utf-8")
    tex_by_id = {i: p for p, i in TEX_DEF_RE.findall(body)}

    canvas = Image.new("RGBA", (width, height), (0, 0, 0, 0))
    if args.background:
        background = ROOT / args.background.replace("res://", "")
        if background.exists():
            with Image.open(background) as image:
                canvas.alpha_composite(image.convert("RGBA").resize((width, height)))

    poses = {}
    for node, prop, value in parse_tracks(body):
        poses.setdefault(node, {})[prop] = value

    drawn = []
    for node in order:
        props = poses.get(node)
        if not props or props.get("visible") != "true":
            continue
        tex_ref = props.get("texture", "")
        tex_id = re.search(r'ExtResource\("([^"]+)"\)', tex_ref)
        tex_path = tex_by_id.get(tex_id.group(1)) if tex_id else None
        if not tex_path:
            continue
        image_path = ROOT / tex_path.replace("res://", "")
        if not image_path.exists():
            continue
        with Image.open(image_path) as raw:
            sprite = raw.convert("RGBA")
        sx, sy = parse_vec(props.get("scale"), (1.0, 1.0))
        if abs(sx - 1.0) > 1e-3 or abs(sy - 1.0) > 1e-3:
            sprite = sprite.resize(
                (max(1, int(round(sprite.width * sx))), max(1, int(round(sprite.height * sy)))),
                Image.LANCZOS,
            )
        rotation = float(props.get("rotation") or 0.0)
        if abs(rotation) > 1e-4:
            sprite = sprite.rotate(-math.degrees(rotation), expand=True, resample=Image.BICUBIC)
        px, py = parse_vec(props.get("position"))
        canvas.alpha_composite(sprite, (int(round(px)), int(round(py))))
        drawn.append(node)

    canvas.save(args.out)
    print(f"{args.anim}: {len(drawn)} parts ({', '.join(drawn)}) -> {args.out}")


if __name__ == "__main__":
    main()
