"""Civil 3D MCP server.

Claude Desktop starts this program. It lists the tools to Claude and forwards every
call to the Civil 3D plugin over 127.0.0.1:8765 (see bridge.py).
"""
from __future__ import annotations

import asyncio
import json
import sys
import threading
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import anyio  # noqa: E402
import mcp.types as types  # noqa: E402
from mcp.server.lowlevel import Server  # noqa: E402
from mcp.server.stdio import stdio_server  # noqa: E402

import os  # noqa: E402

import bridge  # noqa: E402
import help_lib  # noqa: E402
import standards_lib  # noqa: E402
import pdf_lib  # noqa: E402
import pkt_lib  # noqa: E402
import skills_lib  # noqa: E402
from tools import LOCAL, META, MODES, READ_ONLY, ADDITIVE, all_tools, hints, meta  # noqa: E402

MODE = os.environ.get("CIVIL3D_MCP_MODE", "full").strip().lower()  # full | lean | code | search
if MODE not in MODES:
    print(f"civil3d-mcp: unknown CIVIL3D_MCP_MODE '{MODE}', using 'full'. Modes: {', '.join(MODES)}",
          file=sys.stderr)
    MODE = "full"
# Results longer than this are shortened (long lists cut to a prefix) so a big drawing can't flood the chat.
MAX_RESULT_CHARS = int(os.environ.get("CIVIL3D_MCP_MAX_RESULT_CHARS", "60000"))
# Drawing lock: tools that can change something only run on the drawing Claude last looked at (doc_info).
DRAWING_LOCK = os.environ.get("CIVIL3D_MCP_DRAWING_LOCK", "1").strip() != "0"
# Read-only connection: only tools that never change the drawing are listed or run.
READ_ONLY_MODE = os.environ.get("CIVIL3D_MCP_READ_ONLY", "0").strip() == "1"
# Confirm mode: the first call of a changing tool only previews it; the same call again (after the user agrees) runs it.
CONFIRM_MODE = os.environ.get("CIVIL3D_MCP_CONFIRM", "0").strip() == "1"
CONFIRM_FREE = {"doc.zoom_extents"}
CONFIRM_SECONDS = 600
SETS_LOCK = {"doc.info", "doc.summary"}


class DrawingLock:
    """Remembers the drawing Claude last looked at ({"id", "name"} from the plugin) for this chat."""

    def __init__(self):
        self.seen: dict | None = None
        self._guard = threading.Lock()

    def seen_id(self) -> str | None:
        with self._guard:
            return self.seen["id"] if self.seen else None

    def expect(self, tool: str) -> dict | None:
        """What to send as expect_doc: only for tools that can change something, once a drawing is known."""
        if not DRAWING_LOCK or tool in READ_ONLY:
            return None
        with self._guard:
            return dict(self.seen) if self.seen else None

    def update(self, tool: str, doc: dict | None, ok: bool) -> str | None:
        """Record the active drawing from a reply. Returns a note for Claude when it differs from the one seen."""
        if not doc or not doc.get("id"):
            return None
        with self._guard:
            seen = self.seen
            if seen is None or (ok and tool in SETS_LOCK):
                self.seen = {"id": doc["id"], "name": doc.get("name")}
                if seen is not None and seen["id"] != doc["id"]:
                    return (f"Note: this is a different drawing from '{seen.get('name')}' that you worked on "
                            f"before. Tools that change things now act on '{doc.get('name')}'.")
                return None
            if seen["id"] != doc["id"] and ok:
                return (f"Note: the active drawing is now '{doc.get('name')}', not '{seen.get('name')}' that you "
                        f"looked at before. Check with the user before changing anything"
                        + ("; changes are refused until you call doc_info." if DRAWING_LOCK else "."))
            return None


LOCK = DrawingLock()


PREVIEW = "doc.preview"


def plugin_call(tool: str, args: dict, dry_run: bool = False) -> tuple[object, str | None]:
    """Call the plugin (in a worker thread) with the drawing lock. Returns the result and an optional note.
    dry_run asks the plugin for a preview: it runs the tool, reports the changes and rolls them back."""
    if dry_run:
        # An older plugin ignores dry_run and would make the change for real, so ask first, every time (Civil 3D
        # may have been restarted with another plugin version since the last call).
        ping = bridge.call("system.ping")
        if "preview" not in (ping.get("features") or [] if isinstance(ping, dict) else []):
            raise bridge.Civil3DError(
                "The Civil 3D plugin is older than this MCP server and can't preview, so nothing was run. Close "
                "Civil 3D, run install.bat again, then restart Claude.")
    try:
        result, doc = bridge.call_with_doc(tool, args, LOCK.expect(tool), dry_run, prefer_doc_id=LOCK.seen_id())
    except bridge.Civil3DError as e:
        LOCK.update(tool, e.doc, ok=False)
        raise
    notes = [n for n in (describe_changes((doc or {}).get("changes")), LOCK.update(tool, doc, ok=True)) if n]
    return result, "\n\n".join(notes) or None


