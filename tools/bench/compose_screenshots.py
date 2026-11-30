#!/usr/bin/env python3
"""Workshop cover from two REAL in-game screenshots (no generated data).

Usage: python3 -I compose_screenshots.py BASELINE.png OPTIMIZED.png OUT.jpg [subtitle]
The two screenshots (F7 full status window, profile=baseline vs default) are scaled to fit
and stacked; only a title bar and the two labels are added. Nothing inside the screenshots is
drawn, edited or re-rendered.
"""
import sys

from PIL import Image, ImageDraw, ImageFont

FONT = "/usr/share/fonts/truetype/wqy/wqy-zenhei.ttc"
SIZE, HEADER, LABEL, PAD = 1254, 120, 46, 14
BG, TEXT, TEXT2, BASE, OPT = (8, 26, 44), (242, 246, 250), (159, 179, 200), (231, 102, 36), (51, 140, 237)

base_path, opt_path, out = sys.argv[1], sys.argv[2], sys.argv[3]
subtitle = sys.argv[4] if len(sys.argv) > 4 else "实机截图 · 同一场景 · F7 状态窗口"
font = lambda size: ImageFont.truetype(FONT, size)

cover = Image.new("RGB", (SIZE, SIZE), BG)
draw = ImageDraw.Draw(cover)
draw.text((PAD * 2, 22), "深渊不卡 Rebound Guard", font=font(48), fill=TEXT)
draw.text((PAD * 2, 80), subtitle, font=font(24), fill=TEXT2)

slot_h = (SIZE - HEADER - 2 * (LABEL + PAD)) // 2
y = HEADER
for path, label, colour in ((base_path, "原版（profile=baseline，全部优化关闭）", BASE), (opt_path, "深渊不卡（默认开启）", OPT)):
    draw.rectangle([PAD * 2, y + 12, PAD * 2 + 22, y + 34], fill=colour)
    draw.text((PAD * 2 + 34, y + 8), label, font=font(26), fill=TEXT)
    y += LABEL
    shot = Image.open(path).convert("RGB")
    scale = min((SIZE - 2 * PAD) / shot.width, slot_h / shot.height)
    shot = shot.resize((int(shot.width * scale), int(shot.height * scale)), Image.LANCZOS)
    cover.paste(shot, ((SIZE - shot.width) // 2, y))
    draw.rectangle([(SIZE - shot.width) // 2 - 2, y - 2, (SIZE + shot.width) // 2 + 1, y + shot.height + 1], outline=colour, width=2)
    y += slot_h + PAD
cover.save(out, quality=92)
print("wrote", out)
