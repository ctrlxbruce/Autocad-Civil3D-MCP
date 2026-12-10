"""C# skill templates: the built-in ones in ../skills and the user's own saved ones (*.skill.md). No Civil 3D needed.

The user's skills live in %APPDATA%\\Civil3DMcp\\skills (CIVIL3D_USER_SKILLS_DIR to change), category "my", so an
update of the repo never touches them. Saved code still goes through the plugin's code check when it runs.
"""
from __future__ import annotations

import json
import os
import re
from pathlib import Path

SKILLS_DIR = Path(os.environ.get("CIVIL3D_SKILLS_DIR", Path(__file__).resolve().parent.parent / "skills"))


def user_dir() -> Path:
    if os.environ.get("CIVIL3D_USER_SKILLS_DIR"):
        return Path(os.environ["CIVIL3D_USER_SKILLS_DIR"])
    base = os.environ.get("APPDATA") or str(Path.home() / "AppData" / "Roaming")
    return Path(base) / "Civil3DMcp" / "skills"


_project_dir: Path | None = None        # the active project's skills folder (<project>/.civil3d-mcp/skills), set by the server


def set_project_dir(p: Path | None) -> None:
    global _project_dir
    _project_dir = p


def _parse(f: Path, user: bool, category: str = "my") -> dict:
    text = f.read_text(encoding="utf-8")
    meta = {}
    m = re.match(r"---\n(.*?)\n---\n", text, re.S)
    if m:
        for line in m.group(1).splitlines():
            if ":" in line:
                k, v = line.split(":", 1)
                meta[k.strip()] = v.strip()
    return {
        "name": meta.get("name", f.stem.replace(".skill", "")),
        "category": category if user else meta.get("category", f.parent.name),
        "description": meta.get("description", ""),
        "tags": meta.get("tags", "").strip("[]"),
        "mode": meta.get("mode", "execute"),
        "path": f,
        "user": user,
    }


def _load() -> list[dict]:
    out = [_parse(f, False) for f in sorted(SKILLS_DIR.rglob("*.skill.md"))]
    ud = user_dir()
    if ud.is_dir():
        out += [_parse(f, True) for f in sorted(ud.glob("*.skill.md"))]
    if _project_dir and _project_dir.is_dir():
        out += [_parse(f, True, "project") for f in sorted(_project_dir.glob("*.skill.md"))]
    return out


def _public(s: dict) -> dict:
    return {k: s[k] for k in ("name", "category", "description", "mode")}


def list_skills(category: str | None = None) -> list[dict]:
    return [_public(s) for s in _load() if not category or s["category"] == category]


def search(query: str) -> list[dict]:
    words = [w.lower() for w in re.findall(r"\w+", query)]
    scored = []
    for s in _load():
        hay = f"{s['name']} {s['category']} {s['description']} {s['tags']}".lower()
        score = sum(hay.count(w) for w in words)
        if score:
            scored.append((score, s))
    scored.sort(key=lambda x: -x[0])
    return [_public(s) for _, s in scored[:10]]


def read(name: str) -> str:
    name = name.replace(".skill.md", "")
    for s in _load():
        if name in (s["name"], f"{s['category']}/{s['name']}"):
            return s["path"].read_text(encoding="utf-8")
    raise KeyError(f"No skill '{name}'. Use skills_list or skills_search.")


_NAME = re.compile(r"[a-z0-9_]{2,40}")


def save(name: str, description: str, code: str, example_inputs: dict | None = None, mode: str = "execute",
         tags: list | None = None, overwrite: bool = False, scope: str = "my", project_dir: Path | None = None) -> dict:
    name = (name or "").strip().lower()
    if not _NAME.fullmatch(name):
        raise ValueError("name must be 2-40 lowercase letters, digits or underscores, e.g. 'label_manholes'.")
    if mode not in ("execute", "query"):
        raise ValueError("mode must be 'execute' or 'query'.")
    if not (code or "").strip():
        raise ValueError("code is empty.")
    existing = {s["name"]: s for s in _load()}
    if name in existing and not existing[name]["user"]:
        raise ValueError(f"'{name}' is a built-in skill; pick another name.")
    if scope not in ("my", "project"):
        raise ValueError("scope must be 'my' (all your projects) or 'project' (this project only).")
    if scope == "project":
        folder = project_dir or _project_dir
        if folder is None:
            raise ValueError("The drawing isn't saved, so there is no project folder for a project skill: save the "
                             "drawing first, or use scope 'my'.")
    else:
        folder = user_dir()
    target = folder / f"{name}.skill.md"
    if target.exists() and not overwrite:
        raise ValueError(f"You already saved a skill called '{name}'. Pass overwrite: true to replace it.")
    cat = "project" if scope == "project" else "my"
    desc = " ".join((description or "").split())[:300]
    tag_text = ",".join(re.sub(r"[^\w-]", "", str(t)) for t in (tags or []) if str(t).strip())
    tool = "code_execute" if mode == "execute" else "code_query"
    body = (f"---\nname: {name}\ncategory: {cat}\ndescription: {desc}\ntags: [{tag_text}]\nmode: {mode}\n---\n\n"
            f"# {name.replace('_', ' ').title()}\n\n{desc}\n\nRun with `{tool}`. Values come in through `inputs`.\n\n"
            f"Example inputs:\n\n```json\n{json.dumps(example_inputs or {}, indent=2)}\n```\n\n"
            f"```csharp\n{code.strip()}\n```\n")
    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_text(body, encoding="utf-8", newline="\n")
    return {"saved": name, "category": cat, "file": str(target), "run_with": tool}


def delete(name: str) -> dict:
    name = (name or "").strip().lower()
    for s in _load():
        if s["name"] == name:
            if not s["user"]:
                raise ValueError(f"'{name}' is a built-in skill and can't be deleted.")
            s["path"].unlink()
            return {"deleted": name}
    raise KeyError(f"You have no saved skill called '{name}'.")


def call(tool: str, args: dict) -> object:
    if tool == "skills.list":
        return list_skills(args.get("category"))
    if tool == "skills.search":
        return search(args["query"])
    if tool == "skills.read":
        return read(args["name"])
    if tool == "skills.save":
        return save(args.get("name"), args.get("description"), args.get("code"), args.get("example_inputs"),
                    args.get("mode", "execute"), args.get("tags"), bool(args.get("overwrite")), args.get("scope", "my"),
                    args.get("_project_skills_dir"))
    if tool == "skills.delete":
        return delete(args.get("name"))
    raise KeyError(tool)