def wait_for_dynamo(started: dict, seconds: int = 60) -> dict:
    """After dynamo_run / dynamo_code: poll dynamo_result until the run is over (or the time is up) and attach it."""
    result = {}
    for _ in range(seconds):
        result, _note = plugin_call("dynamo.result", {"run_id": started["run_id"]})
        if isinstance(result, dict) and result.get("state") != "running":
            break
        time.sleep(1)
    return {**started, "result": result}


def _types(counts: dict) -> str:
    return ", ".join(f"{n} {t}" for t, n in counts.items())


def describe_changes(ch: dict | None) -> str | None:
    """One line on what the plugin measured in the drawing after a change was saved (verify after write)."""
    if not isinstance(ch, dict):
        return None                   # a read, a preview, a command-only tool, or an older plugin
    parts = [f"{label} {_types(ch[key])}" for key, label in (("added", "added"), ("changed", "changed"),
                                                             ("deleted", "deleted")) if ch.get(key)]
    if ch.get("new_handles"):
        parts[0] += f" (new handles {', '.join(ch['new_handles'])}{'...' if len(ch['new_handles']) >= 5 else ''})"
    if ch.get("settings"):
        parts.append("settings " + "; ".join(f"{k}: {v}" for k, v in ch["settings"].items()))
    text = "Checked in the drawing after saving: " + ("; ".join(parts) if parts else "nothing changed")
    if ch.get("problems"):
        text += ". WARNING: " + " ".join(ch["problems"]) + " Tell the user."
    elif not parts:
        text += ". If a change was expected, tell the user and check the inputs."
    return text


def _shrink(value, keep: int):
    if isinstance(value, list):
        items = [_shrink(v, keep) for v in value[:keep]]
        if len(value) > keep:
            items.append({"_summarized": f"{len(value) - keep} more items not shown"})
        return items
    if isinstance(value, dict):
        return {k: _shrink(v, keep) for k, v in value.items()}
    if isinstance(value, str) and len(value) > 2000:
        return value[:2000] + f"... ({len(value) - 2000} more characters)"
    return value


def fit_result(result, limit: int | None = None) -> str:
    """JSON text of a tool result, shortened to `limit` characters while keeping its shape."""
    limit = limit or MAX_RESULT_CHARS
    text = json.dumps(result, indent=1, ensure_ascii=False)
    if len(text) <= limit:
        return text
    original = len(text)
    for keep in (200, 100, 50, 20, 10, 5, 2, 1):
        text = json.dumps(_shrink(result, keep), indent=1, ensure_ascii=False)
        if len(text) <= limit:
            break
    if len(text) > limit:
        text = text[:limit] + "\n..."
    return (f"[Result shortened from {original} to {len(text)} characters. Ask for less (filters, limits, "
            f"or doc_summary) to see everything.]\n" + text)

