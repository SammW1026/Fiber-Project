namespace FiberBlueprint;

// One sheet of the drawing set, for the editor's sheet list.
public record SheetInfo(string Title, Splitter? Splitter);

public class RenderOptions
{
    public bool Overview { get; set; } = true;   // first sheet(s): every splitter and how they connect
    public bool Schedule { get; set; } = true;   // last sheet(s): table of every cable + totals
}

// Draws a Network as a set of blueprint sheets:
//   overview sheet(s) -> one detail sheet per splitter -> cable schedule.
// Drawing goes through ISheet, so the same code makes the PDF and the editor preview.
public static class BlueprintRenderer
{
    // Letter landscape (points).
    public const double PageW = 792, PageH = 612;
    const double Margin = 24, TitleBlockW = 150;
    const double TbX = PageW - Margin - TitleBlockW;          // left edge of title block
    const double DrawLeft = Margin + 14, DrawRight = TbX - 14; // drawing area
    const int ScheduleRowsPerPage = 34;

    // Overview layout.
    const double OvTop = Margin + 46, OvBottom = PageH - Margin - 30;
    const double BandHead = 14, BandGap = 8, MinSlotH = 44, MaxSlotH = 64;

    // 12-fiber color code; port N -> (N-1) % 12.
    public static readonly string[] FiberNames =
        { "blue", "orange", "green", "brown", "slate", "white",
          "red", "black", "yellow", "violet", "rose", "aqua" };

    public static readonly (double r, double g, double b)[] FiberColors =
    {
        (0.00, 0.20, 0.90), (1.00, 0.50, 0.00), (0.00, 0.65, 0.20), (0.50, 0.30, 0.10),
        (0.45, 0.50, 0.55), (0.70, 0.70, 0.70), (0.90, 0.10, 0.10), (0.00, 0.00, 0.00),
        (0.85, 0.75, 0.00), (0.55, 0.20, 0.75), (1.00, 0.45, 0.65), (0.00, 0.75, 0.75),
    };

    static readonly (double, double, double) Black = (0, 0, 0);
    static readonly (double, double, double) White = (1, 1, 1);
    static readonly (double, double, double) Gray = (0.45, 0.45, 0.45);
    static readonly (double, double, double) Shade = (0.93, 0.93, 0.93);
    static readonly (double, double, double) LightShade = (0.97, 0.97, 0.97);

    // Rows of the cable schedule: one per cable, then a totals block.
    abstract record Row;
    record CableRow(Cable Cable, SplitterRef From, string To) : Row;
    record TotalsHeading : Row;
    record TotalRow(string Label, int Cables, double Feet, int NoLength, bool Grand) : Row;

    // Everything needed to lay out the sheet set, worked out once.
    class Plan
    {
        public required Network Net;
        public required Topology Topo;
        public List<List<Pedestal>> OverviewPages = new();
        public Dictionary<Splitter, int> SheetOf = new();          // splitter -> its detail sheet
        public Dictionary<Splitter, int> OverviewSheetOf = new();  // splitter -> overview sheet it is drawn on
        public List<Row> Rows = new();
        public int SchedulePages;
        public int Total;
    }

    public static int Render(Network net, string path, RenderOptions? opts = null)
    {
        var doc = new PdfDocument();
        Draw(net, opts, () => doc.AddPage(PageW, PageH));
        doc.Save(path);
        return doc.PageCount;
    }

