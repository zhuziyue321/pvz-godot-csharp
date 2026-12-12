"""Post-process the R2Ga output of one `.reanim` into the shape the game wants.

`R2Ga` bakes one `.tscn` + one `.tres` per animation.  That raw pair is still not
directly usable here:

  · texture paths point at `pak/reanim/<Name>.png` with R2Ga's own casing, and the
    four big trees (plus their ground overlays and the grass) only ship as alpha-less
    `.jpg` + a separate silhouette mask — those go through `--map` to the RGBA copies
    under `assets/reanim/tree/`;
  · `Bg` / `Grass` are drawn by the reanim itself, but the game paints the same
    background in the UI layer, so the opaque 800x600 copy has to go (node + its tracks,
    otherwise every playback spams "Node not found");
  · R2Ga creates a placeholder `Sprite2D` per `anim_*` track (null texture) — half the
    tracks are dead weight;
  · the `ALL_ANIMS` bundle (`Animation_fuck` / `AnimLib`) is one giant whole-timeline
    animation we never play, and it is bigger than everything else;
  · `.tres` files are named `<stem>_<anim>.tres` with library key `<stem>_<anim>`; the
    game just wants `grow7.tres` / `Play("grow7")`;
  · 52 animations jammed into one scene cost ~6 s to load (10 MB of text), so
    `--single-player` keeps one empty `AnimationPlayer` and lets the game `load()` one
    segment at a time.

History: before R2Ga v4.1 could handle >49 animations this script used to also stitch
the per-chunk scenes back together (`--chunks` still accepts several, in order).
"""
import argparse
import re
from pathlib import Path

HEADER_RE = re.compile(r"^\[")
EXT_ID_RE = re.compile(r'id="([^"]+)"')
EXT_REF_RE = re.compile(r'ExtResource\("([^"]+)"\)')
SUB_REF_RE = re.compile(r'SubResource\("([^"]+)"\)')
LIB_KEY_RE = re.compile(r'&"([^"]+)"')
RES_NAME_RE = re.compile(r'^resource_name = "([^"]*)"', re.MULTILINE)
TEX_PATH_RE = re.compile(r'path="res://pak/reanim/([^"]+)"')

# 动画名保留的前缀（默认空 = 旧口径「只留后缀」）。僵尸数据按
# `<reanim>_<后缀>` 取完整动画名（见 `ZombieDef.get_animation_name()`），
# 给僵尸烘场景时要传 `--anim-prefix "Zombie_"`，否则动画名和代码对不上。
ANIM_PREFIX = ""


def parse_tscn(path):
    """Return (header_lines, ext_headers, sub_blocks, node_blocks) of one baked scene."""
    header, ext, subs, nodes = [], [], [], []
    current = None
    for line in Path(path).read_text(encoding="utf-8").splitlines():
        stripped = line.strip()
        if stripped.startswith("["):
            kind = "header"
            if stripped.startswith("[ext_resource"):
                kind = "ext"
            elif stripped.startswith("[sub_resource"):
                kind = "sub"
            elif stripped.startswith("[node"):
                kind = "node"
            current = (kind, stripped, [])
            if kind == "ext":
                ext.append(current)
            elif kind == "sub":
                subs.append(current)
            elif kind == "node":
                nodes.append(current)
            else:
                header.append(stripped)
        elif current is not None:
            current[2].append(line.rstrip())
    return header, ext, subs, nodes


def node_name(header):
    match = re.search(r'name="([^"]+)"', header)
    return match.group(1) if match else ""


def node_type(header):
    match = re.search(r'type="([^"]+)"', header)
    return match.group(1) if match else ""


def block_text(block, prefix_ids=False, id_prefix=""):
    header, body = block[1], block[2]
    if prefix_ids:
        header = EXT_ID_RE.sub(lambda m: f'id="{id_prefix}{m.group(1)}"', header)
        body = [
            SUB_REF_RE.sub(lambda m: f'SubResource("{id_prefix}{m.group(1)}")', EXT_REF_RE.sub(lambda m: f'ExtResource("{id_prefix}{m.group(1)}")', line))
            for line in body
        ]
    text = header + "\n" + "\n".join(line for line in body if line.strip())
    return text.rstrip("\n") + "\n"


def build_texture_case_map(pak_reanim: Path):
    table = {}
    for entry in pak_reanim.glob("*.png"):
        table[entry.name.lower()] = entry.name
    for entry in pak_reanim.glob("*.jpg"):
        table[entry.name.lower()] = entry.name
    return table


