using System.Text.Json;
using System.Text.RegularExpressions;

namespace FiberBlueprint.Gui;

// The graphical editor (run with --gui, or start the program with no arguments).
//   left:   tree of pedestals > splitters > cables (drag and drop to move things)
//           and a property grid for the selected item
//   right:  live preview of the blueprint sheets, drawn by the same code as the PDF
//   bottom: problems found by the Validator (double-click one to jump to it)
// It reuses NetworkFile, Validator, Topology and BlueprintRenderer unchanged.
public class EditorForm : Form
{
    Network net = null!;
    string? filePath;
    bool dirty;
    readonly RenderOptions renderOpts = new();

    // Controls
    readonly TreeView tree = new() { Dock = DockStyle.Fill, HideSelection = false, AllowDrop = true, ShowNodeToolTips = true };
    readonly PropertyGrid props = new() { Dock = DockStyle.Fill, ToolbarVisible = false, HelpVisible = true };
    readonly PreviewPanel preview = new() { Dock = DockStyle.Fill };
    readonly ComboBox sheetBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
    readonly ListBox problems = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    readonly Label problemsHeader = new() { Dock = DockStyle.Top, Height = 24, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(4, 0, 0, 0) };
    readonly ToolStripStatusLabel status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly ImageList icons = new() { ImageSize = new Size(16, 16), ColorDepth = ColorDepth.Depth32Bit };
    readonly System.Windows.Forms.Timer refreshTimer = new() { Interval = 200 };

    // Last good rendering, kept on screen while the network has problems.
    List<GdiSheet> sheets = new();
    List<SheetInfo> sheetInfo = new();
    List<string> errors = new();
    TreeNode? dropHighlight;

    public EditorForm(string? openPath = null)
    {
        SuspendLayout();
        // Sizes below are written for 96 DPI; WinForms scales them for the actual screen.
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Fiber Blueprint Editor";
        Size = new Size(1400, 860);
        MinimumSize = new Size(800, 500);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        Font = new Font("Segoe UI", 9f);

        BuildIcons();
        BuildLayout();
        ResumeLayout(false);
        PerformLayout();
        refreshTimer.Tick += (_, _) => { refreshTimer.Stop(); Revalidate(); };

        if (openPath != null && File.Exists(openPath)) LoadFile(openPath);
        else SetNetwork(StarterNetwork(), null);
    }

    // ---------------- layout ----------------

    void BuildLayout()
    {
        var menu = new MenuStrip();
        var file = new ToolStripMenuItem("&File");
        file.DropDownItems.AddRange(new ToolStripItem[]
        {
            Item("&New", Keys.Control | Keys.N, (_, _) => NewFile()),
            Item("&Open...", Keys.Control | Keys.O, (_, _) => OpenFile()),
            Item("&Save", Keys.Control | Keys.S, (_, _) => Save(false)),
            Item("Save &As...", Keys.Control | Keys.Shift | Keys.S, (_, _) => Save(true)),
            new ToolStripSeparator(),
            Item("&Export PDF...", Keys.Control | Keys.E, (_, _) => ExportPdf()),
            Item("Export current sheet as &PNG...", Keys.None, (_, _) => ExportPng()),
            new ToolStripSeparator(),
            Item("E&xit", Keys.None, (_, _) => Close()),
        });
        var edit = new ToolStripMenuItem("&Edit");
        edit.DropDownItems.AddRange(new ToolStripItem[]
        {
            Item("Add &pedestal", Keys.Control | Keys.D1, (_, _) => AddPedestal()),
            Item("Add &splitter", Keys.Control | Keys.D2, (_, _) => AddSplitter()),
            Item("Add &cable", Keys.Control | Keys.D3, (_, _) => AddCable()),
            Item("&Fill spare ports with cables", Keys.None, (_, _) => FillSpares()),
            new ToolStripSeparator(),
            Item("Move &up", Keys.Alt | Keys.Up, (_, _) => MoveSelected(-1)),
            Item("Move &down", Keys.Alt | Keys.Down, (_, _) => MoveSelected(+1)),
            Item("&Delete", Keys.None, (_, _) => DeleteSelected()),
        });
        var view = new ToolStripMenuItem("&View");
        var ov = new ToolStripMenuItem("Include &overview sheet(s)") { Checked = true, CheckOnClick = true };
        ov.CheckedChanged += (_, _) => { renderOpts.Overview = ov.Checked; Revalidate(); };
        var sch = new ToolStripMenuItem("Include cable &schedule") { Checked = true, CheckOnClick = true };
        sch.CheckedChanged += (_, _) => { renderOpts.Schedule = sch.Checked; Revalidate(); };
        view.DropDownItems.AddRange(new ToolStripItem[] { ov, sch });
        var help = new ToolStripMenuItem("&Help");
        help.DropDownItems.Add(Item("&How to use", Keys.F1, (_, _) => ShowHelp()));
        menu.Items.AddRange(new ToolStripItem[] { file, edit, view, help });

        var tools = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(4, 2, 4, 2) };
        tools.Items.AddRange(new ToolStripItem[]
        {
            ToolButton("New", (_, _) => NewFile()), ToolButton("Open", (_, _) => OpenFile()), ToolButton("Save", (_, _) => Save(false)),
            new ToolStripSeparator(),
            ToolButton("+ Pedestal", (_, _) => AddPedestal()), ToolButton("+ Splitter", (_, _) => AddSplitter()),
            ToolButton("+ Cable", (_, _) => AddCable()), ToolButton("Fill spares", (_, _) => FillSpares()),
            new ToolStripSeparator(),
            ToolButton("Up", (_, _) => MoveSelected(-1)), ToolButton("Down", (_, _) => MoveSelected(+1)), ToolButton("Delete", (_, _) => DeleteSelected()),
            new ToolStripSeparator(),
            ToolButton("Export PDF", (_, _) => ExportPdf()),
        });