    // Draws every sheet, asking newSheet() for a fresh surface each time.
    // Returns what each sheet shows, in order.
    public static List<SheetInfo> Draw(Network net, RenderOptions? opts, Func<ISheet> newSheet)
    {
        opts ??= new RenderOptions();
        var plan = MakePlan(net, opts);
        var info = new List<SheetInfo>();

        int sheet = 1;
        int ov = plan.OverviewPages.Count;
        for (int i = 0; i < ov; i++)
        {
            info.Add(new SheetInfo($"{sheet}: System overview" + (ov > 1 ? $" ({i + 1} of {ov})" : ""), null));
            DrawOverview(newSheet(), plan, i, sheet++);
        }
        foreach (var r in plan.Topo.All)
        {
            info.Add(new SheetInfo($"{sheet}: {r.Pedestal.Name} - {r.Splitter.Name}", r.Splitter));
            DrawDetail(newSheet(), plan, r, sheet++);
        }
        for (int p = 0; p < plan.SchedulePages; p++)
        {
            info.Add(new SheetInfo($"{sheet}: Cable schedule" + (plan.SchedulePages > 1 ? $" ({p + 1} of {plan.SchedulePages})" : ""), null));
            DrawSchedule(newSheet(), plan,
                plan.Rows.Skip(p * ScheduleRowsPerPage).Take(ScheduleRowsPerPage).ToList(), p + 1, sheet++);
        }
        return info;
    }

    static Plan MakePlan(Network net, RenderOptions opts)
    {
        var topo = new Topology(net);
        var plan = new Plan { Net = net, Topo = topo };

        if (opts.Overview && topo.All.Count > 0)
            plan.OverviewPages = SplitOverview(net, topo);
        for (int i = 0; i < plan.OverviewPages.Count; i++)
            foreach (var sp in plan.OverviewPages[i].SelectMany(p => p.Splitters))
                plan.OverviewSheetOf[sp] = i + 1;

        int ov = plan.OverviewPages.Count;
        for (int i = 0; i < topo.All.Count; i++)
            plan.SheetOf[topo.All[i].Splitter] = ov + 1 + i;

        if (opts.Schedule)
        {
            foreach (var r in topo.All)
                foreach (var c in r.Splitter.Cables.OrderBy(c => c.Port))
                    plan.Rows.Add(new CableRow(c, r, topo.IsDrop(c) ? c.Endpoint : $"splitter {c.Feeds}"));
            if (plan.Rows.Count > 0)
            {
                plan.Rows.Add(new TotalsHeading());
                foreach (var ped in net.Pedestals)
                    plan.Rows.Add(Totals(ped.Name, ped.Splitters.SelectMany(s => s.Cables), false));
                plan.Rows.Add(Totals("ALL PEDESTALS", topo.All.SelectMany(r => r.Splitter.Cables), true));
            }
            plan.SchedulePages = (plan.Rows.Count + ScheduleRowsPerPage - 1) / ScheduleRowsPerPage;
        }

        plan.Total = ov + topo.All.Count + plan.SchedulePages;
        return plan;
    }

    static TotalRow Totals(string label, IEnumerable<Cable> cables, bool grand)
    {
        var list = cables.ToList();
        return new TotalRow(label, list.Count, list.Sum(c => c.LengthFt ?? 0), list.Count(c => c.LengthFt == null), grand);
    }

    // How many rows of splitter boxes a pedestal band needs on the overview.
    static int SlotsOf(Pedestal p, Topology topo) =>
        p.Splitters.Count == 0 ? 1 : p.Splitters.GroupBy(s => topo.DepthOf(s)).Max(g => g.Count());

    // Packs pedestals onto overview sheets, in order, so each sheet stays readable.
    // A pedestal is never split; one too big for a sheet gets a sheet of its own.
    static List<List<Pedestal>> SplitOverview(Network net, Topology topo)
    {
        double room = OvBottom - OvTop;
        var pages = new List<List<Pedestal>>();
        var cur = new List<Pedestal>();
        double used = 0;
        foreach (var ped in net.Pedestals)
        {
            double need = BandHead + BandGap + SlotsOf(ped, topo) * MinSlotH;
            if (cur.Count > 0 && used + need > room)
            {
                pages.Add(cur);
                cur = new List<Pedestal>();
                used = 0;
            }
            cur.Add(ped);
            used += need;
        }
        if (cur.Count > 0) pages.Add(cur);
        return pages;
    }

