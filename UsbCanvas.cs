using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace DeviceTopo;

internal static class UsbColors
{
    public static readonly Color Usb1 = Color.FromArgb(141, 110, 99);
    public static readonly Color Usb2 = Color.FromArgb(55, 71, 79);
    public static readonly Color Usb3 = Color.FromArgb(21, 101, 192);
    public static readonly Color Usb3Plus = Color.FromArgb(0, 137, 123);
    public static readonly Color Unknown = Color.FromArgb(176, 176, 176);
    public static readonly Color Warn = Color.FromArgb(230, 81, 0);
    public static readonly Color Error = Color.FromArgb(198, 40, 40);
    public static readonly Color Live = Color.FromArgb(46, 125, 50);
    public static readonly Color Muted = Color.FromArgb(120, 130, 140);
    public static readonly Color Border = Color.FromArgb(160, 174, 186);
    public static readonly Color Select = Color.FromArgb(255, 143, 0);

    public static Color Of(UsbLink l) => l switch
    {
        UsbLink.Low or UsbLink.Full => Usb1,
        UsbLink.High => Usb2,
        UsbLink.Super => Usb3,
        UsbLink.SuperPlus => Usb3Plus,
        _ => Unknown,
    };

    public static float Width(UsbLink l) => l switch
    {
        UsbLink.Low or UsbLink.Full => 1.6f,
        UsbLink.High => 2.6f,
        UsbLink.Super => 3.8f,
        UsbLink.SuperPlus => 5f,
        _ => 1.4f,
    };
}

internal sealed record HubToggle(PHub Hub);

/// <summary>Fiziksel USB ağacını mantıksal birimlerle yerleştirip ölçeklenmiş olarak çizer.</summary>
internal sealed class UsbCanvas : Control
{
    private const float BoxW = 310, ColGap = 76, Pad = 18, RowH = 22, HeaderH = 56, RootGap = 30, ChildGap = 12, AnchorDy = 17;

    public List<PHub> Roots = new();
    public Dictionary<string, RateInfo> Rates = new(StringComparer.OrdinalIgnoreCase);
    public float Zoom = 1f;
    public bool ShowEmpty = true;
    public readonly HashSet<string> Toggled = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, DateTime> Flash = new(StringComparer.OrdinalIgnoreCase);
    public string? SelectedKey;
    public float DashOffset;
    public event Action<object?>? SelectionChanged;

    private readonly List<(RectangleF R, object Target)> _hits = new();
    private SizeF _content;

    private readonly Font _fTitle = new("Segoe UI Semibold", 13f, GraphicsUnit.Pixel);
    private readonly Font _fText = new("Segoe UI", 12f, GraphicsUnit.Pixel);
    private readonly Font _fSmall = new("Segoe UI", 11f, GraphicsUnit.Pixel);
    private readonly Font _fBadge = new("Segoe UI Semibold", 10f, GraphicsUnit.Pixel);
    private readonly Font _fPort = new("Segoe UI Semibold", 11.5f, GraphicsUnit.Pixel);


