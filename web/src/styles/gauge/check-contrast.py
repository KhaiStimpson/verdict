"""Check every text and boundary pairing that DESIGN.md allows, in both themes.

Run `python check-contrast.py` after editing tokens.json. It exits non-zero if a pairing
falls below WCAG 2.2 AA: 4.5:1 for text, 3:1 for control boundaries and indicators.

A "{role}" value is resolved to the role it refers to. A translucent fill (eight-digit hex)
is composited over each surface it can sit on before it is measured.
"""
import json
import sys
from pathlib import Path

TEXT = 4.5
NON_TEXT = 3.0

# Roles that carry text, and the surfaces they may sit on.
PANES = ["bg-0", "bg-1", "bg-2"]
ALL = PANES + ["bg-3", "bg-4"]
text_rules = {
    "fg-0": ALL + ["sel"],
    "fg-1": ALL + ["sel"],
    "fg-2": ALL + ["sel"],
    "fg-3": PANES,
    "accent": PANES + ["bg-3"],
    "crit": PANES + ["bg-3"],
    "warn": PANES + ["bg-3"],
    "ok": PANES,
    "info": PANES + ["bg-3"],
    "code": ALL,
    "val-str": PANES,
    "val-num": PANES,
    "sel-fg": ["sel"],
    "sel-warn": ["sel"],
    "sel-crit": ["sel"],
    "tm-fg": [f"tm-{n}" for n in range(1, 10)],
}
# Pairs of the form (foreground, background).
text_pairs = [
    ("accent-ink", "accent"),
    ("accent-ink", "accent-hover"),
    ("crit-ink", "crit"),
    ("crit-ink", "crit-hover"),
    ("diff-hunk-fg", "diff-hunk"),
]

# Code views sit on bg-0, or on bg-1 in a reading pane.
CODE_SURFACES = ["bg-0", "bg-1"]

# Boundaries a control or state relies on, against the surfaces it sits on.
non_text_rules = {
    "line-ctl": PANES,
    "accent": ALL,  # focus ring and primary button fill
    "accent-hover": ALL,  # primary button fill on hover
    "crit": ALL,  # danger button fill
    "crit-hover": ALL,  # danger button fill on hover
    "sel-edge": PANES,
    "find-occurrence-mark": CODE_SURFACES,  # a mark in the overview ruler beside code
}

# Line and range fills in code views sit on a code surface, so every code foreground is checked
# on each fill composited over both surfaces.
CODE_FILLS = [
    "diff-add", "diff-add-gutter", "diff-add-word",
    "diff-del", "diff-del-gutter", "diff-del-word",
    "diff-change-word",
    "diff-focus", "find-match", "find-current", "find-occurrence",
]
# Text that appears inside code: body text, gutter labels and every syntax role.
CODE_TEXT = ["fg-0", "fg-1", "fg-2"]
# Each diff sign sits in its own gutter and on its own line. A changed line has no line fill,
# so its sign sits on the code surface itself.
signs = {
    "diff-add-sign": ["diff-add", "diff-add-gutter"],
    "diff-del-sign": ["diff-del", "diff-del-gutter"],
    "diff-change-sign": [],
}
# Edges that mark the current match or the focused line, against the fill they outline.
code_edges = {
    "find-current-edge": ["find-current"],
    "diff-focus-edge": ["diff-focus"],
}


def resolve(theme, role):
    value = theme[role]
    while value.startswith("{"):
        value = theme[value[1:-1]]
    return value


def channels(hex_colour):
    value = hex_colour.lstrip("#")
    alpha = int(value[6:8], 16) / 255 if len(value) == 8 else 1.0
    return [int(value[i : i + 2], 16) for i in (0, 2, 4)], alpha


def over(top, bottom):
    """Composite a possibly translucent colour over an opaque one."""
    (rgb, alpha), (base, _) = channels(top), channels(bottom)
    return "#" + "".join(f"{round(alpha * a + (1 - alpha) * b):02x}" for a, b in zip(rgb, base))


def luminance(hex_colour):
    rgb, _ = channels(hex_colour)
    linear = [(c / 255) / 12.92 if c / 255 <= 0.04045 else ((c / 255 + 0.055) / 1.055) ** 2.4 for c in rgb]
    return 0.2126 * linear[0] + 0.7152 * linear[1] + 0.0722 * linear[2]


def ratio(a, b):
    la, lb = luminance(a), luminance(b)
    return (max(la, lb) + 0.05) / (min(la, lb) + 0.05)


def pairs(theme):
    """Yield (label, foreground, background, minimum) with resolved, opaque colours."""
    def plain(fg, bg, minimum):
        return f"{fg} on {bg}", resolve(theme, fg), resolve(theme, bg), minimum

    for fg, surfaces in text_rules.items():
        yield from (plain(fg, bg, TEXT) for bg in surfaces)
    yield from (plain(fg, bg, TEXT) for fg, bg in text_pairs)
    for fg, surfaces in non_text_rules.items():
        yield from (plain(fg, bg, NON_TEXT) for bg in surfaces)

    code_text = CODE_TEXT + [role for role in theme if role.startswith("syn-")]
    for surface in CODE_SURFACES:
        base = resolve(theme, surface)
        layers = [(surface, base)] + [(f"{fill} over {surface}", over(resolve(theme, fill), base)) for fill in CODE_FILLS]
        for label, background in layers:
            for fg in code_text:
                yield f"{fg} on {label}", resolve(theme, fg), background, TEXT
        for sign, fills in signs.items():
            yield f"{sign} on {surface}", resolve(theme, sign), base, TEXT
            for fill in fills:
                yield f"{sign} on {fill} over {surface}", resolve(theme, sign), over(resolve(theme, fill), base), TEXT
        for edge, fills in code_edges.items():
            yield f"{edge} on {surface}", resolve(theme, edge), base, NON_TEXT
            for fill in fills:
                yield f"{edge} on {fill} over {surface}", resolve(theme, edge), over(resolve(theme, fill), base), NON_TEXT


tokens = json.loads((Path(__file__).resolve().parent / "tokens.json").read_text(encoding="utf-8"))
failures = checked = 0
for name, theme in tokens["themes"].items():
    for label, fg, bg, minimum in pairs(theme):
        checked += 1
        value = ratio(fg, bg)
        if value < minimum:
            failures += 1
            print(f"{name}: {label} is {value:.2f}:1, needs {minimum}:1")
if failures:
    sys.exit(1)
print(f"All {checked} allowed pairings meet WCAG 2.2 AA in both themes.")