        // Left side: tree over property grid.
        tree.ImageList = icons;
        tree.AfterSelect += (_, _) => OnSelect();
        tree.ItemDrag += (_, e) => { if (e.Item is TreeNode n && n.Tag is not Network) DoDragDrop(n, DragDropEffects.Move); };
        tree.DragOver += Tree_DragOver;
        tree.DragDrop += Tree_DragDrop;
        tree.DragLeave += (_, _) => SetDropHighlight(null);
        tree.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete) { DeleteSelected(); e.Handled = true; } };
        props.PropertyValueChanged += Props_ValueChanged;

        var left = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        left.Panel1.Controls.Add(tree);
        left.Panel1.Controls.Add(Header("Network  (drag items to move them)"));
        left.Panel2.Controls.Add(props);
        left.Panel2.Controls.Add(Header("Properties"));

        // Right side: sheet picker + preview over problems list.
        var prev = new Button { Text = "<", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(30, 0) };
        var next = new Button { Text = ">", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(30, 0) };
        prev.Click += (_, _) => { if (sheetBox.SelectedIndex > 0) sheetBox.SelectedIndex--; };
        next.Click += (_, _) => { if (sheetBox.SelectedIndex < sheetBox.Items.Count - 1) sheetBox.SelectedIndex++; };
        sheetBox.SelectedIndexChanged += (_, _) => ShowSheet(sheetBox.SelectedIndex);
        var sheetBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false, Padding = new Padding(4, 3, 0, 3) };
        sheetBar.Controls.AddRange(new Control[] { new Label { Text = "Sheet:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 4, 0) }, prev, sheetBox, next });
        foreach (Control c in sheetBar.Controls) c.Anchor = AnchorStyles.Left;

        problems.DoubleClick += (_, _) => JumpToProblem();
        var right = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        right.Panel1.Controls.Add(preview);
        right.Panel1.Controls.Add(sheetBar);
        right.Panel2.Controls.Add(problems);
        right.Panel2.Controls.Add(problemsHeader);

        var main = new SplitContainer { Dock = DockStyle.Fill };
        main.Panel1.Controls.Add(left);
        main.Panel2.Controls.Add(right);

        var statusStrip = new StatusStrip();
        statusStrip.Items.Add(status);

        Controls.Add(main);
        Controls.Add(tools);
        Controls.Add(menu);
        Controls.Add(statusStrip);
        MainMenuStrip = menu;

        // Fit small screens, then place the dividers by proportion once the size is final.
        Load += (_, _) =>
        {
            var wa = Screen.FromControl(this).WorkingArea;
            if (Width > wa.Width || Height > wa.Height) WindowState = FormWindowState.Maximized;
        };
        Shown += (_, _) =>
        {
            main.SplitterDistance = (int)(main.Width * 0.31);
            left.SplitterDistance = (int)(left.Height * 0.55);
            right.SplitterDistance = right.Height - Math.Max(90, right.Height / 6);
        };
    }

    static Label Header(string text) => new()
    {
        Text = text, Dock = DockStyle.Top, Height = 24, TextAlign = ContentAlignment.MiddleLeft,
        Padding = new Padding(4, 0, 0, 0), BackColor = SystemColors.ControlLight, Font = new Font("Segoe UI", 9f, FontStyle.Bold),
    };

    static ToolStripMenuItem Item(string text, Keys keys, EventHandler onClick) =>
        new(text, null, onClick) { ShortcutKeys = keys };

    static ToolStripButton ToolButton(string text, EventHandler onClick) =>
        new(text, null, onClick) { DisplayStyle = ToolStripItemDisplayStyle.Text };

    // Small drawn icons: network, pedestal, splitter, and one swatch per fiber color for cables.
    void BuildIcons()
    {
        Bitmap Icon(Action<Graphics> draw)
        {
            var b = new Bitmap(16, 16);
            using var g = Graphics.FromImage(b);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            draw(g);
            return b;
        }
        icons.Images.Add("network", Icon(g => { g.FillRectangle(Brushes.Black, 1, 2, 14, 12); g.FillRectangle(Brushes.White, 3, 6, 10, 2); }));
        icons.Images.Add("pedestal", Icon(g => { using var p = new Pen(Color.DimGray, 1.4f) { DashPattern = new[] { 2f, 1.5f } }; g.DrawRectangle(p, 1, 2, 13, 11); }));
        icons.Images.Add("splitter", Icon(g =>
        {
            g.DrawLine(Pens.Black, 1, 8, 6, 8);
            g.FillRectangle(Brushes.White, 6, 2, 4, 12); g.DrawRectangle(Pens.Black, 6, 2, 4, 12);
            g.DrawLine(Pens.Black, 10, 4, 15, 4); g.DrawLine(Pens.Black, 10, 8, 15, 8); g.DrawLine(Pens.Black, 10, 12, 15, 12);
        }));
        for (int i = 0; i < 12; i++)
        {
            var (r, gg, b) = BlueprintRenderer.FiberColors[i];
            var c = Color.FromArgb((int)(r * 255), (int)(gg * 255), (int)(b * 255));
            icons.Images.Add($"fiber{i}", Icon(g =>
            {
                using var br = new SolidBrush(c);
                g.FillRectangle(br, 2, 3, 12, 10);
                g.DrawRectangle(Pens.Gray, 2, 3, 12, 10);
            }));
        }
    }

    // ---------------- network / file ----------------

    static Network StarterNetwork() => new()
    {
        Name = "New Fiber Network",
        Revision = "A",
        DrawnBy = Environment.UserName,
        Pedestals =
        {
            new Pedestal
            {
                Name = "Main Pedestal",
                Splitters = { new Splitter { Name = "PON1 Primary", Ratio = 4, Input = "OLT port 1" } },
            },
        },
    };

    void SetNetwork(Network n, string? path)
    {
        net = n;
        filePath = path;
        dirty = false;
        SplitterNameConverter.Current = net;
        RebuildTree(net);
        Revalidate();
        UpdateTitle();
    }

    void UpdateTitle() =>
        Text = $"Fiber Blueprint Editor - {(filePath == null ? "untitled" : Path.GetFileName(filePath))}{(dirty ? " *" : "")}";

    void MarkDirty()
    {
        dirty = true;
        UpdateTitle();
        refreshTimer.Stop();
        refreshTimer.Start();
    }

    bool ConfirmDiscard()
    {
        if (!dirty) return true;
        var r = MessageBox.Show(this, "Save changes to the current network first?", "Fiber Blueprint",
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (r == DialogResult.Cancel) return false;
        return r == DialogResult.No || Save(false);
    }

    void NewFile()
    {
        if (ConfirmDiscard()) SetNetwork(StarterNetwork(), null);
    }

    void OpenFile()
    {
        if (!ConfirmDiscard()) return;
        using var dlg = new OpenFileDialog { Filter = "Network files (*.json)|*.json|All files (*.*)|*.*" };
        if (filePath != null) dlg.InitialDirectory = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (dlg.ShowDialog(this) == DialogResult.OK) LoadFile(dlg.FileName);
    }

    void LoadFile(string path)
    {
        try
        {
            var n = NetworkFile.Load(path) ?? throw new JsonException("the file is empty");
            SetNetwork(n, path);
            status.Text = $"Opened {path}";
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Could not open '{path}':\n{ex.Message}", "Open", MessageBoxButtons.OK, MessageBoxIcon.Error);
            if (net == null) SetNetwork(StarterNetwork(), null);
        }
    }

    bool Save(bool saveAs)
    {
        string? path = filePath;
        if (saveAs || path == null)
        {
            using var dlg = new SaveFileDialog { Filter = "Network files (*.json)|*.json", FileName = SafeName(net.Name) + ".json" };
            if (dlg.ShowDialog(this) != DialogResult.OK) return false;
            path = dlg.FileName;
        }
        try
        {
            NetworkFile.Save(net, path);
            filePath = path;
            dirty = false;
            UpdateTitle();
            status.Text = $"Saved {path}" + (errors.Count > 0 ? $" (still has {errors.Count} problem(s))" : "");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Could not save:\n{ex.Message}", "Save", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    static string SafeName(string s)
    {
        var bad = Path.GetInvalidFileNameChars();
        var clean = new string(s.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim();
        return clean.Length == 0 ? "network" : clean;
    }

    bool CheckValidFor(string action)
    {
        if (errors.Count == 0) return true;
        MessageBox.Show(this, $"Fix these problem(s) before you {action}:\n\n- " + string.Join("\n- ", errors.Take(12)) +
            (errors.Count > 12 ? $"\n...and {errors.Count - 12} more" : ""), "Fiber Blueprint", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return false;
    }

    void ExportPdf()
    {
        Revalidate();
        if (!CheckValidFor("export the PDF")) return;
        using var dlg = new SaveFileDialog
        {
            Filter = "PDF files (*.pdf)|*.pdf",
            FileName = filePath != null ? Path.ChangeExtension(Path.GetFileName(filePath), ".pdf") : SafeName(net.Name) + ".pdf",
        };
        if (filePath != null) dlg.InitialDirectory = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            int pages = BlueprintRenderer.Render(net, dlg.FileName, renderOpts);
            status.Text = $"Wrote {dlg.FileName} ({pages} page(s))";
            if (MessageBox.Show(this, $"Wrote {pages} page(s). Open the PDF now?", "Export PDF",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
        }
        catch (IOException ex)
        {
            MessageBox.Show(this, $"Could not write the PDF ({ex.Message}). Is it open in a PDF viewer?", "Export PDF",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    void ExportPng()
    {
        int i = sheetBox.SelectedIndex;
        if (i < 0 || i >= sheets.Count) return;
        using var dlg = new SaveFileDialog { Filter = "PNG image (*.png)|*.png", FileName = $"{SafeName(net.Name)}-sheet{i + 1}.png" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        sheets[i].SavePng(dlg.FileName, 2.5f);
        status.Text = $"Wrote {dlg.FileName}";
    }

    void ShowHelp() => MessageBox.Show(this,
        "Build the network in the tree on the left:\n\n" +
        "- Use + Pedestal, + Splitter and + Cable (they add to whatever is selected).\n" +
        "- Edit the selected item in the Properties box. Feeds has a drop-down of splitter names:\n" +
        "  pick one to make the cable feed that splitter, leave it blank for a drop cable.\n" +
        "- Drag a cable onto a splitter to move it there, or onto another cable on the same\n" +
        "  splitter to swap their ports. Drag splitters onto pedestals, and pedestals to reorder.\n" +
        "- 'Fill spares' adds a cable to every free port of the selected splitter.\n\n" +
        "The preview on the right redraws as you type. Problems are listed underneath;\n" +
        "double-click one to jump to it. Export PDF when there are no problems.",
        "How to use", MessageBoxButtons.OK, MessageBoxIcon.Information);

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!ConfirmDiscard()) e.Cancel = true;
        base.OnFormClosing(e);
    }

    // ---------------- tree ----------------

    void RebuildTree(object? select)
    {
        var expanded = new HashSet<object>();
        void Collect(TreeNodeCollection nodes)
        {
            foreach (TreeNode n in nodes) { if (n.IsExpanded && n.Tag != null) expanded.Add(n.Tag); Collect(n.Nodes); }
        }
        bool first = tree.Nodes.Count == 0;
        Collect(tree.Nodes);

        tree.BeginUpdate();
        tree.Nodes.Clear();
        var root = NewNode(net);
        tree.Nodes.Add(root);
        foreach (var ped in net.Pedestals)
        {
            var pn = NewNode(ped);
            root.Nodes.Add(pn);
            foreach (var sp in ped.Splitters)
            {
                var sn = NewNode(sp);
                pn.Nodes.Add(sn);
                foreach (var c in sp.Cables.OrderBy(c => c.Port)) sn.Nodes.Add(NewNode(c));
                if (expanded.Contains(sp)) sn.Expand();
            }
            if (first || expanded.Contains(ped)) pn.Expand();
        }
        root.Expand();
        tree.EndUpdate();

        var target = select != null ? FindNode(select) : null;
        tree.SelectedNode = target ?? root;
        target?.EnsureVisible();
    }

    TreeNode NewNode(object tag)
    {
        var n = new TreeNode { Tag = tag };
        RefreshNode(n);
        return n;
    }

    void RefreshNode(TreeNode n)
    {
        string key;
        switch (n.Tag)
        {
            case Network nw:
                n.Text = $"{(string.IsNullOrWhiteSpace(nw.Name) ? "(no name)" : nw.Name)}   rev {nw.Revision}";
                key = "network";
                break;
            case Pedestal p:
                n.Text = string.IsNullOrWhiteSpace(p.Name) ? "(unnamed pedestal)" : p.Name;
                key = "pedestal";
                break;
            case Splitter s:
                n.Text = $"{(string.IsNullOrWhiteSpace(s.Name) ? "(unnamed)" : s.Name)}   1:{s.Ratio}   [{s.Cables.Count}/{s.Ratio} used]";
                key = "splitter";
                break;
            case Cable c:
                string to = string.IsNullOrWhiteSpace(c.Feeds) ? c.Endpoint : $"=> {c.Feeds}";
                n.Text = $"p{c.Port}  {c.Label}   {to}" + (c.LengthFt is double ft ? $"   ({ft:#,0.#} ft)" : "");
                key = c.Port >= 1 ? $"fiber{(c.Port - 1) % 12}" : "fiber5";
                n.ToolTipText = $"Port {c.Port} ({(c.Port >= 1 ? BlueprintRenderer.FiberNames[(c.Port - 1) % 12] : "?")} fiber)" +
                                (string.IsNullOrWhiteSpace(c.Notes) ? "" : $"\n{c.Notes}");
                break;
            default:
                return;
        }
        n.ImageKey = n.SelectedImageKey = key;
    }

    void RefreshAllNodes()
    {
        void Walk(TreeNodeCollection nodes) { foreach (TreeNode n in nodes) { RefreshNode(n); Walk(n.Nodes); } }
        Walk(tree.Nodes);
    }

    TreeNode? FindNode(object tag)
    {
        TreeNode? Walk(TreeNodeCollection nodes)
        {
            foreach (TreeNode n in nodes)
            {
                if (ReferenceEquals(n.Tag, tag)) return n;
                var f = Walk(n.Nodes);
                if (f != null) return f;
            }
            return null;
        }
        return Walk(tree.Nodes);
    }

    object? Selected => tree.SelectedNode?.Tag;

    Pedestal? PedestalOf(object? o) => o switch
    {
        Pedestal p => p,
        Splitter s => net.Pedestals.FirstOrDefault(p => p.Splitters.Contains(s)),
        Cable c => net.Pedestals.FirstOrDefault(p => p.Splitters.Any(s => s.Cables.Contains(c))),
        _ => null,
    };

    Splitter? SplitterOf(object? o) => o switch
    {
        Splitter s => s,
        Cable c => net.Pedestals.SelectMany(p => p.Splitters).FirstOrDefault(s => s.Cables.Contains(c)),
        _ => null,
    };

    void OnSelect()
    {
        props.SelectedObject = Selected;
        // Show the sheet that matches the selection.
        var sp = SplitterOf(Selected);
        int idx = sp != null ? sheetInfo.FindIndex(s => s.Splitter == sp) : 0;
        if (idx >= 0 && idx < sheetBox.Items.Count && sheetBox.SelectedIndex != idx) sheetBox.SelectedIndex = idx;
    }

    void Props_ValueChanged(object? s, PropertyValueChangedEventArgs e)
    {
        // Renaming a splitter keeps cables that feed it pointing at it.
        if (props.SelectedObject is Splitter && e.ChangedItem?.PropertyDescriptor?.Name == nameof(Splitter.Name)
            && e.OldValue is string oldName && !string.IsNullOrWhiteSpace(oldName))
        {
            var newName = ((Splitter)props.SelectedObject).Name;
            foreach (var c in AllCables().Where(c => string.Equals(c.Feeds, oldName, StringComparison.OrdinalIgnoreCase)))
                c.Feeds = newName;
        }
        if (props.SelectedObject is Cable && e.ChangedItem?.PropertyDescriptor?.Name == nameof(Cable.Port))
            RebuildTree(props.SelectedObject); // keep cables in port order
        else
            RefreshAllNodes();
        MarkDirty();
    }

    IEnumerable<Cable> AllCables() => net.Pedestals.SelectMany(p => p.Splitters).SelectMany(s => s.Cables);

    // ---------------- editing ----------------

    string UniqueSplitterName(string prefix)
    {
        var names = net.Pedestals.SelectMany(p => p.Splitters).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; ; i++) if (!names.Contains($"{prefix}{i}")) return $"{prefix}{i}";
    }

    void AddPedestal()
    {
        var names = net.Pedestals.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int i = net.Pedestals.Count + 1;
        while (names.Contains($"Pedestal {i}")) i++;
        var ped = new Pedestal { Name = $"Pedestal {i}" };
        var after = PedestalOf(Selected);
        net.Pedestals.Insert(after != null ? net.Pedestals.IndexOf(after) + 1 : net.Pedestals.Count, ped);
        RebuildTree(ped);
        status.Text = "Added a pedestal. Add a splitter to it next (+ Splitter).";
        MarkDirty();
    }

    void AddSplitter()
    {
        var ped = PedestalOf(Selected) ?? net.Pedestals.LastOrDefault();
        if (ped == null) { AddPedestal(); ped = net.Pedestals.Last(); }
        var sp = new Splitter { Name = UniqueSplitterName("PON1_"), Ratio = 16 };
        var after = Selected as Splitter ?? SplitterOf(Selected);
        int at = after != null && ped.Splitters.Contains(after) ? ped.Splitters.IndexOf(after) + 1 : ped.Splitters.Count;
        ped.Splitters.Insert(at, sp);
        RebuildTree(sp);
        status.Text = $"Added splitter {sp.Name} to {ped.Name}. Set a cable's Feeds to {sp.Name} to connect it.";
        MarkDirty();
    }

    Cable? NewCable(Splitter sp)
    {
        int port = Enumerable.Range(1, Math.Max(0, sp.Ratio)).FirstOrDefault(p => sp.Cables.All(c => c.Port != p));
        if (port == 0) return null;
        int spNo = net.Pedestals.SelectMany(p => p.Splitters).ToList().IndexOf(sp) + 1;
        var cable = new Cable { Port = port, Label = $"CBL#{spNo}-{port:00}", Endpoint = "TBD" };
        sp.Cables.Add(cable);
        return cable;
    }

    void AddCable()
    {
        var sp = SplitterOf(Selected);
        if (sp == null) { status.Text = "Select a splitter (or one of its cables) first."; return; }
        var cable = NewCable(sp);
        if (cable == null) { status.Text = $"All {sp.Ratio} ports on {sp.Name} are used."; return; }
        RebuildTree(cable);
        status.Text = $"Added cable on port {cable.Port}. Set its Endpoint, or pick a splitter in Feeds.";
        props.Focus();
        MarkDirty();
    }

    void FillSpares()
    {
        var sp = SplitterOf(Selected);
        if (sp == null) { status.Text = "Select a splitter first."; return; }
        int added = 0;
        while (NewCable(sp) != null) added++;
        RebuildTree(sp);
        FindNode(sp)?.Expand();
        status.Text = added == 0 ? $"{sp.Name} has no spare ports." : $"Added {added} cable(s) to {sp.Name} (endpoint TBD).";
        if (added > 0) MarkDirty();
    }

    void DeleteSelected()
    {
        object? sel = Selected;
        switch (sel)
        {
            case Pedestal p:
                if (!Confirm($"Delete pedestal '{p.Name}' and its {p.Splitters.Count} splitter(s)?")) return;
                foreach (var s in p.Splitters) Unlink(s);
                net.Pedestals.Remove(p);
                RebuildTree(net);
                break;
            case Splitter s:
                if (s.Cables.Count > 0 && !Confirm($"Delete splitter '{s.Name}' and its {s.Cables.Count} cable(s)?")) return;
                var ped = PedestalOf(s)!;
                Unlink(s);
                ped.Splitters.Remove(s);
                RebuildTree(ped);
                break;
            case Cable c:
                var owner = SplitterOf(c)!;
                owner.Cables.Remove(c);
                RebuildTree(owner);
                break;
            default:
                return;
        }
        MarkDirty();
    }

    // Cables that fed a deleted splitter become plain drop cables.
    void Unlink(Splitter s)
    {
        foreach (var c in AllCables().Where(c => string.Equals(c.Feeds, s.Name, StringComparison.OrdinalIgnoreCase)))
        {
            c.Feeds = null;
            if (string.IsNullOrWhiteSpace(c.Endpoint) || c.Endpoint.Contains(s.Name)) c.Endpoint = "TBD";
        }
    }

    bool Confirm(string q) =>
        MessageBox.Show(this, q, "Fiber Blueprint", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

    // Up/down: reorders pedestals and splitters; for a cable it swaps ports with its neighbour.
    void MoveSelected(int dir)
    {
        object? sel = Selected;
        bool moved = sel switch
        {
            Pedestal p => Shift(net.Pedestals, p, dir),
            Splitter s => Shift(PedestalOf(s)!.Splitters, s, dir),
            Cable c => ShiftPort(SplitterOf(c)!, c, dir),
            _ => false,
        };
        if (!moved) return;
        RebuildTree(sel);
        MarkDirty();
    }

    static bool Shift<T>(List<T> list, T item, int dir)
    {
        int i = list.IndexOf(item), j = i + dir;
        if (i < 0 || j < 0 || j >= list.Count) return false;
        (list[i], list[j]) = (list[j], list[i]);
        return true;
    }

    static bool ShiftPort(Splitter sp, Cable c, int dir)
    {
        int target = c.Port + dir;
        if (target < 1 || target > sp.Ratio) return false;
        var other = sp.Cables.FirstOrDefault(x => x.Port == target);
        if (other != null) other.Port = c.Port;
        c.Port = target;
        return true;
    }

    // ---------------- drag and drop ----------------

    // What happens if 'dragged' is dropped on 'target' (null = not allowed).
    Action? DropAction(object dragged, object target)
    {
        switch (dragged, target)
        {
            case (Cable c, Splitter s):
                return MoveCableTo(c, s, null);
            case (Cable c, Cable other) when !ReferenceEquals(c, other):
                var sp = SplitterOf(other)!;
                return MoveCableTo(c, sp, sp.Cables.Contains(c) ? other : null);
            case (Splitter s, Pedestal p):
                return () => { PedestalOf(s)!.Splitters.Remove(s); p.Splitters.Add(s); };
            case (Splitter s, Splitter other) when !ReferenceEquals(s, other):
                return () =>
                {
                    PedestalOf(s)!.Splitters.Remove(s);
                    var ped = PedestalOf(other)!;
                    ped.Splitters.Insert(ped.Splitters.IndexOf(other), s);
                };
            case (Pedestal p, Pedestal other) when !ReferenceEquals(p, other):
                return () => { net.Pedestals.Remove(p); net.Pedestals.Insert(net.Pedestals.IndexOf(other), p); };
            default:
                return null;
        }
    }

    // Moves a cable to a splitter. Dropped on a cable of its own splitter: swap ports.
    Action? MoveCableTo(Cable c, Splitter to, Cable? swapWith)
    {
        var from = SplitterOf(c)!;
        if (swapWith != null)
            return () => (c.Port, swapWith.Port) = (swapWith.Port, c.Port);
        if (ReferenceEquals(from, to)) return null;
        bool keepPort = c.Port >= 1 && c.Port <= to.Ratio && to.Cables.All(x => x.Port != c.Port);
        int port = keepPort ? c.Port : Enumerable.Range(1, Math.Max(0, to.Ratio)).FirstOrDefault(p => to.Cables.All(x => x.Port != p));
        if (port == 0) return null; // no free port
        return () => { from.Cables.Remove(c); c.Port = port; to.Cables.Add(c); };
    }

    void Tree_DragOver(object? sender, DragEventArgs e)
    {
        var target = tree.GetNodeAt(tree.PointToClient(new Point(e.X, e.Y)));
        var dragged = e.Data?.GetData(typeof(TreeNode)) as TreeNode;
        bool ok = target?.Tag != null && dragged?.Tag != null && DropAction(dragged.Tag, target.Tag) != null;
        e.Effect = ok ? DragDropEffects.Move : DragDropEffects.None;
        SetDropHighlight(ok ? target : null);
        if (target != null && !target.IsExpanded && target.Nodes.Count > 0 && ok) target.Expand();
    }

    void Tree_DragDrop(object? sender, DragEventArgs e)
    {
        SetDropHighlight(null);
        var target = tree.GetNodeAt(tree.PointToClient(new Point(e.X, e.Y)));
        var dragged = e.Data?.GetData(typeof(TreeNode)) as TreeNode;
        if (target?.Tag == null || dragged?.Tag == null) return;
        var action = DropAction(dragged.Tag, target.Tag);
        if (action == null) return;
        action();
        RebuildTree(dragged.Tag);
        status.Text = $"Moved {dragged.Text.Split("   ")[0].Trim()} to {target.Text.Split("   ")[0].Trim()}.";
        MarkDirty();
    }

    void SetDropHighlight(TreeNode? n)
    {
        if (dropHighlight == n) return;
        if (dropHighlight != null) dropHighlight.BackColor = Color.Empty;
        dropHighlight = n;
        if (n != null) n.BackColor = Color.LightSkyBlue;
    }

    // ---------------- validation + preview ----------------

    void Revalidate()
    {
        errors = Validator.Validate(net);
        problems.BeginUpdate();
        problems.Items.Clear();
        foreach (var err in errors) problems.Items.Add(err);
        problems.EndUpdate();
        problemsHeader.Text = errors.Count == 0 ? "  No problems - ready to export" : $"  {errors.Count} problem(s) - double-click to jump to it";
        problemsHeader.BackColor = errors.Count == 0 ? Color.FromArgb(214, 240, 214) : Color.FromArgb(250, 220, 210);

        if (errors.Count == 0)
        {
            // Only a valid network is drawn; the last good drawing stays up otherwise.
            var keep = sheetBox.SelectedIndex >= 0 && sheetBox.SelectedIndex < sheetInfo.Count ? sheetInfo[sheetBox.SelectedIndex] : null;
            (sheets, sheetInfo) = GdiSheet.RenderAll(net, renderOpts);
            sheetBox.BeginUpdate();
            sheetBox.Items.Clear();
            foreach (var s in sheetInfo) sheetBox.Items.Add(s.Title);
            sheetBox.EndUpdate();

            int idx = -1;
            var want = SplitterOf(Selected) ?? keep?.Splitter;
            if (want != null) idx = sheetInfo.FindIndex(s => s.Splitter == want);
            if (idx < 0 && keep != null) idx = sheetInfo.FindIndex(s => s.Title == keep.Title);
            if (idx < 0) idx = 0;
            if (sheetBox.Items.Count > 0) sheetBox.SelectedIndex = Math.Min(idx, sheetBox.Items.Count - 1);
            preview.Banner = null;

            var topo = new Topology(net);
            status.Text = $"{net.Pedestals.Count} pedestal(s), {topo.All.Count} splitter(s), " +
                          $"{AllCables().Count()} cable(s) - {sheets.Count} sheet(s)";
        }
        else
        {
            preview.Banner = sheets.Count > 0
                ? $"Preview not updated: fix {errors.Count} problem(s) listed below"
                : $"Nothing to preview yet: fix {errors.Count} problem(s) listed below";
        }
        preview.Invalidate();
    }

    void ShowSheet(int i)
    {
        preview.Sheet = i >= 0 && i < sheets.Count ? sheets[i] : null;
        preview.Invalidate();
    }

    // Problem messages name the splitter or pedestal they are about; select it.
    void JumpToProblem()
    {
        if (problems.SelectedItem is not string msg) return;
        var m = Regex.Match(msg, @"Splitter (?:name )?'([^']+)'");
        object? tag = null;
        if (m.Success)
            tag = net.Pedestals.SelectMany(p => p.Splitters)
                .FirstOrDefault(s => string.Equals(s.Name, m.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
        var port = Regex.Match(msg, @"port (\d+)");
        if (tag is Splitter sp && port.Success && int.TryParse(port.Groups[1].Value, out int p))
            tag = sp.Cables.FirstOrDefault(c => c.Port == p) ?? (object)sp;
        if (tag == null)
        {
            var pm = Regex.Match(msg, @"Pedestal '([^']+)'");
            if (pm.Success) tag = net.Pedestals.FirstOrDefault(x => x.Name == pm.Groups[1].Value);
        }
        var node = FindNode(tag ?? net);
        if (node != null) { tree.SelectedNode = node; node.EnsureVisible(); tree.Focus(); }
    }
}

// Draws one sheet scaled to fit, with a drop shadow, plus an optional warning banner.
public class PreviewPanel : Panel
{
    public GdiSheet? Sheet { get; set; }
    public string? Banner { get; set; }

    public PreviewPanel()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Color.FromArgb(120, 126, 134);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        const float pad = 16;
        float w = (float)BlueprintRenderer.PageW, h = (float)BlueprintRenderer.PageH;
        float scale = Math.Max(0.05f, Math.Min((Width - 2 * pad) / w, (Height - 2 * pad) / h));
        float x = (Width - w * scale) / 2, y = (Height - h * scale) / 2;

        if (Sheet != null)
        {
            using (var shadow = new SolidBrush(Color.FromArgb(70, 0, 0, 0)))
                g.FillRectangle(shadow, x + 4, y + 4, w * scale, h * scale);
            Sheet.Paint(g, scale, x, y);
        }

        if (Banner != null)
        {
            using var font = new Font("Segoe UI", 10f, FontStyle.Bold);
            var size = g.MeasureString(Banner, font);
            var r = new RectangleF((Width - size.Width) / 2 - 12, 8, size.Width + 24, size.Height + 10);
            using var bg = new SolidBrush(Color.FromArgb(235, 190, 40, 30));
            g.FillRectangle(bg, r);
            g.DrawString(Banner, font, Brushes.White, r.X + 12, r.Y + 5);
        }
    }
}
