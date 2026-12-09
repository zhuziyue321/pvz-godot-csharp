"""Sanity-check a baked reanim scene: every animation track must target a node that
actually exists in the scene, and every texture must resolve to a file on disk."""
import re
import sys
from pathlib import Path

NODE_RE = re.compile(r'^\[node name="([^"]+)"', re.MULTILINE)
PATH_RE = re.compile(r'NodePath\("([^":]+):([^"]+)"\)')
TEX_RE = re.compile(r'\[ext_resource type="Texture2D" path="res://([^"]+)"')


def main(scene):
    scene_path = Path(scene)
    text = scene_path.read_text(encoding="utf-8")
    nodes = set(NODE_RE.findall(text))
    root = Path("C:/Users/zhuziyue321/Desktop/pvz-godot-csharp")

    bad_nodes, bad_tex, anims = {}, [], []
    for tres in sorted(scene_path.parent.glob("*.tres")):
        body = tres.read_text(encoding="utf-8")
        anims.append(tres.stem)
        for node, prop in PATH_RE.findall(body):
            if node not in nodes:
                bad_nodes.setdefault((node, prop), []).append(tres.stem)
        for rel in TEX_RE.findall(body):
            if not (root / rel).exists():
                bad_tex.append((tres.stem, rel))

    print(f"scene={scene_path.name} nodes={len(nodes)} anims={len(anims)}")
    print("anim names: " + ", ".join(anims[:4]) + " ... " + ", ".join(anims[-3:]))
    if bad_nodes:
        print(f"BAD: {len(bad_nodes)} track targets missing")
        for (node, prop), users in list(bad_nodes.items())[:10]:
            print(f"  {node}:{prop} <- {', '.join(sorted(set(users))[:3])}")
    if bad_tex:
        print(f"BAD: {len(bad_tex)} missing textures")
        for anim, rel in bad_tex[:10]:
            print(f"  {anim}: {rel}")
    if not bad_nodes and not bad_tex:
        print("OK")


if __name__ == "__main__":
    main(sys.argv[1])
