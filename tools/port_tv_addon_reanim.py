"""把电视版 addon 的扩展植物 / 僵尸动画从 `.reanim.compiled` 批量搬成 Godot 场景。

用法（工作目录 = 项目根）：
    python tools/port_tv_addon_reanim.py plants
    python tools/port_tv_addon_reanim.py zombies
    python tools/port_tv_addon_reanim.py griditems
    python tools/port_tv_addon_reanim.py zombies --only Zombie_skeleton,Zombie_jackson

每只产物落在 `mods/pvp/assets/reanim/tv/<group>/<slug>/`：
`<名>.tscn` + 每段一个 `<名>_<动作>.tres` + 该角色用到的贴图（全小写）。

流程照 `docs/架构/资源.md` §5.2：
1. `tools/bin2reanim.py` 把 `.reanim.compiled` 解回 XML（只有二进制、没有 XML 可抄）；
2. R2Ga 烘成文本 `.tscn` + `.tres`（`-om auto`，贴图目录给产物目录自己）；
3. 补 R2Ga 两刀：动画 `ext_resource` 漏 `res://`、库键写成 String（要 `&""`）；
4. `tools/check_reanim_scene.py` 静态校验（轨道目标在、贴图落盘）。

mods/pvp 下的动画用文本场景（跟 `super_fan_imp` / `target_zombie` 一致），不进核心预加载，
所以不跑二进制重烘。
"""
import argparse
import glob
import os
import re
import shutil
import subprocess
import sys

ROOT = r'C:\Users\zhuziyue321\Desktop\pvz-godot-csharp'
sys.path.insert(0, os.path.join(ROOT, 'tools'))
import bin2reanim
TV = r'C:\Users\zhuziyue321\Desktop\PvZ-TV-v3227(最新版)\assets\files'
ADDON_COMPILED = os.path.join(TV, 'addonFiles', 'compiled', 'reanim')
ADDON_ART = {
    'plants': os.path.join(TV, 'addonFiles', 'reanim', 'ExtendedPlants'),
    'zombies': os.path.join(TV, 'addonFiles', 'reanim', 'ExtendedZombies'),
    'griditems': os.path.join(TV, 'addonFiles', 'reanim', 'ExtendedGridItems'),
}
TV_MAIN_ART = os.path.join(TV, 'reanim')
PAK_ART = os.path.join(ROOT, 'pak', 'reanim')
OUT_ROOT = os.path.join(ROOT, 'mods', 'pvp', 'assets', 'reanim', 'tv')
R2GA = r'C:\Users\zhuziyue321\Desktop\PVZ_reanim2godot_animation_v4.1_714.exe'
SCRATCH = os.path.join(os.environ.get('TEMP', '.'), 'tvport')

# 组 → 该组的 reanim 名单（按 addonFiles/compiled/reanim 里能解出完整角色的挑）
GROUPS = {
    'plants': [
        'AKEE', 'Bloomerang', 'BonkChoy', 'CeleryStalker', 'ChillyPepper', 'chiloosh',
        'Endurian', 'IcebergLettuce', 'ImpPear', 'LightningReed', 'Peanut', 'RedStinger',
        'SporeShroom', 'SunBean', 'SweetPotato', 'apple_clock',
    ],
    'zombies': [
        'Zombie_jackson', 'Zombie_skeleton', 'Zombie_skeleton_colorful',
        'Zombie_pigeon', 'Zombie_pigeon_feeder', 'Zombie_dogwalker', 'Zombie_explorer',
        'Zombie_scientist', 'Zombie_gravedigger', 'Zombie_sunday_edition',
        'Zombie_crossing_guard', 'Zombie_dog',
        'Zombie_electrocution', 'Zombie_electrocution_imp', 'Zombie_electrocution_gargantuar',
        'Zombie_giga_football', 'Zombie_giga_gargantuar', 'Zombie_giga_imp',
        'Zombie_giga_polevaulter', 'Zombie_super_nova_gargantuar',
        'Zombie_teleportation', 'Zombie_zomblob', 'Zombie_zomblob_middle', 'Zombie_zomblob_small',
    ],
    'griditems': ['VSmounds'],
}

IMG_RE = re.compile(r'<i>(IMAGE_REANIM_[^<]+)</i>')


