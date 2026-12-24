"""
compare_views.py - Stitch reference drawing photo(s) next to exported SolidWorks views into one comparison image.

Why: AI agents (and beginners) often think "model looks fine" until they see it side-by-side with the original drawing.
This produces a single side-by-side comparison JPG in the DRAFT folder for the user to judge.

Usage:
  python compare_views.py --reference "path/to/drawing.jpg" --views "view1.png" "view2.png" ... --labels "主视图" "俯视图" ... --out "draft/compare.jpg"
"""
import argparse
import os
from PIL import Image, ImageDraw, ImageFont


def load_font(size=28):
    for cand in [
        r"C:\Windows\Fonts\msyh.ttc",
        r"C:\Windows\Fonts\simhei.ttf",
        r"C:\Windows\Fonts\simsun.ttc",
    ]:
        if os.path.exists(cand):
            try:
                return ImageFont.truetype(cand, size)
            except Exception:
                pass
    return ImageFont.load_default()


def fit_into(im, w, h, bg=(255, 255, 255)):
    im = im.convert("RGB")
    ratio = min(w / im.width, h / im.height)
    nw, nh = max(1, int(im.width * ratio)), max(1, int(im.height * ratio))
    resized = im.resize((nw, nh), Image.LANCZOS)
    canvas = Image.new("RGB", (w, h), bg)
    canvas.paste(resized, ((w - nw) // 2, (h - nh) // 2))
    return canvas


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--reference", required=True, help="Original drawing image path (first panel)")
    ap.add_argument("--views", nargs="+", required=True, help="Exported model view PNG paths")
    ap.add_argument("--labels", nargs="*", default=[], help="Labels for model views")
    ap.add_argument("--out", required=True, help="Output comparison JPG path (put in draft folder)")
    ap.add_argument("--panel-h", type=int, default=900)
    args = ap.parse_args()

    all_paths = [args.reference] + list(args.views)
    all_labels = ["原图（题目）"] + (list(args.labels) if args.labels else [f"模型视图{i+1}" for i in range(len(args.views))])
    if len(all_labels) < len(all_paths):
        all_labels += [f"面板{i+1}" for i in range(len(all_labels), len(all_paths))]

    panel_w = 850
    font = load_font(28)
    total_w = panel_w * len(all_paths) + 20 * (len(all_paths) + 1)
    total_h = args.panel_h + 90
    out_im = Image.new("RGB", (total_w, total_h), (245, 246, 250))
    draw = ImageDraw.Draw(out_im)

    for idx, (p, lbl) in enumerate(zip(all_paths, all_labels)):
        x0 = 20 + idx * (panel_w + 20)
        if not os.path.exists(p):
            raise SystemExit(f"找不到图片文件：{p}")
        im = Image.open(p)
        panel = fit_into(im, panel_w, args.panel_h)
        out_im.paste(panel, (x0, 70))
        draw.text((x0 + 16, 20), lbl, fill=(30, 30, 30), font=font)

    os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
    out_im.save(args.out, quality=92)
    print("对比图已生成：" + args.out)


if __name__ == "__main__":
    main()
