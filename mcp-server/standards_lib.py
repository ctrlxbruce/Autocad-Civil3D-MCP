"""Project standards: a global set plus per-project overrides, each as rules.md (text Claude reads) and standards.json
(values the tools check and use). Global: %APPDATA%\\Civil3DMcp\\standards (CIVIL3D_STANDARDS_DIR to change). Project: a
.civil3d-mcp folder in the project, found by walking up from the drawing's folder. The project overrides the global.
Nothing here needs Civil 3D.
"""
from __future__ import annotations

import copy
import json
import os
import shutil
from pathlib import Path

PROJECT_DIR_NAME = ".civil3d-mcp"
MAX_NOTE_CHARS = 6000


def global_dir() -> Path:
    if os.environ.get("CIVIL3D_STANDARDS_DIR"):
        return Path(os.environ["CIVIL3D_STANDARDS_DIR"])
    base = os.environ.get("APPDATA") or str(Path.home() / "AppData" / "Roaming")
    return Path(base) / "Civil3DMcp" / "standards"


def find_project_dir(dwg_path: str | None) -> Path | None:
    """The nearest .civil3d-mcp folder at or above the drawing's folder."""
    if not dwg_path:
        return None
    p = Path(dwg_path).resolve().parent
    for d in [p, *p.parents]:
        if (d / PROJECT_DIR_NAME).is_dir():
            return d / PROJECT_DIR_NAME
    return None


def merge(base, over):
    """over wins. Objects merge key by key; lists of objects with a "name" merge by name (an entry in over replaces the
    base entry of that name and the rest stay); other lists and values are replaced."""
    if isinstance(base, dict) and isinstance(over, dict):
        out = {k: copy.deepcopy(v) for k, v in base.items()}
        for k, v in over.items():
            out[k] = merge(out[k], v) if k in out else copy.deepcopy(v)
        return out
    if (isinstance(base, list) and isinstance(over, list) and all(isinstance(x, dict) and "name" in x for x in base + over)
            and base + over):
        out = [copy.deepcopy(x) for x in base]
        index = {str(x["name"]).lower(): i for i, x in enumerate(out)}
        for x in over:
            i = index.get(str(x["name"]).lower())
            if i is None:
                out.append(copy.deepcopy(x))
            else:
                keep = out[i]["name"]                 # same name in another case: keep the first spelling
                out[i] = merge(out[i], x)
                out[i]["name"] = keep
        return out
    return copy.deepcopy(over)


def _read_json(p: Path) -> dict:
    try:
        data = json.loads(p.read_text(encoding="utf-8"))
        return data if isinstance(data, dict) else {}
    except (OSError, ValueError):
        return {}


def _read_text(p: Path) -> str:
    try:
        return p.read_text(encoding="utf-8").strip()
    except OSError:
        return ""


def load(dwg_path: str | None = None, project_folder: str | None = None) -> dict:
    """Both levels and the merged result."""
    g = global_dir()
    proj = Path(project_folder) / PROJECT_DIR_NAME if project_folder else find_project_dir(dwg_path)
    glob = {"rules_md": _read_text(g / "rules.md"), "standards": _read_json(g / "standards.json"), "folder": str(g)}
    prj = ({"rules_md": _read_text(proj / "rules.md"), "standards": _read_json(proj / "standards.json"), "folder": str(proj)}
           if proj and proj.is_dir() else None)
    merged = merge(glob["standards"], prj["standards"]) if prj else copy.deepcopy(glob["standards"])
    parts = []
    if glob["rules_md"]:
        parts.append("## Global rules\n\n" + glob["rules_md"])
    if prj and prj["rules_md"]:
        parts.append("## Project rules (these override the global rules)\n\n" + prj["rules_md"])
    return {"global": glob, "project": prj, "standards": merged, "rules_md": "\n\n".join(parts),
            "has_any": bool(parts or merged)}


def _write(p: Path, text: str) -> None:
    p.parent.mkdir(parents=True, exist_ok=True)
    if p.exists():
        shutil.copy2(p, p.with_suffix(p.suffix + ".bak"))
    p.write_text(text, encoding="utf-8", newline="\n")


def save(scope: str, rules_md: str | None = None, standards: dict | None = None, dwg_path: str | None = None,
         project_folder: str | None = None, replace: bool = False) -> dict:
    """Write rules.md and/or standards.json at the global or project level. standards are merged into what is there
    (by name) unless replace is true. The old file is kept as .bak."""
    if scope not in ("global", "project"):
        raise ValueError("scope must be 'global' or 'project'.")
    if rules_md is None and standards is None:
        raise ValueError("Give rules_md and/or standards to save.")
    if scope == "global":
        folder = global_dir()
    else:
        found = find_project_dir(dwg_path)
        if project_folder:
            root = Path(project_folder)
            if not root.is_absolute():
                raise ValueError("project_folder must be a full path.")
            folder = root / PROJECT_DIR_NAME
        elif found:
            folder = found
        elif dwg_path:
            folder = Path(dwg_path).resolve().parent / PROJECT_DIR_NAME
        else:
            raise ValueError("The drawing isn't saved, so there is no project folder: pass project_folder (a full path).")
    saved = []
    if rules_md is not None:
        _write(folder / "rules.md", rules_md.strip() + "\n")
        saved.append("rules.md")
    if standards is not None:
        if not isinstance(standards, dict):
            raise ValueError("standards must be an object.")
        cur = {} if replace else _read_json(folder / "standards.json")
        _write(folder / "standards.json", json.dumps(merge(cur, standards), indent=2, ensure_ascii=False))
        saved.append("standards.json")
    return {"scope": scope, "folder": str(folder), "saved": saved,
            "note": "Previous versions are kept as .bak. Standards apply from the next call." if True else ""}


