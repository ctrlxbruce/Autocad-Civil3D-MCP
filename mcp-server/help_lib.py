"""Search Autodesk's offline help for Civil 3D installed on this PC, so Claude can answer "how do I..." with the
matching Autodesk topic. Nothing is sent anywhere: the help pages are read from disk and indexed once into
%LOCALAPPDATA%\\Civil3DMcp\\help-index.json (rebuilt when the help folder changes).

The help is found under Program Files\\Autodesk (folders whose name mentions Civil 3D and Help), or set
CIVIL3D_HELP_DIR to the folder that holds the help's .htm / .html files.
"""
from __future__ import annotations

import html
import json
import os
import re
from pathlib import Path

_index: dict | None = None
MAX_TEXT = 20000            # characters kept per topic in the index
NOT_INSTALLED = ("The Autodesk offline help for Civil 3D isn't installed on this PC (or CIVIL3D_HELP_DIR doesn't point "
                 "to it). Install it from Autodesk's offline help page for your Civil 3D version, or answer from what "
                 "you know and say that it isn't from the Autodesk help.")


def help_dirs() -> list[Path]:
    if os.environ.get("CIVIL3D_HELP_DIR"):
        p = Path(os.environ["CIVIL3D_HELP_DIR"])
        return [p] if p.is_dir() else []
    found = []
    for root in (os.environ.get("ProgramFiles", r"C:\Program Files"), os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")):
        base = Path(root) / "Autodesk"
        if not base.is_dir():
            continue
        for d in base.iterdir():
            n = d.name.lower()
            if d.is_dir() and "help" in n and ("civil" in n or "c3d" in n):
                found.append(d)
        help_root = base / "Help"
        if help_root.is_dir():
            found += [d for d in help_root.iterdir() if d.is_dir() and ("civil" in d.name.lower() or "c3d" in d.name.lower())]
    return found


def _clean(raw: str) -> tuple[str, str]:
    m = re.search(r"<title[^>]*>(.*?)</title>", raw, re.S | re.I)
    title = html.unescape(re.sub(r"\s+", " ", m.group(1))).strip() if m else ""
    body = re.sub(r"(?is)<(script|style|head)[^>]*>.*?</\1>", " ", raw)
    body = re.sub(r"(?i)<br\s*/?>|</p>|</li>|</h\d>|</tr>", "\n", body)
    body = re.sub(r"<[^>]+>", " ", body)
    text = html.unescape(body)
    text = re.sub(r"[ \t\r\f\v]+", " ", text)
    text = re.sub(r"\n\s*\n+", "\n", text).strip()
    return title, text


def _cache_file() -> Path:
    base = os.environ.get("LOCALAPPDATA") or str(Path.home() / "AppData" / "Local")
    return Path(base) / "Civil3DMcp" / "help-index.json"


def _stamp(dirs: list[Path]) -> str:
    return "|".join(f"{d}:{int(d.stat().st_mtime)}" for d in dirs)


def index() -> dict:
    """{"stamp", "topics": [{"id", "title", "text"}]} built from the help folders (cached)."""
    global _index
    dirs = help_dirs()
    if not dirs:
        return {"stamp": "", "topics": []}
    stamp = _stamp(dirs)
    if _index and _index.get("stamp") == stamp:
        return _index
    cache = _cache_file()
    try:
        data = json.loads(cache.read_text(encoding="utf-8"))
        if data.get("stamp") == stamp:
            _index = data
            return data
    except (OSError, ValueError):
        pass
    topics = []
    for d in dirs:
        for f in d.rglob("*"):
            if f.suffix.lower() not in (".htm", ".html") or not f.is_file():
                continue
            try:
                title, text = _clean(f.read_text(encoding="utf-8", errors="replace"))
            except OSError:
                continue
            if len(text) < 40:
                continue
            topics.append({"id": str(f), "title": title or f.stem, "text": text[:MAX_TEXT]})
    _index = {"stamp": stamp, "topics": topics}
    try:
        cache.parent.mkdir(parents=True, exist_ok=True)
        cache.write_text(json.dumps(_index), encoding="utf-8")
    except OSError:
        pass
    return _index


def _words(q: str) -> list[str]:
    stop = {"how", "do", "i", "to", "the", "a", "an", "in", "of", "civil", "3d", "and", "or", "for", "with", "what", "is"}
    return [w for w in re.findall(r"[a-z0-9]+", q.lower()) if w not in stop and len(w) > 1]


def search(query: str, limit: int = 5) -> object:
    topics = index()["topics"]
    if not topics:
        return {"results": [], "note": NOT_INSTALLED}
    words = _words(query)
    if not words:
        raise ValueError("query needs some words, e.g. 'grading criteria' or 'data shortcut publish'.")
    scored = []
    for t in topics:
        title, text = t["title"].lower(), t["text"].lower()
        hits = [w for w in words if w in title or w in text]
        if not hits:
            continue
        score = sum(6 * title.count(w) + min(text.count(w), 10) for w in hits) * len(hits) / len(words)
        scored.append((score, t))
    scored.sort(key=lambda x: -x[0])
    out = []
    for _, t in scored[:max(1, min(limit, 15))]:
        low = t["text"].lower()
        pos = min((low.find(w) for w in words if w in low), default=0)
        start = max(0, pos - 120)
        out.append({"topic": t["id"], "title": t["title"],
                    "snippet": ("..." if start else "") + t["text"][start:start + 360].replace("\n", " ") + "..."})
    return {"results": out, "note": "From the Autodesk offline help on this PC. Read a topic with help_read."}


def read(topic: str) -> object:
    for t in index()["topics"]:
        if t["id"] == topic or Path(t["id"]).name == topic:
            return {"title": t["title"], "topic": t["id"], "text": t["text"][:12000],
                    "source": "Autodesk Civil 3D offline help (local file)"}
    if not help_dirs():
        return {"note": NOT_INSTALLED}
    raise KeyError(f"No help topic '{topic}'. Use help_search to find one.")
