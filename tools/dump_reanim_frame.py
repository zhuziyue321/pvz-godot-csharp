"""Print what a baked animation actually shows on its last frame (visible parts,
textures, positions) — handy for eyeballing a reanim without opening the editor."""
import re
import sys
from pathlib import Path

TRACK_RE = re.compile(
    r"tracks/(\d+)/path = NodePath\(\"([^\":]+):([^\"]+)\"\)(.*?)(?=\ntracks/\d+/|\Z)", re.DOTALL
)
TEX_EXT_RE = re.compile(r'\[ext_resource type="Texture2D" path="([^"]+)" id="([^"]+)"\]')


def last_value(block):
    values = re.search(r'"values": \[(.*?)\]', block, re.DOTALL)
    if not values:
        return None
    body = values.group(1)
    # 值里可能带逗号（Vector2(...) / Color(...)），按顶层逗号切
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
    return parts[-1] if parts else None


def main(path):
    body = Path(path).read_text(encoding="utf-8")
    tex = {i: p for p, i in TEX_EXT_RE.findall(body)}
    parts = {}
    for _, node, prop, rest in TRACK_RE.findall(body):
        parts.setdefault(node, {})[prop] = last_value(rest)

    print(f"== {Path(path).name} ==")
    for node, props in parts.items():
        if props.get("visible") != "true":
            continue
        texture = props.get("texture", "")
        name = tex.get(texture, texture)
        name = name.rsplit("/", 1)[-1].replace(".png", "")
        print(f"  {node:10s} {name:24s} pos={props.get('position')} scale={props.get('scale')} rot={props.get('rotation')}")


if __name__ == "__main__":
    for arg in sys.argv[1:]:
        main(arg)
