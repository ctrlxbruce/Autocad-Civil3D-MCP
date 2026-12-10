"""Learn what a PDF shows: page sizes, fonts (and whether they are embedded), text sizes, line weights, line colours,
and layer names when the PDF was exported with layers. No Civil 3D needed; the PDF is only read.

A PDF holds the drawn result, not the drawing's styles: no dimension or leader styles and, unless exported with layers,
no layer names. Sizes are measured in the page's own units after the scaling in the content (cm) and text matrices; a
scaled-down plot shows plot sizes, not drawing-unit sizes.
"""
from __future__ import annotations

import math
import re
from collections import Counter
from pathlib import Path

MAX_OPS = 400_000
PT_TO_MM = 25.4 / 72.0
_SHOW = {"Tj", "TJ", "'", '"'}
_STROKE = {"S", "s", "B", "B*", "b", "b*"}


def _name(obj) -> str:
    s = str(obj)
    s = s[1:] if s.startswith("/") else s
    return re.sub(r"^[A-Z]{6}\+", "", s)               # drop the subset prefix ABCDEF+


def _scale(a, b, c, d) -> float:
    det = abs(a * d - b * c)
    return math.sqrt(det) if det > 0 else 1.0


def _color(op: str, vals) -> str | None:
    try:
        v = [float(x) for x in vals]
    except (TypeError, ValueError):
        return None
    if op in ("RG", "rg") and len(v) == 3:
        return "#%02X%02X%02X" % tuple(round(max(0, min(1, x)) * 255) for x in v)
    if op in ("G", "g") and len(v) == 1:
        g = round(max(0, min(1, v[0])) * 255)
        return "#%02X%02X%02X" % (g, g, g)
    if op in ("K", "k") and len(v) == 4:
        c, m, y, k = v
        return "#%02X%02X%02X" % tuple(round(255 * (1 - min(1, x + k))) for x in (c, m, y))
    return None


