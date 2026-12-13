"""把 PvZ 电视版的 `.reanim.compiled` 还原成 `.reanim` XML（R2Ga 只吃 XML）。

电视版包里不少角色的 reanim 只有 `assets/files/addonFiles/compiled/reanim/<名>.reanim.compiled`
（`0xDEADFED4` 魔数 + zlib），资源根目录下那份 `.reanim.compiled.reanim` 只覆盖本体角色，
扩展僵尸（如 `Zombie_super_fan_imp`）没有 XML 可抄。这个脚本按二进制布局解回来。

格式（逆出来的，已用 `Zombie_imp` / `Zombie_charred_imp` 的官方 XML 逐帧校验：
变换值、`<f>`、轨道名、图像名全部一致，只差「多条图像逐帧切换」那种轨道 ——
那部分 compiled 里只剩图像列表、帧号已丢）：

    +0x00 u32 0 | +0x04 u32 | +0x08 u32 轨道数 n | +0x0C f32 fps | +0x14 u32 n
    +0x18 起 n × 20 字节三元组，帧数在 +0x18+20k+12；轨道数据从 +0x18+20n 开始
    每轨：[u32 名长][名字][u32 48][n × 48 字节]；48 字节 = x,y,kx,ky,sx,sy（缺失 -10000）
          + f32 帧号（-10000 = 无）+ 24 字节常量块
    帧数组后是图像名：[u32 长][IMAGE_REANIM_…]，扩展资源后面再跟一条
          [u32 长][addonFiles/reanim/…] 路径

输出刻意与官方 XML 逐字节同形：**平铺**（没有 xml 声明 / 没有根节点）、每帧都写 `<t>`、
`<f>0</f>` 不省 —— R2Ga 的扫描器认这个形状，`<t>` 靠顺序定帧号，抽空帧会把后面整体前移。

用法：python tools/bin2reanim.py <in.reanim.compiled> <out.reanim>
"""
import struct, sys, zlib

SENTINEL = -10000.0

def _fmt(v):
    if v == int(v) and abs(v) < 1e6:
        return str(int(v))
    s = ('%.3f' % v).rstrip('0').rstrip('.')
    return s if s not in ('', '-0') else '0'

def _name_at(d, q):
    if q + 8 > len(d):
        return None
    ln = struct.unpack_from('<I', d, q)[0]
    if not (1 <= ln <= 96) or q + 4 + ln + 4 > len(d):
        return None
    raw = d[q + 4:q + 4 + ln]
    if not all(32 <= c < 127 for c in raw):
        return None
    if struct.unpack_from('<I', d, q + 4 + ln)[0] != 48:
        return None
    return raw.decode()

def parse(path):
    b = open(path, 'rb').read()
    if b[:4] == b'\xd4\xfe\xad\xde':
        data = zlib.decompress(b[8:])
    else:
        data = b
    d = data
    n = struct.unpack_from('<I', d, 8)[0]
    fps = struct.unpack_from('<f', d, 12)[0]
    counts = [struct.unpack_from('<I', d, 0x18 + 20 * k + 12)[0] for k in range(n)]
    pos = 0x18 + 20 * n
    tracks = []
    for i in range(n):
        name = _name_at(d, pos)
        if name is None:
            raise SystemExit(f'track {i} 名字解析失败 @ {pos}')
        pos += 4 + len(name) + 4
        cnt = counts[i]
        frames = []
        for r in range(cnt):
            o = pos + r * 48
            x, y, kx, ky, sx, sy = struct.unpack_from('<6f', d, o)
            f = struct.unpack_from('<f', d, o + 24)[0]
            frames.append((x, y, kx, ky, sx, sy, f))
        pos += cnt * 48
        imgs = []
        while True:
            nm = _name_at_raw(d, pos)
            if nm is None:
                break
            imgs.append(nm)
            pos += 4 + len(nm)
        tracks.append((name, frames, imgs))
        q = pos
        while q < len(d) - 8:
            if _name_at(d, q):
                pos = q
                break
            q += 1
    return fps, tracks, d

