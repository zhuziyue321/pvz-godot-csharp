"""按名字不变的保守口径重烘一份僵尸场景：只删「纯 anim_* 标记节点」及其轨道。

与 tools/postprocess_reanim_scene.py 的区别：不改动画名 / 不改 .tres 文件名 / 不合并播放器 /
不重写节点文本 —— 场景走逐行手术，除删掉的目标节点块外一字不动（重写过一次 `libraries`
多行字典被写丢，播放器全成了空库）。代码里 `play("Zombie_walk")` 这类调用因此不受影响。
"""
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from postprocess_reanim_scene import prune_and_renumber  # noqa: E402

DEAD = {
    "Anim_superlongdeath", "Anim_swim", "Anim_death2", "Anim_death", "Anim_walk2",
    "Anim_walk", "Anim_idle2", "Anim_idle", "Anim_eat", "Anim_waterdeath", "Anim_dance",
}
NODE_RE = re.compile(r'^\[node name="([^"]+)"')


def prune_scene(scene: Path) -> int:
    lines = scene.read_text(encoding="utf-8").splitlines(keepends=True)
    out, dropped, skipping = [], 0, False
    for line in lines:
        if line.startswith("["):
            match = NODE_RE.match(line)
            skipping = bool(match and match.group(1) in DEAD)
            if skipping:
                dropped += 1
                continue
        if not skipping:
            out.append(line)
    scene.write_text("".join(out), encoding="utf-8", newline="")
    return dropped


def prune_embedded_anims(scene: Path) -> int:
    """场景里内嵌的 Animation 子资源（`ALL_ANIMS` 那份）也要剪，否则它还在找已删节点。"""
    lines = scene.read_text(encoding="utf-8").splitlines(keepends=True)
    out, index, changed = [], 0, 0
    while index < len(lines):
        line = lines[index]
        if line.startswith('[sub_resource type="Animation"') and "id=" in line:
            end = index + 1
            while end < len(lines) and not lines[end].startswith("["):
                end += 1
            body = "".join(lines[index:end])
            new = prune_and_renumber(body, DEAD)
            if new != body:
                changed += 1
            out.append(new if new.endswith("\n") else new + "\n")
            index = end
            continue
        out.append(line)
        index += 1
    scene.write_text("".join(out), encoding="utf-8", newline="")
    return changed


def main():
    scene = Path(sys.argv[1])
    dropped = prune_scene(scene)
    embedded = prune_embedded_anims(scene)
    changed = 0
    for tres in sorted(scene.parent.glob("Zombie_*.tres")):
        body = tres.read_text(encoding="utf-8")
        new = prune_and_renumber(body, DEAD)
        if new != body:
            tres.write_text(new, encoding="utf-8", newline="")
            changed += 1
    print(f"dropped_nodes={dropped} pruned_embedded={embedded} pruned_tres={changed}")


if __name__ == "__main__":
    main()