INSTRUCTIONS = """You control Autodesk Civil 3D through these tools.
- When the user says "use Civil 3D" (or starts asking for drawing work), call system_ping, then doc_info,
  and give a 2-3 line summary of the open drawing. If ping fails, ask them to open Civil 3D and a drawing.
- On a large or unfamiliar drawing, call doc_summary before listing objects.
- "Civil 3D is busy" means a dialog box is open or the user is in a command (named in the message); nothing was
  run. Ask the user to close or finish it, then try once more.
- Errors start with "ERROR [kind]:". [permission] means the user said No in Civil 3D to edits of that drawing: don't
  retry, ask them (they can type MCPALLOW). The first change to each drawing makes Civil 3D ask the user once.
- Project standards: when doc_info says they are loaded, follow them (fonts, text, layers, leaders, layouts) and run
  standards_check after a big piece of work. To teach new ones, learn them from an approved drawing with
  standards_learn_from_dwg, show the user the draft, and save only what they approve with standards_save.
- AutoLISP: routines live in trusted folders (lisp_list / lisp_read / lisp_save / lisp_run); read one before running it,
  and check the drawing afterwards (no result comes back). automation_list shows LISP, Dynamo and ENCivil in one call.
  Dynamo works the same way (dynamo_list / dynamo_read / dynamo_save / dynamo_run, inputs by name; dynamo_code runs
  DesignScript once, wait: true returns what Dynamo printed). If the ENCivil
  plugin is installed, encivil_info lists its commands and encivil_run runs one.
- To see your result, doc_image returns a picture of the current view (after doc_zoom_extents to see everything).
- Before writing C#, check unfamiliar classes or methods with code_api_lookup (it shows which members are static).
  When a script worked and the user will need it again, offer skills_save.
- After a change, the reply ends with "Checked in the drawing after saving: ..." (measured in the drawing). Report
  from it; if it says nothing changed or has a WARNING, tell the user.
- To take back your own change, use doc_undo; if it refuses, the user changed the drawing since: ask them to
  press Ctrl+Z in Civil 3D.
- Before deleting or changing many objects (or running code_execute on existing objects), preview it with
  doc_preview (same tool name and args, nothing changes), tell the user the result and wait for a yes.
- "Drawing lock" (or a note that the drawing changed) means the user switched drawings: nothing was changed.
  Ask which drawing to work on before calling doc_info again; never switch on your own.
- Coordinates are drawing units; points are [x, y] or [x, y, z].
- Angles are DEGREES in dedicated tools, but RADIANS in props_set / props_call (raw API).
- Every create tool returns a handle. Civil objects can also be referred to by NAME.
- To change any property not covered by a tool: props_get (see names) then props_set.
- To use any API method: props_methods then props_call.
- Last resort: doc_run_command sends text to the command line.
- Styles live in collections: use styles_categories / styles_list / styles_get / styles_set / styles_display.
- For anything complex or not covered: skills_search → skills_read → adapt → code_query (read) / code_execute (write).
"""
SEARCH_INSTRUCTIONS = """- Only a few tools are listed. Find any other tool with tools_search (words or a group), then run it with
  tools_read (read-only tools) or tools_call (tools that add, change or delete). The tool names above
  (props_set, skills_search, code_query...) are reached the same way.
"""
if MODE == "search":
    INSTRUCTIONS += SEARCH_INSTRUCTIONS

TYPE_MAP = {
    "string": {"type": "string"},
    "number": {"type": "number"},
    "integer": {"type": "integer"},
    "boolean": {"type": "boolean"},
    "object": {"type": "object"},
    "object_or_json": {"type": ["object", "string"]},   # some clients send nested objects as JSON text
    "array": {"type": "array"},
    "point": {"type": "array", "items": {"type": "number"}, "minItems": 2, "maxItems": 3},
    "points": {"type": "array", "items": {"type": "array", "items": {"type": "number"}, "minItems": 2, "maxItems": 3}},
    "strings": {"type": "array", "items": {"type": "string"}},
    "numbers": {"type": "array", "items": {"type": "number"}},
}


def mcp_name(plugin_name: str) -> str:
    return plugin_name.replace(".", "_")


def input_schema(params: dict) -> dict:
    props, required = {}, []
    for p, spec in params.items():
        ptype, pdesc = spec[0], spec[1]
        schema = dict(TYPE_MAP[ptype])
        # 'size' can be a name or index; 'value' any scalar
        if p in ("size", "value"):
            schema = {"type": ["string", "number", "boolean"]}
        if pdesc:
            schema["description"] = pdesc
        props[p] = schema
        if len(spec) > 2 and spec[2]:
            required.append(p)
    schema = {"type": "object", "properties": props}
    if required:
        schema["required"] = required
    return schema


def build_tools() -> tuple[list[types.Tool], dict[str, str]]:
    tools, lookup = [], {}
    for name, (desc, params) in all_tools(MODE).items():
        if READ_ONLY_MODE and not hints(name).get("readOnlyHint"):
            continue
        n = mcp_name(name)
        lookup[n] = name
        tools.append(types.Tool(name=n, description=desc, inputSchema=input_schema(params),
                                annotations=types.ToolAnnotations(**hints(name))))
    return tools, lookup


TOOLS, LOOKUP = build_tools()
FULL = all_tools("full")      # every tool, reachable by name in search mode
server = Server("civil3d", instructions=INSTRUCTIONS)


def kind(name: str) -> str:
    return "read-only" if name in READ_ONLY else "adds objects" if name in ADDITIVE else "changes or deletes"


