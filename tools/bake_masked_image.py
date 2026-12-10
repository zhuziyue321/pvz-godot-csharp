"""把 pak 里「彩色图 + `_` 遮罩」的一对图片合成 RGBA 存到 assets/。

用法：python tools/bake_masked_image.py <pak 彩色图> <pak 遮罩图> <输出路径>
遮罩直接当 alpha（与 assets/image/battle/tombstones.png 的烘法一致，不预乘）。
"""

import sys

from PIL import Image
import numpy as np


def main():
    color_path, mask_path, out_path = sys.argv[1:4]
    color = Image.open(color_path).convert("RGB")
    mask = Image.open(mask_path).convert("L")
    if color.size != mask.size:
        raise SystemExit(f"尺寸不一致：{color.size} vs {mask.size}")
    rgb = np.asarray(color)
    alpha = np.asarray(mask)
    out = np.dstack([rgb, alpha])
    Image.fromarray(out, "RGBA").save(out_path)
    print(f"{out_path} {out.shape[1]}x{out.shape[0]}")


if __name__ == "__main__":
    main()