def _name_at_raw(d, q):
    if q + 4 > len(d):
        return None
    ln = struct.unpack_from('<I', d, q)[0]
    if not (1 <= ln <= 96) or q + 4 + ln > len(d):
        return None
    raw = d[q + 4:q + 4 + ln]
    if not all(32 <= c < 127 for c in raw):
        return None
    return raw.decode()

def _attach_images(tracks, resolver=None):
    """逐帧换图的轨道在 compiled 里是「部件轨后面跟一条 `IMAGE_REANIM_...` 伪轨」：
    伪轨的**名字**就是这张图的名字（PvZ2 版数据把图像列表塞进了轨道表）。
    部件轨自己没图时先就近取后面那条伪轨的名字；再没有就按「部件轨名 = IMAGE_REANIM_<大写>」
    推一张（PvZ 的老约定），`resolver` 给了就只在文件真的存在时才用这张。
    多图轮流切换的（Endurian 尖刺 / Peanut 眨眼）只取第一张，切换动画丢失。"""
    out = []
    for i, (name, frames, imgs) in enumerate(tracks):
        if name.startswith('IMAGE_'):
            continue
        if not imgs:
            j = i + 1
            while j < len(tracks) and tracks[j][0].startswith('IMAGE_'):
                imgs = [tracks[j][0]]
                break
        # 少数文件把图名写成小写 `image_reanim_x`（LightningReed），统一成 R2Ga 认的大写形式
        imgs = ['IMAGE_REANIM_' + x[len('image_reanim_'):].upper()
                if x.lower().startswith('image_reanim_') and not x.startswith('IMAGE_REANIM_') else x
                for x in imgs]
        if not imgs:
            guess = 'IMAGE_REANIM_%s' % name.upper()
            if resolver is None or resolver(guess):
                imgs = [guess]
        out.append((name, frames, imgs))
    return out


def to_xml(fps, tracks, resolver=None):
    # 官方 .reanim 是**平铺**的：没有 xml 声明、没有 <reanim> 根节点，R2Ga 的扫描器只认这个形状
    out = []
    out.append('<fps>%s</fps>' % _fmt(fps))
    for name, frames, imgs in _attach_images(tracks, resolver):
        # 逐帧换图的轨道在 compiled 里多带一条以图像名命名的伪轨（`IMAGE_REANIM_...`，
        # 帧数据是把图像名块按 48 字节读出来的垃圾，几十个 `<f>0</f>` 会让 R2Ga 当成分段标记
        # 去生成几十份动画、一动就是十几分钟）。真轨从来不以 `IMAGE_` 开头，直接丢。
        if name.startswith('IMAGE_'):
            continue
        out.append('<track>')
        out.append('<name>%s</name>' % name)
        img = imgs[0] if imgs else None
        for idx, (x, y, kx, ky, sx, sy, f) in enumerate(frames):
            parts = []
            if idx == 0 and img:
                parts.append('<i>%s</i>' % img)
            for tag, val in (('x', x), ('y', y), ('kx', kx), ('ky', ky), ('sx', sx), ('sy', sy)):
                if val != SENTINEL:
                    parts.append('<%s>%s</%s>' % (tag, _fmt(val), tag))
            # f=0 是「这段动画的第 0 帧从这里开始」，R2Ga 靠它切分动作，不能省
            if f != SENTINEL:
                parts.append('<f>%s</f>' % _fmt(f))
            # 空帧也要写出来：`<t>` 是靠顺序定帧号的，抽掉空帧会把后面整体前移
            out.append('<t>%s</t>' % ''.join(parts))
        out.append('</track>')
    return '\n'.join(out) + '\n'

if __name__ == '__main__':
    src, dst = sys.argv[1], sys.argv[2]
    fps, tracks, d = parse(src)
    xml = to_xml(fps, tracks)
    open(dst, 'w', encoding='utf-8', newline='\n').write(xml)
    print('fps', fps, 'tracks', len(tracks), 'bytes', len(xml))
    for name, frames, imgs in tracks:
        print('  %-28s frames=%d imgs=%s' % (name, len(frames), imgs))
