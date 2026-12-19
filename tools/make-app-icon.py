"""Generates the application icon (src/Needle/Needle.ico) with no image libraries.

Usage: python tools/make-app-icon.py

The mark is a record on an amber tile with the tonearm resting on its label.
Every size is drawn with 4x4 supersampling and stored as a PNG inside the .ico.
"""
import math
import struct
import zlib
from pathlib import Path

SIZES = (16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
AMBER = (230, 162, 60)
AMBER_DEEP = (208, 138, 38)
INK = (26, 20, 8)
SUPERSAMPLE = 4


def mix(a, b, t):
    return tuple(a[i] + (b[i] - a[i]) * t for i in range(3))


def sample(x, y, size):
    """Colour of one supersample in pixel units, or None when it falls outside the tile."""
    s = size

    # Rounded tile, lighter at the top left
    radius = 0.235 * s
    cx = min(max(x, radius), s - radius)
    cy = min(max(y, radius), s - radius)
    if (x - cx) ** 2 + (y - cy) ** 2 > radius * radius:
        return None
    color = mix(AMBER_DEEP, AMBER, 1.0 - (x + y) / (2 * s))

    # Record: ink disc, one amber groove, amber label, ink spindle
    distance = math.hypot(x - 0.5 * s, y - 0.53 * s)
    if distance <= 0.335 * s:
        color = INK
    if size >= 32 and abs(distance - 0.25 * s) <= 0.024 * s:
        color = AMBER
    if distance <= 0.105 * s:
        color = AMBER
    if distance <= 0.04 * s:
        color = INK

    # Tonearm: a line from the top right corner onto the label
    ax, ay, bx, by = 0.86 * s, 0.13 * s, 0.56 * s, 0.47 * s
    vx, vy = bx - ax, by - ay
    t = max(0.0, min(1.0, ((x - ax) * vx + (y - ay) * vy) / (vx * vx + vy * vy)))
    if math.hypot(x - (ax + vx * t), y - (ay + vy * t)) <= 0.048 * s:
        color = INK
    return color


def render(size):
    pixels = bytearray(size * size * 4)
    total = SUPERSAMPLE * SUPERSAMPLE
    step = 1.0 / SUPERSAMPLE
    for y in range(size):
        for x in range(size):
            r = g = b = 0
            hits = 0
            for sy in range(SUPERSAMPLE):
                for sx in range(SUPERSAMPLE):
                    c = sample(x + (sx + 0.5) * step, y + (sy + 0.5) * step, size)
                    if c:
                        r += c[0]
                        g += c[1]
                        b += c[2]
                        hits += 1
            i = (y * size + x) * 4
            if hits:
                pixels[i:i + 4] = bytes((round(r / hits), round(g / hits), round(b / hits), round(255 * hits / total)))
    return pixels


def png(size, pixels):
    rows = b"".join(b"\x00" + bytes(pixels[y * size * 4:(y + 1) * size * 4]) for y in range(size))

    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xffffffff)

    return (b"\x89PNG\r\n\x1a\n"
            + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(rows, 9))
            + chunk(b"IEND", b""))


def ico(images):
    header = struct.pack("<HHH", 0, 1, len(images))
    entries = b""
    payload = b""
    offset = 6 + 16 * len(images)
    for size, blob in images:
        side = size if size < 256 else 0
        entries += struct.pack("<BBBBHHII", side, side, 0, 0, 1, 32, len(blob), offset)
        payload += blob
        offset += len(blob)
    return header + entries + payload


def main():
    images = [(size, png(size, render(size))) for size in SIZES]
    target = Path(__file__).resolve().parents[1] / "src" / "Needle" / "Needle.ico"
    target.write_bytes(ico(images))
    print(f"wrote {target.name}: {', '.join(str(size) for size in SIZES)} px, {target.stat().st_size} bytes")


if __name__ == "__main__":
    main()
