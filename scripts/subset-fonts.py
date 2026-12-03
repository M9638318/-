#!/usr/bin/env python3
"""Create compact app font subsets from the original licensed font files.

Example:
  python scripts/subset-fonts.py \
    --android-source /path/to/MiSans-Regular.ttf \
    --windows-source /path/to/zh-cn-l.ttf

The original font binaries are intentionally not stored in this repository.
"""
from __future__ import annotations

import argparse
from pathlib import Path

from fontTools import subset
from fontTools.ttLib import TTFont

TEXT_EXTENSIONS = {
    ".dart", ".cs", ".xaml", ".xml", ".json", ".yaml", ".yml",
    ".resw", ".txt", ".md", ".iss", ".gradle", ".kts",
    ".c", ".cc", ".cpp", ".h", ".hpp", ".mm", ".rc", ".properties", ".ini",
}
EXTRA_UNICODE_RANGES = (
    (0x20, 0xFF),       # ASCII + Latin-1
    (0x2000, 0x206F),   # General punctuation
    (0x3000, 0x303F),   # CJK punctuation
    (0xFF00, 0xFFEF),   # Full-width forms
)


def collect_text(root: Path, extra_file: Path | None) -> str:
    chars: set[str] = set()
    ignored = {".git", "build", ".dart_tool", "bin", "obj"}
    for path in root.rglob("*"):
        if not path.is_file() or path.suffix.lower() not in TEXT_EXTENSIONS:
            continue
        if any(part in ignored for part in path.parts):
            continue
        try:
            chars.update(path.read_text(encoding="utf-8", errors="ignore"))
        except OSError:
            continue
    for start, end in EXTRA_UNICODE_RANGES:
        chars.update(chr(codepoint) for codepoint in range(start, end + 1))
    if extra_file and extra_file.exists():
        chars.update(extra_file.read_text(encoding="utf-8", errors="ignore"))
    return "".join(sorted(char for char in chars if ord(char) >= 0x20))


def subset_font(source: Path, destination: Path, text: str) -> tuple[int, int]:
    options = subset.Options()
    options.layout_features = ["*"]
    options.name_IDs = ["*"]
    options.name_languages = ["*"]
    options.glyph_names = True
    options.symbol_cmap = True
    options.legacy_cmap = True
    options.notdef_glyph = True
    options.notdef_outline = True
    options.recommended_glyphs = True

    font = TTFont(str(source))
    subsetter = subset.Subsetter(options=options)
    subsetter.populate(text=text)
    subsetter.subset(font)
    destination.parent.mkdir(parents=True, exist_ok=True)
    font.save(str(destination))
    return len(font.getBestCmap()), destination.stat().st_size


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--android-source", type=Path, required=True)
    parser.add_argument("--windows-source", type=Path, required=True)
    parser.add_argument("--extra-text-file", type=Path, default=Path("scripts/font-subset-extra.txt"))
    args = parser.parse_args()

    root = Path(__file__).resolve().parents[1]
    text = collect_text(root, args.extra_text_file)
    outputs = (
        (args.android_source, root / "mobile/assets/fonts/MiSans-Subset.ttf"),
        (args.windows_source, root / "src/Osmium.App/Assets/zh-cn-l-subset.ttf"),
    )
    for source, destination in outputs:
        if not source.is_file():
            raise SystemExit(f"Missing source font: {source}")
        glyphs, size = subset_font(source, destination, text)
        print(f"{destination}: {glyphs} glyphs, {size:,} bytes")
    print(f"Subset text characters: {len(text):,}")


if __name__ == "__main__":
    main()
