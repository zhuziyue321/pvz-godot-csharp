"""重烘后的收尾：修 R2Ga 的两个坑 → 跟基线比对 → 剪掉纯标记节点。

只做文本层面的事，二进制重烘交给 tools/bake_reanim_binary.ps1。

用法：
    python tools/rebake_prune.py <scene.tscn> --baseline <audit.json>

`<audit.json>` 是 `test/ReanimAuditProbe.cs` 在**重烘前**对整个 assets/reanim 扫出来的
`AUDIT {...}` 行（每行一份场景）。校验不通过就返回非 0，调用方应当丢掉这次的文本产物。

三步：
1. 修 `path="assets/` → `path="res://assets/`（R2Ga 的 ext_resource 漏前缀）；
   `libraries = { "" : ... }` → `&"": ...`（库键要是 StringName，否则整库静默加载失败）。
2. 校验：动画名集合、每段动画的（轨道数，关键帧数）必须和基线逐项相等 —— 不等说明
   这次用的烘焙选项和当初不同，直接放弃，别拿它替换线上资产。
3. 剪枝：删「`Anim_*` 且任何动画都不给它贴图」的 Sprite2D，连同动画里它的轨道。
"""
import argparse
import json
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from postprocess_reanim_scene import prune_and_renumber  # noqa: E402

NODE_HEAD_RE = re.compile(r'^\[node name="([^"]+)" type="([^"]+)"')
TRACK_PATH_RE = re.compile(r'^tracks/(\d+)/path = NodePath\("([^":]+):')
TRACK_TYPE_RE = re.compile(r'^tracks/(\d+)/type = "([^"]+)"')
KEY_TIME_RE = re.compile(r'^tracks/(\d+)/keys/(\d+)/time = ')
EXT_ANIM_RE = re.compile(r'^\[ext_resource type="Animation" path="([^"]+)"')
ANIM_SUBRES_RE = re.compile(r'^\[sub_resource type="Animation" id="([^"]+)"')
SPRITE_TEX_RE = re.compile(r'^texture = ')


def load_baseline(path, scene_res_path):
    for line in Path(path).read_text(encoding="utf-8-sig").splitlines():
        if not line.startswith("AUDIT "):
            continue
        row = json.loads(line[6:])
        if row["path"] == scene_res_path:
            return row
    return None


def fix_pitfalls(text):
    text = text.replace('path="assets/', 'path="res://assets/')
    text = re.sub(r'libraries = \{\s*\n""\s*:', 'libraries = {\n&"":', text)
    return text


def texture_case_map(pak_reanim: Path, scene_dir: Path = None):
    """stem(小写) -> 实际 res:// 路径。R2Ga 把贴图前缀硬写成 res://pak/reanim/，
    但角色专属贴图其实躺在场景同目录（assets/reanim/<dir>/），同名不同大小写也常见。"""
    table = {}
    dirs = [pak_reanim]
    if scene_dir is not None and scene_dir != pak_reanim:
        dirs.append(scene_dir)
    for d in dirs:
        if not d.exists():
            continue
        rel = d.as_posix()
        for entry in list(d.glob("*.png")) + list(d.glob("*.jpg")):
            table.setdefault(entry.name.lower(), f"res://{rel}/{entry.name}")
    return table


def fix_texture_case(text, case_map):
    """对不上的路径整条改成实际路径；Godot 资源加载区分大小写，对不上整份加载失败。"""
    def repl(m):
        stem = m.group(1).rsplit("/", 1)[-1]
        actual = case_map.get(stem.lower())
        if actual is None:
            return m.group(0)
        return f'path="{actual}"'
    return re.sub(r'path="res://pak/reanim/([^"]+)"', repl, text)


def split_blocks(text):
    """按 `[` 开头的行切块，返回 [(header, body_lines)]；第一块是文件头。"""
    blocks, current = [], None
    for line in text.splitlines():
        if line.startswith("["):
            current = [line, []]
            blocks.append(current)
        elif current is not None:
            current[1].append(line)
    return blocks