    public UsbCanvas()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Color.White;
        SetStyle(ControlStyles.Selectable, true);
    }

    private float S => DeviceDpi / 96f * Zoom;

    public SizeF ContentSize => _content;

    public bool HasActivity => Rates.Values.Any(r => r.Total > 1024);

    // ---------------- yerleşim ----------------

    public bool IsCollapsed(PHub h)
    {
        bool def = h.Ports.Count > 8 && !h.Ports.Any(p => p.AnyConnected || p.Failure != null);
        return Toggled.Contains(h.Key) ? !def : def;
    }

    private List<PPort> VisibleRows(PHub h, out int hidden)
    {
        if (IsCollapsed(h))
        {
            hidden = h.Ports.Count;
            return new List<PPort>();
        }
        if (ShowEmpty)
        {
            hidden = 0;
            return h.Ports;
        }
        var v = h.Ports.Where(p => !p.AllEmpty).ToList();
        hidden = h.Ports.Count - v.Count;
        return v;
    }

    public void Relayout()
    {
        _hits.Clear();
        float y = Pad, maxX = 0;
        foreach (var r in Roots) y = Place(r, 0, y, ref maxX) + RootGap;
        _content = new SizeF(maxX + Pad, y);
        var px = new Size((int)Math.Ceiling(_content.Width * S), (int)Math.Ceiling(_content.Height * S));
        if (Size != px) Size = px;
        Invalidate();
    }

    private float Place(PNode node, int depth, float y, ref float maxX)
    {
        float x = Pad + depth * (BoxW + ColGap);
        maxX = Math.Max(maxX, x + BoxW);

        if (node is PDevice d)
        {
            d.Bounds = new RectangleF(x, y, BoxW, DeviceHeight(d));
            _hits.Add((d.Bounds, d));
            return d.Bounds.Bottom;
        }

        var hub = (PHub)node;
        var rows = VisibleRows(hub, out int hidden);
        int rowCount = rows.Count + (hidden > 0 ? 1 : 0);
        hub.Bounds = new RectangleF(x, y, BoxW, HeaderH + rowCount * RowH + 6);
        hub.HeaderBounds = new RectangleF(x, y, BoxW, HeaderH);
        hub.SummaryRow = hidden > 0 ? new RectangleF(x, y + HeaderH + rows.Count * RowH, BoxW, RowH) : RectangleF.Empty;
        _hits.Add((hub.HeaderBounds, hub));
        if (hidden > 0) _hits.Add((hub.SummaryRow, new HubToggle(hub)));
        foreach (var p in hub.Ports) p.Bounds = RectangleF.Empty;

        float cursor = y, bottom = hub.Bounds.Bottom;
        for (int i = 0; i < rows.Count; i++)
        {
            var p = rows[i];
            p.Bounds = new RectangleF(x, y + HeaderH + i * RowH, BoxW, RowH);
            _hits.Add((p.Bounds, p));
            float rowMid = p.Bounds.Top + RowH / 2;
            foreach (var c in p.Children)
            {
                float b = Place(c, depth + 1, Math.Max(cursor, rowMid - AnchorDy), ref maxX);
                cursor = b + ChildGap;
                bottom = Math.Max(bottom, b);
            }
        }
        return bottom;
    }

    private float DeviceHeight(PDevice d)
    {
        float h = 8 + 18 + 22 + 17;               // ad, hız şeridi, veri akışı
        if (FunctionsLine(d) != null) h += 16;
        if (d.Port.Underperforming) h += 16;
        if (d.Port.Device is { HasProblem: true } || d.Port.Device is null) h += 16;
        return h + 6;
    }

    // ---------------- çizim ----------------

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        Render(e.Graphics, S);
    }

    public Bitmap RenderBitmap(float scale)
    {
        int w = Math.Max(1, (int)Math.Ceiling(_content.Width * scale));
        int h = Math.Max(1, (int)Math.Ceiling(_content.Height * scale));
        var bmp = new Bitmap(w, h);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.White);
        Render(g, scale);
        return bmp;
    }

    private void Render(Graphics g, float s)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        var state = g.Save();
        g.ScaleTransform(s, s);
        var sums = new Dictionary<PNode, (double In, double Out, bool Any)>();
        foreach (var r in Roots) Sum(r, sums);
        foreach (var r in Roots) DrawLinks(g, r, sums);
        foreach (var r in Roots) DrawBoxes(g, r, sums);
        g.Restore(state);
    }

    private (double, double, bool) Sum(PNode n, Dictionary<PNode, (double In, double Out, bool Any)> sums)
    {
        (double In, double Out, bool Any) v = (0, 0, false);
        if (n is PDevice d)
        {
            if (Rates.TryGetValue(d.Port.DeviceId ?? "", out var r) && (r.InBps != null || r.OutBps != null))
                v = (r.InBps ?? 0, r.OutBps ?? 0, true);
        }
        else
        {
            foreach (var c in ((PHub)n).Ports.SelectMany(p => p.Children))
            {
                var (i, o, a) = Sum(c, sums);
                v = (v.In + i, v.Out + o, v.Any || a);
            }
        }
        sums[n] = v;
        return v;
    }

    private IEnumerable<(PPort Port, PNode Child)> VisibleEdges(PHub h)
    {
        if (IsCollapsed(h)) yield break;
        foreach (var p in h.Ports)
        {
            if (p.Bounds.IsEmpty) continue;
            foreach (var c in p.Children) yield return (p, c);
        }
    }

    private static (UsbPort? Lane, bool Dual) UplinkOf(PNode child) => child switch
    {
        PDevice d => (d.Port, false),
        PHub h => (h.Uplink, h.UplinkSs is { Connected: true } && h.UplinkHs is { Connected: true }),
        _ => (null, false),
    };

    private void DrawLinks(Graphics g, PHub hub, Dictionary<PNode, (double In, double Out, bool Any)> sums)
    {
        var edges = VisibleEdges(hub).ToList();
        // Dikey parçalar kademeli: ilk kenar en sağda. Alt satırların çocukları aşağıda durduğu için çizgiler kesişmez.
        float step = edges.Count <= 1 ? 0 : Math.Min(10f, (ColGap - 30) / (edges.Count - 1));
        for (int k = 0; k < edges.Count; k++)
        {
            var (port, child) = edges[k];
            var (lane, dual) = UplinkOf(child);
            var link = lane?.Link ?? UsbLink.Unknown;
            float w = UsbColors.Width(link);
            float x1 = port.Bounds.Right, y1 = port.Bounds.Top + RowH / 2;
            float x2 = child.Bounds.Left, y2 = child.Bounds.Top + AnchorDy;
            float mx = edges.Count <= 1 ? x1 + ColGap / 2 : x1 + ColGap - 16 - k * step;
            var pts = new[] { new PointF(x1, y1), new PointF(mx, y1), new PointF(mx, y2), new PointF(x2, y2) };

            if (dual)
            {
                var hsPts = new[] { new PointF(x1, y1 + 5), new PointF(mx - 4, y1 + 5), new PointF(mx - 4, y2 + 5), new PointF(x2, y2 + 5) };
                using var hsPen = new Pen(UsbColors.Of(UsbLink.High), 1.6f) { LineJoin = LineJoin.Round };
                g.DrawLines(hsPen, hsPts);
            }
            using (var pen = new Pen(UsbColors.Of(link), w) { LineJoin = LineJoin.Round })
                g.DrawLines(pen, pts);

            if (sums.TryGetValue(child, out var t) && t.In + t.Out > 1024)
            {
                using var flow = new Pen(Color.White, Math.Max(1.2f, w * 0.55f))
                {
                    DashPattern = new[] { 1.5f, 2.5f },
                    DashOffset = -DashOffset,
                    LineJoin = LineJoin.Round,
                };
                g.DrawLines(flow, pts);
            }

            if (child is PHub ch) DrawLinks(g, ch, sums);
        }
    }

    private void DrawBoxes(Graphics g, PHub hub, Dictionary<PNode, (double In, double Out, bool Any)> sums)
    {
        DrawHub(g, hub, sums[hub]);
        foreach (var (_, child) in VisibleEdges(hub))
        {
            if (child is PHub ch) DrawBoxes(g, ch, sums);
            else DrawDevice(g, (PDevice)child);
        }
    }

    private static GraphicsPath Rounded(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    private static readonly StringFormat Ellipsis = new(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter, LineAlignment = StringAlignment.Center };
    private static readonly StringFormat RightAlign = new(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter, Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
    private static readonly StringFormat Center = new(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

    private void Label(Graphics g, string s, Font f, Color c, RectangleF r, StringFormat? fmt = null)
    {
        using var b = new SolidBrush(c);
        g.DrawString(s, f, b, r, fmt ?? Ellipsis);
    }

    private float FlashAlpha(string key)
    {
        if (!Flash.TryGetValue(key, out var until)) return 0;
        double left = (until - DateTime.Now).TotalSeconds;
        return left <= 0 ? 0 : (float)Math.Min(1, left / 3);
    }

    private void DrawHub(Graphics g, PHub hub, (double In, double Out, bool Any) sum)
    {
        var r = hub.Bounds;
        using (var path = Rounded(r, 7))
        {
            using var fill = new SolidBrush(Color.FromArgb(250, 251, 252));
            g.FillPath(fill, path);
            var head = hub.HeaderBounds;
            var oldClip = g.Clip;
            g.SetClip(path, CombineMode.Intersect);
            using (var hb = new SolidBrush(hub.IsRoot ? Color.FromArgb(225, 238, 252) : Color.FromArgb(234, 238, 241)))
                g.FillRectangle(hb, head);
            float a = FlashAlpha(hub.Key);
            if (a > 0)
                using (var fb = new SolidBrush(Color.FromArgb((int)(150 * a), 129, 199, 132))) g.FillRectangle(fb, r);
            g.Clip = oldClip;

            bool sel = hub.Key == SelectedKey;
            using var pen = new Pen(sel ? UsbColors.Select : UsbColors.Border, sel ? 2.6f : 1.2f);
            g.DrawPath(pen, path);
        }

        var hd = hub.HeaderBounds;
        bool collapsed = IsCollapsed(hub);
        Label(g, hub.Title, _fTitle, Color.FromArgb(33, 33, 33), new RectangleF(hd.X + 10, hd.Y + 4, hd.Width - 40, 18));
        Label(g, collapsed ? "▸" : "▾", _fTitle, UsbColors.Muted, new RectangleF(hd.Right - 26, hd.Y + 4, 18, 18), Center);
        Label(g, hub.Kind, _fSmall, UsbColors.Muted, new RectangleF(hd.X + 10, hd.Y + 21, hd.Width - 18, 16));

        int connected = hub.Ports.Count(p => p.AnyConnected);
        string line3 = L.T($"{hub.Ports.Count} port · {connected} dolu", $"{hub.Ports.Count} ports · {connected} in use");
        if (hub.VidPid.Length > 0) line3 += " · " + hub.VidPid;
        float l3w = hd.Width - 18;
        if (sum.Any)
        {
            string s = $"Σ ↓ {RateInfo.Fmt(sum.In)} ↑ {RateInfo.Fmt(sum.Out)}";
            Label(g, s, _fSmall, sum.In + sum.Out > 1024 ? UsbColors.Live : UsbColors.Muted, new RectangleF(hd.X + 10, hd.Y + 37, hd.Width - 18, 16), RightAlign);
            l3w = hd.Width * 0.5f;
        }
        Label(g, line3, _fSmall, UsbColors.Muted, new RectangleF(hd.X + 10, hd.Y + 37, l3w, 16));

        using (var sep = new Pen(Color.FromArgb(214, 220, 226)))
            g.DrawLine(sep, hd.X, hd.Bottom, hd.Right, hd.Bottom);

        int i = 0;
        foreach (var p in hub.Ports)
        {
            if (p.Bounds.IsEmpty) continue;
            DrawPortRow(g, p, i++);
        }
        if (!hub.SummaryRow.IsEmpty)
        {
            int hidden = collapsed ? hub.Ports.Count : hub.Ports.Count(p => p.Bounds.IsEmpty);
            string t = collapsed ? L.T($"▸ {hidden} port gizli — açmak için tıklayın", $"▸ {hidden} ports hidden — click to expand") : L.T($"+ {hidden} boş port gizli", $"+ {hidden} empty ports hidden");
            Label(g, t, _fSmall, UsbColors.Muted, new RectangleF(hub.SummaryRow.X + 10, hub.SummaryRow.Y, hub.SummaryRow.Width - 20, RowH));
        }
    }

    private float Badge(Graphics g, string text, float x, RectangleF row, Color? active, Color outline)
    {
        float w = text.Length <= 1 ? 16 : 26;
        var r = new RectangleF(x, row.Y + 4, w, RowH - 8);
        using var path = Rounded(r, 3);
        if (active is { } c)
        {
            using var b = new SolidBrush(c);
            g.FillPath(b, path);
            Label(g, text, _fBadge, Color.White, r, Center);
        }
        else
        {
            using var pen = new Pen(outline, 1f);
            g.DrawPath(pen, path);
            Label(g, text, _fBadge, outline, r, Center);
        }
        return x + w + 4;
    }

    private void DrawPortRow(Graphics g, PPort p, int i)
    {
        var r = p.Bounds;
        if (i % 2 == 1)
            using (var b = new SolidBrush(Color.FromArgb(243, 245, 247))) g.FillRectangle(b, r.X + 1, r.Y, r.Width - 2, r.Height);
        if (p.Key == SelectedKey)
            using (var pen = new Pen(UsbColors.Select, 2f)) g.DrawRectangle(pen, r.X + 2, r.Y + 1, r.Width - 4, r.Height - 2);

        Label(g, p.Label, _fPort, Color.FromArgb(55, 55, 55), new RectangleF(r.X + 10, r.Y, 36, RowH));
        float bx = r.X + 46;
        var idle = Color.FromArgb(170, 178, 186);
        if (p.Hs != null) bx = Badge(g, "2.0", bx, r, p.Hs.Connected ? UsbColors.Of(p.Hs.Link) : null, idle);
        if (p.Ss != null) bx = Badge(g, "3.x", bx, r, p.Ss.Connected ? UsbColors.Of(p.Ss.Link) : null, UsbColors.Usb3);
        if (p.TypeC) bx = Badge(g, "C", bx, r, null, idle);
        if (p.PropsOk && !p.UserConnectable)
        {
            Label(g, L.T("dahili", "internal"), _fSmall, idle, new RectangleF(bx, r.Y, 40, RowH));
            bx += 40;
        }

        string txt;
        Color col;
        var fail = p.Failure;
        if (fail != null)
        {
            txt = fail;
            col = UsbColors.Error;
        }
        else if (p.AnyConnected)
        {
            var child = p.Children.FirstOrDefault();
            var (lane, dual) = child is null ? (p.Ss is { Connected: true } ? p.Ss : p.Hs, false) : UplinkOf(child);
            txt = lane is null ? L.T("bağlı", "connected") : UsbTopology.LinkShort(lane);
            if (dual) txt += " + USB 2";
            col = lane is null ? UsbColors.Muted : UsbColors.Of(lane.Link);
            if (lane is { Underperforming: true })
            {
                txt = "⚠ " + txt;
                col = UsbColors.Warn;
            }
        }
        else
        {
            txt = L.T("boş", "empty");
            col = idle;
        }
        Label(g, txt, p.AnyConnected ? _fPort : _fSmall, col, new RectangleF(bx, r.Y, r.Right - bx - 10, RowH), RightAlign);
    }

    private string? FunctionsLine(PDevice d)
    {
        var f = d.Port.Functions;
        string? name = d.Port.Device?.Name;
        var items = f.ToList();
        if (name != null && UsbTopology.IsGenericName(name) && items.Count > 0) items.Remove(UsbTopology.DisplayName(d.Port));
        if (items.Count == 0) return null;
        string s = string.Join(" · ", items.Take(3));
        if (items.Count > 3) s += $" · +{items.Count - 3}";
        return s;
    }

    private static string DeviceTitle(PDevice d) => UsbTopology.DisplayName(d.Port);

    private void DrawDevice(Graphics g, PDevice d)
    {
        var r = d.Bounds;
        var port = d.Port;
        var color = UsbColors.Of(port.Link);
        using (var path = Rounded(r, 7))
        {
            using (var fill = new SolidBrush(Color.White)) g.FillPath(fill, path);
            float a = FlashAlpha(d.Key);
            if (a > 0)
                using (var fb = new SolidBrush(Color.FromArgb((int)(150 * a), 129, 199, 132))) g.FillPath(fb, path);
            var oldClip = g.Clip;
            g.SetClip(path, CombineMode.Intersect);
            using (var sb = new SolidBrush(color)) g.FillRectangle(sb, r.X, r.Y, 6, r.Height);
            g.Clip = oldClip;
            bool sel = d.Key == SelectedKey;
            using var pen = new Pen(sel ? UsbColors.Select : UsbColors.Border, sel ? 2.6f : 1.2f);
            g.DrawPath(pen, path);
        }

        float x = r.X + 14, w = r.Width - 22, y = r.Y + 6;
        Label(g, DeviceTitle(d), _fTitle, Color.FromArgb(33, 33, 33), new RectangleF(x, y, w, 18));
        y += 20;

        string speed = UsbTopology.LinkShort(port);
        var sz = g.MeasureString(speed, _fBadge);
        var pill = new RectangleF(x, y + 1, sz.Width + 12, 17);
        using (var pp = Rounded(pill, 4))
        using (var pb = new SolidBrush(color))
            g.FillPath(pb, pp);
        Label(g, speed, _fBadge, Color.White, pill, Center);
        Label(g, $"bcdUSB {UsbTopology.BcdText(port.BcdUsb)} · {port.Vid:X4}:{port.Pid:X4}", _fSmall, UsbColors.Muted,
            new RectangleF(pill.Right + 8, y, r.Right - pill.Right - 16, 19));
        y += 22;

        if (FunctionsLine(d) is { } fl)
        {
            Label(g, fl, _fSmall, UsbColors.Muted, new RectangleF(x, y, w, 16));
            y += 16;
        }

        if (Rates.TryGetValue(port.DeviceId ?? "", out var rate))
            Label(g, L.T("Veri akışı: ", "Data rate: ") + rate.Short, _fText, rate.Total > 1024 ? UsbColors.Live : Color.FromArgb(80, 90, 100), new RectangleF(x, y, w, 17));
        else
            Label(g, L.T("Veri akışı: ölçülemiyor (sayaç yok)", "Data rate: not measurable (no counters)"), _fSmall, Color.FromArgb(160, 166, 172), new RectangleF(x, y, w, 17));
        y += 17;

        if (port.Underperforming)
        {
            string cap = port.SSPCapable ? "SuperSpeed+" : "USB 3";
            Label(g, L.T($"⚠ {cap} destekli, düşük hızda çalışıyor", $"⚠ {cap} capable, running at lower speed"), _fSmall, UsbColors.Warn, new RectangleF(x, y, w, 16));
            y += 16;
        }
        if (port.Device is null)
            Label(g, L.T("Windows aygıt düğümü eşleşmedi", "No matching Windows device node"), _fSmall, UsbColors.Error, new RectangleF(x, y, w, 16));
        else if (port.Device.HasProblem)
            Label(g, L.T("Sorun: ", "Problem: ") + Topology.StatusText(port.Device), _fSmall, UsbColors.Error, new RectangleF(x, y, w, 16));
    }

    // ---------------- etkileşim ----------------

    private object? HitTest(Point p, out PointF logical)
    {
        logical = new PointF(p.X / S, p.Y / S);
        for (int i = _hits.Count - 1; i >= 0; i--)
            if (_hits[i].R.Contains(logical)) return _hits[i].Target;
        return null;
    }

    public static string? KeyOf(object? o) => o switch
    {
        PDevice d => d.Key,
        PHub h => h.Key,
        PPort p => p.Key,
        _ => null,
    };

    public object? FindByKey(string? key)
    {
        if (key is null) return null;
        foreach (var h in UsbPhysical.AllHubs(Roots))
        {
            if (h.Key == key) return h;
            foreach (var p in h.Ports)
            {
                if (p.Key == key) return p;
                foreach (var c in p.Children)
                    if (c is PDevice d && d.Key == key) return d;
            }
        }
        return null;
    }

    private void Toggle(PHub h)
    {
        if (!Toggled.Remove(h.Key)) Toggled.Add(h.Key);
        Relayout();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        var t = HitTest(e.Location, out var lp);
        if (t is HubToggle ht)
        {
            if (IsCollapsed(ht.Hub)) Toggle(ht.Hub);
            else
            {
                ShowEmpty = true;
                Relayout();
            }
            return;
        }
        if (t is PHub h && lp.X > h.HeaderBounds.Right - 30 && e.Button == MouseButtons.Left)
        {
            Toggle(h);
            return;
        }
        SelectedKey = KeyOf(t);
        Invalidate();
        SelectionChanged?.Invoke(t);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (HitTest(e.Location, out _) is PHub h) Toggle(h);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Cursor = HitTest(e.Location, out _) is null ? Cursors.Default : Cursors.Hand;
    }

    public event Action<int>? ZoomRequested;

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if ((ModifierKeys & Keys.Control) != 0)
        {
            ZoomRequested?.Invoke(Math.Sign(e.Delta));
        }
        else if (Parent is ScrollableControl sc)
        {
            var cur = sc.AutoScrollPosition;
            int step = e.Delta / 2;
            sc.AutoScrollPosition = (ModifierKeys & Keys.Shift) != 0
                ? new Point(-cur.X - step, -cur.Y)
                : new Point(-cur.X, -cur.Y - step);
        }
        if (e is HandledMouseEventArgs he) he.Handled = true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _fTitle.Dispose();
            _fText.Dispose();
            _fSmall.Dispose();
            _fBadge.Dispose();
            _fPort.Dispose();
        }
        base.Dispose(disposing);
    }
}
