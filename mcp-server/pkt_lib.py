"""Read a Subassembly Composer package (.pkt) without Civil 3D: is it a sound package, what is it, what parameters does it
take. A .pkt is a zip (OPC) holding a compiled subassembly (.dll), its definition (.xaml) and an .atc catalogue file
with the parameters. Read-only. Creating a new .pkt needs Subassembly Composer itself (it compiles the .dll)."""
from __future__ import annotations

import re
import xml.etree.ElementTree as ET
import zipfile
from pathlib import Path


def _check_path(path: str) -> Path:
    p = Path(path)
    if not p.is_absolute() or p.suffix.lower() != ".pkt":
        raise ValueError("path must be the full path of a .pkt file.")
    if not p.is_file():
        raise ValueError(f"No file at {path}.")
    return p


def inspect(path: str) -> dict:
    p = _check_path(path)
    problems: list[str] = []
    try:
        z = zipfile.ZipFile(p)
    except zipfile.BadZipFile:
        return {"file": str(p), "valid": False, "problems": ["Not a valid package: it is not a zip file."]}
    names = z.namelist()
    ext = lambda e: [n for n in names if n.lower().endswith(e)]  # noqa: E731
    for need in (".atc", ".dll", ".xaml", ".cfg"):
        if not ext(need):
            problems.append(f"Missing the {need} part.")
    if "[Content_Types].xml" not in names:
        problems.append("Missing [Content_Types].xml.")
    for n in [x for x in names if x.lower().endswith((".atc", ".cfg", ".pvd", ".emd", ".xml"))]:
        try:
            ET.fromstring(z.read(n).decode("utf-8-sig"))
        except ET.ParseError as e:
            problems.append(f"{n} is not well-formed XML: {e}")
    out: dict = {"file": str(p), "parts": [{"name": i.filename, "bytes": i.file_size} for i in z.infolist()]}
    if ext(".cfg"):
        cfg = z.read(ext(".cfg")[0]).decode("utf-8-sig", "replace")
        m = re.search(r"<ProductName>(.*?)</ProductName>.*?<VersionNumber>(.*?)</VersionNumber>", cfg, re.S)
        if m:
            out["created_with"] = f"{m.group(1)} {m.group(2)}"
    if ext(".atc"):
        try:
            root = ET.fromstring(z.read(ext(".atc")[0]).decode("utf-8-sig"))
            tool = root.find(".//Tool")
            if tool is not None:
                out["name"] = tool.get("Name")
                out["description"] = (tool.findtext(".//Description") or "").strip()
            node = root.find(".//AeccDbSubassembly")
            if node is not None:
                out["generation"] = node.findtext("GeometryGenerateMode")
                out["class"] = (node.find("DotNetClass").text if node.find("DotNetClass") is not None else None)
                params = []
                for el in node.find("Params") if node.find("Params") is not None else []:
                    enum = {e.get("DisplayName") or e.tag: (e.text or "").strip() for e in el.findall("./Enum/*")}
                    params.append({"name": el.get("DisplayName") or el.tag, "key": el.tag, "type": el.get("DataType"),
                                   "default": (el.text or "").strip(), "description": el.get("Description"),
                                   **({"choices": enum} if enum else {})})
                out["parameters"] = params
        except ET.ParseError:
            pass
    out["valid"] = not problems
    out["problems"] = problems
    out["note"] = ("Add it to an assembly with assembly_add_subassembly (pkt: this path). Parameter names are the "
                   "'name' values above.")
    return out
