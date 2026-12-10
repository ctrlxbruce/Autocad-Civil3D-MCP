"""Run:  python -m pytest tests   (or just: python tests/test_server.py)

1. Every MCP tool maps to a [Tool("...")] in the C# plugin (and vice versa).
2. End-to-end: start server.py over stdio, call a tool, and check it reaches a fake plugin.
"""
import json
import os
import re
import socket
import sys
import threading
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
sys.path.insert(0, str(ROOT))

from tools import ADDITIVE, LOCAL, READ_ONLY, all_tools, hints  # noqa: E402


def cs_tools() -> set:
    names = set()
    for f in (ROOT.parent / "civil3d-plugin").rglob("*.cs"):
        names |= set(re.findall(r'(?m)^\s*\[Tool\("([a-z0-9_.]+)"', f.read_text(encoding="utf-8")))
    return names | {"system.ping", "system.list_tools"}


def test_catalogue_matches_plugin():
    py = set(all_tools()) - LOCAL
    cs = cs_tools()
    assert py - cs == set(), f"in Python but not C#: {sorted(py - cs)}"
    assert cs - py == set(), f"in C# but not Python: {sorted(cs - py)}"


def test_read_only_matches_plugin():
    """The plugin aborts the transaction of ReadOnly tools (no empty undo step); Python labels them read-only."""
    cs = set()
    for f in (ROOT.parent / "civil3d-plugin").rglob("*.cs"):
        cs |= set(re.findall(r'\[Tool\("([a-z0-9_.]+)"[^\]]*ReadOnly = true', f.read_text(encoding="utf-8")))
    py = {n for n in READ_ONLY if n not in LOCAL and not n.startswith("system.")}
    assert cs == py, f"ReadOnly only in C#: {sorted(cs - py)}; only in Python: {sorted(py - cs)}"


def fake_plugin(port, seen, state=None):
    """Answers every request. With state={"doc": {"id", "name"}} it also names the active drawing and refuses
    requests whose expect_doc is another drawing, like the real plugin's drawing lock."""
    srv = socket.socket()
    srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    srv.bind(("127.0.0.1", port))
    srv.listen()

    def loop():
        while True:
            conn, _ = srv.accept()
            with conn:
                data = b""
                while not data.endswith(b"\n"):
                    data += conn.recv(65536)
                req = json.loads(data)
                seen.append(req)
                reply = {"id": req["id"], "ok": True, "result": {"handle": "2A3", "echo": req["tool"]}}
                if req["tool"] == "doc.image":
                    reply["result"] = {"png_base64": "iVBORw0KGgo=", "width": 10, "height": 5}
                if req["tool"] == "system.ping":
                    old = bool(state and state.get("old_plugin"))
                    reply["result"] = {"pong": True, **({} if old else {"features": ["drawing_lock", "preview"]})}
                if state:
                    doc = state["doc"]
                    want = req.get("expect_doc")
                    if want and want["id"] != doc["id"]:
                        reply = {"id": req["id"], "ok": False, "error": "Drawing lock: nothing was changed."}
                    reply["doc"] = dict(doc)
                    if "changes" in state and req["tool"] == "drafting.line" and reply["ok"]:
                        reply["changes"] = state["changes"]
                conn.sendall((json.dumps(reply) + "\n").encode())

    threading.Thread(target=loop, daemon=True).start()


def test_annotations():
    names = set(all_tools())
    assert READ_ONLY <= names, f"unknown READ_ONLY names: {sorted(READ_ONLY - names)}"
    assert ADDITIVE <= names, f"unknown ADDITIVE names: {sorted(ADDITIVE - names)}"
    assert not READ_ONLY & ADDITIVE
    assert hints("system.ping") == {"readOnlyHint": True, "openWorldHint": False}
    assert hints("drafting.line")["destructiveHint"] is False
    for n in ("entity.delete", "layers.delete", "code.execute", "doc.run_command", "doc.save", "props.set"):
        assert hints(n)["destructiveHint"] is True, n
    assert "openWorldHint" not in hints("code.execute")


def test_modes():
    assert len(all_tools("code")) == 9 and "code.api_lookup" in all_tools("code")
    assert len(all_tools("code")) < len(all_tools("lean")) < len(all_tools("full"))
    search = all_tools("search")
    assert len(search) == 11 and {"tools.search", "tools.read", "tools.call", "doc.preview", "doc.image"} <= set(search)
    assert "{groups}" not in search["tools.search"][0] and "pipes (10)" in search["tools.search"][0]
    assert not {"tools.search", "tools.read", "tools.call"} & set(all_tools("full"))


def test_search_ranking():
    from tools import meta
    full = all_tools("full")
    top = {q: meta.search(full, q)[0][0] for q in
           ["pipe slope", "dimension radius", "import points csv", "manning capacity", "rainfall runoff",
            "plot pdf", "water main", "rename layer", "hatch", "cost estimate"]}
    assert top == {"pipe slope": "pipes.add_pipe", "dimension radius": "dim.radius",
                   "import points csv": "points.import", "manning capacity": "pipes.hydraulics",
                   "rainfall runoff": "hydrology.rational", "plot pdf": "layouts.plot_pdf",
                   "water main": "pressure.network_create", "rename layer": "layers.set", "hatch": "drafting.hatch",
                   "cost estimate": "qty.cost_estimate"}, top
    assert len(meta.search(full, "", "pipes", 40)[0]) == 10
    assert meta.resolve(full, "mcp__civil3d__pipes_add_pipe") == "pipes.add_pipe"
    assert meta.resolve(full, "points.import") == "points.import" and meta.resolve(full, "nope") is None