    static string Ft(double feet) => $"{feet:#,0.#} ft";

    // ---------- shared frame + title block ----------

    // Draws the border, heading and title block.
    static void DrawFrame(ISheet page, Plan plan, string heading,
        IEnumerable<(string label, string value)> fields, int sheetNo)
    {
        var net = plan.Net;
        page.StrokeColor(Black);
        page.LineWidth(1.5);
        page.Rect(Margin, Margin, PageW - 2 * Margin, PageH - 2 * Margin);
        page.LineWidth(1);
        page.Line(TbX, Margin, TbX, PageH - Margin);

        // Project banner at the top of the title block.
        page.FillColor(Black);
        page.Rect(TbX, Margin, TitleBlockW, 30, fill: true);
        page.FillColor(White);
        page.Text(TbX + 8, Margin + 13, "FIBER BLUEPRINT", 7, bold: true);
        page.Text(TbX + 8, Margin + 24, Fit(net.Name, 30), 8.5, bold: true);

        double ty = Margin + 48;
        void Field(string label, string value)
        {
            page.FillColor(Gray);
            page.Text(TbX + 8, ty, label, 6.5);
            page.FillColor(Black);
            page.Text(TbX + 8, ty + 12, Fit(value, 24), 9.5, bold: true);
            page.StrokeColor(Shade);
            page.LineWidth(0.6);
            page.Line(TbX + 6, ty + 19, PageW - Margin - 6, ty + 19);
            ty += 31;
        }

        foreach (var (label, value) in fields) Field(label, value);
        Field("REVISION", string.IsNullOrWhiteSpace(net.Revision) ? "-" : net.Revision);
        Field("DRAWN BY", string.IsNullOrWhiteSpace(net.DrawnBy) ? "-" : net.DrawnBy);
        Field("SHEET", $"{sheetNo} of {plan.Total}");

        page.FillColor(Black);
        page.Text(DrawLeft, Margin + 26, heading, 14, bold: true);
    }

    // Two-column swatch list of the 12 fiber colors, at the bottom of the title block.
    static void DrawColorLegend(ISheet page)
    {
        double y = PageH - Margin - 104;
        page.FillColor(Gray);
        page.Text(TbX + 8, y, "FIBER COLOR CODE", 6.5);
        for (int i = 0; i < 12; i++)
        {
            double x = TbX + 8 + (i / 6) * 70;
            double ry = y + 10 + (i % 6) * 14;
            page.FillColor(FiberColors[i]);
            page.Rect(x, ry, 12, 8, fill: true);
            page.StrokeColor(Gray);
            page.LineWidth(0.4);
            page.Rect(x, ry, 12, 8);
            page.FillColor(Black);
            page.Text(x + 16, ry + 7, $"{i + 1} {FiberNames[i]}", 7);
        }
    }

    // ---------- overview sheet(s) ----------