SHORT_TYPES = {"point": "[x,y] or [x,y,z]", "points": "list of [x,y(,z)]", "strings": "list of text",
               "numbers": "list of numbers", "string": "text", "object_or_json": "object"}


def short_params(params: dict) -> dict:
    """Parameters as one short line each, e.g. 'start': '[x,y] or [x,y,z], required: Start point'."""
    out = {}
    for p, spec in params.items():
        t = "text or number" if p in ("size", "value") else SHORT_TYPES.get(spec[0], spec[0])
        req = ", required" if len(spec) > 2 and spec[2] else ""
        out[p] = f"{t}{req}" + (f": {spec[1]}" if spec[1] else "")
    return out


def run_meta(tool: str, args: dict):
    """tools.search returns ("result", data); tools.read / tools.call return ("run", plugin tool, its args)."""
    if tool == "tools.search":
        limit = max(1, min(int(args.get("limit", 6)), 40))
        names, total = meta.search(FULL, args.get("query", ""), args.get("group", ""), limit)
        if not names:
            return "result", {"tools": [], "note": "Nothing matched. Try other words, or one of the groups: "
                                                   + meta.groups_text(FULL)}
        found = [{"name": mcp_name(n), "kind": kind(n), "description": FULL[n][0],
                  "parameters": short_params(FULL[n][1])} for n in names]
        out = {"tools": found, "run_with": "tools_read for read-only tools, tools_call for the others"}
        if total > len(names):
            out["more"] = f"{total - len(names)} more matched; raise limit or add words to narrow it down"
        return "result", out
    if tool == "tools.read":
        named = meta.resolve(FULL, str(args.get("name", "")))
        if named is not None and named not in READ_ONLY:
            raise ValueError(f"{mcp_name(named)} can change the drawing ({kind(named)}); run it with tools_call.")
    target, targs = prepare(args)
    return "run", target, targs


def prepare(args: dict) -> tuple[str, dict]:
    """Resolve {"name": tool, "args": {...}} (tools_read, tools_call, doc_preview) and check the parameters."""
    target = meta.resolve(FULL, str(args.get("name", "")))
    if target is None:
        close, _ = meta.search(FULL, str(args.get("name", "")).replace("_", " "), "", 5)
        raise ValueError(f"No tool named '{args.get('name')}'. Did you mean: "
                         f"{', '.join(mcp_name(n) for n in close) or 'nothing close; use tools_search'}?")
    targs = args.get("args") or {}
    if isinstance(targs, str):
        targs = json.loads(targs) if targs.strip() else {}
    if not isinstance(targs, dict):
        raise ValueError("args must be an object of parameter names and values.")
    targs = {k: v for k, v in targs.items() if v is not None}
    schema = input_schema(FULL[target][1])
    missing = [p for p in schema.get("required", []) if p not in targs]
    unknown = [p for p in targs if p not in schema["properties"]]
    if missing or unknown:
        problems = ([f"missing {', '.join(missing)}"] if missing else []) + \
                   ([f"unknown {', '.join(unknown)}"] if unknown else [])
        raise ValueError(f"{mcp_name(target)}: {'; '.join(problems)}. Parameters: "
                         f"{json.dumps(short_params(FULL[target][1]), ensure_ascii=False)}")
    return target, targs


def preview_target(args: dict) -> tuple[str, dict]:
    """The tool doc_preview should dry-run, after checking it can be previewed at all."""
    target, targs = prepare(args)
    if target in LOCAL or target in META or target == PREVIEW:
        raise ValueError(f"{mcp_name(target)} runs in the MCP server, not in Civil 3D; there is nothing to preview.")
    if target in READ_ONLY:
        raise ValueError(f"{mcp_name(target)} only reads the drawing; run it directly, no preview needed.")
    return target, targs


@server.list_tools()
async def list_tools() -> list[types.Tool]:
    return TOOLS


# What kind of failure an error is, so Claude can tell "try again later" from "fix the inputs" from "ask the user".
ERROR_KINDS = [
    ("Civil 3D is busy", "busy"), ("Drawing lock", "drawing_changed"), ("Editing not allowed", "permission"),
    ("Blocked for safety", "blocked"), ("Missing or wrong token", "auth"), ("not reachable", "not_running"),
    ("still working on this request", "still_running"), ("did not answer in time", "timeout"),
    ("Preview: the tool would fail", "would_fail"), ("can't be previewed", "not_previewable"),
    ("can't be undone safely", "undo_refused"), ("left to undo", "undo_refused"),
    ("older than this MCP server", "old_plugin"), ("read-only", "read_only"),
    ("ArgumentException", "invalid_input"), ("Nothing found", "invalid_input"), ("missing ", "invalid_input"),
    ("No tool named", "invalid_input"), ("unknown ", "invalid_input"),
]


