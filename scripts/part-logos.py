#!/usr/bin/env python3
"""Draws the parts' logos for notifications: src/Foyer.Host/assets/icons/part-<id>.png, from the shell's own icons, and badge.png, the
one-colour mark Android puts in its status bar. A phone takes only a picture file there. Needs cairosvg. Run it after changing a part's
icon or colour, or adding a part."""
import pathlib, re
import cairosvg

root = pathlib.Path(__file__).resolve().parent.parent
icons = root / "src/Foyer.Host/assets/icons"
sprite = (root / "src/Foyer.Host/Components/IconSprite.razor").read_text()
# The light theme's colour of each: a notification doesn't follow the theme.
colours = {"mise": "#ffd34e", "prospera": "#9fdcb9", "feeding": "#ffb9a0", "potager": "#9ccc4f", "tablinum": "#a9d5f5"}
for part, colour in colours.items():
    drawing = re.search(rf'id="i-{part}"[^>]*>(.*?)</symbol>', sprite)[1]
    cairosvg.svg2png(write_to=str(icons / f"part-{part}.png"), output_width=192, output_height=192, bytestring=f'''
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 38 38"><rect width="38" height="38" fill="{colour}"/>
<g transform="translate(8 8) scale(.91667)" fill="none" stroke="#13211b" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">{drawing}</g></svg>'''.encode())
cairosvg.svg2png(write_to=str(icons / "badge.png"), output_width=96, output_height=96, bytestring=b'''
<svg xmlns="http://www.w3.org/2000/svg" viewBox="86 82 340 340"><path fill-rule="evenodd" d="M148 390V214a108 108 0 0 1 216 0v176zM245 276a13 13 0 1 0-26 0a13 13 0 1 0 26 0z" fill="#fff"/><path d="M108 404h296" stroke="#fff" stroke-width="24" stroke-linecap="round"/></svg>''')