def test_result_trimming():
    import server
    small = {"a": [1, 2, 3]}
    assert server.fit_result(small, 1000) == json.dumps(small, indent=1)
    big = {"items": [{"i": i, "text": "x" * 40} for i in range(5000)], "name": "big"}
    text = server.fit_result(big, 5000)
    assert len(text) < 5300 and "_summarized" in text and "Result shortened" in text
    assert '"name": "big"' in text          # the shape (other keys) is kept


def test_end_to_end():
    import anyio
    from mcp import ClientSession, StdioServerParameters
    from mcp.client.stdio import stdio_client

    import tempfile
    port = 18765
    seen = []
    fake_plugin(port, seen)
    token_file = Path(tempfile.mkdtemp()) / f"token-{port}"
    token_file.write_text("ABC123", encoding="ascii")      # what the plugin writes when it starts

    async def run():
        params = StdioServerParameters(command=sys.executable, args=[str(ROOT / "server.py")],
                                       env={**os.environ, "CIVIL3D_MCP_PORT": str(port),
                                            "CIVIL3D_MCP_TOKEN_FILE": str(token_file)})
        async with stdio_client(params) as (r, w):
            async with ClientSession(r, w) as s:
                await s.initialize()
                tools = (await s.list_tools()).tools
                assert len(tools) == len(all_tools())
                assert all(re.fullmatch(r"[a-zA-Z0-9_-]{1,64}", t.name) for t in tools)
                by_name = {t.name: t for t in tools}
                assert by_name["system_ping"].annotations.readOnlyHint is True
                assert by_name["entity_delete"].annotations.destructiveHint is True
                res = await s.call_tool("drafting_line", {"start": [0, 0], "end": [10, 5], "layer": "C-ROAD"})
                return len(tools), res.content[0].text

    n, text = anyio.run(run)
    import skills_lib
    assert skills_lib.search("contour smoothing")[0]["name"] == "contour_style"
    assert "csharp" in skills_lib.read("surfaces/contour_style")
    assert '"2A3"' in text
    assert seen[-1]["tool"] == "drafting.line"
    assert seen[-1]["args"]["layer"] == "C-ROAD"
    assert seen[-1]["token"] == "ABC123"              # every request carries the plugin's token
    return n


def test_search_mode_end_to_end():
    import anyio
    import tempfile
    from mcp import ClientSession, StdioServerParameters
    from mcp.client.stdio import stdio_client

    port = 18766
    seen = []
    fake_plugin(port, seen)
    token_file = Path(tempfile.mkdtemp()) / f"token-{port}"
    token_file.write_text("XYZ", encoding="ascii")

    async def run():
        params = StdioServerParameters(command=sys.executable, args=[str(ROOT / "server.py")],
                                       env={**os.environ, "CIVIL3D_MCP_PORT": str(port), "CIVIL3D_MCP_MODE": "search",
                                            "CIVIL3D_MCP_TOKEN_FILE": str(token_file)})
        async with stdio_client(params) as (r, w):
            async with ClientSession(r, w) as s:
                init = await s.initialize()
                tools = {t.name: t for t in (await s.list_tools()).tools}
                assert len(tools) == 11 and "drafting_line" not in tools
                assert tools["tools_read"].annotations.readOnlyHint is True
                assert tools["tools_call"].annotations.destructiveHint is True
                assert "tools_search" in (init.instructions or "")

                async def text(tool, args):
                    return (await s.call_tool(tool, args)).content[0].text

                found = json.loads(await text("tools_search", {"query": "draw line"}))
                assert found["tools"][0]["name"] == "drafting_line"
                assert found["tools"][0]["kind"] == "adds objects"
                assert found["tools"][0]["parameters"]["start"].startswith("[x,y] or [x,y,z], required")
                assert "required" not in found["tools"][0]["parameters"].get("layer", "")

                assert "run it with tools_call" in await text("tools_read", {"name": "drafting_line", "args": {}})
                assert "missing end" in await text("tools_call", {"name": "drafting_line", "args": {"start": [0, 0]}})
                assert "unknown colour" in await text(
                    "tools_call", {"name": "drafting_line", "args": {"start": [0, 0], "end": [1, 1], "colour": 1}})
                assert "Did you mean" in await text("tools_call", {"name": "draw_line_please", "args": {}})
                assert len(seen) == 0                                  # nothing invalid reached the plugin

                assert '"2A3"' in await text("tools_call", {"name": "drafting_line",
                                                            "args": {"start": [0, 0], "end": [3, 4]}})
                assert seen[-1]["tool"] == "drafting.line" and seen[-1]["args"]["end"] == [3, 4]
                r = await text("tools_read", {"name": "pipes.network_info", "args": '{"network": "SEWER"}'})
                assert seen[-1]["tool"] == "pipes.network_info" and seen[-1]["args"] == {"network": "SEWER"}, r
                assert "csharp" in await text("tools_read", {"name": "skills_read",
                                                             "args": {"name": "surfaces/contour_style"}})
                assert seen[-1]["token"] == "XYZ"

    anyio.run(run)