class ToolFailure(Exception):
    """Raised for a failed call: the MCP SDK turns it into a result with isError set and this text."""


def failure(message: object) -> ToolFailure:
    text = str(message).strip()
    if isinstance(message, KeyError) and text.startswith(("'", '"')):
        text = text[1:-1]
    kind = next((k for marker, k in ERROR_KINDS if marker in text), "error")
    return ToolFailure(f"ERROR [{kind}]: {text}")


def local_call(tool: str, args: dict) -> object:
    """Tools the MCP server answers itself: skills, the offline Autodesk help, choosing a Civil 3D."""
    if tool == "help.search":
        return help_lib.search(args["query"], int(args.get("limit", 5)))
    if tool == "help.read":
        return help_lib.read(args["topic"])
    if tool == "standards.get":
        st = standards_lib.load(_active_dwg_path(), args.get("project_folder"))
        return {"rules_md": st["rules_md"], "standards": st["standards"],
                "global_folder": st["global"]["folder"], "project_folder": st["project"]["folder"] if st["project"] else None,
                "note": None if st["has_any"] else "No standards saved yet. Learn them from an approved drawing with "
                                                   "standards_learn_from_dwg, then save with standards_save."}
    if tool == "standards.save":
        return standards_lib.save(args["scope"], args.get("rules_md"), args.get("standards"), _active_dwg_path(),
                                  args.get("project_folder"), bool(args.get("replace")))
    if tool == "standards.learn_from_pdf":
        info = pdf_lib.inspect(args["path"], int(args.get("max_pages", 3)))
        info["draft_rules_md"] = pdf_lib.draft_rules_md(info)
        return info
    if tool == "pkt.inspect":
        return pkt_lib.inspect(args["path"])
    if tool == "system.instances":
        found = bridge.instances()
        return {"instances": found, "using": bridge.PORT or bridge._chosen,
                "note": None if len(found) < 2 else "Several Civil 3D are open: ask the user which one, then system_use_instance."}
    if tool == "system.use_instance":
        return {"using": bridge.use_instance(int(args["port"])),
                "note": "Call doc_info next: changes are refused until you have looked at this drawing."}
    if tool.startswith("skills."):
        proj = standards_lib.find_project_dir(_last_dwg_path)
        skills_lib.set_project_dir(proj / "skills" if proj else None)
        if tool == "skills.save" and args.get("scope") == "project":
            folder = proj or (Path(_last_dwg_path).resolve().parent / standards_lib.PROJECT_DIR_NAME if _last_dwg_path else None)
            args = {**args, "_project_skills_dir": folder / "skills" if folder else None}
    return skills_lib.call(tool, args)


_last_dwg_path: str | None = None


def _active_dwg_path() -> str | None:
    """Full path of the active drawing (None if it isn't saved or Civil 3D isn't reachable)."""
    global _last_dwg_path
    try:
        res, _ = bridge.call_with_doc("doc.info", {}, prefer_doc_id=LOCK.seen_id())
        _last_dwg_path = res.get("path") if isinstance(res, dict) else None
    except bridge.Civil3DError:
        pass
    return _last_dwg_path


_pending_confirm: dict[str, float] = {}


def confirm_first(tool: str, args: dict) -> str | None:
    """In confirm mode: the preview text to send back instead of running, or None when the call may run now."""
    import hashlib
    import time
    key = hashlib.sha1((tool + json.dumps(args, sort_keys=True, default=str)).encode()).hexdigest()
    now = time.time()
    for k in [k for k, t in _pending_confirm.items() if now - t > CONFIRM_SECONDS]:
        _pending_confirm.pop(k)
    if key in _pending_confirm:
        _pending_confirm.pop(key)
        return None
    _pending_confirm[key] = now
    try:
        preview, note = plugin_call(tool, args, dry_run=True)
        what = fit_result(preview) + (f"\n\n{note}" if note else "")
    except bridge.Civil3DError as e:
        if "can't be previewed" not in str(e):
            _pending_confirm.pop(key, None)
            raise
        what = f"(No preview: {e})"
    return (f"CONFIRM MODE: nothing was changed yet. What {mcp_name(tool)} would do:\n{what}\n\nShow this to the user. "
            f"If they agree, call {mcp_name(tool)} again with exactly the same arguments within "
            f"{CONFIRM_SECONDS // 60} minutes; that call makes the change.")


