# Fiber Optic System Blueprint Generator (FiberBlueprint)

CSC 461 final project, Track 1 
GitHub repository: https://github.com/SammW1026/Fiber-Project.git

FiberBlueprint draws printable blueprints of small and medium fiber optic (PON) networks.
You describe the network (pedestals, 1:2 to 1:32 splitters and the cables on each port),
either in the editor window or in a JSON file, and the program checks it for mistakes and
writes a multi-page PDF:

- **System overview** sheet(s): every splitter, grouped by pedestal and ordered by the port
  that feeds it, with the cables that link splitters (dashed when the cable runs between
  pedestals). Big networks split across several overview sheets with "continues on sheet N"
  references.
- **One detail sheet per splitter**: title block, numbered output ports in the standard
  12-fiber color code, cable labels and lengths, connectors, endpoints, spare ports and
  cross-references to the sheets that feed / are fed by this splitter.
- **Cable schedule**: a table of every cable (from splitter/port, fiber color, connector,
  destination, pedestal, length, notes) followed by cable count and length totals per pedestal.

## Required software

| Software | Version | Notes |
|---|---|---|
| Windows | 10 or 11 | The editor window uses Windows Forms. |
| .NET SDK | 8.0 or newer |
| Visual Studio 2022 (optional) | 17.8+ with ".NET desktop development" | Or run everything from a terminal. |
| A PDF viewer | any | To open the output. |

**Dependencies:** none beyond the .NET SDK. There are no NuGet packages: the PDF is written
by the project's own small PDF writer (`PdfWriter.cs`), JSON uses the built-in
`System.Text.Json`, and the editor uses Windows Forms, which ships with .NET on Windows.

## Setup

```
git clone https://github.com/SammW1026/Fiber-Project.git
cd Fiber-Project
dotnet build
```

(Or open `FiberBlueprint.sln` in Visual Studio and press Build.)

## How to run

### Editor window 

```
dotnet run                                   # opens the editor with a starter network
dotnet run -- --gui samples/demolarge.json   # opens the editor with a file
```

In Visual Studio pick **Editor window** from the Run button drop-down and press Run.

- Use **+ Pedestal / + Splitter / + Cable** (they add to whatever is selected in the tree),
  and edit the selected item in the Properties box. `Feeds` has a drop-down of splitter names.
- **Drag and drop** in the tree: drag a cable onto a splitter to move it, onto another cable
  of the same splitter to swap their ports; drag splitters onto pedestals; drag pedestals to reorder.
- **Fill spares** adds a cable to every free port of the selected splitter.
- The right side is a live preview of the real blueprint sheets (drawn by the same code as the
  PDF). Problems are listed underneath; double-click one to jump to it.
- **File > Export PDF** (Ctrl+E) writes the PDF; **File > Export current sheet as PNG** saves an image.

### Command line

```
dotnet run -- samples/demomedium.json output/demomedium.pdf
dotnet run -- samples/demohuge.json output/demohuge.pdf          (25 splitters, 3 overview sheets)
dotnet run -- samples/demolarge.json output/demolarge.pdf --png  (also one PNG per sheet)
dotnet run -- samples/demolarge.json output/x.pdf --no-overview --no-schedule
dotnet run -- --check samples/badfeedsloop.json                  (validate only)
dotnet run -- --new output/mynetwork.json                        (console question-and-answer builder)
```

Exit codes: 0 = OK, 1 = input invalid, 2 = usage or file error.

Other Visual Studio run profiles: Demo (medium / large / huge network), Validate only (bad
sample), Interactive builder (console).

## Tests

```
./run_tests.sh        (Git Bash)
.\run_tests.ps1       (PowerShell)
```

Both build the project and run 21 checks: 4 good networks (page counts), PNG export,
`--no-overview`, `--check`, 10 bad input files that must be rejected with the right message,
a missing file, an unknown option, and the console builder driven by a script
(`samples/builder_input.txt`) whose output is re-loaded and checked.

## Files

| File | What it does |
|---|---|
| `Program.cs` | Command-line options, loading/validating, starts the editor or the builder |
| `Models.cs` | `Network`, `Pedestal`, `Splitter`, `Cable` classes (the JSON format) |
| `NetworkFile.cs` | Load/save JSON |
| `Validator.cs` | All input checks (ratios, ports, labels, feeds, loops, unique names, lengths) |
| `Topology.cs` | Works out which splitter feeds which, depth, loops, port-order sort key |
| `BlueprintRenderer.cs` | Lays out and draws all sheets through the `ISheet` interface |
| `PdfWriter.cs` | `ISheet` interface + minimal PDF writer (`PdfPage`, `PdfDocument`) |
| `Gui/EditorForm.cs` | The editor window (tree, properties, drag and drop, preview, problems) |
| `Gui/GdiSheet.cs` | `ISheet` implementation that draws with GDI+ (preview and PNG export) |
| `Builder.cs` | Console question-and-answer builder |
| `samples/` | Demo networks, bad input files and the builder test script |
| `output/` | Generated PDFs/PNGs (created when you run the samples or tests) |

## Input format

```json
{
  "name": "Demo Colony Fiber",
  "revision": "B",
  "drawnBy": "Your name",
  "pedestals": [
    { "name": "Main Pedestal",
      "splitters": [
        { "name": "PON1 Primary", "ratio": 4, "input": "OLT port 1",
          "cables": [ { "port": 1, "label": "CBL#1-01", "feeds": "PON1_1", "lengthFt": 620 } ] },
        { "name": "PON1_1", "ratio": 16,
          "cables": [ { "port": 1, "label": "CBL#2-01", "endpoint": "House A",
                        "lengthFt": 180, "notes": "bored under driveway" } ] }
      ] }
  ]
}
```

- `ratio`: 2, 4, 8, 16 or 32. `port`: 1 to the ratio, each port used once.
- `feeds` (optional) names the downstream splitter a cable goes to; otherwise `endpoint` is required.
  The validator rejects unknown targets, splitters fed by two cables, feed loops and duplicate names.
- `connector` defaults to SC-APC. `lengthFt` and `notes` are optional (lengths must not be negative).
