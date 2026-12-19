using System.Text;

namespace DeviceTopo;

public sealed class MainForm : Form
{
    private static readonly Guid UnknownClass = new("4d36e97e-e325-11ce-bfc1-08002be10318");
    private static readonly Color AddedColor = Color.FromArgb(198, 239, 206);
    private static readonly Color RemovedColor = Color.FromArgb(255, 199, 206);
    private static readonly Color ChangedColor = Color.FromArgb(255, 235, 156);
    private const int HighlightSeconds = 6;

    private readonly TreeView _tree = new() { Dock = DockStyle.Fill, HideSelection = false, ShowNodeToolTips = true };
    private readonly ListView _details = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true };
    private readonly ListView _log = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true };
    private readonly ImageList _images = new() { ColorDepth = ColorDepth.Depth32Bit };
    private readonly ToolStripTextBox _search = new() { AutoSize = false, Width = 220, ToolTipText = L.T("Ad ya da aygıt yolunda ara (Enter / F3: sonraki)", "Search name or device path (Enter / F3: next)") };
    private readonly ToolStripButton _showLocation = new(L.T("Konum bilgisi", "Location info")) { CheckOnClick = true, Checked = true };
    private readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripStatusLabel _lastChange = new();

    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = 400 };
    private readonly System.Windows.Forms.Timer _safetyNet = new() { Interval = 60000 };
    private readonly System.Windows.Forms.Timer _highlightTimer = new() { Interval = 1000 };

    private Dictionary<string, DeviceInfo> _current = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TreeNode> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, int> _iconIndex = new();
    private readonly List<(TreeNode Node, DateTime Until, bool Remove)> _highlights = new();
    private bool _scanning, _rescanRequested, _firstLoad = true;

    public MainForm()
    {
        Text = L.T("DeviceTopo — Aygıt Bağlantı Topolojisi (canlı)", "DeviceTopo — Device Connection Topology (live)");
        Width = 1280;
        Height = 820;
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        if (Program.AppIcon != null) Icon = Program.AppIcon;

        int iconSize = 16 * DeviceDpi / 96;
        _images.ImageSize = new Size(iconSize, iconSize);
        _images.Images.Add(SystemIcons.Application.ToBitmap());
        _tree.ImageList = _images;

        _details.Columns.Add(L.T("Özellik", "Property"), 190);
        _details.Columns.Add(L.T("Değer", "Value"), 520);
        _log.Columns.Add(L.T("Saat", "Time"), 80);
        _log.Columns.Add(L.T("Olay", "Event"), 90);
        _log.Columns.Add(L.T("Aygıt", "Device"), 300);
        _log.Columns.Add(L.T("Ayrıntı", "Detail"), 420);

        var right = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        right.Panel1.Controls.Add(_details);
        right.Panel2.Controls.Add(_log);
        right.Panel2.Controls.Add(new Label { Text = L.T("Son değişiklikler", "Recent changes"), Dock = DockStyle.Top, Height = 22, Padding = new Padding(4, 4, 0, 0) });

        var main = new SplitContainer { Dock = DockStyle.Fill };
        main.Panel1.Controls.Add(_tree);
        main.Panel2.Controls.Add(right);

        var tools = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden };
        tools.Items.Add(new ToolStripButton(L.T("Yenile", "Refresh"), null, (_, _) => RequestScan()) { ToolTipText = "F5" });
        tools.Items.Add(new ToolStripButton(L.T("Tümünü aç", "Expand all"), null, (_, _) => _tree.ExpandAll()));
        tools.Items.Add(new ToolStripButton(L.T("Tümünü kapat", "Collapse all"), null, (_, _) => { _tree.CollapseAll(); if (_tree.Nodes.Count > 0) _tree.Nodes[0].Expand(); }));
        tools.Items.Add(new ToolStripSeparator());
        tools.Items.Add(_showLocation);
        tools.Items.Add(new ToolStripSeparator());
        tools.Items.Add(new ToolStripLabel(L.T("Ara:", "Search:")));
        tools.Items.Add(_search);
        tools.Items.Add(new ToolStripButton(L.T("Sonraki", "Next"), null, (_, _) => FindNext()));
        tools.Items.Add(new ToolStripSeparator());
        tools.Items.Add(new ToolStripButton(L.T("Dışa aktar…", "Export…"), null, (_, _) => Export()));
        tools.Items.Add(new ToolStripSeparator());
        tools.Items.Add(new ToolStripButton(L.T("USB Topolojisi", "USB Topology"), null, (_, _) => OpenUsb()) { ToolTipText = L.T("USB hub ve aygıtlarının görsel şeması (Ctrl+U)", "Visual diagram of USB hubs and devices (Ctrl+U)") });
        tools.Items.Add(L.Picker());

        var statusBar = new StatusStrip();
        statusBar.Items.Add(_status);
        statusBar.Items.Add(_lastChange);

        Controls.Add(main);
        Controls.Add(tools);
        Controls.Add(statusBar);

        var menu = new ContextMenuStrip();
        menu.Items.Add(L.T("Aygıt örnek yolunu kopyala", "Copy device instance path"), null, (_, _) => { if (_tree.SelectedNode?.Tag is string id) Clipboard.SetText(id); });
        menu.Items.Add(L.T("Ayrıntıları kopyala", "Copy details"), null, (_, _) => CopyDetails());
        _tree.ContextMenuStrip = menu;
        _tree.NodeMouseClick += (_, e) => { if (e.Button == MouseButtons.Right) _tree.SelectedNode = e.Node; };
        _tree.AfterSelect += (_, _) => ShowDetails();

        _showLocation.CheckedChanged += (_, _) => RefreshAllTexts();
        _search.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; FindNext(); } };
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.F5) RequestScan();
            else if (e.KeyCode == Keys.F3) FindNext();
            else if (e.Control && e.KeyCode == Keys.F) _search.Focus();
            else if (e.Control && e.KeyCode == Keys.U) OpenUsb();
        };

        _debounce.Tick += (_, _) => { _debounce.Stop(); RequestScan(); };
        _safetyNet.Tick += (_, _) => RequestScan();
        _highlightTimer.Tick += (_, _) => ExpireHighlights();

        Shown += (_, _) =>
        {
            main.SplitterDistance = Math.Max(300, main.Width * 45 / 100);
            right.SplitterDistance = Math.Max(200, right.Height * 62 / 100);
            _safetyNet.Start();
            _highlightTimer.Start();
            RequestScan();
            if (ReopenUsb) { ReopenUsb = false; OpenUsb(); }
        };
        L.Changed += LanguageChanged;
        FormClosed += (_, _) => L.Changed -= LanguageChanged;
    }

    /// <summary>Dil değişince pencere aynı yer ve boyutta yeniden açılır (Program.Main döngüsü).</summary>
    public static bool RestartRequested;
    public static Rectangle? RestartBounds;
    public static FormWindowState RestartState;
    private static bool ReopenUsb;

    private void LanguageChanged() => BeginInvoke(() =>
    {
        if (IsDisposed) return;
        RestartRequested = true;
        RestartBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        RestartState = WindowState == FormWindowState.Minimized ? FormWindowState.Normal : WindowState;
        ReopenUsb = _usb is { IsDisposed: false };
        _usb?.Close();
        Close();
    });

    /// <summary>Windows, aygıt ağacı her değiştiğinde üst düzey pencerelere DBT_DEVNODES_CHANGED yollar.</summary>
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
        if (_scanning) { _rescanRequested = true; return; }
        _scanning = true;
        try
        {
            do
            {
                _rescanRequested = false;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var snap = await Task.Run(Topology.Scan);
                sw.Stop();
                if (IsDisposed) return;
                Apply(snap);
                _status.Text = L.T($"{snap.Count} aygıt bağlı · son tarama {DateTime.Now:HH:mm:ss} ({sw.ElapsedMilliseconds} ms) · canlı izleme açık",
                                  $"{snap.Count} devices present · last scan {DateTime.Now:HH:mm:ss} ({sw.ElapsedMilliseconds} ms) · live monitoring on");
            } while (_rescanRequested);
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

    private void Apply(List<DeviceInfo> snap)
    {
        if (snap.Count == 0) return; // kök okunamadı; eldeki ağaç silinmez
        var diff = Topology.Diff(_current, snap);
        bool first = _firstLoad;
        if (!first && diff.Added.Count == 0 && diff.Removed.Count == 0 && diff.Changed.Count == 0) return;

        _tree.BeginUpdate();
        try
        {
            foreach (var d in diff.Removed)
            {
                if (!_nodes.Remove(d.Id, out var node)) continue;
                node.BackColor = RemovedColor;
                node.Text = NodeText(d) + L.T("   (çıkarıldı)", "   (removed)");
                _highlights.Add((node, DateTime.Now.AddSeconds(HighlightSeconds), true));
                AddLog(L.T("Çıkarıldı", "Removed"), RemovedColor, d, d.Location ?? "");
            }

            foreach (var d in diff.Added) // ön-sıralı: üst aygıt önce gelir
            {
                var node = new TreeNode { Tag = d.Id };
                Style(node, d);
                Insert(node, d.ParentId);
                _nodes[d.Id] = node;
                if (first) continue;
                node.BackColor = AddedColor;
                _highlights.Add((node, DateTime.Now.AddSeconds(HighlightSeconds), false));
                for (var p = node.Parent; p != null; p = p.Parent) p.Expand();
                AddLog(L.T("Bağlandı", "Connected"), AddedColor, d, d.Location ?? "");
            }

            foreach (var (old, now) in diff.Changed)
            {
                if (!_nodes.TryGetValue(now.Id, out var node)) continue;
                Style(node, now);
                if (!string.Equals(old.ParentId, now.ParentId, StringComparison.OrdinalIgnoreCase))
                {
                    node.Remove();
                    Insert(node, now.ParentId);
                }
                node.BackColor = ChangedColor;
                _highlights.Add((node, DateTime.Now.AddSeconds(HighlightSeconds), false));
                AddLog(L.T("Değişti", "Changed"), ChangedColor, now, DescribeChange(old, now));
            }
        }
        finally
        {
            _tree.EndUpdate();
        }

        _current = snap.ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);

        if (first)
        {
            _firstLoad = false;
            _tree.ExpandAll();
            if (_tree.Nodes.Count > 0)
            {
                _tree.SelectedNode = _tree.Nodes[0];
                _tree.TopNode = _tree.Nodes[0];
            }
        }
        else
        {
            _lastChange.Text = L.T("Son değişiklik: ", "Last change: ") + $"{DateTime.Now:HH:mm:ss}  (+{diff.Added.Count} / −{diff.Removed.Count} / ~{diff.Changed.Count})";
            if (_tree.SelectedNode?.Tag is string sel && diff.Changed.Any(c => c.New.Id.Equals(sel, StringComparison.OrdinalIgnoreCase)))
                ShowDetails();
        }
    }

    private static string DescribeChange(DeviceInfo old, DeviceInfo now)
    {
        var parts = new List<string>();
        string none = Topology.None;
        if (old.Name != now.Name) parts.Add($"{L.T("ad", "name")}: {old.Name ?? none} → {now.Name ?? none}");
        if (old.ParentId != now.ParentId) parts.Add($"{L.T("üst aygıt", "parent")}: {old.ParentId ?? none} → {now.ParentId ?? none}");
        if (old.Location != now.Location) parts.Add($"{L.T("konum", "location")}: {old.Location ?? none} → {now.Location ?? none}");
        if (old.Status != now.Status || old.Problem != now.Problem)
            parts.Add($"{L.T("durum", "status")}: {Topology.StatusText(old)} → {Topology.StatusText(now)}");
        if (old.Class != now.Class) parts.Add($"{L.T("sınıf", "class")}: {old.Class ?? none} → {now.Class ?? none}");
        return string.Join("; ", parts);
    }

    private void Insert(TreeNode node, string? parentId)
    {
        var siblings = parentId != null && _nodes.TryGetValue(parentId, out var parent) ? parent.Nodes : _tree.Nodes;
        int i = 0;
        while (i < siblings.Count && string.Compare(siblings[i].Text, node.Text, StringComparison.CurrentCultureIgnoreCase) <= 0) i++;
        siblings.Insert(i, node);
    }

    private string NodeText(DeviceInfo d)
    {
        // Ad okunamadıysa uydurulmaz; aygıt örnek yolu gösterilir.
        string text = d.ParentId is null ? $"{Environment.MachineName}  ({d.Id})" : d.Name ?? d.Id;
        if (_showLocation.Checked && d.Location != null) text += $"   [{d.Location}]";
        if (d.HasProblem) text += $"   ⚠ {Topology.StatusText(d)}";
        return text;
    }

    private void Style(TreeNode node, DeviceInfo d)
    {
        node.Text = NodeText(d);
        node.ToolTipText = d.Id;
        node.ForeColor = d.HasProblem ? (d.Problem == 22 ? Color.Gray : Color.Firebrick) : Color.Empty;
        node.ImageIndex = node.SelectedImageIndex = IconIndex(d.ClassGuid);
    }

    /// <summary>Aygıt sınıfının Windows'taki kendi simgesi (Aygıt Yöneticisi ile aynı).</summary>
    private int IconIndex(Guid? classGuid)
    {
        Guid key = classGuid ?? UnknownClass;
        if (_iconIndex.TryGetValue(key, out int idx)) return idx;
        idx = 0;
        if (Native.SetupDiLoadClassIcon(key, out IntPtr hIcon, out _) && hIcon != IntPtr.Zero)
        {
            using (var icon = Icon.FromHandle(hIcon)) _images.Images.Add(icon.ToBitmap());
            Native.DestroyIcon(hIcon);
            idx = _images.Images.Count - 1;
        }
        _iconIndex[key] = idx;
        return idx;
    }

    private void RefreshAllTexts()
    {
        _tree.BeginUpdate();
        foreach (var (id, node) in _nodes)
            if (_current.TryGetValue(id, out var d)) node.Text = NodeText(d);
        _tree.EndUpdate();
    }

    private void ExpireHighlights()
    {
        if (_highlights.Count == 0) return;
        var now = DateTime.Now;
        for (int i = _highlights.Count - 1; i >= 0; i--)
        {
            var (node, until, remove) = _highlights[i];
            if (until > now) continue;
            if (remove) node.Remove();
            else node.BackColor = Color.Empty;
            _highlights.RemoveAt(i);
        }
    }

    private void AddLog(string kind, Color color, DeviceInfo d, string detail)
    {
        var item = new ListViewItem(new[] { DateTime.Now.ToString("HH:mm:ss"), kind, d.Name ?? d.Id, detail })
        {
            ToolTipText = d.Id,
            BackColor = color,
            ForeColor = Color.Black,
        };
        _log.Items.Insert(0, item);
        while (_log.Items.Count > 500) _log.Items.RemoveAt(_log.Items.Count - 1);
    }

    private void ShowDetails()
    {
        _details.BeginUpdate();
        _details.Items.Clear();
        if (_tree.SelectedNode is { Tag: string id } node && _current.TryGetValue(id, out var d))
        {
            foreach (var (label, value) in Topology.Details(d, node.Nodes.Count))
                _details.Items.Add(new ListViewItem(new[] { label, value.Replace("\r\n", " | ") }) { ToolTipText = value });
        }
        _details.EndUpdate();
    }

    private void CopyDetails()
    {
        if (_details.Items.Count == 0) return;
        var sb = new StringBuilder();
        foreach (ListViewItem it in _details.Items) sb.AppendLine($"{it.Text}\t{it.SubItems[1].Text}");
        Clipboard.SetText(sb.ToString());
    }

    private IEnumerable<TreeNode> AllNodes(TreeNodeCollection nodes)
    {
        foreach (TreeNode n in nodes)
        {
            yield return n;
            foreach (var c in AllNodes(n.Nodes)) yield return c;
        }
    }

    private void FindNext()
    {
        string term = _search.Text.Trim();
        if (term.Length == 0) return;
        var all = AllNodes(_tree.Nodes).ToList();
        if (all.Count == 0) return;
        int start = _tree.SelectedNode is null ? -1 : all.IndexOf(_tree.SelectedNode);
        for (int k = 1; k <= all.Count; k++)
        {
            var n = all[(start + k) % all.Count];
            if (n.Text.Contains(term, StringComparison.CurrentCultureIgnoreCase)
                || (n.Tag is string id && id.Contains(term, StringComparison.OrdinalIgnoreCase)))
            {
                _tree.SelectedNode = n;
                n.EnsureVisible();
                _tree.Focus();
                return;
            }
        }
        _lastChange.Text = L.T($"\"{term}\" bulunamadı", $"\"{term}\" not found");
    }

    private UsbTopoForm? _usb;

    private void OpenUsb()
    {
        if (_usb is { IsDisposed: false })
        {
            if (_usb.WindowState == FormWindowState.Minimized) _usb.WindowState = FormWindowState.Normal;
            _usb.Activate();
            return;
        }
        _usb = new UsbTopoForm(SelectDevice);
        _usb.Show();
    }

    /// <summary>USB penceresinden: aygıtı ağaçta seçip bu pencereyi öne getirir.</summary>
    private void SelectDevice(string id)
    {
        if (!_nodes.TryGetValue(id, out var node)) return;
        _tree.SelectedNode = node;
        node.EnsureVisible();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        _tree.Focus();
    }

    private void Export()
    {
        using var dlg = new SaveFileDialog
        {
            Filter = L.T("Metin dosyası (*.txt)|*.txt", "Text file (*.txt)|*.txt"),
            FileName = L.T("aygit_topolojisi_", "device_topology_") + $"{DateTime.Now:yyyyMMdd_HHmmss}.txt",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        var sb = new StringBuilder();
        sb.AppendLine(L.T("Aygıt bağlantı topolojisi", "Device connection topology") + $" — {Environment.MachineName} — {DateTime.Now.ToString(L.DateTimeFormat)} — {_current.Count} " + L.T("aygıt", "devices"));
        sb.AppendLine();
        void Walk(TreeNodeCollection nodes, int depth)
        {
            foreach (TreeNode n in nodes)
            {
                if (n.Tag is not string id || !_current.TryGetValue(id, out var d)) continue;
                sb.Append(' ', depth * 2).Append(d.Name ?? L.T("(ad yok)", "(no name)"));
                if (d.Location != null) sb.Append($"  [{d.Location}]");
                sb.Append($"  <{d.Id}>");
                if (d.HasProblem) sb.Append($"  !! {Topology.StatusText(d)}");
                sb.AppendLine();
                Walk(n.Nodes, depth + 1);
            }
        }
        Walk(_tree.Nodes, 0);
        File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
    }
}
