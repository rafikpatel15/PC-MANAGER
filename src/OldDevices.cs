// PC Manager - Old devices (PC tools): devices Windows remembers that aren't connected now, like Device
// Manager's View > Show hidden devices: USB drives, phones, printers, monitors, Bluetooth audio... with
// their type, when they were last connected (DEVPKEY last arrival / removal) and driver. Read with SetupAPI
// (SetupDiGetClassDevs over all classes, DEVPKEY_Device_IsPresent false). Connected devices are never
// listed. Windows' own entries (software devices, volumes, root-enumerated and similar) are hidden unless
// "Show system devices" is on. Remove is Device Manager's Uninstall device: `pnputil /remove-device` for
// each ticked one, in one elevated run; driver packages are kept, so plugging it in again sets it up again.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PCManager
{
    sealed class OldDevice
    {
        public string Id, Name, Class, Type, Driver, Maker;
        public DateTime Last; // DateTime.MinValue: Windows doesn't know
        public bool System, Ticked;
    }

    static class DeviceScan
    {
        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public int DevInst; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        struct DEVPROPKEY { public Guid fmtid; public uint pid; public DEVPROPKEY(string g, uint p) { fmtid = new Guid(g); pid = p; } }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevs(IntPtr classGuid, string enumerator, IntPtr parent, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiEnumDeviceInfo(IntPtr set, int index, ref SP_DEVINFO_DATA data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDeviceInstanceId(IntPtr set, ref SP_DEVINFO_DATA data, StringBuilder id, int size, out int needed);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, out uint type, byte[] buffer, int size, out int needed, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        const int DIGCF_ALLCLASSES = 0x4;
        const string General = "a45c254e-df1c-4efd-8020-67d146a850e0", Dates = "83da6326-97a6-4088-9453-a1923f573b29",
            DriverKeys = "a8b865dd-2e3d-4094-ad97-e593a70c75d6", Presence = "540b947e-8b40-45bc-a8a2-6a0b894cbda2";
        static DEVPROPKEY FriendlyName = new DEVPROPKEY(General, 14), DeviceDesc = new DEVPROPKEY(General, 2), ClassName = new DEVPROPKEY(General, 9),
            Manufacturer = new DEVPROPKEY(General, 13), LastArrival = new DEVPROPKEY(Dates, 102), LastRemoval = new DEVPROPKEY(Dates, 103),
            DriverDesc = new DEVPROPKEY(DriverKeys, 4), DriverVersion = new DEVPROPKEY(DriverKeys, 3), DriverProvider = new DEVPROPKEY(DriverKeys, 9),
            IsPresent = new DEVPROPKEY(Presence, 5), BusName = new DEVPROPKEY(Presence, 4);

        // Windows' own plumbing: hidden unless "Show system devices".
        static readonly HashSet<string> SystemClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "System", "SoftwareDevice", "SoftwareComponent", "Volume", "VolumeSnapshot", "LegacyDriver", "Computer", "Processor", "HDC", "SCSIAdapter",
            "SecurityDevices", "Firmware", "Extension", "AudioProcessingObject", "SmartCardFilter", "DiskDrive_Filter", "ComputeAccelerator", "SoftwareDevices",
        };
        static readonly string[] SystemPrefixes = { @"ROOT\", @"SWD\", @"HTREE\", @"ACPI\", @"ACPI_HAL\", @"UMB\", @"STORAGE\VOLUME", @"SW\", @"BTHENUM\{", @"SCSI\", @"STORAGE\" };

        static readonly Dictionary<string, string> TypeNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "USB", "USB device" }, { "USBDevice", "USB device" }, { "DiskDrive", "Drive" }, { "WPD", "Phone / portable device" }, { "Printer", "Printer" },
            { "PrintQueue", "Printer queue" }, { "Monitor", "Monitor" }, { "Bluetooth", "Bluetooth" }, { "MEDIA", "Sound device" }, { "AudioEndpoint", "Audio output / input" },
            { "Net", "Network adapter" }, { "Display", "Graphics card" }, { "HIDClass", "Input device" }, { "Keyboard", "Keyboard" }, { "Mouse", "Mouse" },
            { "Image", "Camera / scanner" }, { "Camera", "Camera" }, { "Ports", "COM port" }, { "Biometric", "Fingerprint reader" }, { "Sensor", "Sensor" },
            { "CDROM", "CD / DVD drive" }, { "SmartCardReader", "Card reader" }, { "Modem", "Modem" }, { "AndroidUsbDeviceClass", "Android phone" },
        };

        public static List<OldDevice> NotConnected()
        {
            var list = new List<OldDevice>();
            IntPtr set = SetupDiGetClassDevs(IntPtr.Zero, null, IntPtr.Zero, DIGCF_ALLCLASSES);
            if (set == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var data = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA)) };
                for (int i = 0; SetupDiEnumDeviceInfo(set, i, ref data); i++)
                {
                    var present = Bool(set, ref data, IsPresent);
                    if (present != false) continue; // connected (or unknown): never listed
                    var sb = new StringBuilder(512);
                    int needed;
                    if (!SetupDiGetDeviceInstanceId(set, ref data, sb, sb.Capacity, out needed)) continue;
                    var d = new OldDevice { Id = sb.ToString() };
                    d.Class = Str(set, ref data, ClassName) ?? "";
                    d.Name = Str(set, ref data, FriendlyName) ?? Str(set, ref data, BusName) ?? Str(set, ref data, DeviceDesc) ?? d.Id;
                    d.Maker = Str(set, ref data, Manufacturer) ?? "";
                    string ver = Str(set, ref data, DriverVersion), provider = Str(set, ref data, DriverProvider);
                    d.Driver = string.Join(" ", new[] { provider, ver }.Where(s => !string.IsNullOrEmpty(s)));
                    var arrived = Date(set, ref data, LastArrival);
                    var removed = Date(set, ref data, LastRemoval);
                    d.Last = removed > arrived ? removed : arrived;
                    string type;
                    d.Type = TypeNames.TryGetValue(d.Class, out type) ? type : d.Class.Length > 0 ? d.Class : "Other";
                    d.System = d.Class.Length == 0 || SystemClasses.Contains(d.Class) || SystemPrefixes.Any(p => d.Id.StartsWith(p, StringComparison.OrdinalIgnoreCase));
                    list.Add(d);
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return list.OrderByDescending(d => d.Last).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        static byte[] Prop(IntPtr set, ref SP_DEVINFO_DATA data, DEVPROPKEY key, out uint type)
        {
            int needed;
            var buf = new byte[1024];
            if (SetupDiGetDevicePropertyW(set, ref data, ref key, out type, buf, buf.Length, out needed, 0)) return buf.Take(needed).ToArray();
            if (Marshal.GetLastWin32Error() != 122 || needed <= buf.Length) return null; // 122: buffer too small
            buf = new byte[needed];
            return SetupDiGetDevicePropertyW(set, ref data, ref key, out type, buf, buf.Length, out needed, 0) ? buf : null;
        }

        static string Str(IntPtr set, ref SP_DEVINFO_DATA data, DEVPROPKEY key)
        {
            uint type;
            var b = Prop(set, ref data, key, out type);
            if (b == null || type != 0x12) return null; // DEVPROP_TYPE_STRING
            var s = Encoding.Unicode.GetString(b).TrimEnd('\0').Trim();
            return s.Length == 0 ? null : s;
        }

        static bool? Bool(IntPtr set, ref SP_DEVINFO_DATA data, DEVPROPKEY key)
        {
            uint type;
            var b = Prop(set, ref data, key, out type);
            if (b == null || type != 0x11 || b.Length < 1) return null; // DEVPROP_TYPE_BOOLEAN
            return b[0] != 0;
        }

        static DateTime Date(IntPtr set, ref SP_DEVINFO_DATA data, DEVPROPKEY key)
        {
            uint type;
            var b = Prop(set, ref data, key, out type);
            if (b == null || type != 0x10 || b.Length < 8) return DateTime.MinValue; // DEVPROP_TYPE_FILETIME
            long ft = BitConverter.ToInt64(b, 0);
            try { return ft <= 0 ? DateTime.MinValue : DateTime.FromFileTimeUtc(ft).ToLocalTime(); }
            catch (ArgumentOutOfRangeException) { return DateTime.MinValue; }
        }

        // Uninstalls the devices (not their drivers) with pnputil, all in one elevated run.
        // Returns null when it ran, else why not.
        public static string Remove(IEnumerable<OldDevice> devices)
        {
            var ids = devices.Select(d => d.Id).Where(id => id.IndexOf('"') < 0).ToList();
            if (ids.Count == 0) return null;
            string script = Path.Combine(Path.GetTempPath(), "PCManager-remove-devices-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".cmd");
            var lines = new List<string> { "@echo off" };
            lines.AddRange(ids.Select(id => "pnputil /remove-device \"" + id.Replace("%", "%%") + "\" >nul 2>&1"));
            File.WriteAllLines(script, lines, Encoding.Default);
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c \"\"" + script + "\"\"")
                { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden, CreateNoWindow = true };
                using (var p = Process.Start(psi)) p.WaitForExit(5 * 60 * 1000);
                return null;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return "Cancelled: removing devices needs administrator permission, and it wasn't given."; }
            catch (Exception ex) { Log.Error(ex); return ex.Message; }
            finally { try { File.Delete(script); } catch (Exception logEx) { Log.Error(logEx); } }
        }
    }

    sealed class OldDevicesWindow : Form
    {
        static OldDevicesWindow instance;
        readonly ListView list = Ui.List("", "Device", "Type", "Last connected", "Driver");
        readonly Label heading = new Label { AutoSize = false, Dock = DockStyle.Top, Height = Ui.S(26), ForeColor = Theme.Text, Font = new Font("Segoe UI Semibold", 10.5F) };
        readonly Label note = new Label { AutoSize = false, Dock = DockStyle.Top, Height = Ui.S(22), ForeColor = Theme.Muted,
            Text = "Connected devices are never listed. Removing one is Device Manager's Uninstall device: plug it in again and Windows sets it up again." };
        readonly CheckBox showSystem = new CheckBox { Text = "Show system devices", AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(Ui.S(8), Ui.S(6), 0, 0) };
        readonly Button tickOld = Ui.Btn("Tick old ones (6+ months)", 180), refresh = Ui.Btn("Refresh", 80), remove = Ui.Btn("Remove", 140);
        List<OldDevice> all = new List<OldDevice>();
        bool busy;

        public static void ShowWindow()
        {
            if (instance == null || instance.IsDisposed) instance = new OldDevicesWindow();
            if (!instance.Visible) instance.Show();
            if (instance.WindowState == FormWindowState.Minimized) instance.WindowState = FormWindowState.Normal;
            instance.Activate();
            instance.Scan();
        }

        OldDevicesWindow()
        {
            Text = "Old devices - " + AppInfo.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(Ui.S(820), Ui.S(500));
            MinimumSize = new Size(Ui.S(640), Ui.S(380));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }
            var info = new Panel { Dock = DockStyle.Top, Height = Ui.S(56), Padding = new Padding(Ui.S(14), Ui.S(6), Ui.S(10), 0), BackColor = Theme.Panel };
            info.Controls.Add(note); info.Controls.Add(heading);
            var bar = Ui.Bar();
            bar.Dock = DockStyle.Bottom;
            remove.BackColor = Theme.Selected;
            bar.Controls.AddRange(new Control[] { tickOld, refresh, showSystem, remove });
            Controls.Add(Ui.Box(list, Ui.HViolet));
            Controls.Add(bar);
            Controls.Add(info);
            list.MultiSelect = true;
            Ui.Fit(list, Ui.S(34), Ui.S(290), Ui.S(175), Ui.S(120), Ui.S(180));

            list.MouseClick += (s, e) => { var h = list.HitTest(e.Location); if (h.Item != null && h.Item.SubItems.IndexOf(h.SubItem) == 0) Toggle(h.Item); };
            list.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Space || list.SelectedItems.Count == 0) return;
                bool on = !list.SelectedItems.Cast<ListViewItem>().All(r => ((OldDevice)r.Tag).Ticked);
                foreach (ListViewItem r in list.SelectedItems) ((OldDevice)r.Tag).Ticked = on;
                e.Handled = true;
                Fill();
            };
            showSystem.CheckedChanged += delegate { Fill(); };
            refresh.Click += delegate { Scan(); };
            tickOld.Click += delegate
            {
                var cut = DateTime.Now.AddMonths(-6);
                foreach (var d in Shown()) d.Ticked = d.Last != DateTime.MinValue && d.Last < cut;
                Fill();
            };
            remove.Click += async delegate { await Remove(); };
            FormClosing += (s, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SettingsForm.DarkTitleBar(Handle); }

        IEnumerable<OldDevice> Shown() { return all.Where(d => showSystem.Checked || !d.System); }

        void Toggle(ListViewItem row)
        {
            var d = row.Tag as OldDevice;
            if (d == null) return;
            d.Ticked = !d.Ticked;
            Fill();
        }

        void Scan() { var ignore = ScanAsync(); }

        async Task ScanAsync()
        {
            if (busy) return;
            busy = true;
            heading.Text = "Looking for devices that aren't connected...";
            UpdateButtons();
            List<OldDevice> found = null;
            string error = null;
            await Task.Run(() =>
            {
                try { found = DeviceScan.NotConnected(); }
                catch (Exception ex) { Log.Error(ex); error = ex.Message; }
            });
            busy = false;
            if (IsDisposed) return;
            if (error != null) { heading.Text = "Couldn't read the devices: " + error; UpdateButtons(); return; }
            var ticked = new HashSet<string>(all.Where(d => d.Ticked).Select(d => d.Id));
            all = found;
            foreach (var d in all) d.Ticked = ticked.Contains(d.Id);
            Fill();
        }

        void Fill()
        {
            var shown = Shown().ToList();
            int hidden = all.Count - shown.Count;
            heading.Text = shown.Count + " device" + (shown.Count == 1 ? "" : "s") + " not connected" + (hidden > 0 ? "  (" + hidden + " system entries hidden)" : "");
            int top = list.TopItem != null ? list.TopItem.Index : 0;
            var keep = new HashSet<OldDevice>(list.SelectedItems.Cast<ListViewItem>().Select(r => (OldDevice)r.Tag));
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var d in shown)
            {
                var row = new ListViewItem(d.Ticked ? "\u2713" : "") { Tag = d, Selected = keep.Contains(d) };
                row.SubItems.Add(d.Name);
                row.SubItems.Add(d.Type);
                row.SubItems.Add(d.Last == DateTime.MinValue ? "unknown" : d.Last.ToString("d MMM yyyy"));
                row.SubItems.Add(d.Driver);
                list.Items.Add(row);
            }
            list.EndUpdate();
            if (top > 0 && top < list.Items.Count) list.TopItem = list.Items[top];
            UpdateButtons();
        }

        void UpdateButtons()
        {
            int n = all.Count(d => d.Ticked && (showSystem.Checked || !d.System));
            remove.Text = n == 0 ? "Remove" : "Remove " + n + " device" + (n == 1 ? "" : "s");
            remove.Enabled = n > 0 && !busy;
            refresh.Enabled = tickOld.Enabled = !busy;
        }

        async Task Remove()
        {
            var picked = all.Where(d => d.Ticked && (showSystem.Checked || !d.System)).ToList();
            if (picked.Count == 0 || busy) return;
            string names = string.Join("\n", picked.Take(12).Select(d => d.Name)) + (picked.Count > 12 ? "\n...and " + (picked.Count - 12) + " more" : "");
            if (MessageBox.Show(this, "Remove " + picked.Count + " device" + (picked.Count == 1 ? "" : "s") + " from Windows?\n\n" + names +
                "\n\nTheir drivers stay; plugging one in again sets it up again. Windows asks for administrator rights.",
                AppInfo.Name, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            busy = true;
            UpdateButtons();
            heading.Text = "Removing " + picked.Count + "...";
            string err = await Task.Run(() => DeviceScan.Remove(picked));
            busy = false;
            if (IsDisposed) return;
            if (err != null) { heading.Text = err; UpdateButtons(); return; }
            var before = new HashSet<string>(picked.Select(d => d.Id));
            await ScanAsync();
            int left = all.Count(d => before.Contains(d.Id));
            if (left > 0 && !IsDisposed)
                MessageBox.Show(this, left + " of them couldn't be removed (Windows keeps some devices it still needs).", AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