def test_drawing_lock_end_to_end():
    import anyio
    import tempfile
    from mcp import ClientSession, StdioServerParameters
    from mcp.client.stdio import stdio_client

    port = 18767
    seen = []
    state = {"doc": {"id": "aaa", "name": "Site.dwg"}}
    fake_plugin(port, seen, state)
    token_file = Path(tempfile.mkdtemp()) / f"token-{port}"
    token_file.write_text("T", encoding="ascii")

    async def run():
        params = StdioServerParameters(command=sys.executable, args=[str(ROOT / "server.py")],
                                       env={**os.environ, "CIVIL3D_MCP_PORT": str(port),
                                            "CIVIL3D_MCP_TOKEN_FILE": str(token_file)})
        async with stdio_client(params) as (r, w):
            async with ClientSession(r, w) as s:
                await s.initialize()

                async def text(tool, args=None):
                    return (await s.call_tool(tool, args or {})).content[0].text

                line = {"start": [0, 0], "end": [1, 1]}
                await text("doc_info")                                       # Claude looks at Site.dwg
                await text("drafting_line", line)
                assert seen[-1]["expect_doc"] == {"id": "aaa", "name": "Site.dwg"}
                await text("query_list")
                assert "expect_doc" not in seen[-1]                          # reads are never locked

                state["doc"] = {"id": "bbb", "name": "Other.dwg"}            # the user switches drawings
                t = await text("query_list")
                assert "now 'Other.dwg', not 'Site.dwg'" in t and "doc_info" in t
                n = len(seen)
                t = await text("drafting_line", line)
                assert t.startswith("ERROR [drawing_changed]: Drawing lock") and seen[-1]["expect_doc"]["id"] == "aaa" and len(seen) == n + 1
                t = await text("drafting_line", line)                        # still refused, no silent switch
                assert t.startswith("ERROR [drawing_changed]: Drawing lock")

                t = await text("doc_info")                                   # Claude looks again: lock moves
                assert "different drawing from 'Site.dwg'" in t
                state["changes"] = {"added": {"Line": 1}, "new_handles": ["2A3"]}
                t = await text("drafting_line", line)
                assert '"2A3"' in t and seen[-1]["expect_doc"]["id"] == "bbb"
                assert "dry_run" not in seen[-1]                             # normal calls are real
                assert "Checked in the drawing after saving: added 1 Line (new handles 2A3)" in t
                state["changes"] = {}
                assert "nothing changed" in await text("drafting_line", line)
                state.pop("changes")

                # Preview: the target tool goes to the plugin with dry_run, under the same drawing lock.
                n = len(seen)
                await text("doc_preview", {"name": "entity_delete", "args": {"handles": ["2A3"]}})
                assert seen[-1]["tool"] == "entity.delete" and seen[-1]["dry_run"] is True
                assert seen[-1]["args"] == {"handles": ["2A3"]} and seen[-1]["expect_doc"]["id"] == "bbb"
                assert "only reads" in await text("doc_preview", {"name": "query_list"})
                assert "nothing to preview" in await text("doc_preview", {"name": "skills_read",
                                                                          "args": {"name": "x"}})
                assert "missing handles" in await text("doc_preview", {"name": "entity_delete"})
                assert len(seen) == n + 2                                    # ping + preview; refused ones never sent

                state["old_plugin"] = True                                   # a plugin without preview support
                n = len(seen)
                t = await text("doc_preview", {"name": "entity_delete", "args": {"handles": ["2A3"]}})
                assert "older than this MCP server" in t and "nothing was run" in t
                assert [r["tool"] for r in seen[n:]] == ["system.ping"]      # the delete itself was never sent

    anyio.run(run)


def test_describe_changes():
    import server
    assert server.describe_changes(None) is None                        # reads, previews, older plugins
    t = server.describe_changes({"added": {"Line": 2, "Circle": 1}, "new_handles": ["A1", "A2", "A3"],
                                 "settings": {"current layer": "0 -> C-ROAD"}})
    assert t == ("Checked in the drawing after saving: added 2 Line, 1 Circle (new handles A1, A2, A3); "
                 "settings current layer: 0 -> C-ROAD")
    assert "deleted 1 Line" in server.describe_changes({"deleted": {"Line": 1}})
    assert "nothing changed. If a change was expected" in server.describe_changes({})
    w = server.describe_changes({"added": {"Line": 1}, "problems": ["1 of the new objects are not in the drawing."]})
    assert "WARNING: 1 of the new objects" in w and "Tell the user" in w


def test_drawing_lock_unit():
    import server
    lock = server.DrawingLock()
    a, b = {"id": "1", "name": "A.dwg"}, {"id": "2", "name": "B.dwg"}
    assert lock.expect("drafting.line") is None                              # nothing seen yet: no check
    assert lock.update("system.ping", a, ok=True) is None                    # first reply sets the lock
    assert lock.expect("drafting.line") == a and lock.expect("query.list") is None
    assert lock.update("query.list", b, ok=True).startswith("Note: the active drawing is now 'B.dwg'")
    assert lock.expect("code.execute") == a                                  # a read doesn't move the lock
    assert lock.update("drafting.line", b, ok=False) is None                 # the refusal speaks for itself
    assert "different drawing" in lock.update("doc.info", b, ok=True)
    assert lock.expect("entity.delete") == b
    assert lock.update("doc.summary", None, ok=True) is None                 # an old plugin sends no doc


def _client(port, token_file, **env):
    """Server parameters for a fresh MCP server process with extra environment variables."""
    from mcp import StdioServerParameters
    return StdioServerParameters(command=sys.executable, args=[str(ROOT / "server.py")],
                                 env={**os.environ, "CIVIL3D_MCP_PORT": str(port),
                                      "CIVIL3D_MCP_TOKEN_FILE": str(token_file), **env})


def test_error_kinds():
    import server
    assert str(server.failure("Civil 3D is busy: the LINE command is running.")).startswith("ERROR [busy]: Civil 3D is busy")
    assert str(server.failure("Editing not allowed: the user said No")).startswith("ERROR [permission]:")
    assert str(server.failure(KeyError("No skill 'x'. Use skills_list"))).startswith("ERROR [error]: No skill 'x'")
    assert str(server.failure("ArgumentException: bad radius")).startswith("ERROR [invalid_input]:")
    assert str(server.failure("Something odd")).startswith("ERROR [error]:")


