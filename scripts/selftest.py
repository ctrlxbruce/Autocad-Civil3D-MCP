"""One-minute live check of the Civil 3D MCP on a BLANK new drawing.

    python scripts/selftest.py

Open Civil 3D, press Ctrl+N (a new, empty Drawing1), type MCPALLOW, then run this. It draws a line, runs a LISP
routine and a Dynamo graph, checks the safety scans refuse dangerous input, and removes everything it made.
It refuses to run when the active drawing is not an empty DrawingN.dwg, and re-checks that before every delete.
"""
import json
import os
import re
import sys
import time
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8", errors="replace")
sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "mcp-server"))
import bridge  # noqa: E402

BLANK = re.compile(r"^Drawing\d+\.dwg$")
LISP_DIR = Path(os.environ.get("APPDATA", "")) / "Civil3DMcp" / "lisp"
LISP_NAME = "zz_selftest.lsp"
LISP_SRC = "(defun c:ZZSELFTEST () (command \"_.LINE\" '(0 0 0) '(5 5 0) \"\") (princ))\n"
DYN_CODE = ('Autodesk.AutoCAD.DynamoNodes.Line.ByTwoPoints(Point.ByCoordinates(0,0,0), Point.ByCoordinates(7,7,0), "0", '
            'Autodesk.AutoCAD.DynamoNodes.Document.Current.ModelSpace);')
results = []


def check(name, ok, detail=""):
    results.append(bool(ok))
    print(("PASS  " if ok else "FAIL  ") + name + ("" if ok or not detail else "  -> " + str(detail)[:200]), flush=True)
    return ok


def call(tool, args=None):
    try:
        return bridge.call(tool, args or {}), None
    except bridge.Civil3DError as e:
        return None, str(e)


def lines():
    r, e = call("query.count_by_type")
    return (r or {}).get("AcDbLine", 0) if e is None else None


def still_blank():
    r, e = call("doc.info")
    if e is not None:
        return None                                        # Civil 3D busy (a dialog is open) or gone: can't tell
    return bool(BLANK.match(str((r or {}).get("name", ""))))


def wait_lines(n, seconds=20):
    for _ in range(seconds):
        if lines() == n:
            return True
        time.sleep(1)
    return lines() == n


def remove_new_lines():
    """Delete only lines, and only while the active drawing is still the blank one this test started in."""
    state = still_blank()
    if state is None:
        print("      (Civil 3D is busy, probably a dialog box is open: nothing deleted. Answer it, then delete the test line yourself.)")
        return
    if not state:
        print("      (the active drawing changed: nothing deleted)")
        return
    r, e = call("query.list", {"type": "Line", "limit": 100})
    handles = [o["handle"] for o in (r or {}).get("items", [])]
    if handles and still_blank():
        call("entity.delete", {"handles": handles})


def main():
    ping, err = call("system.ping")
    if err:
        print(err)
        return 2
    print(f"Plugin {ping.get('version')}, {ping.get('tools') or ping.get('tool_count') or '?'} tools")
    info, err = call("doc.info")
    name = str((info or {}).get("name", ""))
    if err or not BLANK.match(name):
        print(f"The active drawing is '{name}'. Press Ctrl+N in Civil 3D for a new blank drawing and run this again.")
        return 2
    counts, _ = call("query.count_by_type")
    if counts:
        print(f"{name} is not empty ({counts}). Use a new blank drawing.")
        return 2

    created_lisp = False
    try:
        r, err = call("drafting.line", {"start": [0, 0, 0], "end": [10, 10, 0]})
        if err and "permission" in err.lower():
            print("Civil 3D asked for edit permission: type MCPALLOW in Civil 3D, then run this again.")
            return 2
        check("draws a line", err is None and lines() == 1, err)
        remove_new_lines()
        check("deletes it again", lines() == 0)

        r, err = call("lisp.save", {"name": "zz_selftest_bad.lsp", "source": "(startapp \"notepad\")"})
        check("LISP safety scan refuses startapp", err is not None and "Not saved" in err, err)
        r, err = call("lisp.save", {"name": LISP_NAME, "source": LISP_SRC, "overwrite": True})
        created_lisp = err is None
        check("saves a safe LISP routine", created_lisp, err)
        asks = False
        if created_lisp:
            ll, _ = call("lisp.list")
            for f in (ll or {}).get("folders", []):
                t = f.get("trust") or {}
                if f.get("scope") == "my" and str(t.get("secureload")) not in ("0", "None") and not t.get("in_trusted_paths"):
                    asks = True
            if asks:
                print("      (Civil 3D's SECURELOAD would ask before loading from the lisp folder: LISP run skipped. Add the folder to\n"
                      "       Options > Files > Trusted Locations if you want it checked here.)")
        if created_lisp and not asks:
            r, err = call("lisp.run", {"name": LISP_NAME, "command": "ZZSELFTEST"})
            ok = err is None and wait_lines(1)
            if not ok and err is None:
                print("      Civil 3D may be asking 'Unsigned Executable File' (its SECURELOAD protection) about the routine:\n"
                      "      choose 'Load once' in Civil 3D (or add the lisp folder to Options > Files > Trusted Locations).")
            check("runs it and it draws its line", ok, err)
            remove_new_lines()

        r, err = call("dynamo.save", {"name": "zz_selftest_bad.dyn", "code": "Process.Start(\"notepad\");", "overwrite": True})
        check("Dynamo safety scan refuses Process.Start", err is not None and "Not saved" in err, err)
        dl, err = call("dynamo.list")
        if err is None and dl.get("runner_available"):
            r, err = call("dynamo.code", {"code": DYN_CODE})
            ok = err is None and wait_lines(1, 40)
            check("runs Dynamo code and it draws its line", ok, err)
            if r and r.get("run_id"):
                for _ in range(20):
                    res, e2 = call("dynamo.result", {"run_id": r["run_id"]})
                    if e2 or res.get("state") != "running":
                        break
                    time.sleep(1)
                check("dynamo_result says finished with no warnings", e2 is None and res.get("state") == "finished"
                      and not res.get("warnings"), res)
            remove_new_lines()
        else:
            print("      (this Civil 3D has no Dynamo script runner: Dynamo checks skipped)")
        check("the drawing is empty again", lines() == 0)
    finally:
        remove_new_lines()
        if created_lisp:
            try:
                (LISP_DIR / LISP_NAME).unlink()
            except OSError:
                pass
    print(f"\n{sum(results)}/{len(results)} passed")
    return 0 if all(results) else 1


if __name__ == "__main__":
    sys.exit(main())