def animation_files(scene_text, scene_path):
    out = []
    for line in scene_text.splitlines():
        m = EXT_ANIM_RE.match(line)
        if m:
            raw = m.group(1)
            rel = raw[len("res://"):] if raw.startswith("res://") else raw
            out.append(Path.cwd() / rel)
    return out


def analyse_anim(text):
    """→ (轨道数, value 轨道的关键帧数合计, 被上过贴图的节点名集合)

    两种写法都要认：`.tres` 是展开的 `tracks/N/keys/K/value = …`，
    内嵌的 `ALL_ANIMS` 是紧凑字典 `tracks/N/keys = { "times": …, "values": [...] }`。
    """
    order, blocks = [], {}
    current = None
    for line in text.splitlines():
        m = re.match(r'^tracks/(\d+)/', line)
        if m:
            idx = int(m.group(1))
            if idx not in blocks:
                blocks[idx] = []
                order.append(idx)
            current = blocks[idx]
            current.append(line)
            continue
        if current is not None:
            current.append(line)

    total_keys = 0
    textured = set()
    for idx in order:
        block = blocks[idx]
        joined = "\n".join(block)
        m = re.search(r'^tracks/\d+/path = NodePath\("([^":]+):([^"]+)"\)', joined, re.MULTILINE)
        node, prop = (m.group(1), m.group(2)) if m else ("", "")
        is_value = any('type = "value"' in line for line in block)
        if is_value:
            key_ids = set()
            for line in block:
                km = re.search(r'/keys/(\d+)/', line)
                if km:
                    key_ids.add(km.group(1))
            if key_ids:
                total_keys += len(key_ids)
            else:
                for line in block:
                    tm = re.search(r'"times": PackedFloat32Array\(([^)]*)\)', line)
                    if tm and tm.group(1).strip():
                        total_keys += len(tm.group(1).split(","))
        if prop == "texture":
            joined = "\n".join(block)
            if "ExtResource(" in joined or "SubResource(" in joined or re.search(r'value = (?!null)', joined):
                textured.add(node)
    return len(order), total_keys, textured


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("scene")
    ap.add_argument("--baseline", required=True)
    ap.add_argument("--res-path", required=True, help="res:// 形式，和基线里的 path 对应")
    ap.add_argument("--dry-run", action="store_true")
    args = ap.parse_args()

    scene = Path(args.scene)
    raw = scene.read_text(encoding="utf-8")
    text = fix_pitfalls(raw)
    case_map = texture_case_map(Path("pak/reanim"), scene.parent)
    text = fix_texture_case(text, case_map)
    if text != raw:
        scene.write_text(text, encoding="utf-8", newline="")

    baseline = load_baseline(args.baseline, args.res_path)
    if baseline is None:
        print("FAIL 基线里没有这份场景")
        return 2

    base_anims = sorted(baseline["anims"].split("|")) if baseline["anims"] else []
    base_fp = baseline.get("fp", {})
    base_sprites = set(baseline["sprites"].split("|")) if baseline["sprites"] else set()
    base_dead = set(baseline["dead"].split("|")) if baseline["dead"] else set()

    # 校验：动画名 + 每段（轨道数，关键帧数）
    anims, textured, got_fp = [], set(), {}
    bodies = []
    for path in animation_files(text, scene):
        if not path.exists():
            print(f"FAIL 动画文件缺失 {path}")
            return 2
        bodies.append(path.read_text(encoding="utf-8"))
    # 内嵌的 ALL_ANIMS 也要算进去（基线把它算作一段动画）；名字取动画库里的键
    lib_names = {}
    for line in text.splitlines():
        m = re.match(r'^(?:&)?"([^"]+)": SubResource\("([^"]+)"\)', line.strip())
        if m:
            lib_names[m.group(2)] = m.group(1)
    for header, body in split_blocks(text):
        m = ANIM_SUBRES_RE.match(header)
        if m:
            name = lib_names.get(m.group(1))
            block = "\n".join([header] + body)
            tracks, keys, tex = analyse_anim(block)
            textured |= tex
            if name:
                anims.append(name)
                got_fp[name] = (tracks, keys)

    for body in bodies:
        name = None
        m = re.search(r'^resource_name = "([^"]+)"', body, re.MULTILINE)
        if m:
            name = m.group(1)
        tracks, keys, tex = analyse_anim(body)
        textured |= tex
        if name:
            anims.append(name)
            got_fp[name] = (tracks, keys)

    if sorted(anims) != base_anims:
        print(f"FAIL 动画名不一致：新 {len(anims)} / 旧 {len(base_anims)}")
        return 3
    for name in anims:
        old = base_fp.get(name)
        if not old:
            print(f"FAIL 基线缺少 {name} 的指纹")
            return 3
        old_tracks, old_keys = (int(v) for v in old.split(",")[:2])
        new_tracks, new_keys = got_fp[name]
        # 内嵌的 ALL_ANIMS 用紧凑字典写 keys，数不出关键帧，只比轨道数
        if new_keys == 0 and old_keys > 0:
            if old_tracks != new_tracks:
                print(f"FAIL {name} 轨道数不一致：旧 {old_tracks} 新 {new_tracks}")
                return 3
            continue
        if (old_tracks, old_keys) != (new_tracks, new_keys):
            print(f"FAIL {name} 指纹不一致：旧 {old_tracks}/{old_keys} 新 {new_tracks}/{new_keys}")
            return 3

    # 剪枝：Anim_* 且任何动画都不给贴图
    dead = set()
    for header, body in split_blocks(text):
        m = NODE_HEAD_RE.match(header)
        if not m or m.group(2) != "Sprite2D":
            continue
        name = m.group(1)
        if not name.startswith("Anim_"):
            continue
        has_static = any(SPRITE_TEX_RE.match(line) for line in body)
        if not has_static and name not in textured:
            dead.add(name)

    extra_dead = dead - base_dead
    if extra_dead:
        print(f"FAIL 新剪枝集合比基线多：{sorted(extra_dead)}")
        return 4

    if args.dry_run:
        print(f"OK dry-run dead={len(dead)} anims={len(anims)}")
        return 0

    if not dead:
        scene.write_text(text, encoding="utf-8", newline="")
        print("OK dead=0（只修坑，不剪枝）")
        return 0

    lines = text.splitlines(keepends=True)
    pruned, skipping = [], False
    for line in lines:
        if line.startswith("["):
            m = NODE_HEAD_RE.match(line)
            skipping = bool(m and m.group(2) == "Sprite2D" and m.group(1) in dead)
            if skipping:
                continue
        if not skipping:
            pruned.append(line)
    text = "".join(pruned)
    text = prune_embedded(text, dead)
    scene.write_text(text, encoding="utf-8", newline="")

    for path in animation_files(text, scene):
        body = path.read_text(encoding="utf-8")
        new = fix_texture_case(body, case_map)
        if dead:
            new = prune_and_renumber(new, dead)
        if new != body:
            path.write_text(new, encoding="utf-8", newline="")
    print(f"OK dead={len(dead)} anims={len(anims)}")
    return 0


def prune_embedded(text, dead):
    """内嵌 Animation 子资源（ALL_ANIMS）也要剪，否则还在找已删节点。"""
    lines = text.splitlines(keepends=True)
    out, i = [], 0
    while i < len(lines):
        if lines[i].startswith('[sub_resource type="Animation"'):
            end = i + 1
            while end < len(lines) and not lines[end].startswith("["):
                end += 1
            body = "".join(lines[i:end])
            new = prune_and_renumber(body, dead)
            out.append(new if new.endswith("\n") else new + "\n")
            i = end
            continue
        out.append(lines[i])
        i += 1
    return "".join(out)


if __name__ == "__main__":
    raise SystemExit(main())