def inspect(path: str, max_pages: int = 3) -> dict:
    p = Path(path)
    if not p.is_absolute() or p.suffix.lower() != ".pdf":
        raise ValueError("path must be the full path of a .pdf file.")
    if not p.is_file():
        raise ValueError(f"No file at {path}.")
    try:
        from pypdf import PdfReader
        from pypdf.generic import ContentStream
    except ImportError as e:  # pragma: no cover
        raise ValueError("The PDF reader (pypdf) isn't installed: run install.bat again.") from e
    try:
        reader = PdfReader(str(p), strict=False)
        n_pages = len(reader.pages)
    except Exception as e:
        raise ValueError(f"Couldn't read the PDF: {e}") from e

    pages, fonts, sizes, widths, strokes, fills = [], {}, Counter(), Counter(), Counter(), Counter()
    ops_seen = 0
    for pi, page in enumerate(reader.pages[:max(1, max_pages)]):
        box = page.mediabox
        unit = float(page.get("/UserUnit", 1) or 1)
        w_mm, h_mm = float(box.width) * PT_TO_MM * unit, float(box.height) * PT_TO_MM * unit
        pages.append({"page": pi + 1, "size_mm": [round(w_mm, 1), round(h_mm, 1)], "rotation": int(page.get("/Rotate", 0) or 0)})
        res = page.get("/Resources")
        res = res.get_object() if res is not None else {}
        fres = res.get("/Font")
        fres = fres.get_object() if fres is not None else {}
        keymap = {}
        for key, ref in fres.items():
            f = ref.get_object()
            base = _name(f.get("/BaseFont", key))
            desc = f.get("/FontDescriptor")
            if desc is None and "/DescendantFonts" in f:
                d0 = f["/DescendantFonts"].get_object()[0].get_object()
                desc = d0.get("/FontDescriptor")
            embedded = False
            if desc is not None:
                dd = desc.get_object()
                embedded = any(k in dd for k in ("/FontFile", "/FontFile2", "/FontFile3"))
            keymap[str(key)] = base
            fonts.setdefault(base, {"font": base, "type": str(f.get("/Subtype", "")).lstrip("/"), "embedded": embedded, "uses": 0})
        try:
            ops = ContentStream(page.get_contents(), reader).operations
        except Exception:
            continue
        ctm, stack = 1.0, []
        font_key, font_size, tm = None, 0.0, 1.0
        lw, stroke_c, fill_c = 1.0, None, None
        for operands, op in ops:
            ops_seen += 1
            if ops_seen > MAX_OPS:
                break
            op = op.decode() if isinstance(op, bytes) else str(op)
            if op == "q":
                stack.append((ctm, lw, stroke_c, fill_c))
            elif op == "Q" and stack:
                ctm, lw, stroke_c, fill_c = stack.pop()
            elif op == "cm" and len(operands) == 6:
                ctm *= _scale(*[float(x) for x in operands[:4]])
            elif op == "w" and operands:
                lw = float(operands[0])
            elif op in ("RG", "G", "K"):
                stroke_c = _color(op, operands)
            elif op in ("rg", "g", "k"):
                fill_c = _color(op, operands)
            elif op == "Tf" and len(operands) == 2:
                font_key, font_size = str(operands[0]), float(operands[1])
            elif op == "Tm" and len(operands) == 6:
                tm = _scale(*[float(x) for x in operands[:4]])
            elif op == "BT":
                tm = 1.0
            elif op in _SHOW and font_key:
                base = keymap.get(font_key, _name(font_key))
                fonts.setdefault(base, {"font": base, "type": "", "embedded": False, "uses": 0})["uses"] += 1
                pt = abs(font_size * tm * ctm)
                if pt > 0:
                    sizes[(base, round(pt * PT_TO_MM, 2))] += 1
                if fill_c:
                    fills[fill_c] += 1
            elif op in _STROKE:
                widths[round(abs(lw * ctm) * PT_TO_MM, 3)] += 1
                if stroke_c:
                    strokes[stroke_c] += 1

    layers = []
    try:
        ocp = reader.trailer["/Root"].get("/OCProperties")
        if ocp is not None:
            layers = sorted({str(o.get_object().get("/Name")) for o in ocp.get_object().get("/OCGs", [])})
    except Exception:
        pass
    font_list = sorted(fonts.values(), key=lambda f: -f["uses"])
    text_sizes = [{"font": f, "size_mm": s, "size_pt": round(s / PT_TO_MM, 1), "count": n}
                  for (f, s), n in sizes.most_common(25)]
    out = {
        "file": str(p), "pages_total": n_pages, "pages_read": pages, "fonts": font_list, "text_sizes": text_sizes,
        "line_widths_mm": [{"mm": w, "count": n} for w, n in widths.most_common(15)],
        "line_colors": [{"color": c, "count": n} for c, n in strokes.most_common(15)],
        "text_colors": [{"color": c, "count": n} for c, n in fills.most_common(6)],
        "layers": layers,
        "standards_draft": {"rules": {"allowed_fonts": [f["font"] for f in font_list if f["uses"] > 0]}},
        "note": ("Read from the PDF as drawn on the page: sizes are plot sizes (mm on paper) and text sizes are the font size, "
                 "not the cap height. "
                 + ("The PDF has layers (named above). " if layers else "The PDF has no layers, so layer names can't be learned. ")
                 + "Dimension and leader styles aren't in a PDF; learn those from the DWG."),
    }
    return out


def draft_rules_md(info: dict) -> str:
    out = ["# Drawing standards (from a PDF)", "", f"_Drafted from {info['file']}. Edit it before saving._", ""]
    pg = info["pages_read"]
    if pg:
        out += ["## Sheet", "", f"- Page size {pg[0]['size_mm'][0]} x {pg[0]['size_mm'][1]} mm", ""]
    if info["fonts"]:
        out += ["## Fonts", ""]
        out += [f"- {f['font']} ({'embedded' if f['embedded'] else 'not embedded'}), {f['uses']} text items" for f in info["fonts"][:12]]
        out.append("")
    if info["text_sizes"]:
        out += ["## Text sizes (mm on paper)", ""]
        out += [f"- {t['font']} {t['size_mm']} mm ({t['size_pt']} pt): {t['count']} items" for t in info["text_sizes"][:10]]
        out.append("")
    if info["line_widths_mm"]:
        out += ["## Line weights (mm)", ""]
        out += [f"- {w['mm']} mm: {w['count']} lines" for w in info["line_widths_mm"][:10]]
        out.append("")
    if info["line_colors"]:
        out += ["## Line colours", ""]
        out += [f"- {c['color']}: {c['count']} lines" for c in info["line_colors"][:10]]
        out.append("")
    if info["layers"]:
        out += ["## Layers in the PDF", ""] + [f"- {n}" for n in info["layers"][:60]] + [""]
    out += ["## Always", "", "- (Write your own rules here.)", ""]
    return "\n".join(out)
