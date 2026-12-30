#!/usr/bin/env python3
"""Rasterize the source SVG and write (or verify) the portable Windows ICO."""

import argparse
import io
from pathlib import Path
import struct
import subprocess

from PIL import Image

ROOT = Path(__file__).resolve().parent
SIZES = (16, 20, 24, 32, 40, 48, 64, 96, 128, 256)


def render(size):
    # Supersample the vector independently for each Windows shell scale.
    png = subprocess.check_output([
        "inkscape", str(ROOT / "SessionRecovery.svg"), "--export-type=png",
        "--export-filename=-", f"--export-width={size * 4}",
        f"--export-height={size * 4}",
    ])
    with Image.open(io.BytesIO(png)) as image:
        return image.convert("RGBA").resize((size, size), Image.Resampling.BOX)


def dib(image):
    size = image.width
    bottom_up = image.transpose(Image.Transpose.FLIP_TOP_BOTTOM)
    xor = bottom_up.tobytes("raw", "BGRA")
    mask_stride = (size + 31) // 32 * 4
    mask = bytearray(size * mask_stride)
    for i, alpha in enumerate(bottom_up.getchannel("A").tobytes()):
        if alpha == 0:
            y, x = divmod(i, size)
            mask[y * mask_stride + x // 8] |= 0x80 >> (x % 8)
    hdr = struct.pack("<IiiHHIIiiII", 40, size, size * 2, 1, 32, 0, len(xor), 0, 0, 0, 0)
    return hdr + xor + mask


def encode(frames):
    offset = 6 + 16 * len(frames)
    directory, data = [], []
    for size, image in frames.items():
        if size == 256:
            png = io.BytesIO()
            image.save(png, format="PNG", optimize=True)
            payload = png.getvalue()
        else:
            payload = dib(image)
        directory.append(struct.pack(
            "<BBBBHHII", size & 255, size & 255, 0, 0, 1, 32, len(payload), offset,
        ))
        data.append(payload)
        offset += len(payload)
    return struct.pack("<HHH", 0, 1, len(frames)) + b"".join(directory + data)


def verify(content, frames):
    assert struct.unpack_from("<HHH", content) == (0, 1, len(SIZES))
    end = 6 + 16 * len(SIZES)
    for i, size in enumerate(SIZES):
        w, h, c, reserved, planes, depth, length, offset = struct.unpack_from(
            "<BBBBHHII", content, 6 + 16 * i,
        )
        assert (w or 256, h or 256, c, reserved, planes, depth) == (size, size, 0, 0, 1, 32)
        assert offset == end and length > 0
        end += length
        if size == 256:
            assert content[offset:offset + 8] == b"\x89PNG\r\n\x1a\n"
        else:
            assert length == 40 + size * size * 4 + ((size + 31) // 32 * 4) * size
            assert struct.unpack_from("<IiiHH", content, offset) == (40, size, size * 2, 1, 32)
    assert end == len(content)
    with Image.open(io.BytesIO(content)) as image:
        assert image.ico.sizes() == {(size, size) for size in SIZES}
        for size, frame in frames.items():
            actual = image.ico.getimage((size, size)).convert("RGBA")
            assert actual.tobytes() == frame.tobytes(), size
            assert actual.getpixel((0, 0))[3] == 0, size
            assert actual.getchannel("A").getextrema() == (0, 255), size


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--check", action="store_true", help="verify committed output without rewriting")
    args = cli.parse_args()
    frames = {size: render(size) for size in SIZES}
    output = ROOT / "SessionRecovery.ico"
    generated = encode(frames)
    verify(generated, frames)
    if args.check:
        if output.read_bytes() != generated:
            raise SystemExit("SessionRecovery.ico differs from this renderer's SVG output.")
    else:
        output.write_bytes(generated)
    print("Verified 32-bit ICO frames at", ", ".join(map(str, SIZES)))


if __name__ == "__main__":
    main()
