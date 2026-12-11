// PC Manager - quick toggles in the tray menu: Do not disturb, the microphone's mute, and which
// speakers/headphones are the PC's default. Hand-written Core Audio COM, no extra install.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PCManager
{
    static class AudioSwitch
    {
        public sealed class Output { public string Id, Name; public bool IsDefault; }

        static readonly Guid EnumClsid = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        static readonly Guid PolicyClsid = new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");

        public static List<Output> Outputs()
        {
            var list = new List<Output>();
            IEnum en = null;
            try
            {
                en = (IEnum)Activator.CreateInstance(Type.GetTypeFromCLSID(EnumClsid));
                string defId = DefaultId(en, 0);
                IColl coll;
                if (en.EnumAudioEndpoints(0, 1 /* active */, out coll) < 0 || coll == null) return list;
                uint n;
                coll.GetCount(out n);
                for (uint i = 0; i < n; i++)
                {
                    IDev d;
                    if (coll.Item(i, out d) < 0 || d == null) continue;
                    string id;
                    d.GetId(out id);
                    list.Add(new Output { Id = id, Name = Name(d) ?? id, IsDefault = id == defId });
                    Marshal.ReleaseComObject(d);
                }
                Marshal.ReleaseComObject(coll);
            }
            catch (Exception) { }
            finally { if (en != null) Marshal.ReleaseComObject(en); }
            return list;
        }

        public static bool MakeDefault(string id)
        {
            try
            {
                var p = (IPolicy)Activator.CreateInstance(Type.GetTypeFromCLSID(PolicyClsid));
                bool ok = true;
                for (int role = 0; role < 3; role++) ok &= p.SetDefaultEndpoint(id, role) >= 0;
                Marshal.ReleaseComObject(p);
                return ok;
            }
            catch (Exception) { return false; }
        }

        // The default microphone's id, or null when the PC has none.
        public static string MicId()
        {
            IEnum en = null;
            try { en = (IEnum)Activator.CreateInstance(Type.GetTypeFromCLSID(EnumClsid)); return DefaultId(en, 1); }
            catch (Exception) { return null; }
            finally { if (en != null) Marshal.ReleaseComObject(en); }
        }

        public static bool? MicMuted()
        {
            string id = MicId();
            float l; bool m;
            return id != null && PcOutput.Read(id, out l, out m) ? (bool?)m : null;
        }

        public static void ToggleMic()
        {
            string id = MicId();
            float l; bool m;
            if (id != null && PcOutput.Read(id, out l, out m)) PcOutput.SetMute(id, !m);
        }

        static string DefaultId(IEnum en, int flow)
        {
            IDev d;
            if (en.GetDefaultAudioEndpoint(flow, 0, out d) < 0 || d == null) return null;
            string id;
            d.GetId(out id);
            Marshal.ReleaseComObject(d);
            return id;
        }

        static string Name(IDev d)
        {
            IPropStore ps = null;
            try
            {
                if (d.OpenPropertyStore(0, out ps) < 0 || ps == null) return null;
                var key = new PKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
                PV pv;
                if (ps.GetValue(ref key, out pv) < 0) return null;
                string s = pv.vt == 31 ? Marshal.PtrToStringUni(pv.p) : null;
                PropVariantClear(ref pv);
                return s;
            }
            finally { if (ps != null) Marshal.ReleaseComObject(ps); }
        }

        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PV pv);
        [StructLayout(LayoutKind.Sequential)] struct PKEY { public Guid fmtid; public int pid; }
        [StructLayout(LayoutKind.Sequential)] struct PV { public ushort vt, r1, r2, r3; public IntPtr p, p2; }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IEnum
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IColl devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDev device);
        }
        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IColl
        {
            [PreserveSig] int GetCount(out uint n);
            [PreserveSig] int Item(uint i, out IDev d);
        }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDev
        {
            [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
            [PreserveSig] int OpenPropertyStore(int access, out IPropStore store);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }
        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropStore
        {
            [PreserveSig] int GetCount(out uint n);
            [PreserveSig] int GetAt(uint i, out PKEY key);
            [PreserveSig] int GetValue(ref PKEY key, out PV v);
        }
        // The undocumented policy interface every "switch audio device" tool uses.
        [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPolicy
        {
            [PreserveSig] int M1(); [PreserveSig] int M2(); [PreserveSig] int M3(); [PreserveSig] int M4(); [PreserveSig] int M5();
            [PreserveSig] int M6(); [PreserveSig] int M7(); [PreserveSig] int M8(); [PreserveSig] int M9(); [PreserveSig] int M10();
            [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        }
    }

    static class QuickToggles
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings";
        const string Value = "NOC_GLOBAL_SETTING_TOASTS_ENABLED";

        // Windows' Do not disturb: notification pop-ups off.
        public static bool DoNotDisturb
        {
            get
            {
                try { using (var k = Registry.CurrentUser.OpenSubKey(Key)) return k != null && k.GetValue(Value) is int && (int)k.GetValue(Value) == 0; }
                catch (Exception) { return false; }
            }
            set
            {
                try { using (var k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue(Value, value ? 0 : 1, RegistryValueKind.DWord); }
                catch (Exception) { }
            }
        }

        // Adds the "Quick toggles" submenu to the tray menu.
        public static ToolStripMenuItem Menu()
        {
            var root = new ToolStripMenuItem("Quick toggles");
            root.DropDownItems.Add(new ToolStripMenuItem("Do not disturb (silence notifications)", null, delegate { DoNotDisturb = !DoNotDisturb; }) { Checked = DoNotDisturb });
            bool? mic = AudioSwitch.MicMuted();
            root.DropDownItems.Add(new ToolStripMenuItem(mic == null ? "Microphone (none found)" : "Mute the microphone", null, delegate { AudioSwitch.ToggleMic(); })
                { Checked = mic == true, Enabled = mic != null });
            var sp = new ToolStripMenuItem("PC speakers / headphones");
            var outs = AudioSwitch.Outputs();
            foreach (var o in outs)
            {
                var id = o.Id;
                sp.DropDownItems.Add(new ToolStripMenuItem(o.Name, null, delegate { if (!AudioSwitch.MakeDefault(id)) MessageBox.Show("Windows would not switch the output.", AppInfo.Name); }) { Checked = o.IsDefault });
            }
            if (outs.Count == 0) sp.DropDownItems.Add(new ToolStripMenuItem("No outputs found") { Enabled = false });
            root.DropDownItems.Add(sp);
            return root;
        }
    }
}
