"""AutoLISP routines and Dynamo graphs kept in trusted folders, and the commands of the ENCivil plugin."""

TOOLS = {
    "lisp.list": ("List the AutoLISP (.lsp) routines in your lisp folder (%APPDATA%\\Civil3DMcp\\lisp, every project) and the "
                  "project's (.civil3d-mcp\\lisp above the drawing; it wins on equal names). Shows each file's checksum, "
                  "whether it is refused by the safety scan, and whether Civil 3D trusts the folder.", {}),
    "lisp.read": ("Show the source of a routine from lisp_list, with its checksum. Read it (and show the user what it does) "
                  "before running a routine you did not write in this chat.",
                  {"name": ("string", "File name, e.g. 'renum.lsp'", True)}),
    "lisp.save": ("Save an AutoLISP routine to your lisp folder or the project's, so lisp_run can load it now and later. "
                  "Refused when it uses something that can start programs, delete or write files, reach the registry or "
                  "network, change security settings or load other code (startapp, vl-file-delete, vlax-create-object, "
                  "load, setenv, (command \"SHELL\") and the like). Write routines that work on the drawing only.",
                  {"name": ("string", "File name ending in .lsp, no folder", True),
                   "source": ("string", "The AutoLISP code", True),
                   "scope": ("string", "'my' (default, every project) or 'project' (next to this project's drawings)"),
                   "overwrite": ("boolean", "Replace an existing file of that name")}),
    "lisp.run": ("Load a routine from lisp_list into the drawing and optionally run one of its commands, typing the answers "
                 "to its prompts. Only files in the two lisp folders run, and the safety scan is repeated first. Runs right "
                 "after the reply; LISP results are not returned, so check the drawing afterwards (query_list, doc_image). "
                 "doc_undo can't reach behind it: Ctrl+Z in Civil 3D undoes it.",
                 {"name": ("string", "File name from lisp_list", True),
                  "command": ("string", "Command the file defines (defun c:NAME), e.g. 'NAME'; omit to only load it"),
                  "inputs": ("strings", "Answers typed to the command's prompts, one per line; '' is Enter"),
                  "sha256": ("string", "Checksum from lisp_read: refuses if the file changed since")}),
    "dynamo.list": ("List the Dynamo graphs (.dyn) in your dynamo folder (%APPDATA%\\Civil3DMcp\\dynamo, every project) and the "
                    "project's (.civil3d-mcp\\dynamo above the drawing; it wins on equal names), with each file's checksum and "
                    "whether the safety scan refuses it. Says whether this Civil 3D has the Dynamo script runner.", {}),
    "dynamo.read": ("Summarise a graph from dynamo_list: its inputs (name, type, value), outputs, the kinds of nodes, the code "
                    "in its Code Block nodes and the functions it calls, with its checksum. Read it before running a graph you "
                    "did not write in this chat.",
                    {"name": ("string", "File name, e.g. 'levels.dyn'", True)}),
    "dynamo.save": ("Save a Dynamo graph to your dynamo folder or the project's. Give 'code' (DesignScript, saved as a graph with "
                    "one Code Block node; e.g. Autodesk.AutoCAD.DynamoNodes.Line.ByTwoPoints(Point.ByCoordinates(0,0,0), "
                    "Point.ByCoordinates(10,10,0), \"0\", Autodesk.AutoCAD.DynamoNodes.Document.Current.ModelSpace); - the AutoCAD "
                    "creation nodes need every argument) or 'graph' (the full .dyn JSON). Refused when it has Python nodes, custom "
                    "nodes, packages, or nodes that write or delete files, start programs or use the web.",
                    {"name": ("string", "File name ending in .dyn, no folder", True),
                     "code": ("string", "DesignScript code for a single Code Block node"),
                     "graph": ("string", "Or: the whole .dyn file as JSON text"),
                     "description": ("string", "What the graph does (with 'code')"),
                     "scope": ("string", "'my' (default, every project) or 'project' (next to this project's drawings)"),
                     "overwrite": ("boolean", "Replace an existing file of that name")}),
    "dynamo.run": ("Run a Dynamo graph from dynamo_list in the open drawing with Civil 3D's own script runner (no Dynamo window; "
                   "refused while a Dynamo window is open). The graph is re-scanned first and runs from a private copy. 'inputs' sets "
                   "the graph's input nodes (the ones marked 'Is Input' in Dynamo; see dynamo_read) by name. It runs right after the "
                   "reply: call dynamo_result for what Dynamo printed (warnings, which node failed), then check the drawing. "
                   "doc_undo can't reach behind it: Ctrl+Z in Civil 3D undoes it.",
                   {"name": ("string", "File name from dynamo_list", True),
                    "inputs": ("object", "Values for input nodes by name, e.g. {\"Length\": 12.5, \"Label\": \"A1\"}"),
                    "sha256": ("string", "Checksum from dynamo_read: refuses if the file changed since")}),
    "dynamo.result": ("What Dynamo printed during the last dynamo_run: state (running, finished, failed), the number of warnings, the "
                      "messages and roughly how many objects it added. Call again if it says running.", {}),
    "encivil.info": ("The ENCivil plugin, when installed: its version, commands (what each does, whether it changes the "
                     "drawing) and its config files (layer standards, sheet setup, design values).", {}),
    "encivil.run": ("Run an ENCivil command (from encivil_info) in the drawing, typing the answers to its prompts. Most "
                    "ENCivil commands start with a dry run or a report: read what Civil 3D printed, tell the user and ask "
                    "before the step that changes things. ENC_TESTDATA opens a new drawing and is not run through Claude.",
                    {"command": ("string", "Command name, e.g. 'ENC_LAYER_STD'", True),
                     "inputs": ("strings", "Answers typed to its prompts, one per line; '' is Enter")}),
}
