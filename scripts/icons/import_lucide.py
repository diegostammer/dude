#!/usr/bin/env python3
"""Imports the Lucide line icons DUDE uses into src/Dude.App/Controls/IconData.cs.

Lucide (https://lucide.dev) is ISC-licensed (some icons MIT, from Feather); the licence is kept in
third_party/lucide/LICENSE. Every SVG element is converted to SVG path data that Avalonia can parse.
    python3 -I scripts/icons/import_lucide.py
"""
import re
import sys
import urllib.request
import xml.etree.ElementTree as ET
from pathlib import Path

VERSION = "1.86.0"
ROOT = Path(__file__).resolve().parents[2]
NAMES = [
    "database", "panel-left", "panel-right", "panel-bottom", "bell", "bell-dot", "scroll-text", "list-checks",
    "search", "settings", "info", "presentation", "x", "plus", "folder-open", "folder", "file", "file-code", "minus",
    "ellipsis-vertical", "ellipsis", "pin", "chevron-down", "chevron-right", "maximize-2", "minimize-2", "terminal",
    "keyboard", "palette", "clock-arrow-up", "sun", "moon", "globe", "shield", "network", "rocket", "hand",
    "lock", "wrench", "stethoscope", "app-window", "columns-2", "rows-2", "copy", "refresh-cw", "layers",
    "table", "languages", "zoom-in", "zoom-out", "book-open", "sparkles", "eye", "panels-top-left", "square-terminal",
    "house", "monitor", "circle-question-mark", "external-link",
    # database UI (M2)
    "circle-x", "loader", "list-ordered", "square-function", "shapes", "puzzle", "user", "folder-tree", "key-round",
    "columns-3", "link", "zap", "play", "square", "undo-2", "check", "plug", "unplug", "pencil", "trash", "save",
    "funnel", "arrow-up-down", "download", "upload", "chevrons-left", "chevrons-right", "chevron-left", "list-tree",
    "hash", "redo-2", "rotate-ccw", "funnel-x",
    # folder and connection appearance
    "folder-plus", "folder-input", "briefcase", "building", "cloud", "server", "flask-conical", "bug", "star",
    "heart", "users", "box", "leaf", "flame", "code", "chart-column", "shopping-cart", "graduation-cap", "warehouse",
    "factory", "landmark", "hard-drive", "container", "cpu", "tag", "flag", "archive", "circle", "shield-check",
    "test-tube", "construction", "gauge", "brain", "wallet", "truck", "mail", "smartphone", "gamepad-2", "school",
    "camera", "map-pin", "coffee", "anchor", "sprout", "ban",
    # explorer objects, data source actions and monitoring
    "arrow-down-a-z", "send", "inbox", "arrow-right-left", "text-search", "package", "clock", "user-check",
    "activity", "layout-dashboard", "file-text", "clipboard-paste", "eraser", "star-off", "octagon-x",
    "circle-stop", "diff", "folder-cog", "lock-keyhole",
    # data editor
    "arrow-left", "arrow-right",
    "sliders-horizontal", "list-collapse", "pin-off", "locate", "eye-off", "text-cursor-input", "message-square-text",
    "heart-pulse", "file-search", "list", "key", "users-round", "brush-cleaning", "scissors", "shield-user",
    # query console
    "file-clock", "binoculars", "timer", "copy-plus",
    # sql editor (M4)
    "list-indent-increase", "list-indent-decrease", "message-square-plus", "message-square-x", "bookmark",
]


def num(v: str) -> float:
    return float(v)


NUMBER = r"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?"
LEADING_RELATIVE_MOVE = re.compile(rf"^\s*m\s*({NUMBER})\s*,?\s*({NUMBER})\s*,?\s*")


def absolute_start(d: str) -> str:
    """Makes a path's leading relative move absolute, so paths can be joined into one.

    A path that starts with "m" is measured from (0, 0); joined after another path it would be measured
    from that path's end instead. Coordinate pairs after it are relative line-tos, hence the "l".
    """
    match = LEADING_RELATIVE_MOVE.match(d)
    if not match:
        return d
    rest = d[match.end():]
    return f"M{match.group(1)} {match.group(2)}" + (f" l{rest}" if re.match(NUMBER, rest) else f" {rest}" if rest else "")