def apply_defaults(standards: dict, tool: str, args: dict, params: dict) -> tuple[dict, dict]:
    """Fill arguments the caller left out from standards["defaults"]. Matches the tool name, then its group ("dim.*"), then
    "*". Only parameters the tool has, only when missing. Returns (args, what was filled)."""
    table = standards.get("defaults") if isinstance(standards, dict) else None
    if not isinstance(table, dict) or not table:
        return args, {}
    group = tool.split(".", 1)[0] + ".*"
    filled: dict = {}
    out = dict(args)
    for key in ("*", group, tool):                       # most specific last, so it wins
        block = table.get(key)
        if isinstance(block, dict):
            for p, v in block.items():
                if p in params and (p not in args or args[p] is None):
                    filled[p] = v
    for p, v in filled.items():
        out[p] = v
    return out, filled


def draft_defaults(usage: dict) -> dict:
    """The most used styles of an approved drawing as per-tool defaults (for the user to edit)."""
    def top(key):
        rows = usage.get(key) or []
        return rows[0]["name"] if rows else None
    d: dict = {}
    if top("text_styles_used"):
        d["annotation.text"] = {"style": top("text_styles_used")}
        d["annotation.mtext"] = {"style": top("text_styles_used")}
    if top("dim_styles_used"):
        d["dim.*"] = {"style": top("dim_styles_used")}
    if top("mleader_styles_used"):
        d["annotation.mleader"] = {"style": top("mleader_styles_used")}
    return d


def session_note(state: dict) -> str | None:
    """What to append to doc_info so Claude follows the standards from the start."""
    if not state["has_any"]:
        return None
    srcs = [s["folder"] for s in (state["global"] if state["global"]["rules_md"] or state["global"]["standards"] else None,
                                  state["project"]) if s]
    rules = state["rules_md"]
    if len(rules) > MAX_NOTE_CHARS:
        rules = rules[:MAX_NOTE_CHARS] + "\n...(cut; standards_get returns it all)"
    sections = [k for k, v in state["standards"].items() if v]
    text = ("Project standards are loaded (" + "; ".join(srcs) + "). Follow them for everything you draw or change "
            "(fonts, text, layers, dimensions, leaders, layouts); standards_check compares the drawing with them. "
            f"Defined: {', '.join(sections) or 'rules text only'}.")
    if rules:
        text += "\n\n" + rules
    return text


def draft_rules_md(standards: dict, source: str = "") -> str:
    """A first rules.md from what learn_from_dwg found, for the user to edit before saving."""
    out = ["# Drawing standards", "", f"_Drafted from {source}. Edit it: anything you delete is not a rule._" if source else
           "_Draft. Edit it._", ""]
    texts = standards.get("text_styles") or []
    if texts:
        out += ["## Text", ""]
        out += [f"- Style **{t['name']}**: font {t.get('font') or '?'}, height {t.get('height')}, width factor {t.get('width_factor')}"
                for t in texts[:20]]
        out.append("")
    dims = standards.get("dim_styles") or []
    if dims:
        out += ["## Dimensions", ""]
        out += [f"- Style **{d['name']}**: text {d.get('dimtxt')} in {d.get('text_style')}, arrow {d.get('arrow')} "
                f"size {d.get('dimasz')}, scale {d.get('dimscale')}, {d.get('dimdec')} decimals" for d in dims[:20]]
        out.append("")
    mls = standards.get("mleader_styles") or []
    if mls:
        out += ["## Leaders", ""]
        out += [f"- Style **{m['name']}**: {m.get('content', 'text')}, text {m.get('text_style')} {m.get('text_height')}, "
                f"arrow {m.get('arrow')} size {m.get('arrow_size')}, landing {m.get('landing')}" for m in mls[:20]]
        out.append("")
    layers = standards.get("layers") or []
    if layers:
        out += ["## Layers", "", "| Layer | Colour | Linetype | Lineweight | Plot |", "|---|---|---|---|---|"]
        out += [f"| {l['name']} | {l.get('color')} | {l.get('linetype')} | {l.get('lineweight')} | {'yes' if l.get('plot') else 'no'} |"
                for l in layers[:80]]
        out.append("")
    lays = standards.get("layouts") or []
    if lays:
        out += ["## Layouts", ""]
        out += [f"- **{l['name']}**: paper {l.get('paper')}, plot style {l.get('plot_style_table') or '-'}, viewport scales "
                f"{l.get('viewport_scales', '-')}, title block {', '.join(l.get('blocks', [])[:3]) or '-'}" for l in lays[:10]]
        out.append("")
    defaults = standards.get("defaults") or {}
    if defaults:
        out += ["## Defaults the tools fill in", ""]
        out += [f"- `{tool}`: " + ", ".join(f"{k} = {v}" for k, v in vals.items()) for tool, vals in defaults.items()]
        out.append("")
    out += ["## Always", "", "- (Write your own rules here: how leaders are drawn, symbology, naming, what to never do.)", ""]
    return "\n".join(out)