def test_saved_skills():
    import tempfile
    import skills_lib
    old = os.environ.get("CIVIL3D_USER_SKILLS_DIR")
    os.environ["CIVIL3D_USER_SKILLS_DIR"] = tempfile.mkdtemp()
    try:
        r = skills_lib.save("label_manholes", "Label every manhole rim", "return 1;", {"network": "SEWER"},
                            "execute", ["pipes", "labels"])
        assert r["saved"] == "label_manholes" and r["category"] == "my"
        assert any(x["name"] == "label_manholes" and x["category"] == "my" for x in skills_lib.list_skills("my"))
        assert skills_lib.search("manhole")[0]["name"] == "label_manholes"
        assert "return 1;" in skills_lib.read("my/label_manholes")
        for bad in ("contour_style", "label_manholes", "Bad Name!"):
            try:
                skills_lib.save(bad, "d", "return 2;")
                raise AssertionError(f"should refuse {bad}")
            except ValueError:
                pass
        assert skills_lib.save("label_manholes", "v2", "return 2;", overwrite=True)["saved"] == "label_manholes"
        try:
            skills_lib.delete("contour_style")
            raise AssertionError("built-in skill deleted")
        except ValueError:
            pass
        assert skills_lib.delete("label_manholes") == {"deleted": "label_manholes"}
    finally:
        if old is None:
            os.environ.pop("CIVIL3D_USER_SKILLS_DIR", None)
        else:
            os.environ["CIVIL3D_USER_SKILLS_DIR"] = old


def test_lost_reply_is_checked_not_repeated():
    """A reply that never comes: the bridge asks the plugin what happened (system.request_status)."""
    import bridge
    import tempfile
    port = 18769
    state = {"status": {"status": "done", "reply": {"ok": True, "result": {"handle": "9F"}}}}
    seen = []
    srv = socket.socket()
    srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    srv.bind(("127.0.0.1", port))
    srv.listen()
    keep = []

    def loop():
        while True:
            conn, _ = srv.accept()
            data = b""
            while not data.endswith(b"\n"):
                data += conn.recv(65536)
            req = json.loads(data)
            seen.append(req)
            if req["tool"] == "system.request_status":
                conn.sendall((json.dumps({"id": req["id"], "ok": True, "result": state["status"]}) + "\n").encode())
                conn.close()
            else:
                keep.append(conn)          # never answer: the reply is "lost"

    threading.Thread(target=loop, daemon=True).start()
    saved = bridge.PORT, bridge.TIMEOUT, os.environ.get("CIVIL3D_MCP_TOKEN_FILE")
    tf = Path(tempfile.mkdtemp()) / "token"
    tf.write_text("T", encoding="ascii")
    bridge.PORT, bridge.TIMEOUT, os.environ["CIVIL3D_MCP_TOKEN_FILE"] = port, 0.5, str(tf)
    try:
        result, _ = bridge.call_with_doc("drafting.line", {"start": [0, 0], "end": [1, 1]})
        assert result == {"handle": "9F"}                                   # it had finished: real reply used
        rid = seen[0]["request_id"]
        assert seen[1]["tool"] == "system.request_status" and seen[1]["args"]["request_id"] == rid
        assert len([q for q in seen if q["tool"] == "drafting.line"]) == 1  # never sent twice
        state["status"] = {"status": "running"}
        try:
            bridge.call_with_doc("drafting.line", {})
            raise AssertionError("should fail")
        except bridge.Civil3DError as e:
            assert "still working" in str(e) and "Don't send it again" in str(e)
        state["status"] = {"status": "unknown"}
        try:
            bridge.call_with_doc("drafting.line", {})
            raise AssertionError("should fail")
        except bridge.Civil3DError as e:
            assert "never ran" in str(e)
        ids = [q["request_id"] for q in seen if q["tool"] == "drafting.line"]
        assert len(ids) == len(set(ids)) == 3                               # every call has its own id
    finally:
        bridge.PORT, bridge.TIMEOUT = saved[0], saved[1]
        if saved[2] is None:
            os.environ.pop("CIVIL3D_MCP_TOKEN_FILE", None)
        else:
            os.environ["CIVIL3D_MCP_TOKEN_FILE"] = saved[2]


def test_image_confirm_and_read_only_end_to_end():
    import anyio
    import tempfile
    from mcp import ClientSession
    from mcp.client.stdio import stdio_client

    port = 18768
    seen = []
    fake_plugin(port, seen)
    tf = Path(tempfile.mkdtemp()) / "token"
    tf.write_text("T", encoding="ascii")
    line = {"start": [0, 0], "end": [1, 1]}

    async def run():
        async with stdio_client(_client(port, tf)) as (r, w):
            async with ClientSession(r, w) as s:
                await s.initialize()
                res = await s.call_tool("doc_image", {"width": 400})
                assert res.content[0].type == "image" and res.content[0].data == "iVBORw0KGgo="
                assert res.content[0].mimeType == "image/png"
                assert "png_base64" not in res.content[1].text and '"width": 10' in res.content[1].text
                bad = await s.call_tool("doc_preview", {"name": "no_such_tool"})
                assert bad.isError and bad.content[0].text.startswith("ERROR [invalid_input]: No tool named")

        async with stdio_client(_client(port, tf, CIVIL3D_MCP_CONFIRM="1")) as (r, w):
            async with ClientSession(r, w) as s:
                await s.initialize()
                n = len(seen)
                t = (await s.call_tool("drafting_line", line)).content[0].text
                assert t.startswith("CONFIRM MODE: nothing was changed yet"), t
                assert [q.get("dry_run", False) for q in seen[n:] if q["tool"] == "drafting.line"] == [True]
                t = (await s.call_tool("drafting_line", line)).content[0].text   # same call again: runs for real
                assert '"2A3"' in t and seen[-1]["tool"] == "drafting.line" and "dry_run" not in seen[-1]
                t = (await s.call_tool("drafting_line", {"start": [0, 0], "end": [2, 2]})).content[0].text
                assert t.startswith("CONFIRM MODE")                             # other arguments: preview again
                assert '"2A3"' in (await s.call_tool("query_list", {})).content[0].text   # reads never ask

        async with stdio_client(_client(port, tf, CIVIL3D_MCP_READ_ONLY="1")) as (r, w):
            async with ClientSession(r, w) as s:
                await s.initialize()
                names = {t.name for t in (await s.list_tools()).tools}
                assert "query_list" in names and "doc_image" in names
                assert not {"drafting_line", "entity_delete", "code_execute", "skills_save"} & names
                res = await s.call_tool("doc_preview", {"name": "entity_delete", "args": {"handles": ["1"]}})
                assert not res.isError                                          # a preview changes nothing

    anyio.run(run)


