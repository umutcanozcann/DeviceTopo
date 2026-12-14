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
    private readonly ToolStripButton _empty = new("Boş portlar") { CheckOnClick = true, Checked = true, ToolTipText = "Boş port satırlarını göster/gizle" };
    private readonly ToolStripLabel _zoomLabel = new("%100");
    private readonly ToolStripButton _netRate = new("Ağ aygıtı hızını ölç")
    {
        CheckOnClick = true,
        ToolTipText = "USB ağ bağdaştırıcılarının (Wi-Fi/Ethernet) veri akışını saniyede bir sürücüden sorgular." +
                      "\nUSB Wi-Fi kartında, özellikle erişim noktası açıkken, bağlantıyı bozabilir; varsayılan kapalı.",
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
        Text = "DeviceTopo — USB Topolojisi (canlı)";
        Width = 1500;
        Height = 900;
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        if (Program.AppIcon != null) Icon = Program.AppIcon;

        _details.Columns.Add("Özellik", 170);
        _details.Columns.Add("Değer", 400);
        _log.Columns.Add("Saat", 70);
        _log.Columns.Add("Olay", 90);
        _log.Columns.Add("Aygıt", 230);
        _log.Columns.Add("Ayrıntı", 260);

        _scroll.Controls.Add(_canvas);

        var right = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        right.Panel1.Controls.Add(_details);
        right.Panel2.Controls.Add(_log);
        right.Panel2.Controls.Add(new Label { Text = "Son değişiklikler", Dock = DockStyle.Top, Height = 22, Padding = new Padding(4, 4, 0, 0) });

        var main = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel2 };
        main.Panel1.Controls.Add(_scroll);
        main.Panel2.Controls.Add(right);

        var tools = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden };
        tools.Items.Add(new ToolStripButton("Yenile", null, (_, _) => RequestScan()) { ToolTipText = "F5" });
        tools.Items.Add(_empty);
        tools.Items.Add(new ToolStripButton("Tümünü aç", null, (_, _) => SetAllCollapsed(false)));
        tools.Items.Add(new ToolStripSeparator());
        tools.Items.Add(new ToolStripButton("−", null, (_, _) => ZoomBy(-1)) { ToolTipText = "Uzaklaştır (Ctrl + tekerlek)" });
        tools.Items.Add(_zoomLabel);
        tools.Items.Add(new ToolStripButton("+", null, (_, _) => ZoomBy(1)) { ToolTipText = "Yakınlaştır (Ctrl + tekerlek)" });
        tools.Items.Add(new ToolStripSeparator());
        tools.Items.Add(_netRate);
        tools.Items.Add(new ToolStripSeparator());
        tools.Items.Add(new ToolStripButton("Resim olarak kaydet…", null, (_, _) => SavePng()));
        if (_showInTree != null)
            tools.Items.Add(new ToolStripButton("Aygıt ağacında göster", null, (_, _) => ShowInTree()));

        var legend = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Top };
        legend.Items.Add(new ToolStripLabel("Bağlantı hızı:"));
        void L(string t, Color c) => legend.Items.Add(new ToolStripLabel("■ " + t) { ForeColor = c });
        L("USB 1 — 1,5 / 12 Mbit/s", UsbColors.Usb1);
        L("USB 2 — 480 Mbit/s", UsbColors.Usb2);
        L("USB 3 — 5 Gbit/s", UsbColors.Usb3);
        L("USB 3 SuperSpeed+ — 10 / 20 Gbit/s", UsbColors.Usb3Plus);
        L("⚠ olduğundan düşük hızda", UsbColors.Warn);
        legend.Items.Add(new ToolStripSeparator());
        legend.Items.Add(new ToolStripLabel("Çizgide akan beyaz noktalar: ölçülen veri akışı var") { ForeColor = UsbColors.Live });

        var statusBar = new StatusStrip();
        statusBar.Items.Add(_status);
        statusBar.Items.Add(_last);

        Controls.Add(main);
        Controls.Add(legend);
        Controls.Add(tools);
        Controls.Add(statusBar);

        var menu = new ContextMenuStrip();
        if (_showInTree != null) menu.Items.Add("Aygıt ağacında göster", null, (_, _) => ShowInTree());
        menu.Items.Add("Ayrıntıları kopyala", null, (_, _) => CopyDetails());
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
            _status.Text = "Tarama hatası: " + ex.Message;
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
                    AddLog("Bağlandı", v.Name, LinkName(v.Link), Color.FromArgb(198, 239, 206));
                    var physKey = PhysicalKeyFor(roots, id);
                    if (physKey != null) _canvas.Flash[physKey] = DateTime.Now.AddSeconds(HighlightSeconds);
                    changed = true;
                }
                else if (old.Link != v.Link)
                {
                    AddLog("Hız değişti", v.Name, $"{LinkName(old.Link)} → {LinkName(v.Link)}", Color.FromArgb(255, 235, 156));
                    changed = true;
                }
            }
            foreach (var (id, v) in _prev)
                if (!now.ContainsKey(id))
                {
                    AddLog("Çıkarıldı", v.Name, LinkName(v.Link), Color.FromArgb(255, 199, 206));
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
        _status.Text = $"{scan.Roots.Count} denetleyici · {phys} fiziksel hub ({scan.Hubs.Count - scan.Roots.Count} mantıksal) · {devs} aygıt · tarama {DateTime.Now:HH:mm:ss} ({scan.ElapsedMs} ms) · canlı izleme açık";
        if (changed) _last.Text = $"Son değişiklik: {DateTime.Now:HH:mm:ss}";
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
        UsbLink.Low => "USB 1 · 1,5 Mbit/s",
        UsbLink.Full => "USB 1 · 12 Mbit/s",
        UsbLink.High => "USB 2 · 480 Mbit/s",
        UsbLink.Super => "USB 3 · 5 Gbit/s",
        UsbLink.SuperPlus => "USB 3 · SuperSpeed+",
        _ => "hız okunamadı",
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
                rows.Add(("İpucu", "Ayrıntı için bir hub başlığına, port satırına ya da aygıt kutusuna tıklayın."));
                rows.Add(("", "Hub başlığındaki ▾ / çift tık: portları katla / aç · Ctrl + tekerlek: yakınlaştır"));
                break;

            case PDevice d:
                _canvas.Rates.TryGetValue(d.Port.DeviceId ?? "", out var rate);
                rows.AddRange(UsbTopology.PortDetails(d.Port, rate));
                break;

            case PPort p:
                rows.Add(("Fiziksel port", $"{p.Label} — {p.Owner.Title}"));
                foreach (var lane in p.Lanes)
                {
                    string which = UsbPhysical.IsSsLane(lane) ? "USB 3 hattı" : "USB 2 hattı";
                    rows.Add((which, $"{lane.Hub.Name} · port {lane.Index} · {UsbTopology.StatusText(lane)} · destek: {UsbTopology.ProtocolsText(lane)}"));
                    if (lane.Connected) rows.Add(($"{which} bağlantısı", UsbTopology.LinkLong(lane) + (lane.Device?.Name is { } n ? " — " + n : "")));
                }
                rows.Add(("Konnektör", !p.PropsOk ? "okunamadı" : (p.TypeC ? "USB Type-C" : "Type-C değil") + (p.UserConnectable ? ", kullanıcıya açık" : ", dahili")));
                rows.Add(("Takılı", p.Children.Count == 0 ? "yok" : string.Join(" | ", p.Children.Select(c => c is PHub h ? h.Title + " (hub)" : ((PDevice)c).Port.Device?.Name ?? "?"))));
                break;

            case PHub h:
                rows.Add(("Ad", h.Title));
                rows.Add(("Tür", h.Kind));
                if (h.IsRoot) rows.Add(("Denetleyici", h.Controller?.Name ?? "yok"));
                for (int i = 0; i < h.Halves.Count; i++)
                {
                    var half = h.Halves[i];
                    rows.Add(($"Mantıksal hub {i + 1}", $"{half.Name} · {UsbTopology.HubTypeText(half)} · {half.PortCount} port"));
                    rows.Add(($"  örnek yolu", half.InstanceId));
                    if (half.Error != null) rows.Add(("  hata", half.Error));
                }
                rows.Add(("Fiziksel port", h.Ports.Count.ToString()));
                rows.Add(("Dolu port", h.Ports.Count(p => p.AnyConnected).ToString()));
                if (!h.IsRoot)
                {
                    rows.Add(("Üst bağlantı (USB 3 hattı)", h.UplinkSs is { Connected: true } ss ? UsbTopology.LinkLong(ss) : "yok"));
                    rows.Add(("Üst bağlantı (USB 2 hattı)", h.UplinkHs is { Connected: true } hs ? UsbTopology.LinkLong(hs) : "yok"));
                    rows.Add(("VID:PID", h.VidPid.Length == 0 ? "yok" : h.VidPid));
                    rows.Add(("Kapsayıcı kimliği", UsbTopology.GetContainer(h.Main.InstanceId)));
                }
                var devs = Flatten(h).ToList();
                var measured = devs.Where(d => _canvas.Rates.TryGetValue(d.Port.DeviceId ?? "", out var r) && r.InBps != null).ToList();
                if (measured.Count > 0)
                {
                    double i2 = measured.Sum(d => _canvas.Rates[d.Port.DeviceId!].InBps ?? 0);
                    double o2 = measured.Sum(d => _canvas.Rates[d.Port.DeviceId!].OutBps ?? 0);
                    rows.Add(("Σ veri akışı (ölçülebilen aygıtlar)", $"↓ {RateInfo.Fmt(i2)} ↑ {RateInfo.Fmt(o2)} — {measured.Count}/{devs.Count} aygıt ölçülebiliyor"));
                }
                else rows.Add(("Σ veri akışı", $"bu hub altında ölçülebilen aygıt yok ({devs.Count} aygıt)"));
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
            if (k == "UYARI") it.ForeColor = UsbColors.Warn;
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
            Filter = "PNG resmi (*.png)|*.png",
            FileName = $"usb_topolojisi_{DateTime.Now:yyyyMMdd_HHmmss}.png",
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
