"""AutoLISP routines and Dynamo graphs kept in trusted folders, and the commands of the ENCivil plugin."""

_SCOPE = ("string", "'my' (default, every project) or 'project' (next to this project's drawings)")
_RUN_NOTE = "doc_undo can't reach behind it: Ctrl+Z in Civil 3D undoes it."

TOOLS = {
    "automation.list": ("One short list of what Claude can run besides the dedicated tools: LISP routines and Dynamo graphs "
                        "(name, folder, refused by the safety scan or not), whether Dynamo can run, and the ENCivil commands "
                        "if that plugin is installed. Start here before lisp_list, dynamo_list or encivil_info.", {}),
    "lisp.list": ("List the AutoLISP (.lsp) routines in your lisp folder (%APPDATA%\\Civil3DMcp\\lisp) and the project's "
                  "(.civil3d-mcp\\lisp above the drawing; it wins on equal names): checksum, refused by the safety scan or "
                  "not, and whether Civil 3D trusts the folder.", {}),
    "lisp.read": ("Show the source of a routine from lisp_list, with its checksum. Read it (and tell the user what it does) "
                  "before running a routine you did not write in this chat.",
                  {"name": ("string", "File name, e.g. 'renum.lsp'", True)}),
    "lisp.save": ("Save an AutoLISP routine to your lisp folder or the project's, for lisp_run. Refused when it can start "
                  "programs, delete or write files, reach the registry or network, change security settings or load other "
                  "code (startapp, vl-file-delete, vlax-create-object, load, setenv, (command \"SHELL\")...). Work on the drawing only.",
                  {"name": ("string", "File name ending in .lsp, no folder", True),
                   "source": ("string", "The AutoLISP code", True),
                   "scope": _SCOPE,
                   "overwrite": ("boolean", "Replace an existing file of that name")}),
    "lisp.run": ("Load a routine from lisp_list and optionally run one of its commands, typing the answers to its prompts. "
                 "Only files in the two lisp folders run; the scan is repeated first. Runs right after the reply and no result "
                 "comes back: check the drawing (query_list, doc_image). " + _RUN_NOTE,
                 {"name": ("string", "File name from lisp_list", True),
                  "command": ("string", "Command the file defines (defun c:NAME), e.g. 'NAME'; omit to only load it"),
                  "inputs": ("strings", "Answers typed to the command's prompts, one per line; '' is Enter"),
                  "sha256": ("string", "Checksum from lisp_read: refuses if the file changed since")}),
    "dynamo.list": ("List the Dynamo graphs (.dyn) in your dynamo folder (%APPDATA%\\Civil3DMcp\\dynamo) and the project's "
                    "(.civil3d-mcp\\dynamo; it wins on equal names): checksum, refused by the safety scan or not, and whether "
                    "this Civil 3D can run Dynamo scripts.", {}),
    "dynamo.read": ("Summarise a graph from dynamo_list: inputs (name, type, value), outputs, node kinds, the code in Code Blocks, "
                    "the functions it calls, and its checksum. Read it before running a graph you did not write in this chat.",
                    {"name": ("string", "File name, e.g. 'levels.dyn'", True)}),
    "dynamo.save": ("Save a Dynamo graph to your dynamo folder or the project's. Give 'code' (DesignScript, saved as one Code "
                    "Block node) or 'graph' (the whole .dyn JSON). Refused when it has Python nodes, custom nodes, packages, or "
                    "nodes that write or delete files, start programs or use the web. The AutoCAD creation nodes need every "
                    "argument, e.g. Autodesk.AutoCAD.DynamoNodes.Line.ByTwoPoints(Point.ByCoordinates(0,0,0), "
                    "Point.ByCoordinates(10,10,0), \"0\", Autodesk.AutoCAD.DynamoNodes.Document.Current.ModelSpace);",
                    {"name": ("string", "File name ending in .dyn, no folder", True),
                     "code": ("string", "DesignScript code for a single Code Block node"),
                     "graph": ("string", "Or: the whole .dyn file as JSON text"),
                     "description": ("string", "What the graph does (with 'code')"),
                     "scope": _SCOPE,
                     "overwrite": ("boolean", "Replace an existing file of that name")}),
    "dynamo.run": ("Run a Dynamo graph from dynamo_list with Civil 3D's own script runner (no Dynamo window; refused while one "
                   "is open). Re-scanned first, run from a private copy. 'inputs' sets the graph's input nodes by name (see "
                   "dynamo_read). Runs right after the reply: use wait for what Dynamo printed in the same call, or dynamo_result "
                   "later. " + _RUN_NOTE,
                   {"name": ("string", "File name from dynamo_list", True),
                    "inputs": ("object", "Values for input nodes by name, e.g. {\"Length\": 12.5, \"Label\": \"A1\"}"),
                    "sha256": ("string", "Checksum from dynamo_read: refuses if the file changed since"),
                    "wait": ("boolean", "Wait (up to 60 s) and return what Dynamo printed, instead of calling dynamo_result")}),
    "dynamo.code": ("Run DesignScript code once without saving a graph (one call instead of save + run + result): same safety "
                    "scan and run as dynamo_run. See dynamo_save for the code rules. " + _RUN_NOTE,
                    {"code": ("string", "DesignScript code", True),
                     "wait": ("boolean", "Wait (up to 60 s) and return what Dynamo printed")}),
    "dynamo.result": ("What Dynamo printed during a dynamo_run or dynamo_code: state (running, finished, failed), warnings, the "
                      "messages and roughly how many objects were added. Call again if it says running.",
                      {"run_id": ("string", "From the run's reply; omit for the latest of the last 5 runs")}),
    "encivil.info": ("The ENCivil plugin, when installed: version, commands (what each does, whether it changes the drawing) "
                     "and its config files (layer standards, sheet setup, design values).", {}),
    "encivil.run": ("Run an ENCivil command (from encivil_info), typing the answers to its prompts. Most start with a dry run or "
                    "a report: read what Civil 3D printed, tell the user and ask before the step that changes things. "
                    "ENC_TESTDATA opens a new drawing and is not run through Claude.",
                    {"command": ("string", "Command name, e.g. 'ENC_LAYER_STD'", True),
                     "inputs": ("strings", "Answers typed to its prompts, one per line; '' is Enter")}),
}