def slug(name):
    return re.sub(r'[^a-z0-9]+', '_', name.lower()).strip('_').replace('zombie_', 'zombie_', 1)


def index_art():
    """stem(小写) → 实际文件路径。addon 优先，其次 TV 主包，最后本仓 pak。"""
    idx = {}
    for d in list(ADDON_ART.values()) + [os.path.join(TV, 'addonFiles', 'reanim'), TV_MAIN_ART, PAK_ART]:
        for p in glob.glob(os.path.join(d, '*.png')):
            idx.setdefault(os.path.basename(p)[:-4].lower(), p)
    return idx


def snake(name):
    return re.sub(r'(?<=[a-z0-9])(?=[A-Z])', '_', name).lower()


def _img(stem):
    return 'IMAGE_REANIM_' + stem.upper()


def resolve_images(name, tracks, art_index):
    """部件轨没图时按「轨名 = 图名」推：原名小写 → 驼峰转下划线 → 加前缀/序号找最近的一张。
    全推不出来的（ImpPear 的轨名是拼音 `tx/yezi/gan/yan`）按角色前缀的贴图顺序依次发。"""
    used = set()

    def pick(stem):
        if stem and stem in art_index and stem not in used:
            return stem
        return None

    part_tracks = [t for t in tracks if not t[0].startswith('IMAGE_') and not t[0].startswith('anim_')]
    for tn, frames, imgs in part_tracks:
        for stem in imgs:
            used.add(stem[len('IMAGE_REANIM_'):].lower())
        if imgs:
            continue
        cands = [tn.lower(), snake(tn)]
        chosen = None
        for c in cands:
            chosen = pick(c)
            if chosen:
                break
        if not chosen:
            for c in cands:
                hits = sorted(a for a in art_index
                              if a.startswith(c + '_') or re.match(re.escape(c) + r'\d', a))
                for h in hits:
                    chosen = pick(h)
                    if chosen:
                        break
                if chosen:
                    break
        if chosen:
            imgs[:] = [_img(chosen)]
            used.add(chosen)

    # 兜底：角色前缀的贴图按顺序发给还没图的部件（顺序未必是原版对应关系，但至少不是空壳）
    prefixes = sorted({name.lower(), snake(name)})
    pool = sorted(a for a in art_index if any(a.startswith(p) for p in prefixes) and a not in used)
    leftovers = [t for t in part_tracks if not t[2]]
    for (tn, frames, imgs), stem in zip(leftovers, pool):
        imgs[:] = [_img(stem)]
        used.add(stem)
    return tracks


def decode(name, art_index):
    os.makedirs(SCRATCH, exist_ok=True)
    src = os.path.join(ADDON_COMPILED, name + '.reanim.compiled')
    dst = os.path.join(SCRATCH, name + '.reanim')
    fps, tracks, _ = bin2reanim.parse(src)
    tracks = resolve_images(name, tracks, art_index)

    def resolver(img):
        return img[len('IMAGE_REANIM_'):].lower() in art_index

    open(dst, 'w', encoding='utf-8', newline='\n').write(bin2reanim.to_xml(fps, tracks, resolver))
    return dst


def copy_textures(xml_path, out_dir, art_index):
    os.makedirs(out_dir, exist_ok=True)
    xml = open(xml_path, encoding='utf-8').read()
    names = sorted(set(IMG_RE.findall(xml)))
    copied, missing = [], []
    for img in names:
        stem = img[len('IMAGE_REANIM_'):].lower()
        src = art_index.get(stem)
        if not src:
            missing.append(stem)
            continue
        dst = os.path.join(out_dir, stem + '.png')
        if not os.path.exists(dst):
            shutil.copy2(src, dst)
        copied.append(stem)
    return copied, missing


def bake(xml_path, out_dir, res_dir, scene_name):
    os.makedirs(out_dir, exist_ok=True)
    cmd = [R2GA, xml_path, out_dir + os.sep, res_dir,
           '-of', os.path.join(out_dir, scene_name + '.tscn'), '-om', 'auto']
    r = subprocess.run(cmd, cwd=ROOT, capture_output=True, text=True, encoding='utf-8', errors='replace')
    if r.returncode != 0:
        raise SystemExit('R2Ga 失败 %s rc=%s\n%s\n%s' % (scene_name, r.returncode, r.stdout[-2000:], r.stderr[-2000:]))
    return os.path.join(out_dir, scene_name + '.tscn')


