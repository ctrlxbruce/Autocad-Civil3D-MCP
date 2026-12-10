"""Sends one request to the Civil 3D plugin and waits for the reply.

The plugin listens on 127.0.0.1:8765 (change with env var CIVIL3D_MCP_PORT).
Protocol: one JSON object per line, both directions. Every request carries the token that the plugin
writes to %LOCALAPPDATA%\\Civil3DMcp\\token-<port> each time it starts; only this Windows user can read it.
Every request also carries a random request_id. The plugin never runs the same id twice, and after a timeout
this module asks it what became of the request instead of guessing (system.request_status).
"""
from __future__ import annotations

import itertools
import json
import os
import socket
import uuid
from pathlib import Path

HOST = os.environ.get("CIVIL3D_MCP_HOST", "127.0.0.1")
# A fixed port (CIVIL3D_MCP_PORT) talks to that Civil 3D only. Without it every running Civil 3D is found from the
# token files its plugin writes (ports 8765-8774, one per Civil 3D) and one is chosen (see choose_port).
PORT: int | None = int(os.environ["CIVIL3D_MCP_PORT"]) if os.environ.get("CIVIL3D_MCP_PORT") else None
BASE_PORT, PORT_COUNT = 8765, 10
TIMEOUT = float(os.environ.get("CIVIL3D_MCP_TIMEOUT", "300"))

_ids = itertools.count(1)
_chosen: int | None = None          # the Civil 3D this server talks to, once known


class Civil3DError(RuntimeError):
    def __init__(self, message: str, doc: dict | None = None):
        super().__init__(message)
        self.doc = doc          # the drawing that was active when the plugin answered, if it said


def _token_dir() -> Path:
    base = os.environ.get("LOCALAPPDATA") or str(Path.home() / "AppData" / "Local")
    return Path(base) / "Civil3DMcp"


def token_file(port: int | None = None) -> Path:
    if os.environ.get("CIVIL3D_MCP_TOKEN_FILE"):
        return Path(os.environ["CIVIL3D_MCP_TOKEN_FILE"])
    return _token_dir() / f"token-{port or PORT or _chosen or BASE_PORT}"


def read_token(port: int | None = None) -> str:
    """Read on every call: Civil 3D makes a new token each time the plugin starts."""
    try:
        return token_file(port).read_text(encoding="ascii").strip()
    except OSError:
        return ""


def current_port() -> int:
    return PORT or _chosen or BASE_PORT


def instances() -> list[dict]:
    """Every Civil 3D whose plugin answers: port, process, version and active drawing."""
    ports = [PORT] if PORT else [p for p in range(BASE_PORT, BASE_PORT + PORT_COUNT) if token_file(p).exists()]
    found = []
    for p in ports:
        try:
            r = _send({"id": next(_ids), "token": read_token(p), "tool": "system.ping", "args": {}}, 3, p)
        except (OSError, ValueError, Civil3DError):
            continue
        if r.get("ok"):
            res, doc = r.get("result") or {}, r.get("doc") or {}
            found.append({"port": p, "pid": res.get("pid"), "version": res.get("version"),
                          "drawing": doc.get("name"), "drawing_id": doc.get("id")})
    return found


def use_instance(port: int) -> dict:
    """Talk to the Civil 3D on this port from now on."""
    global _chosen
    match = [i for i in instances() if i["port"] == int(port)]
    if not match:
        raise Civil3DError(f"No Civil 3D answers on port {port}. system_instances lists the running ones.")
    _chosen = int(port)
    return match[0]


