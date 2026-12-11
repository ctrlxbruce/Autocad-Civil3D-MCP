# Changelog

## 1.4.0 (2026-12-11)

13 new tools (230 in total): AutoLISP routines and Dynamo graphs in trusted folders, the commands of the ENCivil plugin, and one list of all three.

**After updating:** close Civil 3D, run `install.bat` again, then restart Claude.

### New

- **AutoLISP**: `lisp_list`, `lisp_read`, `lisp_save` and `lisp_run`. Routines live in `%APPDATA%\Civil3DMcp\lisp`
  (all your work) or `.civil3d-mcp\lisp` in a project (wins on equal names). Only files in those folders run, never a
  path Claude supplies. A routine that uses something able to start programs, delete or write files, reach the registry
  or network, change security settings or load other code is refused when saved and again when run (a text scan, so a
  second line of defence, not a sandbox). `lisp_read` gives a checksum that `lisp_run` can require, so a file changed in
  between is refused. Civil 3D's `SECURELOAD` still applies and the MCP never changes it. `doc_run_command` still
  refuses AutoLISP.
- **ENCivil**: `encivil_info` (installed version, its commands with what each does and whether it changes the drawing,
  its config files) and `encivil_run` (runs a command from the bundle's manifest, typing the answers to its prompts).
  `ENC_TESTDATA` opens a new drawing, so it is refused.
- **Dynamo**: `dynamo_list`, `dynamo_read`, `dynamo_save`, `dynamo_run`, `dynamo_result`. Graphs live in
  `%APPDATA%\Civil3DMcp\dynamo` or `.civil3d-mcp\dynamo` in a project. `dynamo_run` uses Civil 3D's own
  `AeccRunDynamoScript` command (no Dynamo window) on a private copy, and can set the graph's input nodes by name.
  `dynamo_result` reports what Dynamo printed (finished or failed, warnings, the failing node). Python nodes, custom
  nodes, packages and nodes that write or delete files, start programs or use the web are refused when saved and again
  when run (a scan of the graph's JSON, not a sandbox).
- **`automation_list`**: LISP routines, Dynamo graphs and ENCivil commands in one short reply.
- **`dynamo_code`**: runs DesignScript once without saving a graph. `dynamo_run` and `dynamo_code` take `wait: true` (the
  server waits up to 60 s and returns what Dynamo printed), and every run has a `run_id` so `dynamo_result` can read back
  any of the last 5 runs.
- **Safer scans, now tested in CI**: the LISP and Dynamo scans moved to plain C# (`civil3d-plugin/Scan`) with 43 checks
  (`dotnet run --project civil3d-plugin.Tests`) that run on every push. The Dynamo scan now looks only at what a node
  runs (its function signature and code), not at the names people give nodes, so "Process alignments" is no longer refused.
- Dynamo results no longer cut Civil 3D's log file; a log file that only the run created is removed afterwards.
- **`scripts/selftest.py`**: a one-minute live check on a blank drawing. The installer now prints the installed plugin's
  version and checks it is the same file as the release.
- Shorter tool descriptions for the LISP, Dynamo and ENCivil tools (full mode ~32,200 tokens).
- The run tools ask for the drawing permission (`MCPALLOW`), appear in the audit log, are refused while a command is running,
  and end `doc_undo`'s list (Ctrl+Z in Civil 3D undoes them). `lisp_save` only writes a file, so it never asks.

### Tested

Civil 3D 2025, blank drawing: 26 live checks of the LISP and ENCivil tools and 28 of the Dynamo tools, all passed (7
dangerous routines and 5 dangerous graphs refused, a routine and a graph drew their lines, a graph input changed the
line's length, a failing node was reported, ENCivil's `ENC_ABOUT` ran and changed nothing). The 66 security, 17 preview, 10 verify-after-write,
8 undo and 13 permission / audit / API lookup checks still pass. Not tested: the ENCivil commands that change a
drawing, and a project-level lisp folder (the test drawing was unsaved).

## 1.3.0 (2026-12-04)

34 new tools (217 in total): Claude can look at the drawing, ask before editing it, and keep a record. Plus project
standards, drawing audit, comparisons, labels, junction geometry, data shortcuts, LandXML export and custom subassemblies.

**After updating:** close Civil 3D, run `install.bat` again, then restart Claude.

### New

- **Project standards**: global and per-project `rules.md` + `standards.json` (the project overrides the global).
  `standards_learn_from_dwg` reads an approved drawing (or template) in the background, read only, and reports its text
  styles and fonts, dimension and leader styles, layers, layouts and blocks, how much each is used, and a draft
  `rules.md`; `standards_save` stores what you approve; `standards_get` and `doc_info` show it to Claude;
  `standards_check` compares the open drawing with it (fonts, style values, layer properties and names, layout paper,
  ByLayer, text outside the standard). `doc_info` also returns the drawing's path.
- **Standards in action**: `standards_apply` creates or corrects the standard's text styles, layers and dimension styles
  in the open drawing (preview it first); a `defaults` block fills the standard's style and layer into tools when
  Claude doesn't name one (and says so); `skills_save` with scope `project` keeps a skill in the project's own folder;
  `standards_learn_from_pdf` reads fonts, text sizes, line weights and colours, page size and layer names from a PDF
  (needs `pypdf`, installed by `install.bat`).
- **Pictures**: `doc_image` returns a PNG of the current view, so Claude can look at what it drew.
- **Asks before the first change** to each drawing ("Allow Claude to edit this drawing?" in Civil 3D). `MCPALLOW`,
  `MCPREVOKE`, `install.bat -ReadOnly` (only tools that read are offered) and `install.bat -Confirm` (every change is
  previewed, then repeated after you agree). `CIVIL3D_MCP_ASK=0` turns the question off.
- **Audit log** of every change, refusal and Yes/No in `%LOCALAPPDATA%\Civil3DMcpudit.log`.
- **`code_api_lookup`**: look up classes, methods and properties of the loaded AutoCAD and Civil 3D API (marking static
  members) before writing C#.
- **Saved scripts**: `skills_save` / `skills_delete` keep a script that worked as your own skill, in
  `%APPDATA%\Civil3DMcp\skills`, found by `skills_search`.
- **Errors say what kind they are** (`ERROR [busy]`, `[permission]`, `[invalid_input]`...) and are marked as errors.
  Every request has an id, and after a timeout Claude asks what became of it, so a change is never sent twice.
- **Drawing audit and clean-up**: `doc_audit` (units, coordinate system, xrefs, out-of-date surfaces and corridors,
  duplicate and zero-length lines, purgeable definitions), `doc_purge`, `doc_standards_check` (layer names, text styles,
  ByLayer).
- **Comparisons**: `surface_compare_points` (against check points: mean, RMSE, worst points), `surface_compare_surfaces`
  (grid difference and histogram), `profile_compare` (as-built against design, station by station).
- **Labels**: `labels_surface_spot`, `labels_surface_slope`, `labels_station_offset`, `labels_note`, `labels_segment`.
- **Junction geometry**: `road_kerb_return` (simple or three-centred), `road_taper` (straight or reverse curve) and
  `road_turn_check` (a simplified off-tracking check, not a swept-path simulation).
- **Data shortcuts and LandXML**: `ds_status`, `ds_set_project`, `ds_publish`, `ds_create_reference`, and
  `landxml_export` (surfaces, alignments with profiles, COGO points to LandXML 1.2).
- **Offline Autodesk help**: `help_search` / `help_read` answer "how do I..." from the Civil 3D help installed on the PC.
- **Two Civil 3D at once**: the second one takes the next free port; `system_instances` lists them and
  `system_use_instance` picks one (Claude asks you when it can't tell).
- **Custom subassemblies**: `assembly_add_subassembly` takes a Subassembly Composer `.pkt` file, and `pkt_inspect`
  checks one and lists its parameters. Creating a new `.pkt` needs Subassembly Composer itself.

### Fixed

- `doc_audit` and the other reports read the drawing without a document lock, so they leave no empty undo steps.

### Tested

Civil 3D 2025, blank drawings: batch by batch, live. Edit permission 6 (the user said No: nothing changed, retry
refused, reads and previews worked) and 13 (picture, API lookup, saved skills, audit log); drawing audit, comparisons,
labels and junction tools 21; data shortcuts (read only), LandXML export, instances and help 15; custom `.pkt` 6;
project standards 14 (learned from Civil 3D's template and from a test drawing, wrong font and layer name caught)
and 12 more for applying standards, defaults in tools and a PDF plotted by Civil 3D. The 66
security, 17 preview, 10 verify-after-write and 8 undo checks still pass. Not tested: two Civil 3D at once (covered by
automated tests with two fake plugins), publishing data shortcuts, and the offline help (not installed on the test PC).
Civil 3D 2026 and 2027: the maintainer installed this release from GitHub on both and it worked; the full live
suite was run on Civil 3D 2025 only.

## 1.2.0 (2026-11-23)

Working side by side, safely: Claude only changes the drawing it looked at, can preview and undo its own changes,
waits for your dialogs and commands, and checks every change in the drawing itself. Plus a search mode that cuts
the tool list to about 1,100 tokens, and automated tests on GitHub.

**After updating:** close Civil 3D, run `install.bat` again, then restart Claude. The drawing lock needs the new
plugin and the new MCP server together; with only one of them updated everything still works, without the lock.

### New

- **`search` mode** (`install.bat -Mode search`): Claude starts with 10 tools (about 1,100 tokens instead of
  25,900) and still reaches all 183. It finds a tool by words with `tools_search` (for example "pipe slope" or
  "water main") and runs it by name with `tools_read` (read-only tools) or `tools_call` (tools that add, change or
  delete), so Claude can still ask before changing the drawing. Wrong names, missing or misspelt parameters are
  caught before anything reaches Civil 3D. `full` stays the default.
- **Drawing lock**: Claude only changes the drawing it last looked at (`doc_info` or `doc_summary`). If you
  switch to another drawing in the middle of a task, every tool that could change something is refused before it
  runs, nothing is changed, and Claude asks which drawing to work on. Read-only tools still answer, with a note
  that the drawing changed. Set `CIVIL3D_MCP_DRAWING_LOCK=0` to turn it off.
- **Preview (dry run)**: `doc_preview` runs any tool that changes the drawing, including a C# script, and
  reports what it would add, change and delete (type, handle, layer, name), then rolls everything back. Claude is
  told to preview big deletes and edits and ask before doing them. Tools that act outside the drawing (save, plot
  to PDF, command line, layout tabs, xrefs, system variables, CSV export) can't be previewed and say so. With an
  older Civil 3D plugin, which would ignore the preview flag, `doc_preview` refuses instead of running the tool.
- **Undo**: `doc_undo` takes back Claude's own last changes (`steps` for more than one), and only those. The
  plugin keeps a list of Claude's steps on top of Civil 3D's undo history for each drawing; when anything else
  changes the drawing (a command you run, Ctrl+Z, an edit in the Properties palette) or Claude uses the command
  line, a layout or a system variable, the list ends and `doc_undo` refuses and points you to Ctrl+Z. 183 tools.
- **Busy check**: while a dialog box is open in Civil 3D, a tool call now answers within two seconds with
  "Civil 3D is busy: the '...' dialog box is open" instead of waiting five minutes. While you are in the middle
  of a command (for example a LINE waiting for its next point), tools that would change the drawing are refused
  with the command's name; reading still works and your command keeps running.
- **Verify after write**: after every tool that changes the drawing, the plugin measures in the drawing itself
  what was added, changed and deleted (by type, with the new handles) and which settings changed (current layer,
  text style, linetype, LTSCALE...), then checks again after saving that new objects exist and deleted ones are
  gone. Claude gets one line, for example "Checked in the drawing after saving: added 1 Line (new handles D48)",
  or "nothing changed", or a WARNING when Civil 3D didn't keep a change.
- An unknown `CIVIL3D_MCP_MODE` now falls back to `full` with a warning in the MCP log.

### For contributors

- **CI**: GitHub Actions runs the Python tests (Python 3.10 and 3.13 on Windows) and `scripts/ci_checks.py`
  on every push and pull request: scripts stay ASCII and parse in Windows PowerShell 5.1, the release DLL holds
  no local folder paths, and `docs/tool-reference.md` matches the tools (`scripts/gen_tool_reference.py`).
  The C# plugin isn't built there (it needs Autodesk's DLLs); every tool is still matched to its C# handler.

### Fixed

- Every tool call, even one that only reads, left a step in Civil 3D's undo history (Civil 3D records one each
  time a program locks the drawing), so after Claude looked at the drawing you had to press Ctrl+Z several times
  to undo one change. Tools that only read or only send a command no longer lock the drawing, and the listing
  tools open it read-only; now each Ctrl+Z undoes one real change.
- A tool call made while a dialog box was open stayed queued after Claude had been told it timed out, and ran
  as soon as the dialog closed, so a retried change could happen twice. Calls that can't start are now taken
  back and never run.
- Tools could change the drawing in the middle of a command you were running, inside that command's undo step.
- A tool call that arrived while a command Claude had sent was still waiting to run (UNDO, ZOOM, the command
  line) could run first. The next call now waits until that exact command has run (Civil 3D's own hidden
  commands don't end the wait).

### Tested

Civil 3D 2025, two blank drawings: 12 live drawing-lock checks passed (after switching tabs, `drafting_line`,
`code_execute` and `doc_run_command` were refused and nothing was added; reads warned; after `doc_info` writes
worked again). 17 live preview checks passed: adding, deleting and moving lines, a new layer, a C# script and a
TIN surface were reported correctly and nothing was kept; save, command line and PDF plot were refused; a failing
call said so. Undo, live: one and two steps, a zoom and a preview in between, reads leaving no undo step, refusing after a
command-line command and after the user drew a polyline themselves (which was left alone): 12 checks, all
passed, also right after starting Civil 3D. The 66 security checks from 1.1.0 still pass. Verify after write, live: 10 checks passed (a line, a new current layer, a property change, a call that changed
nothing, a C# script, a read and a preview without a check line, deleting lines and a layer). Busy check, live: 9 checks passed (during a LINE command a read went through, a change and C# code were
refused at once and the LINE kept running; with the Text Style dialog open calls answered in 1.5 s; the refused
line never ran after the dialog closed). Search mode was run live (find, draw, measure,
delete) as well as in the automated tests.

## 1.1.0 (2026-11-19)

24 new tools (181 in total) and a security fix. Several ideas came from [Jjo37/new-acad](https://github.com/Jjo37/new-acad) (MIT).

**After updating:** close Civil 3D, run `install.bat` again, then fully quit and reopen Claude Desktop (or start a new
Claude Code session). An older MCP server can't talk to the new plugin ("Missing or wrong token").

### Security

Please update. In 1.0.0 a web page open in your browser could send commands to the plugin while Civil 3D was
running, and through `doc_run_command` start programs on your PC.

- **Secret token on every request.** The plugin makes a new random token each time it starts and saves it where only
  your Windows user can read it (`%LOCALAPPDATA%\Civil3DMcp\`). The MCP server sends it with every call. A request
  without it is refused, and a connection that doesn't start with a plain MCP request (such as a browser's HTTP
  request) is closed at once.
- **`doc_run_command`** refuses commands that start programs or open outside files (`SHELL`, `START`, `BROWSER`…),
  load code (`NETLOAD`, `APPLOAD`, `SCRIPT`, VBA), and `QUIT`. AutoLISP is refused unless Civil 3D is started with
  `CIVIL3D_MCP_ALLOW_LISP=1`.
- **`doc_set_sysvar`** can't change security settings (`SECURELOAD`, `TRUSTEDPATHS`, `TRUSTEDDOMAINS`…).
- **`doc_save`** only accepts a plain `.dwg` path. A path with quotes or line breaks could add commands.
- **Code check** now reads the names the C# compiler resolves, not just the text, so aliases and reflection no
  longer get around it. Scripts can't start programs, write, move or delete files, use the network, registry or
  native code, call methods through reflection or `dynamic`, send text to the command line, or reach the plugin's
  own classes. Reading files and all drawing work still work.
- **Tool labels**: every tool is marked read-only (58), adds objects only (78) or can change or delete existing
  objects (45), so Claude Desktop and Claude Code can ask before the risky ones.

### New

- **Sewer and storm design checks**: `pipes_hydraulics` (Manning full-flow capacity, velocity, normal depth and
  d/D for each pipe from design flows in L/s, plus a simplified hydraulic grade line and manhole freeboard) and
  `pipes_qc` (cover to the pipe's outer top, minimum and maximum slope, unconnected pipe ends, sumps above the
  lowest invert, rims that don't match the ground).
- **Hydrology**: `hydrology_rational` (Q = C·i·A, weighted C, areas or a boundary), `hydrology_time_of_concentration`
  (Kirpich, California / IRC:SP:13, FAA), `hydrology_catchment_area`, `hydrology_low_point`, `hydrology_flow_path`
  (water-drop path on a surface).
- **Pressure (water) networks**: `pressure_parts_lists`, `pressure_network_create`, `pressure_add_pipe` (depth
  from cover), `pressure_add_fitting`, `pressure_add_appurtenance`, `pressure_check_cover`. See the limitation below.
- **Stock subassemblies**: `assembly_list_stock`, `assembly_add_subassembly` (left, right or both sides, with
  parameters, hooked to another subassembly's point code such as ETW), `assembly_subassembly_params`,
  `assembly_info`. Corridors now get real cross sections.
- **Quantities and cost**: `qty_pipe_lengths` (pipe lengths by size and part counts, gravity and pressure),
  `qty_earthwork` (cut and fill of every volume surface), `qty_cost_estimate` (your own items and rates per part
  name applied to the pipe networks, optional CSV).
- **Road checks**: `qc_stopping_distance` (AASHTO or IRC), `qc_profile_k_values` (vertical curve K and length
  against the minimum for the design speed), `qc_alignment` (curve radii against the minimum for the speed).
- **`doc_summary`**: a short overview of a large drawing (object types, layers, extents, where things are,
  Civil objects, xrefs, layouts), so Claude doesn't have to list everything.
- **Big results are trimmed**: replies over 60,000 characters are shortened (long lists cut, with a note saying
  how many items were left out) instead of filling Claude's context. Set `CIVIL3D_MCP_MAX_RESULT_CHARS` to change it.
- `points_import` reads files that use a decimal comma (`1234,56`), detecting it automatically, and names the
  line when a value isn't a number.

### Fixed

- Pressure networks were never found by name: the lookup called an extension method as if it were an instance
  method. Every tool that takes a network name now finds pressure networks.
- `corridor_create` without a start and end ran past the end of the profile, where the corridor dropped to
  elevation 0 and inflated cut volumes. It now defaults to the stations the alignment and profile both cover.
- `corridor_add_surface` returned an empty surface; it now rebuilds the surface and reports its point count, or
  a warning when it has no points.
- The `import_csv` and `eg_from_csv` skill templates didn't compile: they called `ImportPoints` on the drawing's
  point collection, but in Civil 3D 2025 it is a static method (`CogoPointCollection.ImportPoints`).
- The plugin package declares Civil 3D 2025 and 2026 only. Civil 3D 2027 runs on .NET 10 and would fail to load
  this .NET 8 build.

### Known limitation

On Civil 3D 2025.0.1 with the stock metric pressure catalogs, Civil 3D refuses to add pressure pipes, fittings
and appurtenances, both through the API and in its own Pressure Network Creation Tools. The pressure tools now
explain this and suggest what to try (update Civil 3D, another pressure catalog). `pressure_check_cover`,
`pressure_network_info` and `qty_pipe_lengths` work on pressure networks drawn in Civil 3D.

### Tested

Civil 3D 2025 (Metric), blank drawing from the NCS template: 47 live checks of the new tools, all passed (for
example a 200 mm pipe at 1 % carries 32.8 L/s full, matching Manning by hand). Adding pressure parts could not be
tested (above); Civil 3D 2026 is not tested yet.

Security, live on Civil 3D 2025: 66 checks, all passed. A browser-style HTTP request, a request without a token and
one with a wrong token are refused; 8 dangerous commands (shell, LISP, NETLOAD, VBA, QUIT…) and 2 security
variables are blocked while normal commands and variables still work; a `doc_save` path with a line break is
refused; 18 unsafe scripts are refused (programs,
file writes, reflection, `dynamic`, network, registry, command line, the plugin's own classes) while 9 normal ones
run; all 18 skill templates compile and pass the code check.

## 1.0.0 (2026-11-14)

First public release.

### What's included

- **157 ready-made tools** for Civil 3D 2025 / 2026: drafting, modify, layers, annotation and all 9 dimension
  types, blocks, layouts and PDF plotting, COGO points and CSV import, surfaces (analysis, volumes), alignments,
  profiles, corridors, sections, gravity pipe networks and Civil styles.
- **Code execution**: Claude writes C# that runs inside Civil 3D with the full .NET API (`code_query` is read-only,
  `code_execute` commits), starting from a library of tested templates in `skills/`.
- **Three modes** to control token use: `full` (157 tools), `lean` (32) and `code` (8).
- **One-step installer** (`install.bat`): installs the plugin into the Civil 3D autoloader, creates a private
  Python environment, and connects Claude Desktop and Claude Code. Also `uninstall.bat`.
- **Install from Claude Code in one message**: "Install this repo: https://github.com/ctrlxbruce/Autocad-Civil3D-MCP"
  (instructions for the assistant are in `CLAUDE.md`).
- **`/civil3d` skill** for Claude Code: checks the connection, sums up the drawing, then works side by side.

### Fixed during release testing (Civil 3D 2025)

- `surface_analysis` always returned an empty list: it called an API method that doesn't exist in Civil 3D 2025.
  It now builds equal elevation or slope bands, saves them on the surface and returns them. Unknown `kind` values
  now raise an error instead of being ignored.
- `pipes_add_pipe` treated `start_invert` / `end_invert` as the pipe centreline, so inverts were off by half the
  pipe height. The reply now includes the inverts and whether the pipe falls from start to end.
- `pipes_add_pipe` connected pipes to structures before setting their elevations, so manhole sumps were computed
  from a pipe at elevation 0. Pipes are now connected after their inverts and slope are set.
- Pipe and structure tools no longer hide failures: settings that can't be applied come back as `warnings`, and
  a pipe left at elevation 0 is flagged.
- `pipes_interference_check` sent a command name that doesn't exist; it now starts `AeccCreateInterferenceCheck`.
- Code execution couldn't compile scripts that use `Pipe`, `Structure` or `Network` when they ran before Civil 3D
  had loaded its AEC base library. References are now refreshed when new assemblies load.
- The tool descriptions and docs named Civil 3D commands that don't exist (`SetNetworkCatalog`, `LandXMLIn`,
  `CreateSurfaceFromCorridor`) and the wrong ribbon tab for the pipe catalog. Corrected to `AeccSetNetworkCatalog`,
  `AeccLandXMLIn` and Home tab → Create Design → Pipe Network → Set Pipe Network Catalog.
- Release builds no longer embed the builder's local folder path in the DLL.
- The installer didn't connect current Microsoft Store builds of Claude Desktop, which keep their settings in
  `%LOCALAPPDATA%\Claude-Data\...`. It now writes there and skips folders that Claude Desktop has abandoned
  (marked `.user-data-left`). The uninstaller cleans all of them.
- Installing from a deeply nested folder failed while creating the Python environment, because some pip files
  passed Windows' 260-character path limit. The installer now falls back to `%LOCALAPPDATA%\Civil3DMcp\venv`,
  and the uninstaller removes that folder too.

### Tested

Civil 3D 2025 (Metric): 143 live tool calls across every group, gravity pipe networks in a drawing from the
Metric NCS template, the installer and uninstaller (sandbox and real PC), and Claude side by side with Civil 3D in
both the Claude Desktop chat and Claude Code.
Not yet tested: Civil 3D 2026, pressure networks, xrefs and DWG import. See the README's
[Known limitations](README.md#known-limitations).
