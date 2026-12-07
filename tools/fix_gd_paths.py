"""把 src 下 .cs 里的 "res://*.gd" 字符串常量改指向同名 .cs。

用法：python tools/fix_gd_paths.py [--dry]
匹配规则：同目录下按"去掉非字母数字后小写相同"的 .cs 文件；找不到就原样保留并打印。
"""

from __future__ import annotations

import argparse
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SCAN_DIRS = ["src/core/battle", "src/battle"]
PATTERN = re.compile(r'"res://([^"]+)\.gd"')


def norm(text: str) -> str:
    return re.sub(r"[^A-Za-z0-9]", "", text).lower()


def resolve(rel: str) -> str | None:
    rel_path = Path(rel)
    directory = ROOT / rel_path.parent
    if not directory.is_dir():
        return None
    target = norm(rel_path.name)
    for candidate in directory.glob("*.cs"):
        if norm(candidate.stem) == target:
            return candidate.name
    return None


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--dry", action="store_true")
    args = parser.parse_args()

    changed = 0
    unmapped: list[str] = []
    for base in SCAN_DIRS:
        for path in (ROOT / base).rglob("*.cs"):
            text = path.read_text(encoding="utf-8")
            if ".gd\"" not in text:
                continue
            out = []
            pos = 0
            for m in PATTERN.finditer(text):
                rel = m.group(1)
                name = resolve(rel)
                if name is None:
                    unmapped.append(f"{path.name}: {m.group(0)}")
                    continue
                new = f'"res://{rel.rsplit("/", 1)[0]}/{name}"'
                out.append(text[pos : m.start()])
                out.append(new)
                pos = m.end()
            if not out:
                continue
            out.append(text[pos:])
            new_text = "".join(out)
            if new_text != text:
                changed += 1
                if not args.dry:
                    path.write_text(new_text, encoding="utf-8")

    print(f"changed={changed} unmapped={len(unmapped)}")
    for item in unmapped:
        print("  " + item)
    return 0


if __name__ == "__main__":
    sys.exit(main())
