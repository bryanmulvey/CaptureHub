#!/usr/bin/env python3
"""Generates the placeholder PWA icons (a plus sign on the theme accent colour) without any image library.

Capture Hub ships no third-party branding (ADR-015); replace these files with real artwork when there is some.
Usage: python3 -I scripts/make-icons.py src/web/public/icons
"""
import struct
import sys
import zlib
from pathlib import Path

ACCENT = (0x24, 0x5B, 0x9C)
WHITE = (0xFF, 0xFF, 0xFF)


def png(size: int, plus_fraction: float, rounded: bool) -> bytes:
    """plus_fraction is the plus sign's overall width as a fraction of the icon; maskable icons keep it inside the safe zone."""
    half_arm = size * plus_fraction / 2
    thickness = size * plus_fraction / 6
    centre = size / 2
    radius = size * 0.18
    rows = []
    for y in range(size):
        row = bytearray([0])
        for x in range(size):
            inside = True
            if rounded:
                dx = max(radius - x, 0, x - (size - 1 - radius))
                dy = max(radius - y, 0, y - (size - 1 - radius))
                inside = dx * dx + dy * dy <= radius * radius
            horizontal = abs(y + 0.5 - centre) <= thickness / 2 and abs(x + 0.5 - centre) <= half_arm
            vertical = abs(x + 0.5 - centre) <= thickness / 2 and abs(y + 0.5 - centre) <= half_arm
            colour = WHITE if horizontal or vertical else ACCENT
            row += bytes((*colour, 255 if inside else 0))
        rows.append(bytes(row))
    raw = b"".join(rows)

    def chunk(kind: bytes, data: bytes) -> bytes:
        body = kind + data
        return struct.pack(">I", len(data)) + body + struct.pack(">I", zlib.crc32(body) & 0xFFFFFFFF)

    header = struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b"")


def main() -> None:
    out = Path(sys.argv[1])
    out.mkdir(parents=True, exist_ok=True)
    (out / "icon-192.png").write_bytes(png(192, 0.56, True))
    (out / "icon-512.png").write_bytes(png(512, 0.56, True))
    # Maskable icons are cropped to a circle or squircle by the OS: full-bleed background, plus inside the 80 percent safe zone.
    (out / "icon-maskable-512.png").write_bytes(png(512, 0.40, False))


if __name__ == "__main__":
    main()
