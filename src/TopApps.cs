// PC Manager - "What's using my PC": the running apps by CPU, memory and network connections, refreshed
// every 2 seconds while the window is open. Network is the number of live connections an app holds:
// bytes per app need Windows' event tracing, which asks for administrator rights.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PCManager
{
    sealed class TopAppsWindow : Form
    {
        sealed class Row { public string Name; public int Count; public double Cpu; public long Memory; public int Connections; public int[] Pids; }

        static TopAppsWindow instance;
        readonly ListView list = Ui.List("App", "CPU", "Memory", "Network connections");
        readonly Label footer = Ui.Text("", true);
        readonly Timer timer = new Timer { Interval = 2000 };
        readonly Dictionary<int, TimeSpan> lastCpu = new Dictionary<int, TimeSpan>();
        DateTime lastAt = DateTime.MinValue;
        int sortColumn = 1;
        bool busy;
        List<Row> rows = new List<Row>();

        public static void ShowWindow()
        {
            if (instance == null || instance.IsDisposed) instance = new TopAppsWindow();
            if (!instance.Visible) instance.Show();
            if (instance.WindowState == FormWindowState.Minimized) instance.WindowState = FormWindowState.Normal;
            instance.Activate();
            instance.BringToFront();
        }

        TopAppsWindow()
        {
            Text = "What's using my PC - " + AppInfo.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(640, 460);
            MinimumSize = new Size(480, 300);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            var bar = Ui.Bar();
            var end = Ui.Btn("End task", 90);
            var folder = Ui.Btn("Show file", 90);
            bar.Controls.AddRange(new Control[] { end, folder });
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 26, BackColor = Theme.Panel };
            footer.Location = new Point(14, 5);
            foot.Controls.Add(footer);
            list.HeaderStyle = ColumnHeaderStyle.Clickable;
            list.MultiSelect = false;
            Controls.Add(list);
            Controls.Add(foot);
            Controls.Add(bar);
            Ui.Fit(list, 250, 80, 110, 160);
            list.ColumnClick += (s, e) => { sortColumn = e.Column; Fill(); };
            end.Click += delegate { EndSelected(); };
            folder.Click += delegate
            {
                var r = Selected();
                if (r == null) return;
                try
                {
                    string path = Process.GetProcessById(r.Pids[0]).MainModule.FileName;
                    Process.Start("explorer.exe", "/select,\"" + path + "\"");
                }
                catch (Exception) { MessageBox.Show(this, "Windows does not let PC Manager read where that one is.", AppInfo.Name); }
            };
            timer.Tick += delegate { Refresh2(); };
            VisibleChanged += delegate { if (Visible) { timer.Start(); Refresh2(); } else timer.Stop(); };
            FormClosing += (s, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SettingsForm.DarkTitleBar(Handle);
        }

        Row Selected()
        {
            return list.SelectedItems.Count == 0 ? null : list.SelectedItems[0].Tag as Row;
        }

        void EndSelected()
        {
            var r = Selected();
            if (r == null) return;
            if (MessageBox.Show(this, "End " + r.Name + (r.Count > 1 ? " (all " + r.Count + " of its processes)" : "") + "?\nUnsaved work in it will be lost.",
                    "End task", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            foreach (int pid in r.Pids)
                try { Process.GetProcessById(pid).Kill(); } catch (Exception) { }
        }

        // Reads the processes on a background thread (a few hundred of them), then shows the result.
        void Refresh2()
        {
            if (busy) return;
            busy = true;
            var before = new Dictionary<int, TimeSpan>(lastCpu);
            var then = lastAt;
            Task.Run(() => Sample(before, then)).ContinueWith(t =>
            {
                busy = false;
                if (IsDisposed || t.IsFaulted) return;
                try { BeginInvoke(new Action(() => { rows = t.Result.Item1; lastCpu.Clear(); foreach (var kv in t.Result.Item2) lastCpu[kv.Key] = kv.Value; lastAt = DateTime.UtcNow; Fill(); })); }
                catch (InvalidOperationException) { }
            });
        }

        static Tuple<List<Row>, Dictionary<int, TimeSpan>> Sample(Dictionary<int, TimeSpan> before, DateTime then)
        {
            double secs = then == DateTime.MinValue ? 0 : Math.Max(0.2, (DateTime.UtcNow - then).TotalSeconds);
            var now = new Dictionary<int, TimeSpan>();
            var conns = Connections();
            var groups = new Dictionary<string, Row>(StringComparer.OrdinalIgnoreCase);
            var pids = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    string name;
                    long mem;
                    try { name = p.ProcessName; mem = p.WorkingSet64; } catch (Exception) { continue; }
                    if (p.Id == 0) continue; // the idle "process"
                    double cpu = 0;
                    try
                    {
                        var t = p.TotalProcessorTime;
                        now[p.Id] = t;
                        TimeSpan prev;
                        if (secs > 0 && before.TryGetValue(p.Id, out prev)) cpu = Math.Max(0, (t - prev).TotalSeconds / secs / Environment.ProcessorCount * 100);
                    }
                    catch (Exception) { } // system processes are not readable
                    Row r;
                    if (!groups.TryGetValue(name, out r)) { groups[name] = r = new Row { Name = name }; pids[name] = new List<int>(); }
                    r.Count++;
                    r.Cpu += cpu;
                    r.Memory += mem;
                    int c;
                    if (conns.TryGetValue(p.Id, out c)) r.Connections += c;
                    pids[name].Add(p.Id);
                }
            }
            foreach (var kv in groups) kv.Value.Pids = pids[kv.Key].ToArray();
            return Tuple.Create(groups.Values.ToList(), now);
        }

        void Fill()
        {
            IEnumerable<Row> sorted = sortColumn == 0 ? rows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                : sortColumn == 2 ? rows.OrderByDescending(r => r.Memory)
                : sortColumn == 3 ? rows.OrderByDescending(r => r.Connections).ThenByDescending(r => r.Cpu)
                : rows.OrderByDescending(r => r.Cpu).ThenByDescending(r => r.Memory);
            var keep = Selected() == null ? null : Selected().Name;
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var r in sorted.Take(150))
            {
                var it = new ListViewItem(r.Name + (r.Count > 1 ? " (" + r.Count + ")" : "")) { Tag = r, Selected = r.Name == keep };
                it.SubItems.Add(r.Cpu >= 0.05 ? r.Cpu.ToString("0.0") + "%" : "");
                it.SubItems.Add(Fmt.Bytes(r.Memory));
                it.SubItems.Add(r.Connections > 0 ? r.Connections.ToString() : "");
                list.Items.Add(it);
            }
            list.EndUpdate();
            footer.Text = rows.Count + " apps running · click a column to sort · the first reading of CPU is empty until the second.";
        }

        // ---- network connections per process (IP Helper) --------------------------------------
        [DllImport("iphlpapi.dll", SetLastError = true)]
        static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int family, int tableClass, uint reserved);

        // Established TCP connections by owning process id (IPv4 and IPv6).
        static Dictionary<int, int> Connections()
        {
            var count = new Dictionary<int, int>();
            Read(count, 2, 24, 12, 20);   // AF_INET: row = state, local addr+port, remote addr+port, pid
            Read(count, 23, 56, 48, 52);  // AF_INET6
            return count;
        }

        static void Read(Dictionary<int, int> count, int family, int rowSize, int stateOffset, int pidOffset)
        {
            int size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, 5 /* TCP_TABLE_OWNER_PID_ALL */, 0);
            if (size <= 0) return;
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(buf, ref size, false, family, 5, 0) != 0) return;
                int n = Marshal.ReadInt32(buf);
                for (int i = 0; i < n; i++)
                {
                    IntPtr row = IntPtr.Add(buf, 4 + i * rowSize);
                    if (Marshal.ReadInt32(row, stateOffset) != 5 /* ESTABLISHED */) continue;
                    int pid = Marshal.ReadInt32(row, pidOffset);
                    int c;
                    count[pid] = count.TryGetValue(pid, out c) ? c + 1 : 1;
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
    }
}