@server.call_tool()
async def call_tool(name: str, arguments: dict | None) -> list:
    global _last_dwg_path
    plugin_tool = LOOKUP.get(name)
    if plugin_tool is None:
        raise ValueError(f"Unknown tool {name}")
    args = {k: v for k, v in (arguments or {}).items() if v is not None}
    wait = bool(args.pop("wait", False)) and plugin_tool in ("dynamo.run", "dynamo.code")
    if plugin_tool in META:
        try:
            step = run_meta(plugin_tool, args)
        except (ValueError, TypeError) as e:
            raise failure(e)
        if step[0] == "result":
            return [types.TextContent(type="text", text=fit_result(step[1]))]
        plugin_tool, args = step[1], step[2]
    dry_run = False
    if plugin_tool == PREVIEW:
        try:
            plugin_tool, args = preview_target(args)
        except (ValueError, TypeError) as e:
            raise failure(e)
        dry_run = True
    if READ_ONLY_MODE and not dry_run and plugin_tool not in READ_ONLY:
        raise failure(f"This Claude connection is read-only (CIVIL3D_MCP_READ_ONLY=1): {mcp_name(plugin_tool)} would "
                      "change the drawing. Nothing was changed.")
    note = None
    filled_note = None
    try:
        if plugin_tool in LOCAL:
            result = await anyio.to_thread.run_sync(local_call, plugin_tool, args)
            if isinstance(result, str):
                return [types.TextContent(type="text", text=result)]
        else:
            if plugin_tool in ("standards.check", "standards.apply"):
                st = standards_lib.load(await anyio.to_thread.run_sync(_active_dwg_path))["standards"]
                if not st:
                    raise ValueError("No standards saved yet: learn them with standards_learn_from_dwg and save them "
                                     "with standards_save first.")
                args = {**args, "standards": st}
            if plugin_tool not in READ_ONLY and plugin_tool in FULL:
                st = standards_lib.load(_last_dwg_path)["standards"]
                args, filled = standards_lib.apply_defaults(st, plugin_tool, args, FULL[plugin_tool][1])
                if filled:
                    filled_note = "Filled in from the project standards: " + ", ".join(f"{k} = {v}" for k, v in filled.items())
            if CONFIRM_MODE and not dry_run and plugin_tool not in READ_ONLY and plugin_tool not in CONFIRM_FREE:
                ask = await anyio.to_thread.run_sync(confirm_first, plugin_tool, args)
                if ask is not None:
                    return [types.TextContent(type="text", text=ask)]
            result, note = await anyio.to_thread.run_sync(plugin_call, plugin_tool, args, dry_run)
            if wait and not dry_run and isinstance(result, dict) and result.get("run_id"):
                result = await anyio.to_thread.run_sync(wait_for_dynamo, result)
    except (bridge.Civil3DError, KeyError, ValueError) as e:
        raise failure(e)
    if filled_note:
        note = note + chr(10) * 2 + filled_note if note else filled_note
    if plugin_tool == "standards.learn_from_dwg" and isinstance(result, dict) and isinstance(result.get("standards"), dict):
        defaults = standards_lib.draft_defaults(result.get("usage") or {})
        if defaults:
            result["standards"]["defaults"] = defaults          # the most used styles become the tools' defaults
        result["draft_rules_md"] = standards_lib.draft_rules_md(result["standards"], result.get("source", ""))
    if plugin_tool == "doc.info" and isinstance(result, dict) and not dry_run:
        _last_dwg_path = result.get("path")
        standards_note = standards_lib.session_note(standards_lib.load(_last_dwg_path))
        if standards_note:
            note = note + chr(10) * 2 + standards_note if note else standards_note
    image = result.pop("png_base64", None) if isinstance(result, dict) else None
    text = fit_result(result)
    content = [types.TextContent(type="text", text=f"{text}\n\n{note}" if note else text)]
    if image:
        content.insert(0, types.ImageContent(type="image", data=image, mimeType="image/png"))
    return content


async def main() -> None:
    async with stdio_server() as (read, write):
        await server.run(read, write, server.create_initialization_options())


if __name__ == "__main__":
    asyncio.run(main())
