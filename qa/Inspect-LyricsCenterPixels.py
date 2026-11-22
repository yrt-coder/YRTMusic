"""Measure the visible highlight in native Windows captures of the lyrics view."""
from __future__ import annotations

import argparse
import json
from pathlib import Path
import struct
import subprocess


def pixel_geometry(ffmpeg: Path, capture: Path) -> dict:
    with capture.open("rb") as source:
        header = source.read(24)
    if header[:8] != b"\x89PNG\r\n\x1a\n" or header[12:16] != b"IHDR":
        raise ValueError(f"Expected a native PNG capture: {capture.name}")
    width, height = struct.unpack(">II", header[16:24])
    result = subprocess.run(
        [str(ffmpeg), "-hide_banner", "-nostdin", "-loglevel", "error",
         "-i", str(capture), "-frames:v", "1", "-f", "rawvideo", "-pix_fmt", "rgb24", "pipe:1"],
        check=True, capture_output=True, timeout=20,
    )
    if len(result.stdout) != width * height * 3:
        raise ValueError(f"Unexpected screenshot pixel extent: {capture.name}")
    left, right = round(width * .55), round(width * .89)
    top, bottom = round(height * .19), round(height * .81)
    red_bounds = [right, bottom, left, top]
    red_pixels = 0
    for y in range(top, bottom):
        for x in range(left, right):
            offset = (y * width + x) * 3
            r, g, b = result.stdout[offset:offset + 3]
            if r >= 170 and g <= 145 and r - g >= 76 and r - b >= 65:
                red_pixels += 1
                red_bounds[0] = min(red_bounds[0], x)
                red_bounds[1] = min(red_bounds[1], y)
                red_bounds[2] = max(red_bounds[2], x)
                red_bounds[3] = max(red_bounds[3], y)
    if red_pixels < 30:
        raise ValueError(f"Visible red lyric text not detected: {capture.name}")
    return {
        "name": capture.name, "image_size": [width, height], "red_pixels": red_pixels,
        "highlight_pixel_bounds": red_bounds,
        "highlight_center_y": round((red_bounds[1] + red_bounds[3]) / 2, 1),
    }


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ffmpeg", type=Path, required=True)
    parser.add_argument("captures", nargs="+", type=Path)
    args = parser.parse_args()
    print(json.dumps([pixel_geometry(args.ffmpeg, path) for path in args.captures],
                     ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()

