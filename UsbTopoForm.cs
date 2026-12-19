namespace DeviceTopo;

/// <summary>USB hub ve aygıtlarının canlı, görsel topolojisi.</summary>
public sealed class UsbTopoForm : Form
{
    private const int HighlightSeconds = 6;

    private readonly UsbCanvas _canvas = new();
    private readonly Panel _scroll = new() { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.White };
    private readonly ListView _details = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true, ShowItemToolTips = true };
    private readonly ListView _log = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, ShowItemToolTips = true };
    private readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripStatusLabel _last = new();
    private readonly ToolStripButton _empty = new(L.T("Boş portlar", "Empty ports")) { CheckOnClick = true, Checked = true, ToolTipText = L.T("Boş port satırlarını göster/gizle", "Show/hide empty port rows") };
    private readonly ToolStripLabel _zoomLabel = new("%100");
    private readonly ToolStripButton _netRate = new(L.T("Ağ aygıtı hızını ölç", "Measure network device rate"))
    {
        CheckOnClick = true,
        ToolTipText = L.T("USB ağ bağdaştırıcılarının (Wi-Fi/Ethernet) veri akışını saniyede bir sürücüden sorgular." +
                           "\nUSB Wi-Fi kartında, özellikle erişim noktası açıkken, bağlantıyı bozabilir; varsayılan kapalı.",
                           "Queries the driver once a second for the data rate of USB network adapters (Wi-Fi/Ethernet)." +
                           "\nOn a USB Wi-Fi card, especially with a hotspot running, this can disrupt the connection; off by default."),
    };

    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = 400 };
    // Tarama olay tabanlı (WM_DEVICECHANGE); bu yalnız kaçan olaya karşı güvenlik ağı.
    private readonly System.Windows.Forms.Timer _safety = new() { Interval = 60000 };
    private readonly System.Windows.Forms.Timer _rateTimer = new() { Interval = 1000 };
    private readonly System.Windows.Forms.Timer _anim = new() { Interval = 80 };

    private readonly UsbRateMeter _meter = new();
    private readonly Action<string>? _showInTree;
    private List<DeviceInfo>? _snap;
    private UsbScan? _scan;
    private Dictionary<string, (string Name, UsbLink Link)>? _prev;
    private bool _scanning, _rescan, _measuring;
    private object? _selected;

    public UsbTopoForm(Action<string>? showInTree = null)
    {
        _showInTree = showInTree;
        Text = L.T("DeviceTopo — USB Topolojisi (canlı)", "DeviceTopo — USB Topology (live)");
        Width = 1500;
        Height = 900;
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        if (Program.AppIcon != null) Icon = Program.AppIcon;

        _details.Columns.Add(L.T("Özellik", "Property"), 170);
        _details.Columns.Add(L.T("Değer", "Value"), 400);
        _log.Columns.Add(L.T("Saat", "Time"), 70);
        _log.Columns.Add(L.T("Olay", "Event"), 90);
        _log.Columns.Add(L.T("Aygıt", "Device"), 230);
        _log.Columns.Add(L.T("Ayrıntı", "Detail"), 260);

        _scroll.Controls.Add(_canvas);

        var right = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        right.Panel1.Controls.Add(_details);
        right.Panel2.Controls.Add(_log);
        right.Panel2.Controls.Add(new Label { Text = L.T("Son değişiklikler", "Recent changes"), Dock = DockStyle.Top, Height = 22, Padding = new Padding(4, 4, 0, 0) });

        var main = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel2 };
        main.Panel1.Controls.Add(_scroll);
        main.Panel2.Controls.Add(right);

        var tools = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden };
        tools.Items.Add(new ToolStripButton(L.T("Yenile", "Refresh"), null, (_, _) => RequestScan()) { ToolTipText = "F5" });
        tools.Items.Add(_empty);
        tools.Items.Add(new ToolStripButton(L.T("Tümünü aç", "Expand all"), null, (_, _) => SetAllCollapsed(false)));
        tools.Items.Add(new ToolStripSeparator());
        tools.Items.Add(new ToolStripButton("−", null, (_, _) => ZoomBy(-1)) { ToolTipText = L.T("Uzaklaştır (Ctrl + tekerlek)", "Zoom out (Ctrl + wheel)") });
        tools.Items.Add(_zoomLabel);
        tools.Items.Add(new ToolStripButton("+", null, (_, _) => ZoomBy(1)) { ToolTipText = L.T("Yakınlaştır (Ctrl + tekerlek)", "Zoom in (Ctrl + wheel)") });
        tools.Items.Add(new ToolStripSeparator());
        tools.Items.Add(_netRate);
        tools.Items.Add(new ToolStripSeparator());
        tools.Items.Add(new ToolStripButton(L.T("Resim olarak kaydet…", "Save as image…"), null, (_, _) => SavePng()));
        if (_showInTree != null)
            tools.Items.Add(new ToolStripButton(L.T("Aygıt ağacında göster", "Show in device tree"), null, (_, _) => ShowInTree()));
        tools.Items.Add(L.Picker());

        var legend = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Top };
        legend.Items.Add(new ToolStripLabel(L.T("Bağlantı hızı:", "Link speed:")));
        void Leg(string t, Color c) => legend.Items.Add(new ToolStripLabel("■ " + t) { ForeColor = c });
        Leg(L.T("USB 1 — 1,5 / 12 Mbit/s", "USB 1 — 1.5 / 12 Mbit/s"), UsbColors.Usb1);
        Leg("USB 2 — 480 Mbit/s", UsbColors.Usb2);
        Leg("USB 3 — 5 Gbit/s", UsbColors.Usb3);
        Leg("USB 3 SuperSpeed+ — 10 / 20 Gbit/s", UsbColors.Usb3Plus);
        Leg(L.T("⚠ olduğundan düşük hızda", "⚠ below its capable speed"), UsbColors.Warn);
        legend.Items.Add(new ToolStripSeparator());
        legend.Items.Add(new ToolStripLabel(L.T("Çizgide akan beyaz noktalar: ölçülen veri akışı var", "White dots moving along a line: measured data flow")) { ForeColor = UsbColors.Live });

        var statusBar = new StatusStrip();
        statusBar.Items.Add(_status);
        statusBar.Items.Add(_last);

        Controls.Add(main);
        Controls.Add(legend);
        Controls.Add(tools);
        Controls.Add(statusBar);

        var menu = new ContextMenuStrip();
        if (_showInTree != null) menu.Items.Add(L.T("Aygıt ağacında göster", "Show in device tree"), null, (_, _) => ShowInTree());
        menu.Items.Add(L.T("Ayrıntıları kopyala", "Copy details"), null, (_, _) => CopyDetails());
        _canvas.ContextMenuStrip = menu;

        _canvas.SelectionChanged += o => { _selected = o; ShowDetails(); };
        _canvas.ZoomRequested += ZoomBy;
        _netRate.Checked = Ayarlar.AgHiziOlc;
        _meter.MeasureNetwork = _netRate.Checked;
        _netRate.CheckedChanged += (_, _) =>
        {
            Ayarlar.AgHiziOlc = _netRate.Checked;
            _meter.MeasureNetwork = _netRate.Checked;
            MeasureRates();
        };
        Resize += (_, _) =>
        {
            // Küçültülünce ölçüm ve canlandırma durur (görülmeyen şey için aygıt sorgulanmaz)
            bool min = WindowState == FormWindowState.Minimized;
            _rateTimer.Enabled = !min;
            _anim.Enabled = !min;
        };
        _empty.CheckedChanged += (_, _) => { _canvas.ShowEmpty = _empty.Checked; _canvas.Relayout(); };
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.F5) RequestScan();
            else if (e.Control && (e.KeyCode == Keys.Add || e.KeyCode == Keys.Oemplus)) ZoomBy(1);
            else if (e.Control && (e.KeyCode == Keys.Subtract || e.KeyCode == Keys.OemMinus)) ZoomBy(-1);
        };

        _debounce.Tick += (_, _) => { _debounce.Stop(); RequestScan(); };
        _safety.Tick += (_, _) => RequestScan();
        _rateTimer.Tick += (_, _) => MeasureRates();
        _anim.Tick += (_, _) =>
        {
            bool flashing = _canvas.Flash.Count > 0;
            if (flashing)
                foreach (var k in _canvas.Flash.Where(kv => kv.Value < DateTime.Now).Select(kv => kv.Key).ToList())
                    _canvas.Flash.Remove(k);
            if (_canvas.HasActivity) _canvas.DashOffset = (_canvas.DashOffset + 0.6f) % 400;
            if (_canvas.HasActivity || flashing) _canvas.Invalidate();
        };

        Shown += (_, _) =>
        {
            main.SplitterDistance = Math.Max(400, main.Width - 440);
            right.SplitterDistance = Math.Max(200, right.Height * 62 / 100);
            _safety.Start();
            _rateTimer.Start();
            _anim.Start();
            RequestScan();
        };
        FormClosed += (_, _) =>
        {
            _safety.Stop();
            _rateTimer.Stop();
            _anim.Stop();
            _debounce.Stop();
        };
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_DEVICECHANGE && (int)m.WParam == Native.DBT_DEVNODES_CHANGED)
        {
            _debounce.Stop();
            _debounce.Start();
        }
        base.WndProc(ref m);
    }

    private async void RequestScan()
    {
        if (_scanning) { _rescan = true; return; }
        _scanning = true;
        try
        {
            do
            {
                _rescan = false;
                var (snap, scan) = await Task.Run(() =>
                {
                    var s = Topology.Scan();
                    return (s, UsbTopology.Scan(s));
                });
                if (IsDisposed) return;
                Apply(snap, scan);
            } while (_rescan);
        }
        catch (Exception ex)
        {
            _status.Text = L.T("Tarama hatası: ", "Scan error: ") + ex.Message;
        }
        finally
        {
            _scanning = false;
        }
    }

    private void Apply(List<DeviceInfo> snap, UsbScan scan)
    {
        _snap = snap;
        _scan = scan;
        var roots = UsbPhysical.Build(scan);

        var now = new Dictionary<string, (string Name, UsbLink Link)>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in scan.AllPorts.Where(p => p.Connected))
            now[p.DeviceId ?? p.Key] = (p.Device?.Name ?? $"{p.Vid:X4}:{p.Pid:X4}", p.Link);

        bool changed = false;
        if (_prev != null)
        {
            foreach (var (id, v) in now)
            {
                if (!_prev.TryGetValue(id, out var old))
                {
                    AddLog(L.T("Bağlandı", "Connected"), v.Name, LinkName(v.Link), Color.FromArgb(198, 239, 206));
                    var physKey = PhysicalKeyFor(roots, id);
                    if (physKey != null) _canvas.Flash[physKey] = DateTime.Now.AddSeconds(HighlightSeconds);
                    changed = true;
                }
                else if (old.Link != v.Link)
                {
                    AddLog(L.T("Hız değişti", "Speed changed"), v.Name, $"{LinkName(old.Link)} → {LinkName(v.Link)}", Color.FromArgb(255, 235, 156));
                    changed = true;
                }
            }
            foreach (var (id, v) in _prev)
                if (!now.ContainsKey(id))
                {
                    AddLog(L.T("Çıkarıldı", "Removed"), v.Name, LinkName(v.Link), Color.FromArgb(255, 199, 206));
                    changed = true;
                }
        }
        _prev = now;

        var scrollPos = _scroll.AutoScrollPosition;
        _canvas.Roots = roots;
        _canvas.Relayout();
        _scroll.AutoScrollPosition = new Point(-scrollPos.X, -scrollPos.Y);

        if (_pendingSelect != null && _canvas.FindByKey(_pendingSelect) is { } want)
        {
            _canvas.SelectedKey = _pendingSelect;
            _pendingSelect = null;
            ScrollTo(want);
        }
        _selected = _canvas.FindByKey(_canvas.SelectedKey);
        if (_selected is null) _canvas.SelectedKey = null;
        ShowDetails();

        int phys = UsbPhysical.AllHubs(roots).Count(h => !h.IsRoot);
        int devs = UsbPhysical.AllDevices(roots).Count();
        _status.Text = L.T($"{scan.Roots.Count} denetleyici · {phys} fiziksel hub ({scan.Hubs.Count - scan.Roots.Count} mantıksal) · {devs} aygıt · tarama {DateTime.Now:HH:mm:ss} ({scan.ElapsedMs} ms) · canlı izleme açık",
                           $"{scan.Roots.Count} controllers · {phys} physical hubs ({scan.Hubs.Count - scan.Roots.Count} logical) · {devs} devices · scan {DateTime.Now:HH:mm:ss} ({scan.ElapsedMs} ms) · live monitoring on");
        if (changed) _last.Text = L.T("Son değişiklik: ", "Last change: ") + DateTime.Now.ToString("HH:mm:ss");
    }

    private string? _pendingSelect;

    /// <summary>Bildirime tıklanınca: aygıtı seçer ve görünür yere kaydırır (gerekirse sonraki taramada).</summary>
    public void SelectWhenReady(string key)
    {
        if (_canvas.FindByKey(key) is { } node)
        {
            _canvas.SelectedKey = key;
            _selected = node;
            ScrollTo(node);
            _canvas.Invalidate();
            ShowDetails();
        }
        else
        {
            _pendingSelect = key;
            RequestScan();
        }
    }

    private void ScrollTo(object node)
    {
        RectangleF r = node switch
        {
            PNode n => n.Bounds,
            PPort p => p.Bounds,
            _ => RectangleF.Empty,
        };
        if (r.IsEmpty) return;
        float s = _canvas.DeviceDpi / 96f * _canvas.Zoom;
        int x = Math.Max(0, (int)(r.X * s) - 60);
        int y = Math.Max(0, (int)(r.Y * s) - 60);
        _scroll.AutoScrollPosition = new Point(x, y);
    }

    private static string? PhysicalKeyFor(List<PHub> roots, string deviceId)
    {
        foreach (var h in UsbPhysical.AllHubs(roots))
        {
            if (h.Halves.Any(x => string.Equals(x.InstanceId, deviceId, StringComparison.OrdinalIgnoreCase))) return h.Key;
            foreach (var p in h.Ports)
                foreach (var c in p.Children)
                    if (c is PDevice d && string.Equals(d.Port.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase)) return d.Key;
        }
        return null;
    }

    private static string LinkName(UsbLink l) => l switch
    {
        UsbLink.Low => L.T("USB 1 · 1,5 Mbit/s", "USB 1 · 1.5 Mbit/s"),
        UsbLink.Full => "USB 1 · 12 Mbit/s",
        UsbLink.High => "USB 2 · 480 Mbit/s",
        UsbLink.Super => "USB 3 · 5 Gbit/s",
        UsbLink.SuperPlus => "USB 3 · SuperSpeed+",
        _ => L.T("hız okunamadı", "speed unreadable"),
    };

    private async void MeasureRates()
    {
        if (_measuring || _scan is null || _snap is null) return;
        _measuring = true;
        try
        {
            var scan = _scan;
            var snap = _snap;
            var rates = await Task.Run(() => _meter.Measure(scan, snap));
            if (IsDisposed) return;
            _canvas.Rates = rates;
            _canvas.Invalidate();
            if (_selected is PDevice or PHub) ShowDetails();
        }
        catch
        {
            // ölçüm hatası topolojiyi etkilemez; değer gösterilmez
        }
        finally
        {
            _measuring = false;
        }
    }

    private void ZoomBy(int dir)
    {
        float[] steps = { 0.5f, 0.6f, 0.75f, 0.9f, 1f, 1.1f, 1.25f, 1.5f, 1.75f, 2f };
        int i = Array.FindIndex(steps, z => Math.Abs(z - _canvas.Zoom) < 0.01f);
        if (i < 0) i = 4;
        i = Math.Clamp(i + dir, 0, steps.Length - 1);
        _canvas.Zoom = steps[i];
        _zoomLabel.Text = $"%{steps[i] * 100:0}";
        _canvas.Relayout();
    }

    private void SetAllCollapsed(bool collapsed)
    {
        _canvas.Toggled.Clear();
        foreach (var h in UsbPhysical.AllHubs(_canvas.Roots))
            if (_canvas.IsCollapsed(h) != collapsed) _canvas.Toggled.Add(h.Key);
        _canvas.Relayout();
    }

    private void AddLog(string kind, string name, string detail, Color color)
    {
        _log.Items.Insert(0, new ListViewItem(new[] { DateTime.Now.ToString("HH:mm:ss"), kind, name, detail }) { BackColor = color, ForeColor = Color.Black });
        while (_log.Items.Count > 500) _log.Items.RemoveAt(_log.Items.Count - 1);
    }

    private List<(string, string)> DetailRows()
    {
        var rows = new List<(string, string)>();
        switch (_selected)
        {
            case null:
                rows.Add((L.T("İpucu", "Tip"), L.T("Ayrıntı için bir hub başlığına, port satırına ya da aygıt kutusuna tıklayın.", "Click a hub header, port row or device box for details.")));
                rows.Add(("", L.T("Hub başlığındaki ▾ / çift tık: portları katla / aç · Ctrl + tekerlek: yakınlaştır", "▾ on a hub header / double-click: collapse / expand ports · Ctrl + wheel: zoom")));
                break;

            case PDevice d:
                _canvas.Rates.TryGetValue(d.Port.DeviceId ?? "", out var rate);
                rows.AddRange(UsbTopology.PortDetails(d.Port, rate));
                break;

            case PPort p:
                rows.Add((L.T("Fiziksel port", "Physical port"), $"{p.Label} — {p.Owner.Title}"));
                foreach (var lane in p.Lanes)
                {
                    string which = UsbPhysical.IsSsLane(lane) ? L.T("USB 3 hattı", "USB 3 lane") : L.T("USB 2 hattı", "USB 2 lane");
                    rows.Add((which, $"{lane.Hub.Name} · port {lane.Index} · {UsbTopology.StatusText(lane)} · {L.T("destek", "supports")}: {UsbTopology.ProtocolsText(lane)}"));
                    if (lane.Connected) rows.Add((L.T($"{which} bağlantısı", $"{which} link"), UsbTopology.LinkLong(lane) + (lane.Device?.Name is { } n ? " — " + n : "")));
                }
                rows.Add((L.T("Konnektör", "Connector"), UsbTopology.ConnectorText(p.PropsOk, p.TypeC, p.UserConnectable)));
                rows.Add((L.T("Takılı", "Plugged in"), p.Children.Count == 0 ? Topology.None : string.Join(" | ", p.Children.Select(c => c is PHub h ? h.Title + " (hub)" : ((PDevice)c).Port.Device?.Name ?? "?"))));
                break;

            case PHub h:
                rows.Add((L.T("Ad", "Name"), h.Title));
                rows.Add((L.T("Tür", "Type"), h.Kind));
                if (h.IsRoot) rows.Add((L.T("Denetleyici", "Controller"), h.Controller?.Name ?? Topology.None));
                for (int i = 0; i < h.Halves.Count; i++)
                {
                    var half = h.Halves[i];
                    rows.Add((L.T($"Mantıksal hub {i + 1}", $"Logical hub {i + 1}"), $"{half.Name} · {UsbTopology.HubTypeText(half)} · {half.PortCount} port"));
                    rows.Add((L.T("  örnek yolu", "  instance path"), half.InstanceId));
                    if (half.Error != null) rows.Add((L.T("  hata", "  error"), half.Error));
                }
                rows.Add((L.T("Fiziksel port", "Physical ports"), h.Ports.Count.ToString()));
                rows.Add((L.T("Dolu port", "Ports in use"), h.Ports.Count(p => p.AnyConnected).ToString()));
                if (!h.IsRoot)
                {
                    rows.Add((L.T("Üst bağlantı (USB 3 hattı)", "Uplink (USB 3 lane)"), h.UplinkSs is { Connected: true } ss ? UsbTopology.LinkLong(ss) : Topology.None));
                    rows.Add((L.T("Üst bağlantı (USB 2 hattı)", "Uplink (USB 2 lane)"), h.UplinkHs is { Connected: true } hs ? UsbTopology.LinkLong(hs) : Topology.None));
                    rows.Add(("VID:PID", h.VidPid.Length == 0 ? Topology.None : h.VidPid));
                    rows.Add((L.T("Kapsayıcı kimliği", "Container ID"), UsbTopology.GetContainer(h.Main.InstanceId)));
                }
                var devs = Flatten(h).ToList();
                var measured = devs.Where(d => _canvas.Rates.TryGetValue(d.Port.DeviceId ?? "", out var r) && r.InBps != null).ToList();
                if (measured.Count > 0)
                {
                    double i2 = measured.Sum(d => _canvas.Rates[d.Port.DeviceId!].InBps ?? 0);
                    double o2 = measured.Sum(d => _canvas.Rates[d.Port.DeviceId!].OutBps ?? 0);
                    rows.Add((L.T("Σ veri akışı (ölçülebilen aygıtlar)", "Σ data rate (measurable devices)"),
                        $"↓ {RateInfo.Fmt(i2)} ↑ {RateInfo.Fmt(o2)} — " + L.T($"{measured.Count}/{devs.Count} aygıt ölçülebiliyor", $"{measured.Count}/{devs.Count} devices measurable")));
                }
                else rows.Add((L.T("Σ veri akışı", "Σ data rate"), L.T($"bu hub altında ölçülebilen aygıt yok ({devs.Count} aygıt)", $"no measurable devices under this hub ({devs.Count} devices)")));
                break;
        }
        return rows;
    }

    private static IEnumerable<PDevice> Flatten(PHub h)
    {
        foreach (var c in h.Ports.SelectMany(p => p.Children))
        {
            if (c is PDevice d) yield return d;
            else foreach (var x in Flatten((PHub)c)) yield return x;
        }
    }

    private void ShowDetails()
    {
        int top = _details.TopItem?.Index ?? 0;
        _details.BeginUpdate();
        _details.Items.Clear();
        foreach (var (k, v) in DetailRows())
        {
            var it = new ListViewItem(new[] { k, v }) { ToolTipText = v };
            if (k == UsbTopology.WarningLabel) it.ForeColor = UsbColors.Warn;
            _details.Items.Add(it);
        }
        _details.EndUpdate();
        if (top > 0 && top < _details.Items.Count) _details.TopItem = _details.Items[top];
    }

    private void CopyDetails()
    {
        var rows = DetailRows();
        if (rows.Count > 0) Clipboard.SetText(string.Join(Environment.NewLine, rows.Select(r => $"{r.Item1}\t{r.Item2}")));
    }

    private void ShowInTree()
    {
        string? id = _selected switch
        {
            PDevice d => d.Port.DeviceId,
            PHub h => h.Main.InstanceId,
            PPort p => p.Lanes.Select(l => l.DeviceId).FirstOrDefault(x => x != null),
            _ => null,
        };
        if (id != null) _showInTree?.Invoke(id);
    }

    private void SavePng()
    {
        using var dlg = new SaveFileDialog
        {
            Filter = L.T("PNG resmi (*.png)|*.png", "PNG image (*.png)|*.png"),
            FileName = L.T("usb_topolojisi_", "usb_topology_") + $"{DateTime.Now:yyyyMMdd_HHmmss}.png",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        using var bmp = _canvas.RenderBitmap(DeviceDpi / 96f * 1.25f);
        bmp.Save(dlg.FileName, System.Drawing.Imaging.ImageFormat.Png);
    }

    /// <summary>Doğrulama/dışa aktarma: pencere açmadan tüm şemayı PNG'ye çizer.</summary>
    public static void RenderToFile(string path, float scale)
    {
        var snap = Topology.Scan();
        var scan = UsbTopology.Scan(snap);
        var meter = new UsbRateMeter();
        meter.Measure(scan, snap);
        Thread.Sleep(1000);
        var rates = meter.Measure(scan, snap);
        using var canvas = new UsbCanvas { Roots = UsbPhysical.Build(scan), Rates = rates };
        canvas.Relayout();
        using var bmp = canvas.RenderBitmap(scale);
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }
}