    static void DrawOverview(ISheet page, Plan plan, int index, int sheetNo)
    {
        var net = plan.Net;
        var topo = plan.Topo;
        var peds = plan.OverviewPages[index];
        int pages = plan.OverviewPages.Count;

        var allCables = topo.All.SelectMany(r => r.Splitter.Cables).ToList();
        int drops = allCables.Count(topo.IsDrop);
        int spare = topo.All.Sum(r => Math.Max(0, r.Splitter.Ratio - r.Splitter.Cables.Count));
        int crossLinks = topo.Links.Count(l => l.CrossesPedestal);
        double feet = allCables.Sum(c => c.LengthFt ?? 0);

        var fields = new List<(string, string)>
        {
            ("PEDESTALS", net.Pedestals.Count.ToString()),
            ("SPLITTERS", topo.All.Count.ToString()),
            ("DROP CABLES", drops.ToString()),
            ("SPARE PORTS", spare.ToString()),
            ("LINKS BETWEEN PEDESTALS", crossLinks.ToString()),
            ("TOTAL CABLE LENGTH", feet > 0 ? Ft(feet) : "-"),
        };
        if (pages > 1) fields.Insert(0, ("OVERVIEW SHEET", $"{index + 1} of {pages}"));
        DrawFrame(page, plan, pages > 1 ? $"System overview ({index + 1} of {pages})" : "System overview",
            fields, sheetNo);

        const double inputW = 70, boxW = 96;

        // Columns by depth (same on every overview sheet): the first splitter on the left,
        // the ones it feeds to its right.
        int levels = topo.All.Max(r => topo.DepthOf(r.Splitter)) + 1;
        double x0 = DrawLeft + inputW;
        double colStep = levels > 1 ? Math.Min(210, (DrawRight - x0 - boxW) / (levels - 1)) : 0;

        // Rows by pedestal: each pedestal is a dashed band; splitters at the same depth stack
        // inside it, sorted by the port that feeds them so lines cross less.
        var bands = peds.Select(p =>
        {
            var byDepth = p.Splitters.GroupBy(s => topo.DepthOf(s)).ToDictionary(
                g => g.Key,
                g => g.OrderBy(s => topo.FeedPath(s), Comparer<List<int>>.Create(Topology.CompareFeedPaths)).ToList());
            return (ped: p, byDepth, slots: SlotsOf(p, topo));
        }).ToList();

        int totalSlots = Math.Max(1, bands.Sum(b => b.slots));
        double slotH = Math.Min(MaxSlotH, (OvBottom - OvTop - bands.Count * (BandHead + BandGap)) / totalSlots);
        double boxH = Math.Max(12, Math.Min(42, slotH - 16));

        var boxes = new Dictionary<Splitter, (double x, double y)>();
        double y = OvTop;
        foreach (var band in bands)
        {
            double bandH = BandHead + band.slots * slotH;
            page.StrokeColor(Gray);
            page.LineWidth(0.7);
            page.Dash(4, 3);
            page.Rect(DrawLeft - 6, y, DrawRight - DrawLeft + 12, bandH);
            page.Solid();
            page.FillColor(Gray);
            page.Text(DrawLeft, y + 10, Fit(band.ped.Name.ToUpperInvariant(), 40), 7.5, bold: true);

            foreach (var (depth, list) in band.byDepth)
                for (int k = 0; k < list.Count; k++)
                    boxes[list[k]] = (x0 + depth * colStep, y + BandHead + k * slotH + (slotH - boxH) / 2);

            y += bandH + BandGap;
        }

        double PortY((double x, double y) b, Splitter s, int port) => b.y + boxH * (port - 0.5) / Math.Max(1, s.Ratio);

        // Links between splitters (drawn first so boxes sit on top).
        // Each on-sheet link gets its own vertical "lane" in the gap after its parent's
        // column, numbered per column, so buses from different parents never overlap.
        var onSheet = topo.Links.Where(l => boxes.ContainsKey(l.From.Splitter) && boxes.ContainsKey(l.To.Splitter))
            .OrderBy(l => boxes[l.From.Splitter].x).ThenBy(l => boxes[l.From.Splitter].y).ThenBy(l => l.Cable.Port)
            .ToList();
        var lane = new Dictionary<FeedLink, (int index, int count)>();
        foreach (var col in onSheet.GroupBy(l => boxes[l.From.Splitter].x))
        {
            var list = col.ToList();
            for (int i = 0; i < list.Count; i++) lane[list[i]] = (i, list.Count);
        }

        foreach (var link in onSheet)
        {
            var p = boxes[link.From.Splitter];
            var c = boxes[link.To.Splitter];
            int port = link.Cable.Port;
            double sy = PortY(p, link.From.Splitter, port);
            double ey = c.y + boxH / 2;
            var (li, lc) = lane[link];
            double room = Math.Max(0, c.x - (p.x + boxW) - 70);   // keep space for the label
            double step = lc > 1 ? Math.Min(5, room / (lc - 1)) : 0;
            double xm = p.x + boxW + 8 + li * step;

            page.StrokeColor(FiberColors[(port - 1) % 12]);
            page.LineWidth(link.CrossesPedestal ? 1.7 : 1.2);
            if (link.CrossesPedestal) page.Dash(5, 2.5);
            page.Line(p.x + boxW, sy, xm, sy);
            page.Line(xm, sy, xm, ey);
            page.Line(xm, ey, c.x, ey);
            page.Solid();

            // Label sits just left of the child box so it never crosses the vertical bus lines.
            double xmax = p.x + boxW + 8 + (lc - 1) * step;
            int fit = (int)((c.x - xmax - 10) / (6.5 * 0.52));
            string label = Fit($"{link.Cable.Label} p{port}", Math.Max(4, fit));
            page.FillColor(Black);
            page.Text(c.x - 4 - PdfPage.TextWidth(label, 6.5), ey - 3, label, 6.5);
        }

        // Links to splitters drawn on another overview sheet: a short stub at each port,
        // and one note under the parent box saying where they continue.
        foreach (var group in topo.Links.Where(l => boxes.ContainsKey(l.From.Splitter) && !boxes.ContainsKey(l.To.Splitter))
                     .GroupBy(l => l.From.Splitter))
        {
            var p = boxes[group.Key];
            foreach (var link in group)
            {
                double sy = PortY(p, group.Key, link.Cable.Port);
                page.StrokeColor(FiberColors[(link.Cable.Port - 1) % 12]);
                page.LineWidth(1.7);
                page.Dash(3, 2);
                page.Line(p.x + boxW, sy, p.x + boxW + 14, sy);
                page.Solid();
                page.FillColor(Black);
                page.Text(p.x + boxW + 15, sy + 2, ">", 6);
            }
            string note = string.Join("; ", group
                .GroupBy(l => plan.OverviewSheetOf.GetValueOrDefault(l.To.Splitter))
                .OrderBy(g => g.Key)
                .Select(g => $"{string.Join(", ", g.Select(l => $"p{l.Cable.Port} {l.To.Splitter.Name}"))} on sheet {g.Key}"));
            int chars = (int)((colStep > 0 ? colStep : boxW + 60) / (5.5 * 0.52));
            page.FillColor(Gray);
            page.Text(p.x, p.y + boxH + 7, Fit("> " + note, chars), 5.5);
        }

        // Splitter boxes.
        foreach (var r in topo.All)
        {
            if (!boxes.TryGetValue(r.Splitter, out var b)) continue;
            var sp = r.Splitter;
            double my = b.y + boxH / 2;

            if (!topo.FedBy.TryGetValue(sp, out var feed))
            {
                // Network input stub.
                page.StrokeColor(Black);
                page.LineWidth(1.8);
                page.Line(DrawLeft, my, b.x, my);
                page.FillColor(Gray);
                page.Text(DrawLeft, my - 4, Fit(sp.Input, 20), 6.5);
            }
            else if (!boxes.ContainsKey(feed.From.Splitter))
            {
                // Fed from a splitter drawn on another overview sheet.
                page.StrokeColor(FiberColors[(feed.Cable.Port - 1) % 12]);
                page.LineWidth(1.7);
                page.Dash(5, 2.5);
                page.Line(b.x - 40, my, b.x, my);
                page.Solid();
                page.FillColor(Black);
                int ov = plan.OverviewSheetOf.GetValueOrDefault(feed.From.Splitter);
                string from = $"from {feed.From.Splitter.Name} p{feed.Cable.Port} (sheet {ov})";
                double maxW = b.x - DrawLeft - 4;
                string fitted = Fit(from, Math.Max(6, (int)(maxW / (6.5 * 0.52))));
                page.Text(b.x - 2 - PdfPage.TextWidth(fitted, 6.5), my - 4, fitted, 6.5);
            }

            page.FillColor(White);
            page.Rect(b.x, b.y, boxW, boxH, fill: true);
            page.StrokeColor(Black);
            page.LineWidth(1.1);
            page.Rect(b.x, b.y, boxW, boxH);

            page.FillColor(Black);
            if (boxH >= 26)
            {
                page.Text(b.x + 5, b.y + 11, Fit(sp.Name, 18), 8.5, bold: true);
                page.Text(b.x + 5, b.y + 21, $"1:{sp.Ratio}   {sp.Cables.Count}/{sp.Ratio} used", 7);
                if (boxH >= 34)
                {
                    page.FillColor(Gray);
                    page.Text(b.x + 5, b.y + 31, $"see sheet {plan.SheetOf[sp]}", 6.5);
                }
            }
            else
            {
                page.Text(b.x + 4, b.y + boxH / 2 + 2.5, Fit($"{sp.Name} 1:{sp.Ratio}", 20), 7, bold: true);
            }
        }

        // Legend.
        double ly = PageH - Margin - 14;
        page.StrokeColor(Black);
        page.LineWidth(1.2);
        page.Line(DrawLeft, ly - 2.5, DrawLeft + 24, ly - 2.5);
        page.FillColor(Black);
        page.Text(DrawLeft + 30, ly, "link inside a pedestal", 7);
        page.LineWidth(1.7);
        page.Dash(5, 2.5);
        page.Line(DrawLeft + 130, ly - 2.5, DrawLeft + 154, ly - 2.5);
        page.Solid();
        page.Text(DrawLeft + 160, ly, "cable run between pedestals", 7);
        page.FillColor(Gray);
        page.Text(DrawLeft + 290, ly, "line color = fiber color of the output port (pN)", 7);
    }