def test_offline_help_search():
    import tempfile
    import help_lib
    saved = {k: os.environ.get(k) for k in ("CIVIL3D_HELP_DIR", "LOCALAPPDATA")}
    d = Path(tempfile.mkdtemp())
    (d / "GUID-1.htm").write_text("<html><head><title>To Create Grading Criteria</title></head><body><p>Grading criteria "
                                  "control how a grading projects from a feature line. Click Home tab, Create Design.</p></body></html>",
                                  encoding="utf-8")
    (d / "sub").mkdir()
    (d / "sub" / "GUID-2.html").write_text("<html><title>Publishing Data Shortcuts</title><p>Publish data shortcuts from a "
                                           "saved drawing to the current project.</p></html>", encoding="utf-8")
    (d / "GUID-3.htm").write_text("<html><title>Pipe Networks</title><p>About pipe networks and parts lists in Civil 3D.</p></html>",
                                  encoding="utf-8")
    try:
        os.environ["CIVIL3D_HELP_DIR"] = str(d)
        os.environ["LOCALAPPDATA"] = tempfile.mkdtemp()
        help_lib._index = None
        r = help_lib.search("how do I create grading criteria")
        assert r["results"][0]["title"] == "To Create Grading Criteria", r
        assert "feature line" in r["results"][0]["snippet"]
        r = help_lib.search("publish data shortcuts")
        assert r["results"][0]["title"] == "Publishing Data Shortcuts"
        topic = help_lib.read(r["results"][0]["topic"])
        assert "saved drawing" in topic["text"] and topic["source"].startswith("Autodesk")
        help_lib._index = None
        assert help_lib.search("pipe")["results"][0]["title"] == "Pipe Networks"   # from the cache file
        os.environ["CIVIL3D_HELP_DIR"] = str(d / "missing")
        help_lib._index = None
        r = help_lib.search("grading")
        assert r["results"] == [] and "isn't installed" in r["note"]
    finally:
        help_lib._index = None
        for k, v in saved.items():
            if v is None:
                os.environ.pop(k, None)
            else:
                os.environ[k] = v


def test_several_civil3d_instances():
    import tempfile
    import bridge
    saved = bridge.PORT, bridge.BASE_PORT, bridge._chosen, os.environ.get("LOCALAPPDATA"), os.environ.get("CIVIL3D_MCP_TOKEN_FILE")
    tmp = Path(tempfile.mkdtemp())
    (tmp / "Civil3DMcp").mkdir()
    a, b = 18800, 18801
    fake_plugin(a, [], {"doc": {"id": "site", "name": "Site.dwg"}})
    fake_plugin(b, [], {"doc": {"id": "road", "name": "Road.dwg"}})
    for p in (a, b):
        (tmp / "Civil3DMcp" / f"token-{p}").write_text("T", encoding="ascii")
    try:
        os.environ["LOCALAPPDATA"] = str(tmp)
        os.environ.pop("CIVIL3D_MCP_TOKEN_FILE", None)
        bridge.PORT, bridge.BASE_PORT, bridge._chosen = None, a, None
        found = {i["port"]: i["drawing"] for i in bridge.instances()}
        assert found == {a: "Site.dwg", b: "Road.dwg"}, found
        try:
            bridge.choose_port()
            raise AssertionError("should ask which one")
        except bridge.Civil3DError as e:
            assert "Several Civil 3D are open" in str(e) and "Site.dwg" in str(e) and "Road.dwg" in str(e)
        assert bridge.choose_port("road") == b                               # the drawing Claude works on decides
        bridge._chosen = None
        result, doc = bridge.call_with_doc("drafting.line", {}, expect_doc={"id": "site", "name": "Site.dwg"})
        assert doc["name"] == "Site.dwg" and bridge._chosen == a
        assert bridge.use_instance(b)["drawing"] == "Road.dwg" and bridge.current_port() == b
        try:
            bridge.use_instance(18809)
            raise AssertionError("no Civil 3D there")
        except bridge.Civil3DError as e:
            assert "No Civil 3D answers on port 18809" in str(e)
        (tmp / "Civil3DMcp" / f"token-{b}").unlink()                          # only one left: chosen by itself
        bridge._chosen = None
        assert bridge.choose_port() == a
    finally:
        bridge.PORT, bridge.BASE_PORT, bridge._chosen = saved[0], saved[1], saved[2]
        for k, v in (("LOCALAPPDATA", saved[3]), ("CIVIL3D_MCP_TOKEN_FILE", saved[4])):
            if v is None:
                os.environ.pop(k, None)
            else:
                os.environ[k] = v