def prune_and_renumber(body, drop_nodes):
    """删掉指定节点上的全部轨道，并把 `tracks/N/...` 重新编号。

    整棵树的 reanim 里 `Bg` 就画在 (0,0) —— 项目已经在界面层画了同一张 `tree_bg.jpg`，
    场景里再留一份不透明的 800x600 会把树顶云（在 Body 后面）整个盖掉。删节点前必须
    连动画里的轨道一起删，否则每次播动画都会刷 "Node not found"。
    """
    if not drop_nodes:
        return body
    lines = body.splitlines()
    prefix = []
    blocks = []
    current = None
    for line in lines:
        match = re.match(r"^tracks/(\d+)/", line)
        if match:
            if current is None or current[0] != int(match.group(1)):
                current = (int(match.group(1)), [])
                blocks.append(current)
            current[1].append(line)
        elif current is None:
            prefix.append(line)
        else:
            # 轨道块里的续行（"times": ... / }）
            current[1].append(line)

    kept = []
    for _, block in blocks:
        path_line = next((l for l in block if "/path = NodePath(" in l), "")
        node = re.search(r'NodePath\("([^":]+):', path_line)
        if node and node.group(1) in drop_nodes:
            continue
        kept.append(block)

    rebuilt = list(prefix)
    for new_index, block in enumerate(kept):
        rebuilt.extend(re.sub(r"^tracks/\d+/", f"tracks/{new_index}/", line) for line in block)
    return "\n".join(rebuilt) + "\n"


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--scene", required=True, help="final .tscn path (inside the repo)")
    ap.add_argument("--chunks", nargs="+", required=True, help="R2Ga 烘出来的 .tscn（老二进制切成多份时按顺序全传）")
    ap.add_argument("--root-name", required=True, help="重建的根节点名（R2Ga 自己那个根会被丢掉）")
    ap.add_argument("--res-dir", required=True, help="res:// dir that will hold the .tres files")
    ap.add_argument(
        "--anim-prefix",
        default="",
        help="动画名保留的前缀（僵尸按 `<reanim>_<后缀>` 取名，传如 `Zombie_`；默认只留后缀）",
    )
    ap.add_argument("--pak-reanim", required=True, help="disk path of pak/reanim (for texture case)")
    ap.add_argument(
        "--map",
        action="append",
        default=[],
        metavar="STEM=RES_PATH",
        help="强制某个 reanim 部件用指定贴图（jpg 无 alpha 的大树走 assets/ 里合成好的 RGBA 版本）",
    )
    ap.add_argument(
        "--drop-node",
        action="append",
        default=[],
        help="从场景和全部动画里去掉一个部件（如 Bg：界面层已经画了同一张背景）",
    )
    ap.add_argument(
        "--drop-anim-placeholders",
        action="store_true",
        help="去掉 R2Ga 给每个 `anim_*` 轨道建的占位 Sprite2D（它们只有 null 贴图，白占一半轨道）",
    )
    ap.add_argument(
        "--single-player",
        metavar="NODE_NAME",
        help="不把 52 个动画塞进场景，只留一个空 AnimationPlayer（动画由游戏按需 load，"
        "否则 14 MB 的 .tres 会拖到进树那一下卡 6 秒）",
    )
    args = ap.parse_args()

    global ANIM_PREFIX
    ANIM_PREFIX = args.anim_prefix

    scene_path = Path(args.scene)
    out_dir = scene_path.parent
    out_dir.mkdir(parents=True, exist_ok=True)
    case_map = build_texture_case_map(Path(args.pak_reanim))
    override = {}
    for item in args.map:
        stem, res_path = item.split("=", 1)
        override[stem.strip().lower()] = res_path.strip()
    drop_nodes = set(args.drop_node)
    if args.drop_anim_placeholders:
        # 先扫一遍把占位节点名收全，后面每个 .tres 剪轨道要用到完整集合
        for chunk_path in args.chunks:
            _, _, _, nodes = parse_tscn(chunk_path)
            for block in nodes:
                if node_type(block[1]) == "Sprite2D" and node_name(block[1]).startswith("Anim_"):
                    drop_nodes.add(node_name(block[1]))

    header = None
    ext_lines, sub_texts, node_texts = [], [], []
    part_names = set()
    player_names = set()
    copied = []
    missing_textures = set()

    for index, chunk_path in enumerate(args.chunks):
        chunk_header, exts, subs, nodes = parse_tscn(chunk_path)
        if header is None:
            header = chunk_header
        chunk_prefix = f"c{index}_" if index else ""

        for block in subs:
            if "_fuck" in block[1]:
                continue
            if args.single_player and "AnimationLibrary_" in block[1]:
                continue
            sub_texts.append(block_text(block, prefix_ids=index > 0, id_prefix=chunk_prefix))
        for block in exts:
            if args.single_player and 'type="Animation"' in block[1]:
                continue
            ext_lines.append(block_text(block, prefix_ids=index > 0, id_prefix=chunk_prefix))
        for block in nodes:
            name = node_name(block[1])
            kind = node_type(block[1])
            # 没有 parent= 的就是 R2Ga 写的根节点：丢掉，最后按 --root-name 重新建一个
            if "parent=" not in block[1]:
                continue
            if kind == "AnimationPlayer" and name == "AnimLib":
                continue
            if args.single_player and kind == "AnimationPlayer":
                continue
            if name in drop_nodes:
                continue
            if args.drop_anim_placeholders and kind == "Sprite2D" and name.startswith("Anim_"):
                drop_nodes.add(name)
                continue
            if kind == "AnimationPlayer":
                player_names.add(name)
            else:
                if name in part_names:
                    continue
                part_names.add(name)
            node_texts.append(block_text(block, prefix_ids=index > 0, id_prefix=chunk_prefix))

        # 动画资源：改名 + 拷到最终目录
        for block in exts:
            path_match = re.search(r'path="([^"]+)"', block[1])
            if 'type="Animation"' not in block[1] or not path_match:
                continue
            source = Path(path_match.group(1))
            anim_name = _anim_name(source.stem)
            target = out_dir / f"{anim_name}.tres"
            body = source.read_text(encoding="utf-8")
            body = RES_NAME_RE.sub(f'resource_name = "{anim_name}"', body, count=1)
            body = TEX_PATH_RE.sub(lambda m: f'path="{_fix(m.group(1), case_map, missing_textures, override)}"', body)
            body = prune_and_renumber(body, drop_nodes)
            target.write_text(body, encoding="utf-8", newline="")
            copied.append(target)

    rebuilt_subs = []
    for text in sub_texts:
        rebuilt_subs.append(LIB_KEY_RE.sub(lambda m: f'&"{_anim_name(m.group(1))}"', text))

    # R2Ga 会把整份贴图表也写进场景（每个动画 .tres 里自带一份），节点本身全靠动画写 texture，
    # 场景里没人引用的那批 Texture2D 只是白占加载，且大小写不一定对得上 —— 直接丢掉
    referenced = EXT_REF_RE.findall("".join(rebuilt_subs) + "".join(node_texts))
    referenced_ids = set(referenced)
    kept_ext = []
    for line in ext_lines:
        if 'type="Animation"' in line:
            path_match = re.search(r'path="([^"]+)"', line)
            source = Path(path_match.group(1))
            anim_name = _anim_name(source.stem)
            line = line.replace(path_match.group(1), f"{args.res_dir.rstrip('/')}/{anim_name}.tres")
        else:
            ext_id = EXT_ID_RE.search(line)
            if ext_id and ext_id.group(1) not in referenced_ids:
                continue
            line = TEX_PATH_RE.sub(lambda m: f'path="{_fix(m.group(1), case_map, missing_textures, override)}"', line)
        kept_ext.append(line)

    chunks_out = []
    chunks_out.append("; Generated by PVZ_reanim2godot_animation v4.1-dev4 (post-processed by tools/postprocess_reanim_scene.py)")
    chunks_out.append("")
    chunks_out.append("[gd_scene]")
    chunks_out.append("")
    chunks_out.extend(line.rstrip("\n") for line in kept_ext)
    chunks_out.append("")
    chunks_out.extend(text.rstrip("\n") + "\n" for text in rebuilt_subs)
    chunks_out.append(f'[node name="{args.root_name}" type="Node2D"]')
    chunks_out.append("")
    chunks_out.extend(text.rstrip("\n") + "\n" for text in node_texts)
    if args.single_player:
        chunks_out.append(f'[node name="{args.single_player}" type="AnimationPlayer" parent="."]')
        chunks_out.append("")

    scene_path.write_text("\n".join(chunks_out).rstrip("\n") + "\n", encoding="utf-8", newline="")

    print(f"scene={scene_path} animations={len(copied)} sprites={len(part_names)} players={len(player_names)}")
    if missing_textures:
        print("missing textures: " + ", ".join(sorted(missing_textures)))


def _anim_name(key):
    return ANIM_PREFIX + (key.split("_", 1)[1] if "_" in key else key)


def _fix(name, case_map, missing, override=None):
    """Resolve a reanim image name to a `res://` path that actually exists.

    R2Ga always appends `.png`, but the exported PvZ assets spell some ids with a
    trailing underscore and the four big trees (plus their ground overlays and the
    grass) only ship as alpha-less `.jpg` with a separate silhouette mask — those are
    pre-composited under `assets/reanim/tree/`, so they go through `override`.
    """
    stem = name[:-4] if name.lower().endswith(".png") else name
    if override and stem.lower() in override:
        return override[stem.lower()]
    for candidate in (f"{stem}.png", f"{stem}.jpg"):
        actual = case_map.get(candidate.lower())
        if actual is not None:
            return f"res://pak/reanim/{actual}"
    missing.add(name)
    return f"res://pak/reanim/{name}"


if __name__ == "__main__":
    main()