    // ---------- detail sheet: one splitter ----------

    static void DrawDetail(ISheet page, Plan plan, SplitterRef r, int sheetNo)
    {
        var topo = plan.Topo;
        var ped = r.Pedestal;
        var sp = r.Splitter;
        topo.FedBy.TryGetValue(sp, out var feed);
        int used = sp.Cables.Count;
        int ratio = Math.Max(1, sp.Ratio);
        double feet = sp.Cables.Sum(c => c.LengthFt ?? 0);

        string fedFrom = feed != null ? $"{feed.From.Splitter.Name} port {feed.Cable.Port}" : sp.Input;
        DrawFrame(page, plan, $"{ped.Name} - {sp.Name} (1:{sp.Ratio} splitter)", new[]
        {
            ("PEDESTAL", ped.Name),
            ("SPLITTER", $"{sp.Name}  1:{sp.Ratio}"),
            ("FED FROM", fedFrom),
            ("PORTS USED", $"{used} of {sp.Ratio} ({Math.Max(0, sp.Ratio - used)} spare)"),
            ("CABLE LENGTH", feet > 0 ? Ft(feet) : "-"),
        }, sheetNo);
        DrawColorLegend(page);

        // Splitter box: one row per output port.
        double top = Margin + 60, bottom = PageH - Margin - 20;
        double rowH = Math.Min(34, (bottom - top) / ratio);
        double boxH = rowH * ratio;
        double boxX = 210, boxW = 16;

        page.StrokeColor(Black);
        page.LineWidth(1.2);
        page.Rect(boxX, top, boxW, boxH);
        page.FillColor(Black);
        page.Text(boxX - 6, top - 8, $"1:{sp.Ratio}", 9, bold: true);

        // Input feed (left).
        double midY = top + boxH / 2;
        page.LineWidth(1.8);
        if (feed != null)
        {
            page.StrokeColor(FiberColors[(feed.Cable.Port - 1) % 12]);
            if (feed.CrossesPedestal) page.Dash(5, 2.5);
        }
        page.Line(Margin + 16, midY, boxX, midY);
        page.Solid();
        page.FillColor(Gray);
        page.Text(Margin + 16, midY - 6, "INPUT", 7);
        page.FillColor(Black);
        if (feed != null)
        {
            page.Text(Margin + 16, midY + 14, Fit(fedFrom, 30), 8.5, bold: true);
            page.Text(Margin + 16, midY + 25, Fit($"cable {feed.Cable.Label} ({FiberNames[(feed.Cable.Port - 1) % 12]})", 32), 8);
            page.FillColor(Gray);
            string from = feed.CrossesPedestal ? $"from {feed.From.Pedestal.Name}, " : "";
            page.Text(Margin + 16, midY + 36, Fit($"{from}see sheet {plan.SheetOf[feed.From.Splitter]}", 34), 7);
        }
        else
        {
            page.Text(Margin + 16, midY + 16, Fit(sp.Input, 30), 9);
        }

        // One line per output port.
        for (int port = 1; port <= sp.Ratio; port++)
        {
            double y = top + rowH * (port - 0.5);
            var color = FiberColors[(port - 1) % 12];
            string fiber = FiberNames[(port - 1) % 12];
            var cable = sp.Cables.FirstOrDefault(c => c.Port == port);

            page.FillColor(Gray);
            page.Text(boxX + boxW + 4, y - 3, $"{port} {fiber}", 6.5);

            page.StrokeColor(color);
            if (cable != null)
            {
                bool isFeed = !topo.IsDrop(cable);
                page.LineWidth(isFeed ? 2.4 : 1.6);
                page.Line(boxX + boxW, y, 420, y);
                page.FillColor(Black);
                string label = Fit(cable.Label, 18);
                page.Text(300, y - 3, label, 8);
                if (cable.LengthFt is double len)
                {
                    string ft = Ft(len);
                    double lx = 300 + PdfPage.TextWidth(label, 8) + 5;
                    if (lx + PdfPage.TextWidth(ft, 6.5) < 418)
                    {
                        page.FillColor(Gray);
                        page.Text(lx, y - 3, ft, 6.5);
                        page.FillColor(Black);
                    }
                }
                page.Text(426, y + 3, Fit(cable.Connector, 8), 8);

                string end = cable.Endpoint;
                if (isFeed && topo.ByName.TryGetValue(cable.Feeds!, out var child))
                    end = $"-> {child.Splitter.Name} (sheet {plan.SheetOf[child.Splitter]})";
                page.Text(466, y + 3, Fit(end, 26), 8, bold: true);
            }
            else
            {
                page.LineWidth(0.8);
                page.Line(boxX + boxW, y, 330, y);
                page.FillColor(Gray);
                page.Text(336, y + 2.5, "spare", 7);
            }
        }
    }