def test_pkt_inspect():
    import tempfile
    import zipfile
    import pkt_lib
    d = Path(tempfile.mkdtemp())
    atc = ('<?xml version="1.0"?><Category><Tools><Tool Name="MyKerb"><Properties><Description>A kerb.</Description></Properties>'
           '<Data><AeccDbSubassembly><GeometryGenerateMode>UseDotNet</GeometryGenerateMode>'
           '<DotNetClass Assembly="a.dll">Subassembly.MyKerb</DotNetClass><Params>'
           '<Width DataType="double" DisplayName="Kerb Width" Description="Width">0.15</Width>'
           '<Side DataType="long" DisplayName="Side">0<Enum><Left DisplayName="Left">1</Left><Right DisplayName="Right">0</Right></Enum></Side>'
           '</Params></AeccDbSubassembly></Data></Tool></Tools></Category>')
    good = d / "kerb.pkt"
    with zipfile.ZipFile(good, "w") as z:
        z.writestr("[Content_Types].xml", "<Types/>")
        z.writestr("x.atc", atc)
        z.writestr("x.cfg", "<Configuration><CreatedWith><ProductName>Composer</ProductName><VersionNumber>1.0</VersionNumber></CreatedWith></Configuration>")
        z.writestr("x.xaml", "<a/>")
        z.writestr("x.dll", "MZ")
    r = pkt_lib.inspect(str(good))
    assert r["valid"] and r["name"] == "MyKerb" and r["description"] == "A kerb." and r["created_with"] == "Composer 1.0"
    assert [x["name"] for x in r["parameters"]] == ["Kerb Width", "Side"] and r["parameters"][0]["default"] == "0.15"
    assert r["parameters"][1]["choices"] == {"Left": "1", "Right": "0"}
    bad = d / "bad.pkt"
    with zipfile.ZipFile(bad, "w") as z:
        z.writestr("x.atc", "<oops")
    r = pkt_lib.inspect(str(bad))
    assert not r["valid"] and any("Missing the .dll" in x for x in r["problems"]) and any("not well-formed" in x for x in r["problems"])
    (d / "notzip.pkt").write_text("hello")
    assert pkt_lib.inspect(str(d / "notzip.pkt"))["valid"] is False
    for badpath in ("rel.pkt", str(d / "x.txt"), str(d / "missing.pkt")):
        try:
            pkt_lib.inspect(badpath)
            raise AssertionError(badpath)
        except ValueError:
            pass


def test_standards_store_and_merge():
    import tempfile
    import standards_lib as sl
    saved = os.environ.get("CIVIL3D_STANDARDS_DIR")
    root = Path(tempfile.mkdtemp()).resolve()          # full names: Windows runners hand out RUNNER~1-style short paths
    os.environ["CIVIL3D_STANDARDS_DIR"] = str(root / "global")
    try:
        # merge: objects key by key, named lists by name, other lists replaced
        base = {"text_styles": [{"name": "A", "font": "Arial", "height": 2.5}, {"name": "B", "font": "Arial"}],
                "rules": {"allowed_fonts": ["Arial"], "bylayer": True}, "layout": {"paper": "A1"}}
        over = {"text_styles": [{"name": "a", "font": "Times New Roman"}], "rules": {"allowed_fonts": ["Times New Roman"]}}
        m = sl.merge(base, over)
        assert m["text_styles"][0] == {"name": "A", "font": "Times New Roman", "height": 2.5} and m["text_styles"][1]["name"] == "B"
        assert m["rules"] == {"allowed_fonts": ["Times New Roman"], "bylayer": True} and m["layout"] == {"paper": "A1"}
        assert base["rules"]["allowed_fonts"] == ["Arial"]                    # inputs are not changed

        assert sl.load(None)["has_any"] is False
        sl.save("global", rules_md="Use Arial.", standards=base)
        project = root / "jobs" / "road1"
        (project / "dwg").mkdir(parents=True)
        dwg = project / "dwg" / "sheet1.dwg"
        r = sl.save("project", rules_md="Use Times New Roman.", standards=over, dwg_path=str(dwg))
        assert Path(r["folder"]) == project / "dwg" / ".civil3d-mcp"           # next to the drawing, until a project root exists
        (project / ".civil3d-mcp").mkdir()
        (project / "dwg" / ".civil3d-mcp" / "standards.json").replace(project / ".civil3d-mcp" / "standards.json")
        (project / "dwg" / ".civil3d-mcp" / "rules.md").replace(project / ".civil3d-mcp" / "rules.md")
        (project / "dwg" / ".civil3d-mcp").rmdir()
        st = sl.load(str(dwg))
        assert st["project"]["folder"] == str(project / ".civil3d-mcp")        # found by walking up from the drawing
        assert st["standards"]["text_styles"][0]["font"] == "Times New Roman" and st["standards"]["rules"]["bylayer"] is True
        assert "Global rules" in st["rules_md"] and "Project rules (these override" in st["rules_md"]
        other = root / "jobs" / "other" / "x.dwg"
        other.parent.mkdir(parents=True)
        assert sl.load(str(other))["project"] is None                          # another project: global only
        sl.save("project", standards={"layout": {"paper": "A3"}}, dwg_path=str(dwg))
        st = sl.load(str(dwg))
        assert st["standards"]["layout"]["paper"] == "A3" and st["standards"]["text_styles"][0]["font"] == "Times New Roman"
        assert (project / ".civil3d-mcp" / "standards.json.bak").exists()      # the old version is kept
        try:
            sl.save("project", rules_md="x")
            raise AssertionError("no folder known")
        except ValueError:
            pass
        note = sl.session_note(st)
        assert "Project standards are loaded" in note and "Times New Roman" in note
        md = sl.draft_rules_md({"text_styles": [{"name": "Std", "font": "Times New Roman", "height": 2.5, "width_factor": 1}],
                                "layers": [{"name": "C-ROAD", "color": "1", "linetype": "Continuous", "lineweight": "0.3", "plot": True}]},
                               "approved.dwg")
        assert "**Std**: font Times New Roman" in md and "| C-ROAD | 1 |" in md and "approved.dwg" in md
    finally:
        if saved is None:
            os.environ.pop("CIVIL3D_STANDARDS_DIR", None)
        else:
            os.environ["CIVIL3D_STANDARDS_DIR"] = saved