def choose_port(prefer_doc_id: str | None = None) -> int:
    """The port to use: fixed, already chosen, the only running Civil 3D, or the one showing the drawing Claude is
    working on. With several and no way to tell, ask the user instead of guessing."""
    global _chosen
    if PORT:
        return PORT
    if _chosen:
        return _chosen
    found = instances()
    if not found:
        raise ConnectionRefusedError()
    if len(found) == 1:
        _chosen = found[0]["port"]
        return _chosen
    match = [i for i in found if prefer_doc_id and i["drawing_id"] == prefer_doc_id]
    if len(match) == 1:
        _chosen = match[0]["port"]
        return _chosen
    listing = "; ".join(f"port {i['port']}: {i['drawing']}" for i in found)
    raise Civil3DError(f"Several Civil 3D are open ({listing}). Ask the user which one to work in, then call "
                       f"system_use_instance with its port. Nothing was run.")


def _send(req: dict, timeout: float, port: int | None = None) -> dict:
    with socket.create_connection((HOST, port or current_port()), timeout=timeout) as s:
        s.sendall((json.dumps(req) + "\n").encode("utf-8"))
        buf = b""
        while not buf.endswith(b"\n"):
            chunk = s.recv(1 << 20)
            if not chunk:
                break
            buf += chunk
    if not buf:
        raise Civil3DError("Empty reply from Civil 3D.")
    return json.loads(buf.decode("utf-8"))


def _after_timeout(request_id: str, port: int) -> dict:
    """The reply was lost or late: ask the plugin what happened to the request, so a change is never repeated."""
    try:
        st = _send({"id": next(_ids), "token": read_token(port), "tool": "system.request_status",
                    "args": {"request_id": request_id}}, 10, port).get("result") or {}
    except (OSError, ValueError, Civil3DError):
        st = {}
    if st.get("status") == "done" and isinstance(st.get("reply"), dict):
        return st["reply"]                                     # it finished after all: use its real reply
    if st.get("status") == "running":
        raise Civil3DError("Civil 3D is still working on this request (it is taking long). Don't send it again; "
                           "check the drawing in a while.")
    if st.get("status") == "unknown":
        raise Civil3DError("Civil 3D did not answer in time and has no record of this request, so it never ran. "
                           "It is safe to try again once Civil 3D responds.")
    raise Civil3DError("Civil 3D did not answer in time and its state is unknown. Don't repeat a change before "
                       "checking the drawing.")


def call(tool: str, args: dict | None = None) -> object:
    return call_with_doc(tool, args)[0]


def call_with_doc(tool: str, args: dict | None = None, expect_doc: dict | None = None,
                  dry_run: bool = False, prefer_doc_id: str | None = None) -> tuple[object, dict | None]:
    """Result plus the active drawing ({"id", "name"}). With expect_doc, the plugin refuses to run the tool when
    another drawing is active (drawing lock). With dry_run, it previews the tool and rolls everything back.
    prefer_doc_id picks the right Civil 3D when several are running."""
    global _chosen
    request_id = uuid.uuid4().hex
    try:
        port = choose_port(prefer_doc_id or (expect_doc or {}).get("id"))
        req = {"id": next(_ids), "token": read_token(port), "tool": tool, "args": args or {}, "request_id": request_id}
        if expect_doc:
            req["expect_doc"] = expect_doc
        if dry_run:
            req["dry_run"] = True
        reply = _send(req, TIMEOUT, port)
    except ConnectionRefusedError as e:
        _chosen = None                                     # that Civil 3D closed: look again next time
        raise Civil3DError(
            "Civil 3D is not reachable. Open Civil 3D, open a drawing, and load the plugin "
            "(NETLOAD Civil3DMcp.dll, or install the autoloader bundle). Type MCPSTATUS in Civil 3D to check."
        ) from e
    except (socket.timeout, ConnectionResetError):
        reply = _after_timeout(request_id, port)
    doc = reply.get("doc") if isinstance(reply.get("doc"), dict) else None
    if not reply.get("ok"):
        raise Civil3DError(reply.get("error", "Unknown error"), doc)
    if isinstance(reply.get("changes"), dict):
        doc = {**(doc or {}), "changes": reply["changes"]}   # what the drawing shows changed (verify after write)
    return reply.get("result"), doc
