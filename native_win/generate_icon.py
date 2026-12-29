"""Generate a multi-size Windows Defender-style shield icon for MdeDeviceOffboarder.exe."""

from __future__ import annotations

from pathlib import Path
from PIL import Image, ImageDraw


def render_shield_icon(size: int) -> Image.Image:
    scale = 4
    hi = size * scale
    img = Image.new("RGBA", (hi, hi), (0, 0, 0, 0))
    draw = ImageDraw.Draw(img)

    # Outer shield silhouette
    pad = int(hi * 0.08)
    w = hi - 2 * pad
    h = hi - 2 * pad
    cx = hi // 2
    shield_pts = [
        (cx, pad),
        (pad + w, pad + int(h * 0.16)),
        (pad + int(w * 0.94), pad + int(h * 0.56)),
        (cx, pad + h),
        (pad + int(w * 0.06), pad + int(h * 0.56)),
        (pad, pad + int(h * 0.16)),
    ]
    draw.polygon(shield_pts, fill=(0, 103, 184, 255), outline=(15, 23, 42, 255))

    # Inner lighter shield highlight on left half
    inner_left = [
        (cx, pad + int(h * 0.08)),
        (cx, pad + int(h * 0.90)),
        (pad + int(w * 0.13), pad + int(h * 0.53)),
        (pad + int(w * 0.08), pad + int(h * 0.20)),
    ]
    draw.polygon(inner_left, fill=(24, 134, 218, 255))

    # Crisp white checkmark / offboard check inside shield
    stroke = max(2, int(hi * 0.10))
    p1 = (pad + int(w * 0.28), pad + int(h * 0.50))
    p2 = (pad + int(w * 0.45), pad + int(h * 0.67))
    p3 = (pad + int(w * 0.74), pad + int(h * 0.34))
    draw.line([p1, p2, p3], fill=(255, 255, 255, 255), width=stroke, joint="curve")

    return img.resize((size, size), Image.Resampling.LANCZOS)


def main() -> None:
    root_dir = Path(__file__).resolve().parents[1]
    out_ico = root_dir / "mde_offboarder.ico"
    sizes = [256, 48, 32, 16]
    base = render_shield_icon(256)
    base.save(out_ico, format="ICO", sizes=[(s, s) for s in sizes])
    print("Generated icon:", out_ico)


if __name__ == "__main__":
    main()