    // ---------- cable schedule ----------

    static void DrawSchedule(ISheet page, Plan plan, List<Row> rows, int pageNo, int sheetNo)
    {
        int pageCount = plan.SchedulePages;
        int cableCount = plan.Rows.OfType<CableRow>().Count();
        double feet = plan.Rows.OfType<CableRow>().Sum(r => r.Cable.LengthFt ?? 0);
        string heading = pageCount > 1 ? $"Cable schedule (page {pageNo} of {pageCount})" : "Cable schedule";
        DrawFrame(page, plan, heading, new[]
        {
            ("CONTENTS", "Cable schedule"),
            ("CABLES", cableCount.ToString()),
            ("TOTAL CABLE LENGTH", feet > 0 ? Ft(feet) : "-"),
        }, sheetNo);

        // Column x positions and max characters.
        (string title, double x, int chars)[] cols =
        {
            ("CABLE", DrawLeft + 4, 13), ("FROM / PORT", DrawLeft + 64, 18),
            ("FIBER", DrawLeft + 140, 7), ("CONN.", DrawLeft + 192, 7), ("TO", DrawLeft + 228, 22),
            ("PEDESTAL", DrawLeft + 318, 14), ("LENGTH", DrawLeft + 378, 9), ("NOTES", DrawLeft + 420, 25),
            ("SHEET", DrawLeft + 524, 4),
        };

        double y = Margin + 46;
        const double headH = 16, rowH = 14;
        page.FillColor(Shade);
        page.Rect(DrawLeft, y, DrawRight - DrawLeft, headH, fill: true);
        page.FillColor(Black);
        foreach (var c in cols) page.Text(c.x, y + 11, c.title, 7, bold: true);
        y += headH;

        for (int i = 0; i < rows.Count; i++)
        {
            double ty = y + 10;
            switch (rows[i])
            {
                case CableRow row:
                {
                    int port = row.Cable.Port;
                    var fiberIdx = ((port - 1) % 12 + 12) % 12;
                    if (i % 2 == 1)
                    {
                        page.FillColor(LightShade);
                        page.Rect(DrawLeft, y, DrawRight - DrawLeft, rowH, fill: true);
                    }
                    page.FillColor(Black);
                    page.Text(cols[0].x, ty, Fit(row.Cable.Label, cols[0].chars), 7.5, bold: true);
                    page.Text(cols[1].x, ty, Fit($"{row.From.Splitter.Name} / {port}", cols[1].chars), 7.5);

                    page.FillColor(FiberColors[fiberIdx]);
                    page.Rect(cols[2].x, ty - 6.5, 9, 7, fill: true);
                    page.StrokeColor(Gray);
                    page.LineWidth(0.4);
                    page.Rect(cols[2].x, ty - 6.5, 9, 7);
                    page.FillColor(Black);
                    page.Text(cols[2].x + 12, ty, FiberNames[fiberIdx], 7.5);

                    page.Text(cols[3].x, ty, Fit(row.Cable.Connector, cols[3].chars), 7.5);
                    page.Text(cols[4].x, ty, Fit(row.To, cols[4].chars), 7.5);
                    page.Text(cols[5].x, ty, Fit(row.From.Pedestal.Name, cols[5].chars), 7.5);
                    page.Text(cols[6].x, ty, row.Cable.LengthFt is double len ? Ft(len) : "-", 7.5);
                    page.Text(cols[7].x, ty, Fit(row.Cable.Notes, cols[7].chars), 7.5);
                    page.Text(cols[8].x, ty, plan.SheetOf[row.From.Splitter].ToString(), 7.5);
                    break;
                }
                case TotalsHeading:
                    page.FillColor(Shade);
                    page.Rect(DrawLeft, y, DrawRight - DrawLeft, rowH, fill: true);
                    page.FillColor(Black);
                    page.Text(cols[0].x, ty, "TOTALS", 7, bold: true);
                    page.Text(cols[4].x, ty, "CABLES", 7, bold: true);
                    page.Text(cols[6].x, ty, "LENGTH", 7, bold: true);
                    page.Text(cols[7].x, ty, "WITHOUT LENGTH", 7, bold: true);
                    break;
                case TotalRow t:
                    if (t.Grand)
                    {
                        page.StrokeColor(Black);
                        page.LineWidth(0.8);
                        page.Line(DrawLeft, y, DrawRight, y);
                    }
                    page.FillColor(Black);
                    page.Text(cols[0].x, ty, Fit(t.Label, 40), 7.5, bold: t.Grand);
                    page.Text(cols[4].x, ty, t.Cables.ToString(), 7.5, bold: t.Grand);
                    page.Text(cols[6].x, ty, t.Feet > 0 ? Ft(t.Feet) : "-", 7.5, bold: t.Grand);
                    page.Text(cols[7].x, ty, t.NoLength == 0 ? "-" : $"{t.NoLength} cable(s)", 7.5, bold: t.Grand);
                    break;
            }
            y += rowH;
        }

        page.StrokeColor(Gray);
        page.LineWidth(0.6);
        page.Line(DrawLeft, y, DrawRight, y);
    }

    // Truncate long text to fit.
    static string Fit(string? s, int max)
    {
        s ??= "";
        return s.Length <= max ? s : s[..(max - 1)] + ".";
    }
}
