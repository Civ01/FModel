"""Make Liberation fonts answer to the Windows font names FModel's WPF UI asks for.

WPF under Wine hard-crashes (FailFast in font fallback) when FModel's fonts are missing. FModel's log/editor use
"Consolas" and "Cascadia Mono", and the UI uses "Segoe UI". This copies Liberation Mono / Liberation Sans with those
family names into the given folder (Wine's virtual C:\\windows\\Fonts: /opt/wine-stable/share/wine/fonts).

Usage: python3 -I rename-fonts.py <liberation dir> <wine fonts dir>
Needs: pip install fonttools
"""
import sys
from pathlib import Path

from fontTools.ttLib import TTFont

RENAMES = [
    # (source file, new family, new postscript prefix, output file)
    ("LiberationMono-Regular.ttf", "Consolas", "Consolas", "consola.ttf"),
    ("LiberationMono-Regular.ttf", "Cascadia Mono", "CascadiaMono", "CascadiaMono.ttf"),
    ("LiberationSans-Regular.ttf", "Segoe UI", "SegoeUI", "segoeui.ttf"),
]


def rename(src: Path, family: str, ps: str, dst: Path) -> None:
    font = TTFont(src)
    names = font["name"]
    for record in names.names:
        if record.nameID in (1, 16):        # family / typographic family
            names.setName(family, record.nameID, record.platformID, record.platEncID, record.langID)
        elif record.nameID == 4:            # full name
            names.setName(f"{family} Regular", 4, record.platformID, record.platEncID, record.langID)
        elif record.nameID == 6:            # postscript name
            names.setName(f"{ps}-Regular", 6, record.platformID, record.platEncID, record.langID)
    font.save(dst)


def main() -> None:
    src_dir, dst_dir = Path(sys.argv[1]), Path(sys.argv[2])
    for src, family, ps, out in RENAMES:
        dst = dst_dir / out
        if dst.exists():
            print(f"exists: {dst}")
            continue
        rename(src_dir / src, family, ps, dst)
        print(f"wrote {dst} ({family})")


if __name__ == "__main__":
    main()