def test_standards_in_the_session():
    """doc_info carries the standards; standards_check gets them filled in; learn adds a draft rules.md."""
    import anyio
    import tempfile
    from mcp import ClientSession
    from mcp.client.stdio import stdio_client
    import standards_lib as sl

    port = 18770
    seen = []
    root = Path(tempfile.mkdtemp()).resolve()          # full names: Windows runners hand out RUNNER~1-style short paths
    gdir = root / "g"
    proj = root / "p"
    (proj / ".civil3d-mcp").mkdir(parents=True)
    dwg = proj / "a.dwg"
    dwg.write_bytes(b"x")
    srv = socket.socket()
    srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    srv.bind(("127.0.0.1", port))
    srv.listen()

    def loop():
        while True:
            conn, _ = srv.accept()
            with conn:
                data = b""
                while not data.endswith(b"\n"):
                    data += conn.recv(65536)
                req = json.loads(data)
                seen.append(req)
                result = {"echo": req["tool"]}
                if req["tool"] == "doc.info":
                    result = {"name": "a.dwg", "path": str(dwg)}
                if req["tool"] == "standards.learn_from_dwg":
                    result = {"source": "approved.dwg", "standards": {"text_styles": [{"name": "Std", "font": "Times New Roman",
                                                                                        "height": 2.5, "width_factor": 1}]}}
                conn.sendall((json.dumps({"id": req["id"], "ok": True, "result": result, "doc": {"id": "d1", "name": "a.dwg"}}) + "\n").encode())

    threading.Thread(target=loop, daemon=True).start()
    tf = root / "token"
    tf.write_text("T", encoding="ascii")
    env = {"CIVIL3D_STANDARDS_DIR": str(gdir)}

    async def run():
        async with stdio_client(_client(port, tf, **env)) as (r, w):
            async with ClientSession(r, w) as s:
                await s.initialize()

                async def text(tool, args=None):
                    res = await s.call_tool(tool, args or {})
                    return res, "\n".join(c.text for c in res.content if c.type == "text")

                _, t = await text("doc_info")
                assert "Project standards are loaded" not in t                   # nothing saved yet
                res, t = await text("standards_check")
                assert res.isError and "No standards saved yet" in t
                res, t = await text("standards_save", {"scope": "project", "rules_md": "All text Times New Roman.",
                                                       "standards": {"text_styles": [{"name": "Std", "font": "Times New Roman"}]}})
                assert not res.isError and json.loads(t)["folder"] == str(proj / ".civil3d-mcp"), t
                _, t = await text("doc_info")
                assert "Project standards are loaded" in t and "All text Times New Roman." in t
                res, t = await text("standards_get")
                assert '"Times New Roman"' in t and "Project rules" in t
                n = len(seen)
                await text("standards_check")
                sent = [q for q in seen[n:] if q["tool"] == "standards.check"][0]
                assert sent["args"]["standards"]["text_styles"][0]["font"] == "Times New Roman"
                _, t = await text("standards_learn_from_dwg", {"path": str(dwg)})
                assert "draft_rules_md" in t and "**Std**: font Times New Roman" in t
                res, t = await text("standards_save", {"scope": "project", "standards": {"defaults": {"annotation.text": {"style": "Std"}}}})
                assert not res.isError
                res, t = await text("annotation_text", {"text": "Hi", "position": [0, 0]})
                sent = [q for q in seen if q["tool"] == "annotation.text"][-1]
                assert sent["args"]["style"] == "Std" and "Filled in from the project standards: style = Std" in t, (sent, t)
                await text("annotation_text", {"text": "Hi", "position": [0, 0], "style": "Mine"})
                assert [q for q in seen if q["tool"] == "annotation.text"][-1]["args"]["style"] == "Mine"     # the caller's value wins

    anyio.run(run)


def test_pdf_learning():
    import tempfile
    import pdf_lib
    from pypdf import PdfWriter
    from pypdf.generic import DecodedStreamObject, DictionaryObject, NameObject, ArrayObject, TextStringObject

    w = PdfWriter()
    page = w.add_blank_page(width=595.28, height=841.89)
    font = DictionaryObject({NameObject("/Type"): NameObject("/Font"), NameObject("/Subtype"): NameObject("/Type1"),
                             NameObject("/BaseFont"): NameObject("/ABCDEF+Times-Roman")})
    page[NameObject("/Resources")] = DictionaryObject({NameObject("/Font"): DictionaryObject({NameObject("/F1"): w._add_object(font)})})
    stream = DecodedStreamObject()
    stream.set_data(b"q 0.5 0 0 0.5 0 0 cm 1 0 0 RG 2 w 10 10 m 100 10 l S 0 0 1 rg BT /F1 12 Tf (Hello) Tj ET Q "
                    b"0 G 0.25 w 0 0 m 50 50 l S")
    page[NameObject("/Contents")] = w._add_object(stream)
    ocg = DictionaryObject({NameObject("/Type"): NameObject("/OCG"), NameObject("/Name"): TextStringObject("C-ROAD")})
    w._root_object[NameObject("/OCProperties")] = DictionaryObject({NameObject("/OCGs"): ArrayObject([w._add_object(ocg)])})
    pdf = Path(tempfile.mkdtemp()) / "approved.pdf"
    with open(pdf, "wb") as fh:
        w.write(fh)

    info = pdf_lib.inspect(str(pdf))
    assert info["pages_read"][0]["size_mm"] == [210.0, 297.0], info["pages_read"]
    assert info["fonts"][0]["font"] == "Times-Roman" and info["fonts"][0]["uses"] == 1 and info["fonts"][0]["embedded"] is False
    assert info["text_sizes"][0]["size_pt"] == 6.0 and info["text_sizes"][0]["count"] == 1        # 12 pt scaled by cm 0.5
    widths = {x["mm"] for x in info["line_widths_mm"]}
    assert 0.353 in widths and 0.088 in widths, widths                                            # 1 pt and 0.25 pt
    colors = {x["color"] for x in info["line_colors"]}
    assert colors == {"#FF0000", "#000000"}, colors
    assert info["text_colors"][0]["color"] == "#0000FF"
    assert info["layers"] == ["C-ROAD"] and info["standards_draft"]["rules"]["allowed_fonts"] == ["Times-Roman"]
    md = pdf_lib.draft_rules_md(info)
    assert "Times-Roman" in md and "0.353 mm" in md and "C-ROAD" in md
    for bad in ("rel.pdf", str(pdf.with_suffix(".txt")), str(pdf.parent / "missing.pdf")):
        try:
            pdf_lib.inspect(bad)
            raise AssertionError(bad)
        except ValueError:
            pass


