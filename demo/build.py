#!/usr/bin/env python3
"""Builds the static demo in docs/ from the real dashboard."""
import pathlib
import shutil

root = pathlib.Path(__file__).resolve().parent.parent
source, target = root / "api" / "wwwroot", root / "docs"
target.mkdir(exist_ok=True)

page = (source / "index.html").read_text()
script = '<script src="lib/signalr.min.js"></script>'
assert script in page and "<header>" in page
page = page.replace(script, '<script src="demo.js"></script>')
page = page.replace('  <script src="config.js"></script>\n', "")
page = page.replace("<header>", '<p class="banner">Demo with simulated data. '
                    "No real virtual machines are created. Reload to reset.</p>\n  <header>")
# The key field is unused here; without "required" the form can submit itself.
page = page.replace('autocomplete="off" required', 'autocomplete="off"')
(target / "index.html").write_text(page)

for name in ("app.js", "style.css"):
    shutil.copy(source / name, target / name)
shutil.copy(root / "demo" / "demo.js", target / "demo.js")
print("demo written to", target)