def to_path(el: ET.Element) -> str:
    tag = el.tag.split("}")[-1]
    a = el.attrib
    if tag == "path":
        return absolute_start(a["d"])
    if tag == "circle":
        cx, cy, r = num(a["cx"]), num(a["cy"]), num(a["r"])
        return f"M{cx - r},{cy} a{r},{r} 0 1,0 {2 * r},0 a{r},{r} 0 1,0 {-2 * r},0 Z"
    if tag == "ellipse":
        cx, cy, rx, ry = num(a["cx"]), num(a["cy"]), num(a["rx"]), num(a["ry"])
        return f"M{cx - rx},{cy} a{rx},{ry} 0 1,0 {2 * rx},0 a{rx},{ry} 0 1,0 {-2 * rx},0 Z"
    if tag == "line":
        return f"M{a['x1']},{a['y1']} L{a['x2']},{a['y2']}"
    if tag in ("polyline", "polygon"):
        pts = re.split(r"[\s,]+", a["points"].strip())
        pairs = [f"{pts[i]},{pts[i + 1]}" for i in range(0, len(pts), 2)]
        return "M" + " L".join(pairs) + (" Z" if tag == "polygon" else "")
    if tag == "rect":
        x, y, w, h = num(a.get("x", "0")), num(a.get("y", "0")), num(a["width"]), num(a["height"])
        rx = num(a.get("rx", a.get("ry", "0")))
        ry = num(a.get("ry", a.get("rx", "0")))
        if rx == 0:
            return f"M{x},{y} h{w} v{h} h{-w} Z"
        return (f"M{x + rx},{y} h{w - 2 * rx} a{rx},{ry} 0 0 1 {rx},{ry} v{h - 2 * ry} a{rx},{ry} 0 0 1 {-rx},{ry} "
                f"h{-(w - 2 * rx)} a{rx},{ry} 0 0 1 {-rx},{-ry} v{-(h - 2 * ry)} a{rx},{ry} 0 0 1 {rx},{-ry} Z")
    raise ValueError(f"unsupported element {tag}")


def main() -> None:
    entries = []
    for name in NAMES:
        url = f"https://raw.githubusercontent.com/lucide-icons/lucide/{VERSION}/icons/{name}.svg"
        svg = urllib.request.urlopen(url, timeout=30).read().decode()
        root = ET.fromstring(svg)
        data = " ".join(to_path(el) for el in root)
        if not re.fullmatch(r"[0-9A-Za-z.,\s\-]+", data):
            sys.exit(f"unexpected characters in {name}")
        key = "".join(p.capitalize() for p in name.split("-"))
        entries.append(f'        ["{key}"] = "{data}",')
    licence = urllib.request.urlopen(f"https://raw.githubusercontent.com/lucide-icons/lucide/{VERSION}/LICENSE", timeout=30).read().decode()
    (ROOT / "third_party" / "lucide" / "LICENSE").write_text(licence)
    out = ROOT / "src" / "Dude.App" / "Controls" / "IconData.cs"
    out.write_text(
        "// <auto-generated> by scripts/icons/import_lucide.py from Lucide " + VERSION + ". Do not edit by hand.\n"
        "// Lucide icons: ISC License, Copyright (c) Lucide Icons and Contributors; icons derived from Feather:\n"
        "// MIT License, Copyright (c) 2013-present Cole Bemis. Full text: third_party/lucide/LICENSE.\n"
        "// </auto-generated>\n"
        "namespace Dude.App.Controls;\n\n"
        "/// <summary>Line icons on a 24×24 grid, drawn with a 2px round stroke (see <see cref=\"Icon\"/>).</summary>\n"
        "public static class IconData\n{\n"
        "    public static readonly IReadOnlyDictionary<string, string> Paths = new Dictionary<string, string>(StringComparer.Ordinal)\n    {\n"
        + "\n".join(entries) + "\n    };\n}\n")
    print(f"{len(entries)} icons written to {out.relative_to(ROOT)}")


if __name__ == "__main__":
    main()