def test_defaults_from_standards():
    import standards_lib as sl
    std = {"defaults": {"*": {"layer": "C-GEN"}, "annotation.*": {"style": "TNR"}, "annotation.mtext": {"style": "TNR-M", "text_height": 2.5},
                        "dim.*": {"style": "DIM-A1"}}}
    params = {"text": ("string", "", True), "style": ("string", ""), "layer": ("string", "")}
    a, f = sl.apply_defaults(std, "annotation.text", {"text": "Hi"}, params)
    assert a == {"text": "Hi", "style": "TNR", "layer": "C-GEN"} and f == {"layer": "C-GEN", "style": "TNR"}
    a, f = sl.apply_defaults(std, "annotation.text", {"text": "Hi", "style": "Mine", "layer": "X"}, params)
    assert a["style"] == "Mine" and a["layer"] == "X" and f == {}                              # what the caller gave wins
    a, f = sl.apply_defaults(std, "annotation.mtext", {"text": "Hi"}, {**params, "text_height": ("number", "")})
    assert a["style"] == "TNR-M" and a["text_height"] == 2.5                                   # the exact tool beats the group
    a, f = sl.apply_defaults(std, "drafting.line", {"start": [0, 0]}, {"start": ("point", ""), "end": ("point", "")})
    assert a == {"start": [0, 0]} and f == {}                                                  # a tool without that parameter
    assert sl.apply_defaults({}, "annotation.text", {"text": "x"}, params) == ({"text": "x"}, {})
    d = sl.draft_defaults({"text_styles_used": [{"name": "TNR", "count": 9}], "dim_styles_used": [{"name": "D1", "count": 2}],
                           "mleader_styles_used": []})
    assert d == {"annotation.text": {"style": "TNR"}, "annotation.mtext": {"style": "TNR"}, "dim.*": {"style": "D1"}}


def test_project_skills():
    import tempfile
    import skills_lib
    root = Path(tempfile.mkdtemp()).resolve()          # full names: Windows runners hand out RUNNER~1-style short paths
    saved_env = os.environ.get("CIVIL3D_USER_SKILLS_DIR")
    os.environ["CIVIL3D_USER_SKILLS_DIR"] = str(root / "user")
    try:
        proj = root / "proj" / ".civil3d-mcp" / "skills"
        skills_lib.set_project_dir(proj)
        r = skills_lib.save("sheet_setup", "Set up an A1 sheet for this project", "return 1;", scope="project", project_dir=proj)
        assert r["category"] == "project" and Path(r["file"]).parent == proj
        skills_lib.save("my_tool", "Mine", "return 2;")
        assert [s["name"] for s in skills_lib.list_skills("project")] == ["sheet_setup"]
        assert skills_lib.search("sheet")[0]["name"] == "sheet_setup" and "return 1;" in skills_lib.read("project/sheet_setup")
        skills_lib.set_project_dir(None)                                                          # another project: not visible
        assert not skills_lib.list_skills("project") and skills_lib.list_skills("my")
        try:
            skills_lib.save("x_skill", "d", "return 3;", scope="project")
            raise AssertionError("no project folder")
        except ValueError:
            pass
        skills_lib.set_project_dir(proj)
        assert skills_lib.delete("sheet_setup") == {"deleted": "sheet_setup"} and not proj.joinpath("sheet_setup.skill.md").exists()
    finally:
        skills_lib.set_project_dir(None)
        if saved_env is None:
            os.environ.pop("CIVIL3D_USER_SKILLS_DIR", None)
        else:
            os.environ["CIVIL3D_USER_SKILLS_DIR"] = saved_env


if __name__ == "__main__":
    test_catalogue_matches_plugin()
    test_annotations()
    test_read_only_matches_plugin()
    test_modes()
    test_search_ranking()
    test_result_trimming()
    n = test_end_to_end()
    test_search_mode_end_to_end()
    test_drawing_lock_unit()
    test_describe_changes()
    test_drawing_lock_end_to_end()
    test_error_kinds()
    test_saved_skills()
    test_lost_reply_is_checked_not_repeated()
    test_image_confirm_and_read_only_end_to_end()
    test_offline_help_search()
    test_several_civil3d_instances()
    test_pkt_inspect()
    test_standards_store_and_merge()
    test_standards_in_the_session()
    test_pdf_learning()
    test_defaults_from_standards()
    test_project_skills()
    print(f"OK: {n} tools, catalogue matches plugin, end-to-end call works, search mode and drawing lock work.")