TEX_PATH_RE = re.compile(r'path="res://([^"]+/([^"/]+))"')
CASE_FIX = {}


def _record_case(out_dir):
    CASE_FIX.clear()
    for p in glob.glob(os.path.join(out_dir, '*.png')):
        CASE_FIX[os.path.basename(p).lower()] = os.path.basename(p)


def _fix_case(text):
    """R2Ga 写出来的贴图路径大小写不一定是磁盘上的那个（`Stone6.png` vs `stone6.png`）：
    Windows 上能过、导出和按精确路径加载就挂，这里按目录里真实文件名改回来。"""
    def sub(m):
        full, base = m.group(1), m.group(2)
        real = CASE_FIX.get(base.lower())
        if real is None or real == base:
            return m.group(0)
        return 'path="res://%s/%s"' % (full.rsplit('/', 1)[0], real)

    return TEX_PATH_RE.sub(sub, text)


def fix_scene(scene_path):
    _record_case(os.path.dirname(scene_path))
    t = open(scene_path, encoding='utf-8').read()
    t = t.replace('path="assets/', 'path="res://assets/')
    # VSmounds 这种「动画路径写成磁盘绝对路径」的：先换成 res:// 再统一斜杠
    t = t.replace('path="%s\\' % ROOT, 'path="res://').replace('path="%s/' % ROOT, 'path="res://')
    t = t.replace('\\', '/')
    t = t.replace('libraries = {\n""', 'libraries = {\n&""')
    t = t.replace('libraries = { ""', 'libraries = { &""')
    t = _fix_case(t)
    open(scene_path, 'w', encoding='utf-8', newline='\n').write(t)


def fix_tres(path):
    _record_case(os.path.dirname(path))
    t = open(path, encoding='utf-8').read()
    t = t.replace('path="assets/', 'path="res://assets/')
    t = t.replace('path="%s\\' % ROOT, 'path="res://').replace('path="%s/' % ROOT, 'path="res://')
    t = t.replace('\\', '/')
    t = _fix_case(t)
    open(path, 'w', encoding='utf-8', newline='\n').write(t)


def port(group, name, art_index):
    out_dir = os.path.join(OUT_ROOT, group, slug(name))
    res_dir = 'res://' + os.path.relpath(out_dir, ROOT).replace(os.sep, '/') + '/'
    xml_path = decode(name, art_index)
    copied, missing = copy_textures(xml_path, out_dir, art_index)
    scene = bake(xml_path, out_dir, res_dir, name)
    for p in glob.glob(os.path.join(out_dir, '*.tscn')):
        fix_scene(p)
    for p in glob.glob(os.path.join(out_dir, '*.tres')):
        fix_tres(p)
    anims = sorted(os.path.basename(p)[:-5] for p in glob.glob(os.path.join(out_dir, '*.tres')))
    single = not anims
    print('%-32s tex=%-3d missing=%-2d anims=%-2d%s  %s' % (
        name, len(copied), len(missing), len(anims), ' (ALL_ANIMS)' if single else '',
        '' if not missing else 'MISSING ' + ','.join(missing)))
    return scene, anims


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('group', choices=sorted(GROUPS))
    ap.add_argument('--only', default='')
    args = ap.parse_args()
    names = GROUPS[args.group]
    if args.only:
        want = {s.strip() for s in args.only.split(',') if s.strip()}
        names = [n for n in names if n in want]
    art = index_art()
    os.makedirs(os.path.join(OUT_ROOT, args.group), exist_ok=True)
    bad = []
    for n in names:
        try:
            scene, anims = port(args.group, n, art)
            if not os.path.exists(os.path.join(scene)):
                bad.append((n, 'no scene'))
        except SystemExit as e:
            print('FAIL %s: %s' % (n, e))
            bad.append((n, 'bake'))
    print('\nported %d / %d' % (len(names) - len(bad), len(names)))
    if bad:
        print('failures:', bad)
        sys.exit(1)


if __name__ == '__main__':
    main()
