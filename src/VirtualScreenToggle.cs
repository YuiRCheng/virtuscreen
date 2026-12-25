using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Runtime.InteropServices;
using System.Threading;
using System.Drawing;
using System.Diagnostics;
using System.Windows.Forms;
using Microsoft.Win32;

static class Paths
{
    public static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VirtualScreenToggle");
    public static readonly string StateFile = Path.Combine(Dir, "state.txt");
    public static readonly string AwakeFile = Path.Combine(Dir, "awake.txt");
    public static readonly string PrimaryFile = Path.Combine(Dir, "primary.txt");
    public static readonly string GoodTopology = Path.Combine(Dir, "topology_good.bin");
    public static readonly string PhysicalTopology = Path.Combine(Dir, "topology_physical.bin");
    public static readonly string VirtualTopology = Path.Combine(Dir, "topology_vdd.bin");
    public static readonly string LastTopology = Path.Combine(Dir, "topology_last.bin");
    public static readonly string PowerFile = Path.Combine(Dir, "power_orig.txt");
    public static readonly string BrightnessFile = Path.Combine(Dir, "brightness_orig.txt");

    public static void Ensure()
    {
        if (!Directory.Exists(Dir)) Directory.CreateDirectory(Dir);
    }
}

// Extracts the embedded assets.zip (icons, icon file, bundled VDD driver + nefcon installer)
// into %LOCALAPPDATA%\VirtualScreenToggle on first run, so the exe is fully self-contained.
static class Assets
{
    const string ResourceName = "assets.zip";

    public static void EnsureExtracted()
    {
        try
        {
            string marker = Path.Combine(Paths.Dir, "icons", "app-128.png");
            string vdd = Path.Combine(Paths.Dir, "vdd", "nefconw.exe");
            string ico = Path.Combine(Paths.Dir, "screenoff.ico");
            if (File.Exists(marker) && File.Exists(vdd) && File.Exists(ico)) return;
            using (Stream res = typeof(Assets).Assembly.GetManifestResourceStream(ResourceName))
            {
                if (res == null) return;
                using (ZipArchive zip = new ZipArchive(res, ZipArchiveMode.Read))
                {
                    foreach (ZipArchiveEntry entry in zip.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name)) continue;
                        string rel = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                        if (rel.IndexOf("..", StringComparison.Ordinal) >= 0) continue;
                        string dest = Path.Combine(Paths.Dir, rel);
                        try
                        {
                            if (File.Exists(dest) && new FileInfo(dest).Length == entry.Length) continue;
                            string parent = Path.GetDirectoryName(dest);
                            if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent)) Directory.CreateDirectory(parent);
                            using (Stream es = entry.Open())
                            using (FileStream fs = new FileStream(dest, FileMode.Create, FileAccess.Write))
                                es.CopyTo(fs);
                        }
                        catch { }
                    }
                }
            }
        }
        catch { }
    }
}

// Detects the MTT virtual display driver and can install the bundled copy (elevated via UAC).
static class VddInstaller
{
    static bool? cached;
    static DateTime cachedAt = DateTime.MinValue;

    public static void Invalidate()
    {
        cached = null;
    }

    public static bool IsInstalled()
    {
        if (cached.HasValue && (DateTime.UtcNow - cachedAt).TotalSeconds < 3.0) return cached.Value;
        bool ok = Detect();
        cached = ok;
        cachedAt = DateTime.UtcNow;
        return ok;
    }

    static bool Detect()
    {
        try
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\ROOT\DISPLAY"))
            {
                if (k != null)
                {
                    foreach (string name in k.GetSubKeyNames())
                    {
                        using (RegistryKey sk = k.OpenSubKey(name))
                        {
                            if (sk == null) continue;
                            string[] hw = sk.GetValue("HardwareID") as string[];
                            if (hw == null) continue;
                            foreach (string id in hw)
                            {
                                if (!string.IsNullOrEmpty(id) &&
                                    id.IndexOf("MttVDD", StringComparison.OrdinalIgnoreCase) >= 0)
                                    return true;
                            }
                        }
                    }
                }
            }
        }
        catch { }
        try
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\DISPLAY\MTT1337"))
            {
                if (k != null) return true;
            }
        }
        catch { }
        return false;
    }

    static string Sq(string p)
    {
        return "'" + p.Replace("'", "''") + "'";
    }

    public static bool Install(out string message)
    {
        message = "";
        string vdd = Path.Combine(Paths.Dir, "vdd");
        string inf = Path.Combine(vdd, "MttVDD.inf");
        string cat = Path.Combine(vdd, "mttvdd.cat");
        string nef = Path.Combine(vdd, "nefconw.exe");
        if (!File.Exists(inf) || !File.Exists(cat) || !File.Exists(nef))
        {
            message = "缺少内置驱动文件（%LOCALAPPDATA%\\VirtualScreenToggle\\vdd），请重新下载完整程序。";
            return false;
        }

        string script = Path.Combine(Paths.Dir, "install-vdd.ps1");
        string log = Path.Combine(Paths.Dir, "vdd-install.log");
        try { if (File.Exists(log)) File.Delete(log); } catch { }

        string[] lines = new string[] {
            "$ErrorActionPreference = 'Stop'",
            "$vdd = " + Sq(vdd),
            "$inf = " + Sq(inf),
            "$cat = " + Sq(cat),
            "$nef = " + Sq(nef),
            "$log = " + Sq(log),
            "try { Start-Transcript -Path $log -Force | Out-Null } catch {}",
            "try {",
            "  $bytes = [System.IO.File]::ReadAllBytes($cat)",
            "  $certs = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2Collection",
            "  $certs.Import($bytes)",
            "  foreach ($c in $certs) {",
            "    $cer = Join-Path $env:TEMP ('vdd-' + $c.Thumbprint + '.cer')",
            "    [System.IO.File]::WriteAllBytes($cer, $c.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))",
            "    Import-Certificate -FilePath $cer -CertStoreLocation 'Cert:\\LocalMachine\\TrustedPublisher' | Out-Null",
            "    Remove-Item -LiteralPath $cer -Force -ErrorAction SilentlyContinue",
            "  }",
            "  $cfgDir = 'C:\\VirtualDisplayDriver'",
            "  $cfgFile = Join-Path $cfgDir 'vdd_settings.xml'",
            "  if (-not (Test-Path -LiteralPath $cfgFile)) {",
            "    New-Item -ItemType Directory -Path $cfgDir -Force | Out-Null",
            "    Copy-Item -LiteralPath (Join-Path $vdd 'vdd_settings.xml') -Destination $cfgFile -Force",
            "  }",
            "  $p = Start-Process -FilePath $nef -ArgumentList ('install \"' + $inf + '\" Root\\MttVDD') -Wait -PassThru -WindowStyle Hidden",
            "  Write-Output ('nefcon exit=' + $p.ExitCode)",
            "  if ($p.ExitCode -ne 0) { exit $p.ExitCode }",
            "  Start-Sleep -Seconds 3",
            "  exit 0",
            "} catch {",
            "  Write-Output ('ERROR: ' + $_.Exception.Message)",
            "  exit 1",
            "} finally {",
            "  try { Stop-Transcript | Out-Null } catch {}",
            "  }",
        };
        try { File.WriteAllText(script, string.Join("\r\n", lines), new UTF8Encoding(true)); }
        catch (Exception ex) { message = "无法写入安装脚本：" + ex.Message; return false; }

        try
        {
            ProcessStartInfo psi = new ProcessStartInfo("powershell.exe",
                "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + script + "\"");
            psi.UseShellExecute = true;
            psi.Verb = "runas";
            int code;
            using (Process p = Process.Start(psi))
            {
                p.WaitForExit(120000);
                code = p.HasExited ? p.ExitCode : -1;
            }
            for (int i = 0; i < 24; i++)
            {
                Invalidate();
                if (IsInstalled())
                {
                    message = "虚拟显示驱动安装成功，现在可以打开虚拟屏了。";
                    return true;
                }
                Thread.Sleep(500);
            }
            string tail = "";
            try
            {
                if (File.Exists(log))
                {
                    string t = File.ReadAllText(log);
                    tail = t.Length > 600 ? t.Substring(t.Length - 600) : t;
                }
            }
            catch { }
            message = "驱动安装未完成（退出码 " + code + "），可能需要重启后再试。" + (tail.Length > 0 ? "\r\n" + tail : "");
            return false;
        }
        catch (Win32Exception ex)
        {
            message = ex.NativeErrorCode == 1223 ? "已取消管理员授权。" : ("无法启动安装程序：" + ex.Message);
            return false;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return false;
        }
    }
}

static class NativeDisplay
{
    public const uint QDC_DATABASE_CURRENT = 4;
    public const uint SDC_USE_SUPPLIED_DISPLAY_CONFIG = 0x20;
    public const uint SDC_APPLY = 0x80;
    public const uint SDC_TOPOLOGY_EXTERNAL = 0x8;
    public const uint SDC_TOPOLOGY_EXTEND = 0x4;
    public const uint ACTIVE = 1;

    [StructLayout(LayoutKind.Sequential)]
    public struct LUID { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RATIONAL { public uint Numerator; public uint Denominator; }

    [StructLayout(LayoutKind.Sequential)]
    public struct REGION { public uint cx; public uint cy; }

    [StructLayout(LayoutKind.Sequential)]
    public struct SIGNAL
    {
        public ulong pixelRate;
        public RATIONAL hSyncFreq;
        public RATIONAL vSyncFreq;
        public REGION activeSize;
        public REGION totalSize;
        public uint videoStandard;
        public uint scanLineOrdering;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SOURCE_MODE
    {
        public uint width;
        public uint height;
        public uint pixelFormat;
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    public struct MODE_INFO
    {
        [FieldOffset(0)] public uint infoType;
        [FieldOffset(4)] public uint id;
        [FieldOffset(8)] public LUID adapterId;
        [FieldOffset(16)] public SIGNAL targetMode;
        [FieldOffset(16)] public SOURCE_MODE sourceMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SOURCE_PATH_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct TARGET_PATH_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public RATIONAL refreshRate;
        public uint scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PATH_INFO
    {
        public SOURCE_PATH_INFO sourceInfo;
        public TARGET_PATH_INFO targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DEVICE_INFO_HEADER
    {
        public uint type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct TARGET_DEVICE_NAME
    {
        public DEVICE_INFO_HEADER header;
        public uint flags;
        public uint outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath;
    }

    [DllImport("user32.dll")]
    public static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements,
        out uint numModeInfoArrayElements);

    [DllImport("user32.dll", EntryPoint = "QueryDisplayConfig")]
    public static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements,
        IntPtr pathArray, ref uint numModeInfoArrayElements,
        IntPtr modeInfoArray, out uint currentTopologyId);

    [DllImport("user32.dll", EntryPoint = "QueryDisplayConfig")]
    static extern int QueryDisplayConfigAll(uint flags, ref uint numPathArrayElements,
        IntPtr pathArray, ref uint numModeInfoArrayElements,
        IntPtr modeInfoArray, IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    public static extern int SetDisplayConfig(uint numPathArrayElements,
        IntPtr pathArray, uint numModeInfoArrayElements,
        IntPtr modeInfoArray, uint flags);

    [DllImport("user32.dll")]
    public static extern int DisplayConfigGetDeviceInfo(ref TARGET_DEVICE_NAME deviceInfo);

    public static PATH_INFO[] Query(out MODE_INFO[] modes, out uint topo)
    {
        return QueryWith(QDC_DATABASE_CURRENT, out modes, out topo);
    }

    public static PATH_INFO[] QueryAll(out MODE_INFO[] modes, out uint topo)
    {
        return QueryWith(1, out modes, out topo);
    }

    public static PATH_INFO[] QueryWith(uint flags, out MODE_INFO[] modes, out uint topo)
    {
        int ps = Marshal.SizeOf(typeof(PATH_INFO));
        int ms = Marshal.SizeOf(typeof(MODE_INFO));
        topo = 0;
        int lastErr = 0;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            uint np, nm;
            int err = GetDisplayConfigBufferSizes(flags, out np, out nm);
            if (err != 0)
            {
                lastErr = err;
                Thread.Sleep(150);
                continue;
            }
            if (np == 0 || nm == 0)
            {
                modes = new MODE_INFO[0];
                return new PATH_INFO[0];
            }
            IntPtr pbuf = Marshal.AllocHGlobal(ps * (int)np);
            IntPtr mbuf = Marshal.AllocHGlobal(ms * (int)nm);
            try
            {
                if (flags == 1)
                {
                    topo = 0;
                    err = QueryDisplayConfigAll(flags, ref np, pbuf, ref nm, mbuf, IntPtr.Zero);
                }
                else
                {
                    err = QueryDisplayConfig(flags, ref np, pbuf, ref nm, mbuf, out topo);
                }
                if (err == 0)
                {
                    PATH_INFO[] paths = new PATH_INFO[np];
                    modes = new MODE_INFO[nm];
                    for (int i = 0; i < np; i++)
                        paths[i] = (PATH_INFO)Marshal.PtrToStructure(IntPtr.Add(pbuf, i * ps), typeof(PATH_INFO));
                    for (int i = 0; i < nm; i++)
                        modes[i] = (MODE_INFO)Marshal.PtrToStructure(IntPtr.Add(mbuf, i * ms), typeof(MODE_INFO));
                    return paths;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(pbuf);
                Marshal.FreeHGlobal(mbuf);
            }
            lastErr = err;
            Thread.Sleep(200);
        }
        throw new Exception("QueryDisplayConfig error " + lastErr);
    }

    public static void DumpCurrent()
    {
        uint topo;
        MODE_INFO[] modes;
        PATH_INFO[] paths = Query(out modes, out topo);
        Log.W("dump-current topo=" + topo + " paths=" + paths.Length + " modes=" + modes.Length);
        for (int i = 0; i < paths.Length; i++)
        {
            string f, dp;
            GetTargetName(paths[i], out f, out dp);
            uint si = paths[i].sourceInfo.modeInfoIdx & 0xFFFF;
            string desc = "cur" + i + " LUID=" + paths[i].targetInfo.adapterId.LowPart.ToString("X") +
                " tgtId=" + paths[i].targetInfo.id + " srcId=" + paths[i].sourceInfo.id +
                " flags=" + paths[i].flags.ToString("X") +
                " tgtAvail=" + paths[i].targetInfo.targetAvailable + " name=" + f;
            if (si < modes.Length && modes[si].infoType == 1)
                desc += " src=" + modes[si].sourceMode.width + "x" + modes[si].sourceMode.height;
            Log.W(desc);
        }
    }

    public static void DumpAll()
    {
        uint topo;
        MODE_INFO[] modes;
        PATH_INFO[] paths = QueryAll(out modes, out topo);
        Log.W("dump-all topo=" + topo + " paths=" + paths.Length + " modes=" + modes.Length);
        for (int i = 0; i < paths.Length; i++)
        {
            string f, dp;
            GetTargetName(paths[i], out f, out dp);
            uint si = paths[i].sourceInfo.modeInfoIdx & 0xFFFF;
            uint ti = paths[i].targetInfo.modeInfoIdx & 0xFFFF;
            string desc = "path" + i + " LUID=" + paths[i].targetInfo.adapterId.LowPart.ToString("X") +
                " tgtId=" + paths[i].targetInfo.id + " srcId=" + paths[i].sourceInfo.id +
                " flags=" + paths[i].flags.ToString("X") +
                " tgtAvail=" + paths[i].targetInfo.targetAvailable +
                " name=" + f;
            if (si < modes.Length && modes[si].infoType == 1)
                desc += " src=" + modes[si].sourceMode.width + "x" + modes[si].sourceMode.height;
            if (ti < modes.Length && modes[ti].infoType == 2)
                desc += " tgt=" + modes[ti].targetMode.activeSize.cx + "x" + modes[ti].targetMode.activeSize.cy;
            Log.W(desc);
        }
    }

    public static void GetTargetName(PATH_INFO p, out string friendly, out string devicePath)
    {
        TARGET_DEVICE_NAME tn = new TARGET_DEVICE_NAME();
        tn.header.type = 2;
        tn.header.size = (uint)Marshal.SizeOf(typeof(TARGET_DEVICE_NAME));
        tn.header.adapterId = p.targetInfo.adapterId;
        tn.header.id = p.targetInfo.id;
        int err = DisplayConfigGetDeviceInfo(ref tn);
        if (err != 0) { friendly = ""; devicePath = ""; return; }
        friendly = tn.monitorFriendlyDeviceName;
        devicePath = tn.monitorDevicePath;
    }

    public static int Apply(PATH_INFO[] paths, MODE_INFO[] modes)
    {
        return Apply(paths, modes, SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_APPLY);
    }

    public static int Apply(PATH_INFO[] paths, MODE_INFO[] modes, uint flags)
    {
        int ps = Marshal.SizeOf(typeof(PATH_INFO));
        int ms = Marshal.SizeOf(typeof(MODE_INFO));
        IntPtr pbuf = Marshal.AllocHGlobal(ps * Math.Max(paths.Length, 1));
        IntPtr mbuf = Marshal.AllocHGlobal(ms * Math.Max(modes.Length, 1));
        try
        {
            for (int i = 0; i < paths.Length; i++)
                Marshal.StructureToPtr(paths[i], IntPtr.Add(pbuf, i * ps), false);
            for (int i = 0; i < modes.Length; i++)
                Marshal.StructureToPtr(modes[i], IntPtr.Add(mbuf, i * ms), false);
            return SetDisplayConfig((uint)paths.Length, pbuf, (uint)modes.Length, mbuf, flags);
        }
        finally
        {
            Marshal.FreeHGlobal(pbuf);
            Marshal.FreeHGlobal(mbuf);
        }
    }

    public static bool IsVirtual(PATH_INFO p)
    {
        string f, dp;
        GetTargetName(p, out f, out dp);
        return dp.IndexOf("MTT1337", StringComparison.OrdinalIgnoreCase) >= 0 ||
               f.IndexOf("VDD", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    static string PathKey(PATH_INFO p)
    {
        return p.targetInfo.adapterId.LowPart.ToString("X") + ":" +
               p.targetInfo.adapterId.HighPart + ":" + p.targetInfo.id;
    }

    // QDC_DATABASE_CURRENT can keep reporting a stale VDD path with flags=1
    // after the monitor layout changed; only paths that QDC_ALL_PATHS still
    // knows about are real and safe to hand back to SetDisplayConfig.
    static bool ExistsInAll(PATH_INFO p, PATH_INFO[] all)
    {
        string k = PathKey(p);
        for (int i = 0; i < all.Length; i++)
            if (PathKey(all[i]) == k) return true;
        return false;
    }

    public static bool LoadTopology(string file, out PATH_INFO[] paths, out MODE_INFO[] modes)
    {
        paths = null;
        modes = null;
        if (!File.Exists(file)) return false;
        int ps = Marshal.SizeOf(typeof(PATH_INFO));
        int ms = Marshal.SizeOf(typeof(MODE_INFO));
        try
        {
            using (FileStream fs = new FileStream(file, FileMode.Open, FileAccess.Read))
            using (BinaryReader br = new BinaryReader(fs))
            {
                int pc = br.ReadInt32();
                int mc = br.ReadInt32();
                br.ReadUInt32();
                if (pc <= 0 || mc <= 0) return false;
                paths = new PATH_INFO[pc];
                modes = new MODE_INFO[mc];
                IntPtr buf = Marshal.AllocHGlobal(Math.Max(ps, ms));
                try
                {
                    for (int i = 0; i < pc; i++)
                    {
                        byte[] b = br.ReadBytes(ps);
                        Marshal.Copy(b, 0, buf, ps);
                        paths[i] = (PATH_INFO)Marshal.PtrToStructure(buf, typeof(PATH_INFO));
                    }
                    for (int i = 0; i < mc; i++)
                    {
                        byte[] b = br.ReadBytes(ms);
                        Marshal.Copy(b, 0, buf, ms);
                        modes[i] = (MODE_INFO)Marshal.PtrToStructure(buf, typeof(MODE_INFO));
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
                return true;
            }
        }
        catch { return false; }
    }

    static int ApplyTrimmed(PATH_INFO p, MODE_INFO[] modes)
    {
        int si = (int)(p.sourceInfo.modeInfoIdx & 0xFFFF);
        int ti = (int)(p.targetInfo.modeInfoIdx & 0xFFFF);
        if (si == 0xFFFF || ti == 0xFFFF || si >= modes.Length || ti >= modes.Length)
            return 87;
        PATH_INFO one = p;
        MODE_INFO[] m2;
        if (si == ti)
        {
            m2 = new MODE_INFO[] { modes[si] };
            one.sourceInfo.modeInfoIdx = 0;
            one.targetInfo.modeInfoIdx = 0;
        }
        else
        {
            m2 = new MODE_INFO[] { modes[si], modes[ti] };
            one.sourceInfo.modeInfoIdx = 0;
            one.targetInfo.modeInfoIdx = 1;
        }
        return Apply(new PATH_INFO[] { one }, m2);
    }

    public static int SaveTopology(string file)
    {
        uint topo;
        MODE_INFO[] modes;
        PATH_INFO[] paths = Query(out modes, out topo);
        if (paths.Length == 0) return 87;
        return WriteTopology(file, paths, modes, topo);
    }

    // Saves only the user's real displays, dropping stale VDD paths that
    // DATABASE_CURRENT may still report with flags=1.
    public static int SaveUserLayout(string file)
    {
        uint topo;
        MODE_INFO[] modes;
        PATH_INFO[] paths = Query(out modes, out topo);
        uint allTopo;
        MODE_INFO[] allModes;
        PATH_INFO[] all = QueryAll(out allModes, out allTopo);
        System.Collections.Generic.List<PATH_INFO> keep =
            new System.Collections.Generic.List<PATH_INFO>();
        for (int i = 0; i < paths.Length; i++)
        {
            if ((paths[i].flags & 0x1) == 0) continue;
            if (IsVirtual(paths[i])) continue;
            if (!ExistsInAll(paths[i], all)) continue;
            keep.Add(paths[i]);
        }
        if (keep.Count == 0) return 87;
        return WriteTopology(file, keep.ToArray(), modes, topo);
    }

    static int WriteTopology(string file, PATH_INFO[] paths, MODE_INFO[] modes, uint topo)
    {
        using (FileStream fs = new FileStream(file, FileMode.Create, FileAccess.Write))
        using (BinaryWriter bw = new BinaryWriter(fs))
        {
            bw.Write(paths.Length);
            bw.Write(modes.Length);
            bw.Write(topo);
            int ps = Marshal.SizeOf(typeof(PATH_INFO));
            int ms = Marshal.SizeOf(typeof(MODE_INFO));
            IntPtr buf = Marshal.AllocHGlobal(Math.Max(ps, ms));
            try
            {
                for (int i = 0; i < paths.Length; i++)
                {
                    Marshal.StructureToPtr(paths[i], buf, false);
                    byte[] b = new byte[ps];
                    Marshal.Copy(buf, b, 0, ps);
                    bw.Write(b);
                }
                for (int i = 0; i < modes.Length; i++)
                {
                    Marshal.StructureToPtr(modes[i], buf, false);
                    byte[] b = new byte[ms];
                    Marshal.Copy(buf, b, 0, ms);
                    bw.Write(b);
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return 0;
    }

    public static int RestoreTopology(string file)
    {
        PATH_INFO[] paths;
        MODE_INFO[] modes;
        if (!LoadTopology(file, out paths, out modes)) return 2;
        int err = Apply(paths, modes);
        if (err != 0)
            err = SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, SDC_TOPOLOGY_EXTEND | SDC_APPLY);
        return err;
    }

    public static bool RestoreLast()
    {
        PATH_INFO[] paths;
        MODE_INFO[] modes;
        if (!LoadTopology(Paths.LastTopology, out paths, out modes)) return false;
        int e = Apply(paths, modes);
        Log.W("restore last apply=" + e + " paths=" + paths.Length);
        return e == 0;
    }

    public static void ValidateGood(string file)
    {
        PATH_INFO[] paths;
        MODE_INFO[] modes;
        if (!LoadTopology(file, out paths, out modes))
        {
            Log.W("validate: load failed " + file);
            return;
        }
        int idx = -1;
        for (int i = 0; i < paths.Length; i++)
            if (IsVirtual(paths[i])) { idx = i; break; }
        if (idx < 0) { Log.W("validate: no VDD in file"); return; }
        int full = Apply(paths, modes, 0x20 | 0x40);
        int e1 = Apply(new PATH_INFO[] { paths[idx] }, modes, 0x20 | 0x40);
        uint si = paths[idx].sourceInfo.modeInfoIdx & 0xFFFF;
        uint ti = paths[idx].targetInfo.modeInfoIdx & 0xFFFF;
        string info = "sourceIdx=" + si + " targetIdx=" + ti;
        if (si < modes.Length && modes[si].infoType == 1)
        {
            info += " src=" + modes[si].sourceMode.width + "x" + modes[si].sourceMode.height +
                "@" + modes[si].sourceMode.x + "," + modes[si].sourceMode.y;
            modes[si].sourceMode.x = 0;
            modes[si].sourceMode.y = 0;
        }
        int e2 = Apply(new PATH_INFO[] { paths[idx] }, modes, 0x20 | 0x40);
        Log.W("validate full=" + full + " original=" + e1 + " pos0=" + e2 + " " + info);
    }

    public static bool SaveSingle(string file, bool wantVirtual)
    {
        uint topo;
        MODE_INFO[] modes;
        PATH_INFO[] paths = Query(out modes, out topo);
        for (int i = 0; i < paths.Length; i++)
        {
            if ((paths[i].flags & 0x1) == 0) continue;
            if (IsVirtual(paths[i]) != wantVirtual) continue;
            using (FileStream fs = new FileStream(file, FileMode.Create, FileAccess.Write))
            using (BinaryWriter bw = new BinaryWriter(fs))
            {
                bw.Write(1);
                bw.Write(modes.Length);
                bw.Write(topo);
                int ps = Marshal.SizeOf(typeof(PATH_INFO));
                int ms = Marshal.SizeOf(typeof(MODE_INFO));
                IntPtr buf = Marshal.AllocHGlobal(Math.Max(ps, ms));
                try
                {
                    Marshal.StructureToPtr(paths[i], buf, false);
                    byte[] pb = new byte[ps];
                    Marshal.Copy(buf, pb, 0, ps);
                    bw.Write(pb);
                    for (int m = 0; m < modes.Length; m++)
                    {
                        Marshal.StructureToPtr(modes[m], buf, false);
                        byte[] mb = new byte[ms];
                        Marshal.Copy(buf, mb, 0, ms);
                        bw.Write(mb);
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            return true;
        }
        return false;
    }

    public static bool ApplySingleFromFile(string file, bool resetPos)
    {
        PATH_INFO[] paths;
        MODE_INFO[] modes;
        if (!LoadTopology(file, out paths, out modes)) return false;
        for (int i = 0; i < paths.Length; i++)
        {
            uint si = paths[i].sourceInfo.modeInfoIdx & 0xFFFF;
            if (resetPos && si < modes.Length && modes[si].infoType == 1)
            {
                modes[si].sourceMode.x = 0;
                modes[si].sourceMode.y = 0;
            }
            int e = Apply(new PATH_INFO[] { paths[i] }, modes,
                SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_APPLY);
            Log.W("apply-single " + file + " apply=" + e);
            return e == 0;
        }
        return false;
    }

    public static bool RefreshGood(string file)
    {
        uint topo;
        MODE_INFO[] modes;
        PATH_INFO[] paths = Query(out modes, out topo);
        bool hasV = false, hasP = false;
        for (int i = 0; i < paths.Length; i++)
        {
            if ((paths[i].flags & 0x1) == 0) continue;
            if (IsVirtual(paths[i])) hasV = true;
            else hasP = true;
        }
        if (!hasV || !hasP) return false;
        return SaveTopology(file) == 0;
    }

    static bool ApplyOne(PATH_INFO p, MODE_INFO[] modes, string tag)
    {
        uint si = p.sourceInfo.modeInfoIdx & 0xFFFF;
        uint ti = p.targetInfo.modeInfoIdx & 0xFFFF;
        if (si < modes.Length && modes[si].infoType == 1)
        {
            modes[si].sourceMode.x = 0;
            modes[si].sourceMode.y = 0;
            // Keep the source surface in step with the target. When the VDD
            // comes back at a fresh default resolution the stored source mode
            // can still be the old panel size, which SetDisplayConfig rejects.
            if (ti < modes.Length && modes[ti].infoType == 2)
            {
                modes[si].sourceMode.width = modes[ti].targetMode.activeSize.cx;
                modes[si].sourceMode.height = modes[ti].targetMode.activeSize.cy;
            }
        }
        int e = Apply(new PATH_INFO[] { p }, modes,
            SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_APPLY);
        Log.W(tag + " apply=" + e + " srcIdx=" + si);
        return e == 0;
    }

    static bool TryActivateFromTemplate(PATH_INFO[] tplPaths, MODE_INFO[] tplModes,
        PATH_INFO cand, string tag)
    {
        if (tplPaths.Length == 0) return false;
        PATH_INFO p = tplPaths[0];
        uint si = p.sourceInfo.modeInfoIdx & 0xFFFF;
        uint ti = p.targetInfo.modeInfoIdx & 0xFFFF;
        if (si == 0xFFFF || ti == 0xFFFF || si >= tplModes.Length || ti >= tplModes.Length)
        {
            Log.W(tag + ": template modes invalid");
            return false;
        }
        MODE_INFO sm = tplModes[si];
        MODE_INFO tm = tplModes[ti];
        p.sourceInfo.adapterId = cand.sourceInfo.adapterId;
        p.targetInfo.adapterId = cand.targetInfo.adapterId;
        p.sourceInfo.id = cand.sourceInfo.id;
        p.targetInfo.id = cand.targetInfo.id;
        p.sourceInfo.modeInfoIdx = 0;
        p.targetInfo.modeInfoIdx = 1;
        sm.adapterId = cand.sourceInfo.adapterId;
        sm.id = cand.sourceInfo.id;
        tm.adapterId = cand.targetInfo.adapterId;
        tm.id = cand.targetInfo.id;
        if (sm.infoType == 1) { sm.sourceMode.x = 0; sm.sourceMode.y = 0; }
        int e = Apply(new PATH_INFO[] { p }, new MODE_INFO[] { sm, tm },
            SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_APPLY);
        Log.W(tag + " template apply=" + e + " LUID=" +
            cand.targetInfo.adapterId.LowPart.ToString("X"));
        return e == 0;
    }

    public static bool SwitchToVirtual()
    {
        uint topo;
        MODE_INFO[] modes;
        PATH_INFO[] paths = Query(out modes, out topo);
        for (int i = 0; i < paths.Length; i++)
        {
            if ((paths[i].flags & 0x1) == 0 || !IsVirtual(paths[i])) continue;
            if (ApplyOne(paths[i], modes, "switch vdd active")) return true;
            Log.W("switch: db vdd path rejected, trying template");
            break;
        }

        PATH_INFO[] tplPaths;
        MODE_INFO[] tplModes;
        // The physical template carries the panel's current mode, which the VDD
        // advertises too. Using it keeps source/target timings consistent even
        // after the VDD has been reset to a different default resolution.
        bool haveTpl = LoadTopology(Paths.PhysicalTopology, out tplPaths, out tplModes);
        if (!haveTpl) haveTpl = LoadTopology(Paths.VirtualTopology, out tplPaths, out tplModes);

        uint atop;
        MODE_INFO[] amodes;
        PATH_INFO[] all = QueryAll(out amodes, out atop);
        for (int i = 0; i < all.Length; i++)
        {
            if (!IsVirtual(all[i])) continue;
            if (all[i].targetInfo.targetAvailable != 1) continue;
            if (haveTpl && TryActivateFromTemplate(tplPaths, tplModes, all[i], "switch vdd")) return true;
            if (ApplyOne(all[i], amodes, "switch vdd from all")) return true;
        }
        Log.W("switch: no VDD target found");
        return false;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAY_DEVICE_GDI
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplayDevices(string lpDevice, uint iDevNum,
        ref DISPLAY_DEVICE_GDI lpDisplayDevice, uint dwFlags);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields;
        public int dmPositionX, dmPositionY;
        public int dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType,
            dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplaySettings(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int ChangeDisplaySettingsEx(string lpszDeviceName, ref DEVMODE lpDevMode,
        IntPtr hwnd, uint dwflags, IntPtr lParam);

    public static bool SetVirtualMode(int w, int h, int hz)
    {
        DISPLAY_DEVICE_GDI dd = new DISPLAY_DEVICE_GDI();
        for (uint i = 0; ; i++)
        {
            dd.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE_GDI));
            if (!EnumDisplayDevices(null, i, ref dd, 0)) break;
            bool attached = (dd.StateFlags & 0x1) != 0;
            string id = dd.DeviceID == null ? "" : dd.DeviceID;
            string nm = dd.DeviceString == null ? "" : dd.DeviceString;
            bool isVdd = id.IndexOf("MttVDD", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         nm.IndexOf("Virtual Display Driver", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!attached || !isVdd) continue;

            DEVMODE best = new DEVMODE();
            best.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            bool found = false;
            DEVMODE probe = new DEVMODE();
            probe.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            for (int m = 0; EnumDisplaySettings(dd.DeviceName, m, ref probe); m++)
            {
                if (probe.dmPelsWidth != w || probe.dmPelsHeight != h) continue;
                if (!found) { best = probe; found = true; }
                if (Math.Abs(probe.dmDisplayFrequency - hz) <= 1) { best = probe; break; }
            }
            if (!found)
            {
                Log.W("virtual mode: " + w + "x" + h + " not offered");
                return false;
            }
            best.dmFields = 0x00080000 | 0x00100000 | 0x00400000 | 0x00040000;
            best.dmBitsPerPel = 32;
            int e = ChangeDisplaySettingsEx(dd.DeviceName, ref best, IntPtr.Zero, 1, IntPtr.Zero);
            Log.W("virtual mode " + w + "x" + h + "@" + best.dmDisplayFrequency +
                " device=" + dd.DeviceName + " apply=" + e);
            return e == 0;
        }
        Log.W("virtual mode: attached VDD device not found");
        return false;
    }

    // Applies a single VDD target at an explicit mode (default 1080p60) by
    // building the source/target mode pair ourselves.
    public static bool ApplyVddMode(int w, int h, int hz)
    {
        uint atop;
        MODE_INFO[] amodes;
        PATH_INFO[] all = QueryAll(out amodes, out atop);

        PATH_INFO cand = new PATH_INFO();
        bool found = false;
        for (int i = 0; i < all.Length; i++)
        {
            if (!IsVirtual(all[i])) continue;
            if (all[i].targetInfo.targetAvailable != 1) continue;
            cand = all[i];
            found = true;
            break;
        }
        if (!found) { Log.W("vdd mode: no target"); return false; }

        uint ti0 = cand.targetInfo.modeInfoIdx & 0xFFFF;
        uint si0 = cand.sourceInfo.modeInfoIdx & 0xFFFF;
        bool tgtOk = ti0 < amodes.Length && amodes[ti0].infoType == 2 &&
            amodes[ti0].targetMode.activeSize.cx == (uint)w &&
            amodes[ti0].targetMode.activeSize.cy == (uint)h;
        bool srcOk = si0 < amodes.Length && amodes[si0].infoType == 1 &&
            amodes[si0].sourceMode.width == (uint)w &&
            amodes[si0].sourceMode.height == (uint)h &&
            amodes[si0].sourceMode.x == 0 && amodes[si0].sourceMode.y == 0;
        if (tgtOk && srcOk)
        {
            Log.W("vdd mode already " + w + "x" + h + " at 0,0");
            return true;
        }
        if (tgtOk && !srcOk && si0 < amodes.Length && amodes[si0].infoType == 1)
        {
            // The resolution is right but the source still sits at the position
            // Windows remembered from the old secondary monitor (e.g. 2560,0).
            // Windows left on that coordinate gets stranded off-screen as soon
            // as the physical display is restored, so force it back to 0,0.
            Log.W("vdd mode ok but source at " + amodes[si0].sourceMode.x + "," +
                amodes[si0].sourceMode.y + " - moving to 0,0");
        }

        MODE_INFO sm = new MODE_INFO();
        sm.infoType = 1;
        sm.id = cand.sourceInfo.id;
        sm.adapterId = cand.sourceInfo.adapterId;
        sm.sourceMode.width = (uint)w;
        sm.sourceMode.height = (uint)h;
        sm.sourceMode.pixelFormat = 4; // DISPLAYCONFIG_PIXELFORMAT_32BPP // DISPLAYCONFIG_PIXELFORMAT_32BPP
        sm.sourceMode.x = 0;
        sm.sourceMode.y = 0;

        MODE_INFO tm = new MODE_INFO();
        tm.infoType = 2;
        tm.id = cand.targetInfo.id;
        tm.adapterId = cand.targetInfo.adapterId;
        tm.targetMode.pixelRate = 148500000;
        tm.targetMode.hSyncFreq.Numerator = 67500;
        tm.targetMode.hSyncFreq.Denominator = 1;
        tm.targetMode.vSyncFreq.Numerator = (uint)hz * 1000;
        tm.targetMode.vSyncFreq.Denominator = 1000;
        tm.targetMode.activeSize.cx = (uint)w;
        tm.targetMode.activeSize.cy = (uint)h;
        tm.targetMode.totalSize.cx = 2200;
        tm.targetMode.totalSize.cy = 1125;
        tm.targetMode.videoStandard = 0;
        tm.targetMode.scanLineOrdering = 1;

        PATH_INFO p = cand;
        p.sourceInfo.modeInfoIdx = 0;
        p.targetInfo.modeInfoIdx = 1;
        p.targetInfo.targetAvailable = 1;
        p.flags = 1;

        int e = Apply(new PATH_INFO[] { p }, new MODE_INFO[] { sm, tm },
            SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_APPLY);
        if (e == 0)
        {
            try
            {
                uint vtopo;
                MODE_INFO[] vmodes;
                PATH_INFO[] vpaths = Query(out vmodes, out vtopo);
                for (int i = 0; i < vpaths.Length; i++)
                {
                    if ((vpaths[i].flags & 1) == 0 || !IsVirtual(vpaths[i])) continue;
                    uint vi = vpaths[i].sourceInfo.modeInfoIdx & 0xFFFF;
                    if (vi < vmodes.Length && vmodes[vi].infoType == 1)
                        Log.W("vdd source now at " + vmodes[vi].sourceMode.x + "," +
                            vmodes[vi].sourceMode.y + " " +
                            vmodes[vi].sourceMode.width + "x" + vmodes[vi].sourceMode.height);
                }
            }
            catch { }
        }
        Log.W("vdd mode " + w + "x" + h + "@" + hz + " apply=" + e);
        return e == 0;
    }

    // 「打开虚拟屏」：只把 VDD 作为扩展屏挂到现有实体屏右侧，实体屏的路径、
    // 分辨率、位置原样保留，主屏仍是实体屏。不会关闭任何实体屏输出。
    public static bool EnableVirtualExtended(int w, int h, int hz)
    {
        uint topo;
        MODE_INFO[] modes;
        PATH_INFO[] paths = Query(out modes, out topo);
        uint allTopo;
        MODE_INFO[] allModes;
        PATH_INFO[] allPaths = QueryAll(out allModes, out allTopo);

        List<PATH_INFO> outPaths = new List<PATH_INFO>();
        List<MODE_INFO> outModes = new List<MODE_INFO>();
        PATH_INFO vddPath = new PATH_INFO();
        bool haveVdd = false;
        MODE_INFO vddSrc = new MODE_INFO();
        MODE_INFO vddTgt = new MODE_INFO();
        bool haveVddModes = false;
        int right = 0;
        for (int i = 0; i < paths.Length; i++)
        {
            if ((paths[i].flags & 1) == 0) continue;
            // Drop stale DB-only paths (a VDD entry that no longer exists in
            // the real topology); otherwise they get mixed into the request
            // and SetDisplayConfig rejects it with ERROR_INVALID_PARAMETER.
            if (!ExistsInAll(paths[i], allPaths)) continue;
            uint si = paths[i].sourceInfo.modeInfoIdx & 0xFFFF;
            uint ti = paths[i].targetInfo.modeInfoIdx & 0xFFFF;
            if (IsVirtual(paths[i]))
            {
                if (paths[i].targetInfo.targetAvailable == 1)
                {
                    vddPath = paths[i];
                    haveVdd = true;
                    if (si < modes.Length && ti < modes.Length &&
                        modes[si].infoType == 1 && modes[ti].infoType == 2)
                    {
                        vddSrc = modes[si];
                        vddTgt = modes[ti];
                        haveVddModes = true;
                    }
                }
                continue;
            }
            if (si == 0xFFFF || ti == 0xFFFF || si >= modes.Length || ti >= modes.Length) continue;
            if (modes[si].infoType != 1 || modes[ti].infoType != 2) continue;

            PATH_INFO p = paths[i];
            p.sourceInfo.modeInfoIdx = (uint)outModes.Count;
            outModes.Add(modes[si]);
            p.targetInfo.modeInfoIdx = (uint)outModes.Count;
            outModes.Add(modes[ti]);
            outPaths.Add(p);

            int r = (int)modes[si].sourceMode.x + (int)modes[si].sourceMode.width;
            if (r > right) right = r;
        }
        if (outPaths.Count == 0) { Log.W("extend vdd: no active physical path"); return false; }

        if (!haveVdd)
        {
            for (int i = 0; i < allPaths.Length; i++)
            {
                if (!IsVirtual(allPaths[i])) continue;
                if (allPaths[i].targetInfo.targetAvailable != 1) continue;
                vddPath = allPaths[i];
                haveVdd = true;
                uint asi = allPaths[i].sourceInfo.modeInfoIdx & 0xFFFF;
                uint ati = allPaths[i].targetInfo.modeInfoIdx & 0xFFFF;
                if (asi < allModes.Length && ati < allModes.Length &&
                    allModes[asi].infoType == 1 && allModes[ati].infoType == 2)
                {
                    vddSrc = allModes[asi];
                    vddTgt = allModes[ati];
                    haveVddModes = true;
                }
                break;
            }
        }
        if (!haveVdd) { Log.W("extend vdd: no available VDD target"); return false; }

        MODE_INFO sm;
        MODE_INFO tm;
        bool reuse = haveVddModes &&
            vddTgt.targetMode.activeSize.cx == (uint)w &&
            vddTgt.targetMode.activeSize.cy == (uint)h;
        if (reuse)
        {
            sm = vddSrc;
            tm = vddTgt;
        }
        else
        {
            sm = new MODE_INFO();
            tm = new MODE_INFO();
            tm.targetMode.pixelRate = 148500000;
            tm.targetMode.hSyncFreq.Numerator = 67500;
            tm.targetMode.hSyncFreq.Denominator = 1;
            tm.targetMode.vSyncFreq.Numerator = (uint)hz * 1000;
            tm.targetMode.vSyncFreq.Denominator = 1000;
            tm.targetMode.activeSize.cx = (uint)w;
            tm.targetMode.activeSize.cy = (uint)h;
            tm.targetMode.totalSize.cx = 2200;
            tm.targetMode.totalSize.cy = 1125;
            tm.targetMode.videoStandard = 0;
            tm.targetMode.scanLineOrdering = 1;
        }
        // The remembered VDD source mode can be stuck at the old panel size
        // (e.g. 3120x2080) while the target mode is 1920x1080. A source/target
        // size mismatch makes SetDisplayConfig fail with 87, so always pin
        // the source surface to the requested mode and the chosen VDD path.
        sm.infoType = 1;
        sm.id = vddPath.sourceInfo.id;
        sm.adapterId = vddPath.sourceInfo.adapterId;
        sm.sourceMode.width = (uint)w;
        sm.sourceMode.height = (uint)h;
        sm.sourceMode.pixelFormat = 4; // DISPLAYCONFIG_PIXELFORMAT_32BPP
        sm.sourceMode.x = right;
        sm.sourceMode.y = 0;
        tm.infoType = 2;
        tm.id = vddPath.targetInfo.id;
        tm.adapterId = vddPath.targetInfo.adapterId;

        PATH_INFO vp = vddPath;
        vp.sourceInfo.modeInfoIdx = (uint)outModes.Count;
        outModes.Add(sm);
        vp.targetInfo.modeInfoIdx = (uint)outModes.Count;
        outModes.Add(tm);
        vp.targetInfo.targetAvailable = 1;
        vp.flags = 1;
        outPaths.Add(vp);

        int e = Apply(outPaths.ToArray(), outModes.ToArray(),
            SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_APPLY);
        Log.W("extend vdd apply=" + e + " paths=" + outPaths.Count +
            " vdd=" + w + "x" + h + " at " + right + ",0 reuseModes=" + reuse +
            " vddLUID=" + vddPath.targetInfo.adapterId.LowPart.ToString("X") +
            " tgtId=" + vddPath.targetInfo.id + " srcId=" + vddPath.sourceInfo.id +
            " modes=" + outModes.Count);
        return e == 0;
    }

    static bool IsVirtualGdi(string deviceId, string deviceString)
    {
        return deviceId.IndexOf("MttVDD", StringComparison.OrdinalIgnoreCase) >= 0 ||
               deviceId.IndexOf("MTT1337", StringComparison.OrdinalIgnoreCase) >= 0 ||
               deviceString.IndexOf("VDD", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    // Maps a WinForms Screen (device name like \\.\DISPLAY25) to the physical
    // monitor behind it, so WindowRescue can tell the VDD apart from real panels.
    public static bool IsScreenVirtual(Screen s)
    {
        if (s == null) return false;
        DISPLAY_DEVICE_GDI md = new DISPLAY_DEVICE_GDI();
        md.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE_GDI));
        if (EnumDisplayDevices(s.DeviceName, 0, ref md, 0))
            return IsVirtualGdi(md.DeviceID, md.DeviceString);
        return false;
    }

    public static void ActiveScreens(out bool physical, out bool virtualScreen)
    {
        physical = false;
        virtualScreen = false;
        DISPLAY_DEVICE_GDI ad = new DISPLAY_DEVICE_GDI();
        ad.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE_GDI));
        for (uint i = 0; EnumDisplayDevices(null, i, ref ad, 0); i++)
        {
            if ((ad.StateFlags & 0x1) == 0) continue;
            if (IsVirtualGdi(ad.DeviceID, ad.DeviceString)) virtualScreen = true;
            else physical = true;
        }
    }

    // 只把 VDD 从当前拓扑里摘掉，其余路径原样提交：两块实体屏的分辨率、
    // 位置和排列都不会被改动。当前没有活动的 VDD 时返回 false（什么都不做）。
    public static bool DisableVddOnly()
    {
        uint topo;
        MODE_INFO[] modes;
        PATH_INFO[] paths = Query(out modes, out topo);
        uint allTopo;
        MODE_INFO[] allModes;
        PATH_INFO[] all = QueryAll(out allModes, out allTopo);
        System.Collections.Generic.List<PATH_INFO> keep =
            new System.Collections.Generic.List<PATH_INFO>();
        bool vddActive = false;
        for (int i = 0; i < paths.Length; i++)
        {
            if (!ExistsInAll(paths[i], all)) continue;
            if (IsVirtual(paths[i]))
            {
                if ((paths[i].flags & 1) != 0) vddActive = true;
                continue;
            }
            if ((paths[i].flags & 1) == 0) continue;
            keep.Add(paths[i]);
        }
        if (!vddActive || keep.Count == 0) return false;
        int e = Apply(keep.ToArray(), modes, SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_APPLY);
        Log.W("disable-vdd-only apply=" + e + " physical=" + keep.Count);
        return e == 0;
    }

    // 切到虚拟屏前记住主屏是哪一个（按显示器 DeviceID，GDI 名字会变），
    // 退出后把主屏还原，避免 Windows 把主屏换掉。
    public static void SavePrimary(string file)
    {
        try
        {
            Screen scr = Screen.PrimaryScreen;
            if (scr == null) return;
            DISPLAY_DEVICE_GDI dd = new DISPLAY_DEVICE_GDI();
            dd.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE_GDI));
            string id = "";
            if (EnumDisplayDevices(scr.DeviceName, 0, ref dd, 0) && dd.DeviceID != null)
                id = dd.DeviceID;
            File.WriteAllText(file, id + "\r\n" + scr.DeviceName);
        }
        catch { }
    }

    public static bool RestorePrimary(string file)
    {
        try
        {
            if (!File.Exists(file)) return false;
            string[] lines = File.ReadAllLines(file);
            string wantId = lines.Length > 0 ? lines[0].Trim() : "";
            string fallback = lines.Length > 1 ? lines[1].Trim() : "";
            string dev = null;

            foreach (Screen s in Screen.AllScreens)
            {
                DISPLAY_DEVICE_GDI md = new DISPLAY_DEVICE_GDI();
                md.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE_GDI));
                if (!EnumDisplayDevices(s.DeviceName, 0, ref md, 0)) continue;
                if (wantId.Length > 0 && md.DeviceID == wantId) { dev = s.DeviceName; break; }
            }
            if (dev == null)
            {
                foreach (Screen s in Screen.AllScreens)
                    if (string.Equals(s.DeviceName, fallback, StringComparison.OrdinalIgnoreCase))
                    { dev = s.DeviceName; break; }
            }
            if (dev == null)
            {
                // 记住的主屏（比如 HDMI）现在不在：退回到任意一块实体屏，绝不能把虚拟屏当主屏。
                foreach (Screen s in Screen.AllScreens)
                {
                    if (IsScreenVirtual(s)) continue;
                    dev = s.DeviceName;
                    break;
                }
            }
            if (dev == null) { Log.W("restore primary: target not found"); return false; }
            if (Screen.PrimaryScreen != null &&
                string.Equals(Screen.PrimaryScreen.DeviceName, dev, StringComparison.OrdinalIgnoreCase))
                return true;

            DEVMODE dm = new DEVMODE();
            dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            if (!EnumDisplaySettings(dev, -1, ref dm))
            {
                Log.W("restore primary: no current mode for " + dev);
                return false;
            }
            dm.dmFields = 0x00000020 | 0x00080000 | 0x00100000; // position | width | height
            int e = ChangeDisplaySettingsEx(dev, ref dm, IntPtr.Zero, 0x1 | 0x10, IntPtr.Zero);
            Log.W("restore primary " + dev + " apply=" + e);
            return e == 0;
        }
        catch (Exception ex)
        {
            Log.W("restore primary error: " + ex.Message);
            return false;
        }
    }

    // 切过去之后复核：活动屏幕里有实体屏就再压一次，只保留 VDD 路径。
    public static bool EnsureVirtualOnly()
    {
        bool p = false, v = false;
        ActiveScreens(out p, out v);
        if (v && !p) return true;

        uint topo;
        MODE_INFO[] modes;
        PATH_INFO[] paths = Query(out modes, out topo);
        for (int i = 0; i < paths.Length; i++)
        {
            if ((paths[i].flags & 1) == 0 || !IsVirtual(paths[i])) continue;
            return ApplyOne(paths[i], modes, "ensure vdd only");
        }
        Log.W("ensure vdd only: no active VDD path");
        return false;
    }

    public static bool ApplyExclusive(bool wantVirtual)
    {
        uint topo;
        MODE_INFO[] modes;
        PATH_INFO[] paths = Query(out modes, out topo);
        bool hasWanted = false;
        for (int i = 0; i < paths.Length; i++)
        {
            bool v = IsVirtual(paths[i]);
            if (v == wantVirtual)
            {
                paths[i].flags |= 1u;
                hasWanted = true;
            }
            else
            {
                paths[i].flags &= ~1u;
            }
        }
        if (!hasWanted) return false;
        int e = Apply(paths, modes, SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_APPLY);
        Log.W("exclusive " + (wantVirtual ? "virtual" : "physical") +
            " apply=" + e + " paths=" + paths.Length);
        return e == 0;
    }

    public static bool ForceTemplateVirtual()
    {
        PATH_INFO[] tplPaths;
        MODE_INFO[] tplModes;
        if (!LoadTopology(Paths.VirtualTopology, out tplPaths, out tplModes)) return false;
        uint topo;
        MODE_INFO[] modes;
        PATH_INFO[] all = QueryAll(out modes, out topo);
        for (int i = 0; i < all.Length; i++)
        {
            if (!IsVirtual(all[i]) || all[i].targetInfo.targetAvailable != 1) continue;
            return TryActivateFromTemplate(tplPaths, tplModes, all[i], "force vdd");
        }
        Log.W("force vdd: no target");
        return false;
    }

    public static bool RestorePhysical()
    {
        if (ApplySingleFromFile(Paths.PhysicalTopology, false)) return true;

        PATH_INFO[] tplPaths;
        MODE_INFO[] tplModes;
        bool haveTpl = LoadTopology(Paths.PhysicalTopology, out tplPaths, out tplModes);

        uint topo;
        MODE_INFO[] modes;
        PATH_INFO[] all = QueryAll(out modes, out topo);
        for (int i = 0; i < all.Length; i++)
        {
            if (IsVirtual(all[i])) continue;
            if (all[i].targetInfo.targetAvailable != 1) continue;
            if (haveTpl) return TryActivateFromTemplate(tplPaths, tplModes, all[i], "restore physical");
            return ApplyOne(all[i], modes, "restore physical from all");
        }
        Log.W("restore physical: no physical target found");
        return false;
    }

    // 从「只有虚拟屏」或任何异常拓扑里把实体屏救回来。按可靠度依次尝试：
    // 上次保存的用户布局 → 保存的实体屏单路径 → Windows 内置内屏拓扑 →
    // 按 QueryAll 里当前可用的实体屏目标重建。返回是否至少点亮了一块实体屏。
    public static bool RestorePhysicalFromAny()
    {
        bool p = false, v = false;
        try { ActiveScreens(out p, out v); } catch { }
        if (p) return true;

        // 1) 上次进入虚拟屏前保存的用户布局（保留实体屏位置/分辨率/排列）
        try
        {
            if (RestoreLast())
            {
                ActiveScreens(out p, out v);
                if (p) { if (v) DisableVddOnly(); return true; }
            }
        }
        catch { }

        // 2) 保存的实体屏单路径布局
        try
        {
            if (RestoreTopology(Paths.PhysicalTopology) == 0)
            {
                ActiveScreens(out p, out v);
                if (p) { if (v) DisableVddOnly(); return true; }
            }
        }
        catch { }

        // 3) Windows 自己知道的内屏拓扑（等同 Win+P 仅电脑屏幕）
        int e = SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, 0x1 | SDC_APPLY);
        Log.W("restore topology internal apply=" + e);
        ActiveScreens(out p, out v);
        if (p) { if (v) DisableVddOnly(); return true; }

        // 4) 按可用实体屏目标重建（当前插着的 HDMI 也会一起带上）
        int err = BuildPhysicalFromAll();
        Log.W("build physical from all apply=" + err);
        ActiveScreens(out p, out v);
        if (p && v) DisableVddOnly();
        return p;
    }

    static int BuildPhysicalFromAll()
    {
        uint topo;
        MODE_INFO[] modes;
        PATH_INFO[] all = QueryAll(out modes, out topo);
        System.Collections.Generic.List<PATH_INFO> outPaths =
            new System.Collections.Generic.List<PATH_INFO>();
        System.Collections.Generic.List<MODE_INFO> outModes =
            new System.Collections.Generic.List<MODE_INFO>();
        for (int i = 0; i < all.Length; i++)
        {
            if (IsVirtual(all[i])) continue;
            if (all[i].targetInfo.targetAvailable != 1) continue;
            uint si = all[i].sourceInfo.modeInfoIdx & 0xFFFF;
            uint ti = all[i].targetInfo.modeInfoIdx & 0xFFFF;
            if (si == 0xFFFF || ti == 0xFFFF || si >= modes.Length || ti >= modes.Length) continue;
            if (modes[si].infoType != 1 || modes[ti].infoType != 2) continue;
            if (modes[si].sourceMode.width == 0 || modes[si].sourceMode.height == 0) continue;
            if (modes[ti].targetMode.activeSize.cx == 0 || modes[ti].targetMode.activeSize.cy == 0) continue;

            bool dup = false;
            for (int k = 0; k < outPaths.Count; k++)
            {
                if (outPaths[k].targetInfo.adapterId.LowPart == all[i].targetInfo.adapterId.LowPart &&
                    outPaths[k].targetInfo.adapterId.HighPart == all[i].targetInfo.adapterId.HighPart &&
                    outPaths[k].targetInfo.id == all[i].targetInfo.id)
                { dup = true; break; }
            }
            if (dup) continue;

            PATH_INFO p = all[i];
            MODE_INFO sm = modes[si];
            MODE_INFO tm = modes[ti];
            // 源和目标分辨率保持一致，否则 SetDisplayConfig 会报参数错误
            sm.sourceMode.width = tm.targetMode.activeSize.cx;
            sm.sourceMode.height = tm.targetMode.activeSize.cy;
            sm.sourceMode.x = 0;
            sm.sourceMode.y = 0;
            p.flags = 1;
            p.sourceInfo.modeInfoIdx = (uint)outModes.Count;
            outModes.Add(sm);
            p.targetInfo.modeInfoIdx = (uint)outModes.Count;
            outModes.Add(tm);
            outPaths.Add(p);
        }
        if (outPaths.Count == 0) return 87;

        // 从左到右重新摆放，避免沿用虚拟屏占过的坐标
        int x = 0;
        for (int i = 0; i < outPaths.Count; i++)
        {
            int si = (int)(outPaths[i].sourceInfo.modeInfoIdx & 0xFFFF);
            MODE_INFO sm = outModes[si];
            sm.sourceMode.x = x;
            sm.sourceMode.y = 0;
            outModes[si] = sm;
            x += (int)sm.sourceMode.width;
        }
        return Apply(outPaths.ToArray(), outModes.ToArray(),
            SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_APPLY);
    }

    public static bool RefreshLayouts()
    {
        SaveSingle(Paths.PhysicalTopology, false);
        SaveSingle(Paths.VirtualTopology, true);
        bool p, v;
        ActiveScreens(out p, out v);
        return p;
    }
}

static class Log
{
    public static void W(string s)
    {
        try
        {
            File.AppendAllText(Path.Combine(Paths.Dir, "toggle.log"),
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff ") + s + "\r\n");
        }
        catch { }
    }
}

static class Ddc
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int left; public int top; public int right; public int bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szPhysicalMonitorDescription;
    }

    public delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);
    public delegate void MonitorAction(string device, string description, IntPtr handle);

    [DllImport("user32.dll")]
    static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);
    [DllImport("dxva2.dll", SetLastError = true)]
    static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint number);
    [DllImport("dxva2.dll", SetLastError = true)]
    static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint arraySize,
        [Out] PHYSICAL_MONITOR[] array);
    [DllImport("dxva2.dll")]
    static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr hMonitor, byte code,
        out uint type, out uint current, out uint max);
    [DllImport("dxva2.dll")]
    static extern bool SetVCPFeature(IntPtr hMonitor, byte code, uint value);
    [DllImport("dxva2.dll")]
    static extern bool DestroyPhysicalMonitors(uint arraySize, [In] PHYSICAL_MONITOR[] array);

    static void Enumerate(MonitorAction action)
    {
        List<IntPtr> monitors = new List<IntPtr>();
        MonitorEnumProc cb = delegate(IntPtr h, IntPtr hdc, ref RECT r, IntPtr d)
        {
            monitors.Add(h);
            return true;
        };
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero);
        foreach (IntPtr hmon in monitors)
        {
            MONITORINFOEX mi = new MONITORINFOEX();
            mi.cbSize = Marshal.SizeOf(typeof(MONITORINFOEX));
            GetMonitorInfo(hmon, ref mi);
            uint count;
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hmon, out count) || count == 0)
                continue;
            PHYSICAL_MONITOR[] pms = new PHYSICAL_MONITOR[count];
            if (!GetPhysicalMonitorsFromHMONITOR(hmon, count, pms))
                continue;
            try
            {
                for (int i = 0; i < pms.Length; i++)
                    action(mi.szDevice, pms[i].szPhysicalMonitorDescription, pms[i].hPhysicalMonitor);
            }
            finally
            {
                DestroyPhysicalMonitors(count, pms);
            }
        }
    }

    static bool ReadBrightness(IntPtr h, out uint value)
    {
        uint type, cur, max;
        bool ok = GetVCPFeatureAndVCPFeatureReply(h, 0x10, out type, out cur, out max);
        value = cur;
        return ok;
    }

    public static int Blacken()
    {
        List<string> originals = new List<string>();
        int parts = 0, ok = 0;
        Enumerate(delegate(string dev, string desc, IntPtr h)
        {
            uint cur;
            if (!ReadBrightness(h, out cur)) return;
            originals.Add(dev + "\t" + desc + "\t" + cur);
            parts++;
            if (SetVCPFeature(h, 0x10, 0)) ok++;
        });
        if (parts > 0) File.WriteAllLines(Paths.BrightnessFile, originals.ToArray());
        Log.W("DDC blacken parts=" + parts + " ok=" + ok);
        return ok;
    }

    static uint FindSaved(List<string[]> lines, string dev, string desc, uint fallback)
    {
        foreach (string[] p in lines)
        {
            if (p.Length >= 3 && p[0] == dev && p[1] == desc)
            {
                uint v;
                if (uint.TryParse(p[2], out v)) return v;
            }
        }
        return fallback;
    }

    public static int Restore()
    {
        List<string[]> lines = new List<string[]>();
        uint fallback = 100;
        if (File.Exists(Paths.BrightnessFile))
        {
            string[] raw = File.ReadAllLines(Paths.BrightnessFile);
            foreach (string line in raw)
            {
                if (line.Length == 0) continue;
                lines.Add(line.Split('\t'));
            }
            if (lines.Count > 0 && lines[0].Length >= 3)
                uint.TryParse(lines[0][2], out fallback);
        }
        int ok = 0;
        Enumerate(delegate(string dev, string desc, IntPtr h)
        {
            uint cur;
            if (!ReadBrightness(h, out cur)) return;
            uint v = FindSaved(lines, dev, desc, fallback);
            if (SetVCPFeature(h, 0x10, v)) ok++;
        });
        Log.W("DDC restore ok=" + ok);
        return ok;
    }
}

static class Power
{
    static readonly Guid VIDEO_SUB = new Guid("7516b95f-f776-4464-8c53-06167f40cc99");
    static readonly Guid VIDEOIDLE = new Guid("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e");
    static readonly Guid SLEEP_SUB = new Guid("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    static readonly Guid STANDBYIDLE = new Guid("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");
    static readonly Guid HIBERNATEIDLE = new Guid("9d7815a6-7ee4-497e-8888-515a05f02364");

    [DllImport("powrprof.dll")]
    static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);
    [DllImport("powrprof.dll")]
    static extern uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid,
        ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, out uint acValueIndex);
    [DllImport("powrprof.dll")]
    static extern uint PowerReadDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid,
        ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, out uint dcValueIndex);
    [DllImport("powrprof.dll")]
    static extern uint PowerWriteACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid,
        ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, uint acValueIndex);
    [DllImport("powrprof.dll")]
    static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);
    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr hMem);

    [StructLayout(LayoutKind.Sequential)]
    public struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    public static bool OnAC()
    {
        SYSTEM_POWER_STATUS s;
        if (!GetSystemPowerStatus(out s)) return true;
        return s.ACLineStatus == 1;
    }

    static Guid GetScheme()
    {
        IntPtr ptr;
        uint err = PowerGetActiveScheme(IntPtr.Zero, out ptr);
        if (err != 0)
            throw new Exception("PowerGetActiveScheme error " + err);
        try
        {
            return (Guid)Marshal.PtrToStructure(ptr, typeof(Guid));
        }
        finally { LocalFree(ptr); }
    }

    public static uint Read(Guid scheme, Guid sub, Guid setting)
    {
        uint v;
        uint err = PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out v);
        if (err != 0) throw new Exception("PowerReadACValueIndex error " + err);
        return v;
    }

    // 秒；0 表示从不。用于面板展示，失败时返回 false。
    public static bool TryReadIdle(out uint acVideo, out uint dcVideo,
        out uint acSleep, out uint dcSleep)
    {
        acVideo = dcVideo = acSleep = dcSleep = 0;
        try
        {
            Guid s = GetScheme();
            Guid videoSub = VIDEO_SUB, videoIdle = VIDEOIDLE;
            Guid sleepSub = SLEEP_SUB, standbyIdle = STANDBYIDLE;
            uint err = PowerReadACValueIndex(IntPtr.Zero, ref s, ref videoSub, ref videoIdle, out acVideo);
            if (err != 0) return false;
            err = PowerReadDCValueIndex(IntPtr.Zero, ref s, ref videoSub, ref videoIdle, out dcVideo);
            if (err != 0) return false;
            err = PowerReadACValueIndex(IntPtr.Zero, ref s, ref sleepSub, ref standbyIdle, out acSleep);
            if (err != 0) return false;
            err = PowerReadDCValueIndex(IntPtr.Zero, ref s, ref sleepSub, ref standbyIdle, out dcSleep);
            return true;
        }
        catch { return false; }
    }

    static void Write(Guid scheme, Guid sub, Guid setting, uint value)
    {
        uint err = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, value);
        if (err != 0) throw new Exception("PowerWriteACValueIndex error " + err);
    }

    public static void SaveOriginals()
    {
        if (File.Exists(Paths.PowerFile)) return;
        Guid s = GetScheme();
        uint video = 600, standby = 0, hibernate = 0;
        try { video = Read(s, VIDEO_SUB, VIDEOIDLE); } catch { }
        try { standby = Read(s, SLEEP_SUB, STANDBYIDLE); } catch { }
        try { hibernate = Read(s, SLEEP_SUB, HIBERNATEIDLE); } catch { }
        File.WriteAllText(Paths.PowerFile, video + " " + standby + " " + hibernate);
    }

    public static void SetAwakeValues()
    {
        Guid s = GetScheme();
        try { Write(s, VIDEO_SUB, VIDEOIDLE, 0); } catch { }
        try { Write(s, SLEEP_SUB, STANDBYIDLE, 0); } catch { }
        try { Write(s, SLEEP_SUB, HIBERNATEIDLE, 0); } catch { }
        PowerSetActiveScheme(IntPtr.Zero, ref s);
    }

    public static void RestoreOriginals()
    {
        uint video = 600, standby = 0, hibernate = 0;
        if (File.Exists(Paths.PowerFile))
        {
            string[] parts = File.ReadAllText(Paths.PowerFile).Split(new char[] { ' ', ',', ';' },
                StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 3)
            {
                uint.TryParse(parts[0], out video);
                uint.TryParse(parts[1], out standby);
                uint.TryParse(parts[2], out hibernate);
            }
        }
        Guid s = GetScheme();
        try { Write(s, VIDEO_SUB, VIDEOIDLE, video); } catch { }
        try { Write(s, SLEEP_SUB, STANDBYIDLE, standby); } catch { }
        try { Write(s, SLEEP_SUB, HIBERNATEIDLE, hibernate); } catch { }
        PowerSetActiveScheme(IntPtr.Zero, ref s);
    }
}

// 保持亮屏：阻止息屏和系统睡眠，直到显式取消。ES_CONTINUOUS 是线程级状态，
// 所以用一个常驻后台线程持有它。
static class AwakeGuard
{
    const uint ES_CONTINUOUS = 0x80000000;
    const uint ES_SYSTEM_REQUIRED = 0x00000001;
    const uint ES_DISPLAY_REQUIRED = 0x00000002;

    [DllImport("kernel32.dll")]
    static extern uint SetThreadExecutionState(uint flags);

    static volatile bool want;
    static Thread thread;
    static readonly object gate = new object();

    public static bool Active
    {
        get { return thread != null && want; }
    }

    public static void Start()
    {
        lock (gate)
        {
            if (thread != null) return;
            want = true;
            thread = new Thread(Loop);
            thread.IsBackground = true;
            thread.Name = "VirtualScreenToggle.Awake";
            thread.Start();
        }
    }

    public static void Stop()
    {
        Thread t;
        lock (gate)
        {
            want = false;
            t = thread;
            thread = null;
        }
        if (t != null)
        {
            try { t.Join(2000); } catch { }
            SetThreadExecutionState(ES_CONTINUOUS);
        }
    }

    static void Loop()
    {
        SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED);
        while (want)
        {
            Thread.Sleep(5000);
            if (want)
                SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED);
        }
        SetThreadExecutionState(ES_CONTINUOUS);
    }
}

// Windows that lived on the virtual monitor keep their old coordinates after the
// physical layout comes back. If those coordinates fall outside every real
// monitor the window is unreachable (clicking the taskbar shows nothing), so this
// pulls any such window back onto the primary display.
static class WindowRescue
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int left, top, right, bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int x, y; }

    [StructLayout(LayoutKind.Sequential)]
    struct WINDOWPLACEMENT
    {
        public int length;
        public int flags;
        public int showCmd;
        public POINT ptMinPosition;
        public POINT ptMaxPosition;
        public RECT rcNormalPosition;
    }

    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")]
    static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll")]
    static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr hWnd, StringBuilder name, int maxCount);
    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")]
    static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT wp);
    [DllImport("user32.dll")]
    static extern bool SetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT wp);
    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    const int GWL_EXSTYLE = -20;
    const int WS_EX_TOOLWINDOW = 0x80;
    const uint SWP_NOZORDER = 0x4;
    const uint SWP_NOACTIVATE = 0x10;
    const uint SWP_NOSENDCHANGING = 0x400;
    const int SW_SHOWMINIMIZED = 2;
    const int SW_SHOWMAXIMIZED = 3;

    static readonly string[] SkipClasses = new string[]
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow", "ForegroundStaging", "TaskListThumbnailWnd",
        "DV2ControlHost", "MultitaskingViewFrame"
    };

    // True when the window is genuinely reachable, i.e. at least half of it
    // covers a real (non-VDD) monitor. The MTT virtual display counts as
    // unreachable even while it is active as an "extended" monitor: nothing is
    // drawn there, so a window on it disappears just like one that is fully
    // off-screen.
    static bool OnAnyRealMonitor(RECT r)
    {
        long total = (long)(r.right - r.left) * (r.bottom - r.top);
        if (total <= 0) return true;
        long covered = 0;
        Screen[] screens = Screen.AllScreens;
        for (int i = 0; i < screens.Length; i++)
        {
            if (NativeDisplay.IsScreenVirtual(screens[i])) continue;
            Rectangle inter = Rectangle.Intersect(
                screens[i].Bounds, Rectangle.FromLTRB(r.left, r.top, r.right, r.bottom));
            if (inter.Width > 0 && inter.Height > 0)
                covered += (long)inter.Width * inter.Height;
        }
        return covered * 2 >= total;
    }

    static Rectangle CenterIn(Rectangle wa, int w, int h)
    {
        if (w > wa.Width) w = wa.Width;
        if (h > wa.Height) h = wa.Height;
        return new Rectangle(wa.Left + (wa.Width - w) / 2,
            wa.Top + (wa.Height - h) / 2, w, h);
    }

    static string Describe(IntPtr h, string cls, RECT r)
    {
        return "hwnd=0x" + h.ToString("X") + " class=" + cls + " rect=" +
            r.left + "," + r.top + " " + (r.right - r.left) + "x" + (r.bottom - r.top);
    }

    public static int Pass(string tag)
    {
        uint myPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        Rectangle primary = Screen.PrimaryScreen.WorkingArea;
        List<IntPtr> windows = new List<IntPtr>();
        EnumWindowsProc cb = delegate(IntPtr h, IntPtr l) { windows.Add(h); return true; };
        EnumWindows(cb, IntPtr.Zero);

        int rescued = 0;
        foreach (IntPtr h in windows)
        {
            try
            {
                if (!IsWindowVisible(h)) continue;
                if ((GetWindowLong(h, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0) continue;
                StringBuilder cn = new StringBuilder(64);
                GetClassName(h, cn, cn.Capacity);
                string cls = cn.ToString();
                if (Array.IndexOf(SkipClasses, cls) >= 0) continue;
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (pid == myPid) continue;

                WINDOWPLACEMENT wp = new WINDOWPLACEMENT();
                wp.length = Marshal.SizeOf(typeof(WINDOWPLACEMENT));
                if (!GetWindowPlacement(h, ref wp)) continue;
                bool iconic = wp.showCmd == SW_SHOWMINIMIZED || IsIconic(h);
                bool zoomed = wp.showCmd == SW_SHOWMAXIMIZED || IsZoomed(h);

                RECT r;
                if (iconic) r = wp.rcNormalPosition;
                else if (!GetWindowRect(h, out r)) continue;

                if (r.right <= r.left || r.bottom <= r.top) continue;
                if (OnAnyRealMonitor(r)) continue;

                Rectangle target = CenterIn(primary, r.right - r.left, r.bottom - r.top);
                bool ok;
                if (iconic)
                {
                    wp.rcNormalPosition.left = target.Left;
                    wp.rcNormalPosition.top = target.Top;
                    wp.rcNormalPosition.right = target.Right;
                    wp.rcNormalPosition.bottom = target.Bottom;
                    ok = SetWindowPlacement(h, ref wp);
                }
                else if (zoomed)
                {
                    wp.rcNormalPosition.left = target.Left;
                    wp.rcNormalPosition.top = target.Top;
                    wp.rcNormalPosition.right = target.Right;
                    wp.rcNormalPosition.bottom = target.Bottom;
                    wp.showCmd = SW_SHOWMAXIMIZED;
                    ok = SetWindowPlacement(h, ref wp);
                }
                else
                {
                    ok = SetWindowPos(h, IntPtr.Zero, target.Left, target.Top,
                        target.Width, target.Height, SWP_NOZORDER | SWP_NOACTIVATE);
                    RECT chk;
                    if (ok && GetWindowRect(h, out chk) &&
                        (Math.Abs(chk.left - target.Left) > 32 || Math.Abs(chk.top - target.Top) > 32))
                    {
                        // The app vetoed the move; retry without the sizing message.
                        ok = SetWindowPos(h, IntPtr.Zero, target.Left, target.Top,
                            target.Width, target.Height,
                            SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOSENDCHANGING);
                    }
                }
                if (ok)
                {
                    rescued++;
                    Log.W("rescue(" + tag + ") moved " + Describe(h, cls, r));
                }
                else
                {
                    Log.W("rescue(" + tag + ") failed " + Describe(h, cls, r));
                }
            }
            catch { }
        }
        Log.W("rescue(" + tag + ") done rescued=" + rescued);
        return rescued;
    }
}

static class HotkeysConfig
{
    public static int ToggleMods;
    public static int ToggleVk;
    public static int OffMods;
    public static int OffVk;
    public static int RescueMods;
    public static int RescueVk;

    static DateTime _lastWrite = DateTime.MinValue;
    static int _lastCheckTick;

    public static string FilePath
    {
        get { return Path.Combine(Paths.Dir, "hotkeys.txt"); }
    }

    public static void Load(bool force)
    {
        try
        {
            int now = Environment.TickCount;
            if (!force && unchecked(now - _lastCheckTick) < 1500) return;
            _lastCheckTick = now;

            string p = FilePath;
            if (!File.Exists(p))
            {
                if (force) { ToggleMods = 0; ToggleVk = 0; OffMods = 0; OffVk = 0; RescueMods = 0; RescueVk = 0; }
                return;
            }
            DateTime wt = File.GetLastWriteTimeUtc(p);
            if (!force && wt == _lastWrite) return;
            _lastWrite = wt;

            int tm = 0, tv = 0, om = 0, ov = 0, rm = 0, rv = 0;
            foreach (string line in File.ReadAllLines(p))
            {
                if (line.StartsWith("toggle="))
                {
                    string[] parts = line.Substring(7).Split(',');
                    if (parts.Length == 2) { int.TryParse(parts[0], out tm); int.TryParse(parts[1], out tv); }
                }
                else if (line.StartsWith("off="))
                {
                    string[] parts = line.Substring(4).Split(',');
                    if (parts.Length == 2) { int.TryParse(parts[0], out om); int.TryParse(parts[1], out ov); }
                }
                else if (line.StartsWith("rescue="))
                {
                    string[] parts = line.Substring(7).Split(',');
                    if (parts.Length == 2) { int.TryParse(parts[0], out rm); int.TryParse(parts[1], out rv); }
                }
            }
            ToggleMods = tm; ToggleVk = tv;
            OffMods = om; OffVk = ov;
            RescueMods = rm; RescueVk = rv;
        }
        catch { }
    }

    public static void Save()
    {
        try
        {
            File.WriteAllText(FilePath,
                "toggle=" + ToggleMods + "," + ToggleVk + "\r\n" +
                "off=" + OffMods + "," + OffVk + "\r\n" +
                "rescue=" + RescueMods + "," + RescueVk + "\r\n");
            _lastWrite = File.GetLastWriteTimeUtc(FilePath);
        }
        catch { }
    }

    public static string Format(int mods, int vk, string defaultText)
    {
        if (vk <= 0) return defaultText;
        List<string> parts = new List<string>();
        if ((mods & 2) != 0) parts.Add("Ctrl");
        if ((mods & 1) != 0) parts.Add("Alt");
        if ((mods & 4) != 0) parts.Add("Shift");
        if ((mods & 8) != 0) parts.Add("Win");
        string kn;
        if (vk >= 0x70 && vk <= 0x7B) kn = "F" + (vk - 0x6F);
        else kn = ((Keys)vk).ToString();
        parts.Add(kn);
        return string.Join(" + ", parts.ToArray());
    }
}

sealed class ChordHook : IDisposable
{
    const int WH_KEYBOARD_LL = 13;
    const int WM_KEYDOWN = 0x100;
    const int WM_KEYUP = 0x101;
    const int WM_SYSKEYDOWN = 0x104;
    const int WM_SYSKEYUP = 0x105;
    const uint QS_ALLINPUT = 0x04FF;
    const uint WM_QUIT = 0x0012;
    const int REINSTALL_MS = 10000;

    delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")]
    static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")]
    static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);
    [DllImport("user32.dll")]
    static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll")]
    static extern IntPtr DispatchMessage(ref MSG lpMsg);
    [DllImport("user32.dll")]
    static extern int MsgWaitForMultipleObjectsEx(uint nCount, IntPtr[] pHandles, uint dwMilliseconds, uint dwWakeMask, uint dwFlags);
    [DllImport("user32.dll")]
    static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
    static extern IntPtr GetModuleHandle(string lpModuleName);
    [DllImport("kernel32.dll")]
    static extern uint GetCurrentThreadId();

    readonly LowLevelKeyboardProc proc;
    readonly Action onChord;
    readonly Action onOffChord;
    readonly Action onRescueChord;
    readonly ManualResetEvent ready = new ManualResetEvent(false);
    Thread thread;
    uint threadId;
    IntPtr hHook = IntPtr.Zero;
    int lastInstall;
    int installError;
    int lastFire;
    int lastFireOff;
    int lastFireRescue;
    bool armed = true;
    bool armedOff = true;
    bool armedRescue = true;
    bool wasInstalled;
    volatile bool running;

    public ChordHook(Action onChord, Action onOffChord, Action onRescueChord)
    {
        this.onChord = onChord;
        this.onOffChord = onOffChord;
        this.onRescueChord = onRescueChord;
        proc = HookProc;
        running = true;
        thread = new Thread(Loop);
        thread.IsBackground = true;
        thread.Name = "VirtualScreenToggle.ChordHook";
        thread.Start();
        if (!ready.WaitOne(3000))
            throw new Exception("SetWindowsHookEx timeout");
        if (hHook == IntPtr.Zero)
            throw new Exception("SetWindowsHookEx failed: " + installError);
    }

    // Dedicated thread + own message pump: the hook never shares the UI thread, so a
    // slow display-config call can't make Windows time it out and silently unhook it.
    void Loop()
    {
        try
        {
            threadId = GetCurrentThreadId();
            MSG m;
            PeekMessage(out m, IntPtr.Zero, 0, 0, 0); // force queue creation
            Install();
            ready.Set();

            while (running)
            {
                MsgWaitForMultipleObjectsEx(0, null, 2000, QS_ALLINPUT, 0);
                while (PeekMessage(out m, IntPtr.Zero, 0, 0, 1))
                {
                    TranslateMessage(ref m);
                    DispatchMessage(ref m);
                }
                if (!running) break;
                if ((Environment.TickCount - lastInstall) >= REINSTALL_MS || (Environment.TickCount - lastInstall) < 0)
                    Install();
            }
        }
        catch (Exception ex)
        {
            installError = Marshal.GetLastWin32Error();
            Log.W("hook thread error: " + ex.Message);
        }
        finally
        {
            if (hHook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(hHook);
                hHook = IntPtr.Zero;
            }
            try { ready.Set(); } catch { }
        }
    }

    void Install()
    {
        lastInstall = Environment.TickCount;
        if (hHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(hHook);
            hHook = IntPtr.Zero;
        }
        hHook = SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(null), 0);
        installError = Marshal.GetLastWin32Error();
        if (hHook == IntPtr.Zero)
        {
            if (wasInstalled) Log.W("hook reinstall failed: " + installError);
            else Log.W("keyboard hook install failed: " + installError);
            wasInstalled = false;
        }
        else if (!wasInstalled)
        {
            wasInstalled = true;
            Log.W("keyboard hook installed");
        }
    }

    static bool ScanIs(IntPtr lParam, int scanCode)
    {
        try
        {
            KBDLLHOOKSTRUCT kb = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
            return (int)(kb.scanCode & 0xFF) == scanCode;
        }
        catch { return false; }
    }

    IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                bool isDown = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                bool isUp = msg == WM_KEYUP || msg == WM_SYSKEYUP;

                if (isDown || isUp)
                {
                    HotkeysConfig.Load(false);
                    KBDLLHOOKSTRUCT kb = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));

                    bool shift = (GetAsyncKeyState(0x10) & 0x8000) != 0;
                    bool ctrl = (GetAsyncKeyState(0x11) & 0x8000) != 0;
                    bool alt = (GetAsyncKeyState(0x12) & 0x8000) != 0;
                    bool win = ((GetAsyncKeyState(0x5B) & 0x8000) != 0) || ((GetAsyncKeyState(0x5C) & 0x8000) != 0);
                    int curMods = (alt ? 1 : 0) | (ctrl ? 2 : 0) | (shift ? 4 : 0) | (win ? 8 : 0);

                    bool firedToggle = false;
                    if (HotkeysConfig.ToggleVk > 0)
                    {
                        if (isDown && (int)kb.vkCode == HotkeysConfig.ToggleVk && curMods == HotkeysConfig.ToggleMods)
                            firedToggle = true;
                    }
                    else
                    {
                        bool k1 = (GetAsyncKeyState(0xDB) & 0x8000) != 0 || ScanIs(lParam, 0x1A);
                        bool k2 = (GetAsyncKeyState(0xDD) & 0x8000) != 0 || ScanIs(lParam, 0x1B);
                        bool k3 = (GetAsyncKeyState(0xDC) & 0x8000) != 0 || ScanIs(lParam, 0x2B);
                        if (!(k1 && k2 && k3)) armed = true;
                        if (isDown && armed && shift && k1 && k2 && k3)
                        {
                            armed = false;
                            firedToggle = true;
                        }
                    }

                    if (firedToggle)
                    {
                        int now = Environment.TickCount;
                        if (now - lastFire > 1200)
                        {
                            lastFire = now;
                            ThreadPool.QueueUserWorkItem(delegate
                            {
                                Log.W("chord fired");
                                try { onChord(); }
                                catch { }
                            });
                            return (IntPtr)1;
                        }
                    }

                    bool firedOff = false;
                    if (HotkeysConfig.OffVk > 0)
                    {
                        if (isDown && (int)kb.vkCode == HotkeysConfig.OffVk && curMods == HotkeysConfig.OffMods)
                            firedOff = true;
                    }
                    else
                    {
                        bool k1 = (GetAsyncKeyState(0xDB) & 0x8000) != 0 || ScanIs(lParam, 0x1A);
                        bool k2 = (GetAsyncKeyState(0xDD) & 0x8000) != 0 || ScanIs(lParam, 0x1B);
                        bool k4 = (GetAsyncKeyState(0x0D) & 0x8000) != 0 || ScanIs(lParam, 0x1C);
                        if (!(k1 && k2 && k4)) armedOff = true;
                        if (isDown && armedOff && shift && k1 && k2 && k4)
                        {
                            armedOff = false;
                            firedOff = true;
                        }
                    }

                    if (firedOff)
                    {
                        int now = Environment.TickCount;
                        if (now - lastFireOff > 1200)
                        {
                            lastFireOff = now;
                            ThreadPool.QueueUserWorkItem(delegate
                            {
                                Log.W("off chord fired");
                                try { onOffChord(); }
                                catch { }
                            });
                            return (IntPtr)1;
                        }
                    }

                    bool firedRescue = false;
                    if (HotkeysConfig.RescueVk > 0)
                    {
                        if (isDown && (int)kb.vkCode == HotkeysConfig.RescueVk && curMods == HotkeysConfig.RescueMods)
                            firedRescue = true;
                    }
                    else
                    {
                        bool k1 = (GetAsyncKeyState(0xDB) & 0x8000) != 0 || ScanIs(lParam, 0x1A);
                        bool k2 = (GetAsyncKeyState(0xDD) & 0x8000) != 0 || ScanIs(lParam, 0x1B);
                        bool k5 = (GetAsyncKeyState(0x52) & 0x8000) != 0 || ScanIs(lParam, 0x13);
                        if (!(k1 && k2 && k5)) armedRescue = true;
                        if (isDown && armedRescue && shift && k1 && k2 && k5)
                        {
                            armedRescue = false;
                            firedRescue = true;
                        }
                    }

                    if (firedRescue)
                    {
                        int now = Environment.TickCount;
                        if (now - lastFireRescue > 1200)
                        {
                            lastFireRescue = now;
                            ThreadPool.QueueUserWorkItem(delegate
                            {
                                Log.W("rescue chord fired");
                                try { onRescueChord(); }
                                catch { }
                            });
                            return (IntPtr)1;
                        }
                    }
                }
            }
        }
        catch { }
        return CallNextHookEx(hHook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        running = false;
        try
        {
            if (threadId != 0) PostThreadMessage(threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        }
        catch { }
        try { thread.Join(3000); } catch { }
        if (hHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(hHook);
            hHook = IntPtr.Zero;
        }
        try { ready.Close(); } catch { }
    }
}

sealed class TrayApp : ApplicationContext
{
    NotifyIcon tray;
    System.Windows.Forms.Timer poll;
    ChordHook hook;
    EventWaitHandle toggleEvt;
    EventWaitHandle rescueEvt;
    EventWaitHandle offEvt;
    EventWaitHandle onEvt;
    EventWaitHandle awakeEvt;
    ToolStripMenuItem itemAwake;
    Control marshal;
    Mutex single;
    bool virtualMode;
    bool keepAwake;
    bool busy;
    bool running;

    public bool IsRunning { get { return running; } }

    public TrayApp()
    {
        Paths.Ensure();
        marshal = new Control();
        marshal.CreateControl();

        bool createdNew;
        single = new Mutex(true, "Local\\VirtualScreenToggle.Single", out createdNew);
        if (!createdNew)
        {
            running = false;
            return;
        }
        running = true;
        WriteAwake("off");
        AwakeGuard.Stop();

        ReconcileOnStart();

        if (!RefreshLayoutsQuiet())
            Log.W("layout refresh deferred (display may not be ready yet)");

        // 启动自检：虚拟屏只允许由 Shift 快捷键唤醒。任何情况下发现 VDD 处于
        // 活动状态（例如上次退出虚拟屏时恢复失败留下的独占虚拟屏）都要清掉：
        // 先确保实体屏亮起来，再把 VDD 从拓扑里摘掉。
        try { EnforceVddOff("startup"); } catch { }

        tray = new NotifyIcon();
        tray.Icon = LoadAppIcon();
        tray.Visible = true;
        UpdateTray();

        ContextMenuStrip menu = new ContextMenuStrip();
        ToolStripMenuItem itemPanel = new ToolStripMenuItem("打开控制面板");
        itemPanel.Font = new Font(menu.Font, FontStyle.Bold);
        itemPanel.Click += delegate { try { Process.Start(Application.ExecutablePath, "--gui"); } catch { } };
        ToolStripMenuItem itemToggle = new ToolStripMenuItem("切换虚拟屏（开 / 关）");
        itemToggle.Click += delegate { Post(Toggle); };
        ToolStripMenuItem itemOn = new ToolStripMenuItem("打开虚拟屏");
        itemOn.Click += delegate { Post(ForceOn); };
        ToolStripMenuItem itemOff = new ToolStripMenuItem("关闭虚拟屏");
        itemOff.Click += delegate { Post(ForceOff); };
        ToolStripMenuItem itemRescue = new ToolStripMenuItem("把跑出屏幕的窗口拉回来");
        itemRescue.Click += delegate { Post(delegate { RunRescue("manual", true); }); };
        itemAwake = new ToolStripMenuItem("保持亮屏（防止睡眠）");
        itemAwake.CheckOnClick = false;
        itemAwake.Click += delegate { Post(ToggleKeepAwake); };
        ToolStripMenuItem itemExit = new ToolStripMenuItem("退出");
        itemExit.Click += delegate { Post(ExitApp); };
        menu.Items.Add(itemPanel);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(itemToggle);
        menu.Items.Add(itemOn);
        menu.Items.Add(itemOff);
        menu.Items.Add(itemRescue);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(itemAwake);
        menu.Items.Add(itemExit);
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += delegate { Post(Toggle); };

        poll = new System.Windows.Forms.Timer();
        poll.Interval = 5000;
        poll.Tick += delegate { Post(PollTick); };
        poll.Start();

        try
        {
            hook = new ChordHook(delegate { Post(Toggle); }, delegate { Post(ForceOff); }, delegate { Post(delegate { RunRescue("hotkey", true); }); });
        }
        catch (Exception ex)
        {
            Log.W("hook install failed: " + ex.Message);
            Balloon("快捷键注册失败", ex.Message);
        }

        toggleEvt = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\VirtualScreenToggle.Toggle");
        rescueEvt = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\VirtualScreenToggle.Rescue");
        offEvt = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\VirtualScreenToggle.Off");
        onEvt = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\VirtualScreenToggle.On");
        awakeEvt = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\VirtualScreenToggle.Awake");
        Thread ipc = new Thread(IpcLoop);
        ipc.IsBackground = true;
        ipc.Start();

        SystemEvents.SessionEnding += delegate
        {
            try { if (virtualMode) RestoreAll(); }
            catch { }
            try { AwakeGuard.Stop(); WriteAwake("off"); }
            catch { }
        };
        AppDomain.CurrentDomain.UnhandledException += delegate
        {
            try { if (virtualMode) RestoreAll(); }
            catch { }
        };
    }

    void IpcLoop()
    {
        WaitHandle[] handles = new WaitHandle[] { toggleEvt, rescueEvt, offEvt, onEvt, awakeEvt };
        while (true)
        {
            int idx = WaitHandle.WaitAny(handles);
            if (idx == 0) Post(Toggle);
            else if (idx == 2) Post(ForceOff);
            else if (idx == 3) Post(ForceOn);
            else if (idx == 4) Post(ToggleKeepAwake);
            else Post(delegate { RunRescue("ipc", true); });
        }
    }

    void Post(Action a)
    {
        try
        {
            if (marshal != null && marshal.IsHandleCreated)
                marshal.BeginInvoke(a);
            else
                a();
        }
        catch { }
    }

    string ReadState()
    {
        try
        {
            if (File.Exists(Paths.StateFile))
                return File.ReadAllText(Paths.StateFile).Trim();
        }
        catch { }
        return "normal";
    }

    void WriteState(string s)
    {
        try { File.WriteAllText(Paths.StateFile, s); }
        catch { }
    }

    void WriteAwake(string s)
    {
        try { File.WriteAllText(Paths.AwakeFile, s); }
        catch { }
    }

    void ReconcileOnStart()
    {
        string s = ReadState();
        if (s == "virtual")
        {
            try { NativeDisplay.RestorePhysicalFromAny(); } catch { }
            try { NativeDisplay.RestorePrimary(Paths.PrimaryFile); } catch { }
            WriteState("normal");
            ScheduleRescue("startup");
        }
        virtualMode = false;
    }

    // 非虚拟屏模式下，VDD 绝不应该处于活动状态。发现它亮着就把实体屏救回来
    // 并摘掉 VDD；只有虚拟屏模式下（由 Shift 快捷键或面板按钮唤醒）才允许它活着。
    void EnforceVddOff(string tag)
    {
        bool p = false, v = false;
        try { NativeDisplay.ActiveScreens(out p, out v); } catch { return; }
        if (!v) return;
        if (!p)
        {
            Log.W("guard(" + tag + "): VDD is the only active screen, restoring physical");
            try { NativeDisplay.RestorePhysicalFromAny(); } catch { }
        }
        try { NativeDisplay.DisableVddOnly(); } catch { }
        try { p = false; v = false; NativeDisplay.ActiveScreens(out p, out v); } catch { }
        if (p && !v) try { NativeDisplay.RestorePrimary(Paths.PrimaryFile); } catch { }
        Log.W("guard(" + tag + ") done physical=" + p + " vdd=" + v);
    }

    void EnterVirtual()
    {
        if (!VddInstaller.IsInstalled())
        {
            Balloon("未检测到虚拟显示驱动", "请右键托盘 → 打开控制面板，点击「打开虚拟屏」按提示一键安装驱动。");
            return;
        }
        if (!Power.OnAC())
        {
            Balloon("未接电源", "虚拟屏模式只在接电时启用。");
            return;
        }

        int saved = 87;
        try { saved = NativeDisplay.SaveUserLayout(Paths.LastTopology); }
        catch (Exception ex) { Log.W("save layout failed: " + ex.Message); }
        if (saved != 0)
        {
            // 当前可能残留着只有虚拟屏的异常布局：先把实体屏救回来再重试保存。
            try
            {
                NativeDisplay.RestorePhysicalFromAny();
                Thread.Sleep(500);
                saved = NativeDisplay.SaveUserLayout(Paths.LastTopology);
            }
            catch { }
        }
        if (saved != 0)
        {
            Balloon("切换失败", "当前显示布局没有保存成功，已取消。");
            return;
        }
        try { NativeDisplay.SaveSingle(Paths.PhysicalTopology, false); } catch { }
        try { NativeDisplay.SavePrimary(Paths.PrimaryFile); } catch { }

        bool switched;
        try { switched = NativeDisplay.SwitchToVirtual(); }
        catch (Exception ex)
        {
            Balloon("切换失败", ex.Message);
            return;
        }
        if (!switched)
        {
            Balloon("切换失败", "关闭实体屏输出的配置没有通过。");
            return;
        }

        try
        {
            Thread.Sleep(600);
            if (!NativeDisplay.ApplyVddMode(1920, 1080, 60))
                NativeDisplay.SetVirtualMode(1920, 1080, 60);
            NativeDisplay.SaveSingle(Paths.VirtualTopology, true);
            // 只让虚拟屏处于活动状态，实体屏输出全部关闭。
            NativeDisplay.EnsureVirtualOnly();
        }
        catch { }

        bool pNow = false, vNow = false;
        try { NativeDisplay.ActiveScreens(out pNow, out vNow); } catch { }
        if (!vNow || pNow)
        {
            // 没有达到「只有虚拟屏」的目标：宁可退回实体屏，也不留下混合/异常状态。
            Log.W("enter virtual: unexpected screens physical=" + pNow + " vdd=" + vNow + ", rolling back");
            try { NativeDisplay.RestorePhysicalFromAny(); } catch { }
            try { NativeDisplay.DisableVddOnly(); } catch { }
            try { NativeDisplay.RestorePrimary(Paths.PrimaryFile); } catch { }
            virtualMode = false;
            WriteState("normal");
            UpdateTray();
            Balloon("切换失败", "没能只保留虚拟屏，已恢复实体屏。");
            return;
        }

        virtualMode = true;
        WriteState("virtual");
        UpdateTray();
        Balloon("已切到虚拟屏", "1920×1080，两块实体屏暂时关闭；按「关闭虚拟屏」原样恢复。");
    }

    void ExitVirtual()
    {
        bool ok = false;
        try { ok = NativeDisplay.RestorePhysicalFromAny(); } catch { }
        // 再确认一次 VDD 没有残留成扩展屏。
        try { NativeDisplay.DisableVddOnly(); } catch { }
        // 恢复原来的主屏，别让 Windows 把主屏换掉。
        try { NativeDisplay.RestorePrimary(Paths.PrimaryFile); } catch { }
        virtualMode = false;
        WriteState("normal");
        UpdateTray();
        if (ok) Balloon("虚拟屏已关闭", "两块实体屏已按原布局恢复。");
        else
        {
            Balloon("关闭失败", "显示布局恢复失败，正在后台自动重试恢复实体屏。");
            Log.W("exit virtual failed: physical restore unsuccessful, guard will retry");
        }
        if (ok) ScheduleRescue("exit");
    }

    void RestoreAll()
    {
        try { NativeDisplay.RestorePhysicalFromAny(); } catch { }
        try { NativeDisplay.DisableVddOnly(); } catch { }
        try { NativeDisplay.RestorePrimary(Paths.PrimaryFile); } catch { }
        virtualMode = false;
        WriteState("normal");
        UpdateTray();
        ScheduleRescue("restore");
    }

    // One sweep right after the display switch settles: any window left outside
    // every real monitor is pulled back onto the primary screen.
    void ScheduleRescue(string tag)
    {
        ThreadPool.QueueUserWorkItem(delegate
        {
            Thread.Sleep(1000);
            Post(delegate { RunRescue(tag, false); });
        });
    }

    void RunRescue(string tag, bool notify)
    {
        int n = 0;
        try { n = WindowRescue.Pass(tag); }
        catch (Exception ex) { Log.W("rescue error: " + ex.Message); }
        if (n > 0) Balloon("已拉回窗口", "把 " + n + " 个跑出屏幕的窗口移回了主屏。");
        else if (notify) Balloon("窗口都正常", "没有发现跑出屏幕的窗口。");
    }

    void Toggle()
    {
        if (busy) return;
        busy = true;
        try
        {
            if (!virtualMode) EnterVirtual();
            else ExitVirtual();
        }
        catch (Exception ex)
        {
            Balloon("操作失败", ex.Message);
        }
        finally { busy = false; }
    }

    // Shift + [ + ] + Enter：不做切换判断，只有一个目标——虚拟屏保持关闭。
    void ForceOff()
    {
        if (busy) return;
        busy = true;
        try
        {
            if (virtualMode)
            {
                ExitVirtual();
                return;
            }

            bool p = false, v = false;
            try { NativeDisplay.ActiveScreens(out p, out v); } catch { }
            if (!v)
            {
                Balloon("虚拟屏已经关闭", "当前没有活动的虚拟屏。");
                return;
            }

            bool ok = false;
            try
            {
                // 若 VDD 独占（实体屏全灭），先把实体屏救回来再摘掉 VDD。
                if (!p) ok = NativeDisplay.RestorePhysicalFromAny();
                if (!ok) ok = NativeDisplay.DisableVddOnly();
                if (!p && !ok) { EnforceVddOff("force-off"); ok = true; }
            }
            catch { }
            virtualMode = false;
            WriteState("normal");
            UpdateTray();
            if (ok)
            {
                Balloon("虚拟屏已关闭", "只关掉了虚拟屏，实体屏设置没有改动。");
                ScheduleRescue("force-off");
            }
            else Balloon("关闭失败", "没能关掉虚拟屏，可按 Win+P 或重启。");
        }
        catch (Exception ex) { Balloon("关闭失败", ex.Message); }
        finally { busy = false; }
    }

    // 「打开虚拟屏」：等同 Shift 快捷键唤醒，进入虚拟屏模式。
    // 不再把 VDD 以「扩展屏」形式挂在实体屏旁边——虚拟屏只允许在唤醒时出现。
    void ForceOn()
    {
        if (busy) return;
        busy = true;
        try
        {
            if (virtualMode)
            {
                Balloon("虚拟屏已经打开", "当前就是虚拟屏模式。");
                return;
            }
            EnterVirtual();
        }
        catch (Exception ex) { Balloon("打开失败", ex.Message); }
        finally { busy = false; }
    }

    void ToggleKeepAwake()
    {
        keepAwake = !keepAwake;
        try
        {
            if (keepAwake)
            {
                AwakeGuard.Start();
                WriteAwake("on");
                Log.W("keep-awake on");
                Balloon("已保持亮屏", "已阻止息屏和睡眠，再点一次取消。");
            }
            else
            {
                AwakeGuard.Stop();
                WriteAwake("off");
                Log.W("keep-awake off");
                Balloon("已取消保持亮屏", "电源计划恢复生效。");
            }
        }
        catch (Exception ex)
        {
            Balloon("保持亮屏失败", ex.Message);
        }
        if (itemAwake != null) itemAwake.Checked = keepAwake;
    }

    void PollTick()
    {
        if (virtualMode && !Power.OnAC())
        {
            RestoreAll();
            Balloon("已拔电", "自动关闭虚拟屏并恢复实体屏。");
            return;
        }
        // 非虚拟屏模式下，VDD 只要亮着就是异常（恢复失败残留、被别的软件挂起等），
        // 一律强制关掉并保证实体屏正常。虚拟屏只有 Shift 快捷键（或面板按钮）能唤醒。
        if (!virtualMode && !busy)
        {
            bool p = false, v = false;
            try { NativeDisplay.ActiveScreens(out p, out v); } catch { }
            if (v)
            {
                Log.W("guard(poll): VDD active outside virtual mode physical=" + p + ", forcing off");
                EnforceVddOff("poll");
                UpdateTray();
            }
        }
    }

    bool RefreshLayoutsQuiet()
    {
        try
        {
            if (NativeDisplay.RefreshLayouts())
            {
                Log.W("layouts refreshed");
                return true;
            }
        }
        catch { }
        return false;
    }

    void UpdateTray()
    {
        if (tray == null) return;
        tray.Text = virtualMode ? "虚拟屏 1920×1080（实体屏已关）" : "虚拟屏切换 · 实体屏正常";
        tray.Icon = LoadAppIcon();
    }

    public static Icon LoadAppIcon()
    {
        try { return new Icon(Path.Combine(Paths.Dir, "screenoff.ico"), 16, 16); }
        catch { return SystemIcons.Application; }
    }

    void Balloon(string title, string text)
    {
        if (tray == null) return;
        try { tray.ShowBalloonTip(2500, title, text, ToolTipIcon.Info); }
        catch { }
    }

    void ExitApp()
    {
        try { if (virtualMode) RestoreAll(); } catch { }
        try { AwakeGuard.Stop(); WriteAwake("off"); } catch { }
        if (poll != null) poll.Stop();
        if (hook != null) hook.Dispose();
        if (tray != null) { tray.Visible = false; tray.Dispose(); }
        ExitThread();
    }
}

// 桌面快捷方式打开的控制面板。真正的显示切换仍在常驻的 TrayApp 里做，
// 这里只负责下发命令和展示当前状态。
sealed class UiCard : Panel
{
    public int Radius = 10;
    public Color BorderColor = Color.FromArgb(226, 232, 240);

    public UiCard()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.White;
    }

    public static System.Drawing.Drawing2D.GraphicsPath Round(Rectangle r, int radius)
    {
        int d = radius * 2;
        System.Drawing.Drawing2D.GraphicsPath p = new System.Drawing.Drawing2D.GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent != null ? Parent.BackColor : Color.FromArgb(245, 247, 250));
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
        using (System.Drawing.Drawing2D.GraphicsPath path = Round(r, Radius))
        {
            using (SolidBrush b = new SolidBrush(BackColor)) e.Graphics.FillPath(b, path);
            using (Pen pen = new Pen(BorderColor)) e.Graphics.DrawPath(pen, path);
        }
    }
}

sealed class UiPill : Control
{
    public Color FillColor = Color.FromArgb(238, 242, 255);
    public Color TextColor = Color.FromArgb(79, 70, 229);

    public UiPill()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                 ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Bold);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent != null ? Parent.BackColor : Color.FromArgb(245, 247, 250));
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
        using (System.Drawing.Drawing2D.GraphicsPath path = UiCard.Round(r, Height / 2))
        {
            using (SolidBrush b = new SolidBrush(FillColor)) e.Graphics.FillPath(b, path);
        }
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, TextColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }
}

sealed class UiButton : Button
{
    public bool Primary;
    public Image Glyph;
    public int Radius = 8;
    public Color Accent = Color.FromArgb(79, 70, 229);
    public Color AccentDark = Color.FromArgb(67, 56, 202);
    public Color AccentSoft = Color.FromArgb(238, 242, 255);
    public Color Line = Color.FromArgb(203, 213, 225);
    public Color Ink = Color.FromArgb(15, 23, 42);
    public Color NormalFill = Color.White;
    public Color HoverFill = Color.FromArgb(241, 245, 249);
    bool hover, down;

    public UiButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        BackColor = Color.White;
        ForeColor = Ink;
        Font = new Font("Microsoft YaHei UI", 9F);
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent != null ? Parent.BackColor : Color.FromArgb(245, 247, 250));
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        Color fill, txt;
        if (Primary) { fill = down ? Color.FromArgb(55, 48, 163) : (hover ? AccentDark : Accent); txt = Color.White; }
        else if (down) { fill = AccentSoft; txt = Ink; }
        else if (hover) { fill = HoverFill; txt = Ink; }
        else { fill = NormalFill; txt = Ink; }

        Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
        using (System.Drawing.Drawing2D.GraphicsPath path = UiCard.Round(r, Radius))
        {
            using (SolidBrush b = new SolidBrush(fill)) e.Graphics.FillPath(b, path);
            if (!Primary)
                using (Pen pen = new Pen(Line)) e.Graphics.DrawPath(pen, path);
        }

        int gsize = Math.Min(26, Math.Max(16, Height * 17 / 50));
        int textLeft = 0, textWidth = Width;
        if (Glyph != null && Text.Length > 0)
        {
            int gx = (int)(Height * 0.26);
            e.Graphics.DrawImage(Glyph, new Rectangle(gx, (Height - gsize) / 2, gsize, gsize));
            textLeft = gx + gsize + (int)(Height * 0.13);
            textWidth = Width - textLeft - 8;
        }
        else if (Glyph != null)
        {
            e.Graphics.DrawImage(Glyph, new Rectangle((Width - gsize) / 2, (Height - gsize) / 2, gsize, gsize));
        }

        if (Text.Length > 0)
            TextRenderer.DrawText(e.Graphics, Text, Font,
                new Rectangle(textLeft, 0, textWidth, Height), txt,
                (Glyph != null ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter) |
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding |
                TextFormatFlags.EndEllipsis);
    }
}

// 桌面快捷方式打开的控制面板。真正的显示切换仍在常驻的 TrayApp 里做，
// 这里只负责下发命令和展示当前状态。
sealed class ControlForm : Form
{
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    Panel header, headerLine;
    UiCard c1, c2, c3;
    UiPill tag, pill;
    Label lblTitle, lblSub, lblPowerHdr, lblHotkeyHdr, lblHk1Desc, lblHk2Desc, lblHk3Desc, lblHint;
    Label lblKey1, lblKey2, lblKey3;
    Label lblState, lblScreens, lblPower;
    UiButton bOn, bOff, bRescue, btnAwake, btnTheme, btnLang, btnSetHk1, btnResetHk1, btnSetHk2, btnResetHk2, btnSetHk3, btnResetHk3;
    System.Windows.Forms.Timer refresh;
    bool awakeOn;
    Image sunWhite, sunInk;
    double _uiScale = 1.0;

    bool isDark;
    bool isEn;
    string themePref = "auto";

    Color PageBg, CardBg, SubtleBg, Ink, Muted, Faint, Line, LineStrong, HoverBg, Accent, AccentDark, AccentSoft;

    string T(string zh, string en) { return isEn ? en : zh; }
    int S(int px) { return (int)Math.Round(px * _uiScale); }

    static bool DetectSystemDark()
    {
        try
        {
            using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
            {
                if (rk != null)
                {
                    object v = rk.GetValue("AppsUseLightTheme");
                    if (v != null && Convert.ToInt32(v) == 0) return true;
                }
            }
        }
        catch { }
        return false;
    }

    void LoadPrefs()
    {
        string theme = "auto", lang = "zh";
        try
        {
            string p = Path.Combine(Paths.Dir, "ui_prefs.txt");
            if (File.Exists(p))
            {
                foreach (string line in File.ReadAllLines(p))
                {
                    if (line.StartsWith("theme=")) theme = line.Substring(6).Trim();
                    else if (line.StartsWith("lang=")) lang = line.Substring(5).Trim();
                }
            }
        }
        catch { }
        themePref = (theme == "dark" || theme == "light" || theme == "auto") ? theme : "auto";
        isDark = (themePref == "dark") ? true : (themePref == "light" ? false : DetectSystemDark());
        isEn = (lang == "en");
    }

    void SavePrefs()
    {
        try
        {
            string p = Path.Combine(Paths.Dir, "ui_prefs.txt");
            File.WriteAllText(p, "theme=" + themePref + "\r\nlang=" + (isEn ? "en" : "zh") + "\r\n");
        }
        catch { }
    }

    void SetPalette()
    {
        if (isDark)
        {
            PageBg = Color.FromArgb(15, 23, 42);
            CardBg = Color.FromArgb(30, 41, 59);
            SubtleBg = Color.FromArgb(24, 34, 52);
            Ink = Color.FromArgb(248, 250, 252);
            Muted = Color.FromArgb(203, 213, 225);
            Faint = Color.FromArgb(148, 163, 184);
            Line = Color.FromArgb(51, 65, 85);
            LineStrong = Color.FromArgb(71, 85, 105);
            HoverBg = Color.FromArgb(51, 65, 85);
            Accent = Color.FromArgb(99, 102, 241);
            AccentDark = Color.FromArgb(79, 70, 229);
            AccentSoft = Color.FromArgb(49, 46, 129);
        }
        else
        {
            PageBg = Color.FromArgb(245, 247, 250);
            CardBg = Color.White;
            SubtleBg = Color.FromArgb(248, 250, 252);
            Ink = Color.FromArgb(15, 23, 42);
            Muted = Color.FromArgb(71, 85, 105);
            Faint = Color.FromArgb(148, 163, 184);
            Line = Color.FromArgb(226, 232, 240);
            LineStrong = Color.FromArgb(203, 213, 225);
            HoverBg = Color.FromArgb(241, 245, 249);
            Accent = Color.FromArgb(79, 70, 229);
            AccentDark = Color.FromArgb(67, 56, 202);
            AccentSoft = Color.FromArgb(238, 242, 255);
        }
    }

    void ApplyWindowFrame()
    {
        try
        {
            int pref = 2;
            DwmSetWindowAttribute(Handle, 33, ref pref, sizeof(int));
            int d = isDark ? 1 : 0;
            DwmSetWindowAttribute(Handle, 20, ref d, sizeof(int));
        }
        catch { }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ApplyWindowFrame();
    }

    public ControlForm()
    {
        try
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
            {
                _uiScale = Math.Max(1.0, g.DpiX / 96.0);
            }
        }
        catch { _uiScale = 1.0; }

        LoadPrefs();
        SetPalette();

        Text = T("虚拟屏控 · VirtuScreen", "VirtuScreen");
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(S(510), S(706));
        MinimumSize = new Size(S(480), S(656));
        BackColor = PageBg;
        Font = new Font("Microsoft YaHei UI", 9F);
        try { Icon = new Icon(Path.Combine(Paths.Dir, "screenoff.ico")); } catch { }

        header = new Panel();
        header.SetBounds(0, 0, S(510), S(82));
        header.BackColor = CardBg;
        header.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        Controls.Add(header);

        headerLine = new Panel();
        headerLine.SetBounds(0, S(81), S(510), 1);
        headerLine.BackColor = Line;
        headerLine.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        header.Controls.Add(headerLine);

        PictureBox pic = new PictureBox();
        pic.SetBounds(S(18), S(20), S(40), S(40));
        pic.SizeMode = PictureBoxSizeMode.Zoom;
        pic.BackColor = Color.Transparent;
        try { pic.Image = Image.FromFile(Path.Combine(Paths.Dir, "icons", "app-128.png")); } catch { }
        header.Controls.Add(pic);

        lblTitle = MkLabel("", S(68), S(16), S(200), S(30), 12.5F, FontStyle.Bold, Ink);
        lblTitle.AutoSize = true;
        header.Controls.Add(lblTitle);

        tag = new UiPill();
        tag.Text = "1920×1080";
        tag.SetBounds(S(68), S(48), S(82), S(22));
        header.Controls.Add(tag);

        lblSub = MkLabel("", S(156), S(49), S(180), S(20), 8.25F, FontStyle.Regular, Muted);
        header.Controls.Add(lblSub);

        pill = new UiPill();
        pill.SetBounds(S(264), S(16), S(96), S(26));
        pill.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        header.Controls.Add(pill);

        btnTheme = new UiButton();
        btnTheme.Radius = S(7);
        btnTheme.Font = new Font("Microsoft YaHei UI", 8F);
        btnTheme.SetBounds(S(366), S(16), S(74), S(26));
        btnTheme.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        btnTheme.Click += delegate {
            string[] order = { "auto", "light", "dark" };
            int idx = Array.IndexOf(order, themePref);
            if (idx < 0) idx = 0;
            themePref = order[(idx + 1) % order.Length];
            isDark = (themePref == "dark") ? true : (themePref == "light" ? false : DetectSystemDark());
            SetPalette(); SavePrefs(); ApplyThemeAndLang();
        };
        header.Controls.Add(btnTheme);

        btnLang = new UiButton();
        btnLang.Radius = S(7);
        btnLang.Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Bold);
        btnLang.SetBounds(S(446), S(16), S(48), S(26));
        btnLang.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        btnLang.Click += delegate { isEn = !isEn; SavePrefs(); ApplyThemeAndLang(); };
        header.Controls.Add(btnLang);

        c1 = new UiCard();
        c1.Radius = S(10);
        c1.SetBounds(S(20), S(98), S(470), S(116));
        c1.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        Controls.Add(c1);

        lblState = MkLabel("", S(18), S(14), S(434), S(30), 11F, FontStyle.Bold, Ink);
        lblState.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        c1.Controls.Add(lblState);

        lblScreens = MkLabel("", S(18), S(50), S(434), S(54), 8.5F, FontStyle.Regular, Muted);
        lblScreens.AutoEllipsis = false;
        lblScreens.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        c1.Controls.Add(lblScreens);

        c2 = new UiCard();
        c2.Radius = S(10);
        c2.SetBounds(S(20), S(226), S(470), S(138));
        c2.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        Controls.Add(c2);
        lblPowerHdr = MkLabel("", S(18), S(12), S(200), S(22), 8.5F, FontStyle.Bold, Faint);
        c2.Controls.Add(lblPowerHdr);

        lblPower = MkLabel("", S(18), S(38), S(434), S(90), 8.5F, FontStyle.Regular, Muted);
        lblPower.AutoEllipsis = false;
        lblPower.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        c2.Controls.Add(lblPower);

        bOn = MkButton("", true, "monitor");
        bOn.Radius = S(8);
        bOn.SetBounds(S(20), S(378), S(228), S(46));
        bOn.Click += delegate { OnOpenVirtualScreen(); };
        Controls.Add(bOn);

        bOff = MkButton("", false, "monitor-off");
        bOff.Radius = S(8);
        bOff.SetBounds(S(262), S(378), S(228), S(46));
        bOff.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        bOff.Click += delegate { Send("Local\\VirtualScreenToggle.Off"); };
        Controls.Add(bOff);

        bRescue = MkButton("", false, "rescue");
        bRescue.Radius = S(8);
        bRescue.SetBounds(S(20), S(434), S(228), S(44));
        bRescue.Click += delegate { Send("Local\\VirtualScreenToggle.Rescue"); };
        Controls.Add(bRescue);

        try { sunWhite = Image.FromFile(Path.Combine(Paths.Dir, "icons", "sun-white-20.png")); } catch { }
        try { sunInk = Image.FromFile(Path.Combine(Paths.Dir, "icons", "sun-ink-20.png")); } catch { }

        btnAwake = MkButton("", false, "sun");
        btnAwake.Radius = S(8);
        btnAwake.SetBounds(S(262), S(434), S(228), S(44));
        btnAwake.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        btnAwake.Click += delegate { Send("Local\\VirtualScreenToggle.Awake"); };
        Controls.Add(btnAwake);

        HotkeysConfig.Load(true);
        c3 = new UiCard();
        c3.Radius = S(10);
        c3.SetBounds(S(20), S(492), S(470), S(196));
        c3.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        Controls.Add(c3);
        lblHotkeyHdr = MkLabel("", S(18), S(12), S(240), S(22), 8.5F, FontStyle.Bold, Faint);
        c3.Controls.Add(lblHotkeyHdr);

        lblKey1 = MkKeycap("", S(18), S(40), S(162), S(26));
        c3.Controls.Add(lblKey1);
        lblHk1Desc = MkLabel("", S(188), S(43), S(130), S(22), 8.75F, FontStyle.Regular, Muted);
        c3.Controls.Add(lblHk1Desc);
        btnSetHk1 = MkMiniButton("", S(326), S(40), S(62), S(26));
        btnSetHk1.Click += delegate { EditHotkey(0); };
        c3.Controls.Add(btnSetHk1);
        btnResetHk1 = MkMiniButton("", S(394), S(40), S(58), S(26));
        btnResetHk1.Click += delegate { ResetHotkey(0); };
        c3.Controls.Add(btnResetHk1);

        lblKey2 = MkKeycap("", S(18), S(76), S(162), S(26));
        c3.Controls.Add(lblKey2);
        lblHk2Desc = MkLabel("", S(188), S(79), S(130), S(22), 8.75F, FontStyle.Regular, Muted);
        c3.Controls.Add(lblHk2Desc);
        btnSetHk2 = MkMiniButton("", S(326), S(76), S(62), S(26));
        btnSetHk2.Click += delegate { EditHotkey(1); };
        c3.Controls.Add(btnSetHk2);
        btnResetHk2 = MkMiniButton("", S(394), S(76), S(58), S(26));
        btnResetHk2.Click += delegate { ResetHotkey(1); };
        c3.Controls.Add(btnResetHk2);

        lblKey3 = MkKeycap("", S(18), S(112), S(162), S(26));
        c3.Controls.Add(lblKey3);
        lblHk3Desc = MkLabel("", S(188), S(115), S(130), S(22), 8.75F, FontStyle.Regular, Muted);
        c3.Controls.Add(lblHk3Desc);
        btnSetHk3 = MkMiniButton("", S(326), S(112), S(62), S(26));
        btnSetHk3.Click += delegate { EditHotkey(2); };
        c3.Controls.Add(btnSetHk3);
        btnResetHk3 = MkMiniButton("", S(394), S(112), S(58), S(26));
        btnResetHk3.Click += delegate { ResetHotkey(2); };
        c3.Controls.Add(btnResetHk3);

        lblHint = MkLabel("", S(18), S(152), S(434), S(32), 8.25F, FontStyle.Regular, Faint);
        lblHint.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        c3.Controls.Add(lblHint);

        EnsureTrayRunning();

        refresh = new System.Windows.Forms.Timer();
        refresh.Interval = 1000;
        refresh.Tick += delegate { RefreshStatus(); };
        refresh.Start();
        ApplyThemeAndLang();
    }

    void ApplyThemeAndLang()
    {
        Text = T("虚拟屏控 · VirtuScreen", "VirtuScreen");
        BackColor = PageBg;
        header.BackColor = CardBg;
        headerLine.BackColor = Line;
        lblTitle.Text = T("虚拟屏控 · VirtuScreen", "VirtuScreen");
        lblTitle.ForeColor = Ink;
        tag.FillColor = AccentSoft;
        tag.TextColor = isDark ? Color.White : Accent;
        tag.Invalidate();
        lblSub.Text = T("实体屏原样恢复 · 托盘常驻", "Restore physical · Tray resident");
        lblSub.ForeColor = Muted;

        if (themePref == "dark") btnTheme.Text = T("🌙 深色", "🌙 Dark");
        else if (themePref == "light") btnTheme.Text = T("☀ 浅色", "☀ Light");
        else btnTheme.Text = T("🌓 自动", "🌓 Auto");
        btnLang.Text = isEn ? "中文" : "EN";

        foreach (UiCard c in new[] { c1, c2 })
        {
            c.BackColor = CardBg;
            c.BorderColor = Line;
            c.Invalidate();
        }
        c3.BackColor = SubtleBg;
        c3.BorderColor = Line;
        c3.Invalidate();

        lblScreens.ForeColor = Muted;
        lblPowerHdr.Text = T("电源与亮屏", "Power & Awake"); lblPowerHdr.ForeColor = Faint;
        lblPower.ForeColor = Muted;
        lblHotkeyHdr.Text = T("全局快捷键（点击设置可自定义）", "Global Hotkeys (Customizable)"); lblHotkeyHdr.ForeColor = Faint;
        lblHk1Desc.Text = T("切换虚拟屏", "Toggle Screen"); lblHk1Desc.ForeColor = Muted;
        lblHk2Desc.Text = T("关闭虚拟屏", "Turn Off"); lblHk2Desc.ForeColor = Muted;
        lblHk3Desc.Text = T("拉回窗口", "Rescue Windows"); lblHk3Desc.ForeColor = Muted;
        lblKey1.Text = HotkeysConfig.Format(HotkeysConfig.ToggleMods, HotkeysConfig.ToggleVk, "Shift + [ + ] + 、");
        lblKey2.Text = HotkeysConfig.Format(HotkeysConfig.OffMods, HotkeysConfig.OffVk, "Shift + [ + ] + Enter");
        lblKey3.Text = HotkeysConfig.Format(HotkeysConfig.RescueMods, HotkeysConfig.RescueVk, "Shift + [ + ] + R");
        btnSetHk1.Text = T("设置…", "Set…");
        btnResetHk1.Text = T("默认", "Reset");
        btnSetHk2.Text = T("设置…", "Set…");
        btnResetHk2.Text = T("默认", "Reset");
        btnSetHk3.Text = T("设置…", "Set…");
        btnResetHk3.Text = T("默认", "Reset");
        lblHint.Text = T("保持亮屏由托盘程序维持；关闭本窗口不会取消。", "Keep Awake is maintained by the tray daemon; closing this window will not cancel it.");
        lblHint.ForeColor = Faint;

        foreach (Label k in new[] { lblKey1, lblKey2, lblKey3 })
        {
            k.ForeColor = isDark ? Color.White : Accent;
            k.BackColor = AccentSoft;
        }

        bOn.Text = T("打开虚拟屏", "Virtual Screen On");
        bOff.Text = T("关闭虚拟屏", "Virtual Screen Off");
        bRescue.Text = T("拉回窗口", "Rescue Windows");
        btnAwake.Text = awakeOn ? T("取消保持亮屏", "Disable Awake") : T("保持亮屏", "Keep Awake");

        foreach (UiButton b in new[] { bOn, bOff, bRescue, btnAwake, btnTheme, btnLang, btnSetHk1, btnResetHk1, btnSetHk2, btnResetHk2, btnSetHk3, btnResetHk3 })
        {
            b.Accent = Accent;
            b.AccentDark = AccentDark;
            b.AccentSoft = AccentSoft;
            b.Line = LineStrong;
            b.Ink = Ink;
            b.NormalFill = CardBg;
            b.HoverFill = HoverBg;
            b.Invalidate();
        }

        if (IsHandleCreated) ApplyWindowFrame();
        RefreshStatus();
    }

    UiButton MkMiniButton(string text, int x, int y, int w, int h)
    {
        UiButton b = new UiButton();
        b.Text = text;
        b.Radius = S(6);
        b.Font = new Font("Microsoft YaHei UI", 8F);
        b.SetBounds(x, y, w, h);
        b.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        return b;
    }

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vKey);

    void EditHotkey(int which)
    {
        int curMods = which == 0 ? HotkeysConfig.ToggleMods : which == 1 ? HotkeysConfig.OffMods : HotkeysConfig.RescueMods;
        int curVk = which == 0 ? HotkeysConfig.ToggleVk : which == 1 ? HotkeysConfig.OffVk : HotkeysConfig.RescueVk;
        string defTxt = which == 0 ? "Shift + [ + ] + 、" : which == 1 ? "Shift + [ + ] + Enter" : "Shift + [ + ] + R";

        using (Form dlg = new Form())
        {
            dlg.Text = T("设置快捷键", "Set Hotkey");
            dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
            dlg.MaximizeBox = false;
            dlg.MinimizeBox = false;
            dlg.ShowInTaskbar = false;
            dlg.StartPosition = FormStartPosition.CenterParent;
            dlg.ClientSize = new Size(S(380), S(190));
            dlg.BackColor = CardBg;
            dlg.KeyPreview = true;

            Label ttl = MkLabel(T("请按下新的组合键", "Press desired key combination"), S(20), S(18), S(340), S(26), 11F, FontStyle.Bold, Ink);
            Label sub = MkLabel(T("需包含 Ctrl / Alt / Shift / Win 之一，或 F1–F12", "Include Ctrl / Alt / Shift / Win, or F1–F12"), S(20), S(46), S(340), S(22), 8.5F, FontStyle.Regular, Muted);
            Label badge = MkKeycap(HotkeysConfig.Format(curMods, curVk, defTxt), S(20), S(78), S(340), S(38));
            badge.Font = new Font("Microsoft YaHei UI", 10.5F, FontStyle.Bold);
            Label warn = MkLabel(T("按 Esc 取消", "Press Esc to cancel"), S(20), S(124), S(340), S(22), 8.25F, FontStyle.Regular, Faint);

            UiButton btnCancel = MkMiniButton(T("取消", "Cancel"), S(276), S(148), S(84), S(30));
            btnCancel.Accent = Accent; btnCancel.AccentDark = AccentDark; btnCancel.AccentSoft = AccentSoft;
            btnCancel.Line = LineStrong; btnCancel.Ink = Ink; btnCancel.NormalFill = CardBg; btnCancel.HoverFill = HoverBg;
            btnCancel.Click += delegate { dlg.DialogResult = DialogResult.Cancel; dlg.Close(); };

            dlg.Controls.AddRange(new Control[] { ttl, sub, badge, warn, btnCancel });
            dlg.Load += delegate
            {
                try
                {
                    int pref = 2; DwmSetWindowAttribute(dlg.Handle, 33, ref pref, sizeof(int));
                    int d = isDark ? 1 : 0; DwmSetWindowAttribute(dlg.Handle, 20, ref d, sizeof(int));
                }
                catch { }
            };
            dlg.KeyDown += delegate(object s, KeyEventArgs e)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                if (e.KeyCode == Keys.Escape && !e.Control && !e.Alt && !e.Shift) { dlg.Close(); return; }
                if (e.KeyCode == Keys.ControlKey || e.KeyCode == Keys.ShiftKey || e.KeyCode == Keys.Menu ||
                    e.KeyCode == Keys.LWin || e.KeyCode == Keys.RWin ||
                    e.KeyCode == Keys.LControlKey || e.KeyCode == Keys.RControlKey ||
                    e.KeyCode == Keys.LShiftKey || e.KeyCode == Keys.RShiftKey ||
                    e.KeyCode == Keys.LMenu || e.KeyCode == Keys.RMenu) return;

                int mods = 0;
                if (e.Alt) mods |= 1;
                if (e.Control) mods |= 2;
                if (e.Shift) mods |= 4;
                if ((GetAsyncKeyState(0x5B) & 0x8000) != 0 || (GetAsyncKeyState(0x5C) & 0x8000) != 0) mods |= 8;
                int vk = (int)e.KeyCode;
                bool isFn = vk >= 0x70 && vk <= 0x7B;
                if (mods == 0 && !isFn)
                {
                    warn.Text = T("请至少按住 Ctrl / Alt / Shift / Win 之一（或 F1–F12）", "Hold Ctrl / Alt / Shift / Win (or use F1–F12)");
                    warn.ForeColor = Color.FromArgb(239, 68, 68);
                    return;
                }
                if (which == 0) { HotkeysConfig.ToggleMods = mods; HotkeysConfig.ToggleVk = vk; }
                else if (which == 1) { HotkeysConfig.OffMods = mods; HotkeysConfig.OffVk = vk; }
                else { HotkeysConfig.RescueMods = mods; HotkeysConfig.RescueVk = vk; }
                HotkeysConfig.Save();
                dlg.DialogResult = DialogResult.OK;
                dlg.Close();
            };

            if (dlg.ShowDialog(this) == DialogResult.OK)
                ApplyThemeAndLang();
        }
    }

    void ResetHotkey(int which)
    {
        if (which == 0) { HotkeysConfig.ToggleMods = 0; HotkeysConfig.ToggleVk = 0; }
        else if (which == 1) { HotkeysConfig.OffMods = 0; HotkeysConfig.OffVk = 0; }
        else { HotkeysConfig.RescueMods = 0; HotkeysConfig.RescueVk = 0; }
        HotkeysConfig.Save();
        ApplyThemeAndLang();
    }

    Label MkKeycap(string text, int x, int y, int w, int h)
    {
        Label l = new Label();
        l.Text = text;
        l.SetBounds(x, y, w, h);
        l.Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Bold);
        l.ForeColor = isDark ? Color.White : Accent;
        l.BackColor = AccentSoft;
        l.TextAlign = ContentAlignment.MiddleCenter;
        return l;
    }

    static Label MkLabel(string text, int x, int y, int w, int h, float size, FontStyle style, Color color)
    {
        Label l = new Label();
        l.Text = text;
        l.SetBounds(x, y, w, h);
        l.Font = new Font("Microsoft YaHei UI", size, style);
        l.ForeColor = color;
        l.BackColor = Color.Transparent;
        l.AutoEllipsis = true;
        return l;
    }

    UiButton MkButton(string text, bool primary, string glyph)
    {
        UiButton b = new UiButton();
        b.Text = text;
        b.Primary = primary;
        b.Font = new Font("Microsoft YaHei UI", 9F);
        try
        {
            b.Glyph = Image.FromFile(Path.Combine(Paths.Dir, "icons",
                string.Format("{0}-{1}-20.png", glyph, primary ? "white" : "ink")));
        }
        catch { }
        return b;
    }

    static bool Signal(string name)
    {
        try
        {
            using (EventWaitHandle e = EventWaitHandle.OpenExisting(name))
            {
                e.Set();
                return true;
            }
        }
        catch { return false; }
    }

    void EnsureTrayRunning()
    {
        try
        {
            using (EventWaitHandle e = EventWaitHandle.OpenExisting("Local\\VirtualScreenToggle.Toggle")) { }
            return;
        }
        catch { }
        try
        {
            Process.Start(Application.ExecutablePath);
            Thread.Sleep(900);
        }
        catch { }
    }

    void OnOpenVirtualScreen()
    {
        if (!VddInstaller.IsInstalled())
        {
            string msg = T("未检测到虚拟显示驱动（VDD）。\r\n\r\n是否现在安装内置的虚拟显示驱动？需要管理员权限（会弹出 UAC 确认），大约 10 秒。",
                           "Virtual display driver (VDD) was not found.\r\n\r\nInstall the bundled driver now? Requires administrator rights (UAC prompt), takes about 10 seconds.");
            if (MessageBox.Show(msg, T("安装虚拟显示驱动", "Install Virtual Display Driver"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            bool ok = false;
            string result = "";
            Cursor = Cursors.WaitCursor;
            try { ok = VddInstaller.Install(out result); }
            finally { Cursor = Cursors.Default; }
            VddInstaller.Invalidate();
            MessageBox.Show(result, T("虚拟显示驱动", "Virtual Display Driver"),
                MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            RefreshStatus();
            if (!ok) return;
        }
        Send("Local\\VirtualScreenToggle.On");
    }

    void Send(string name)
    {
        EnsureTrayRunning();
        if (!Signal(name))
        {
            MessageBox.Show("虚拟屏切换的常驻程序没有在运行，请重新登录后再试。",
                "虚拟屏切换", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        refresh.Interval = 400;
        ThreadPool.QueueUserWorkItem(delegate
        {
            Thread.Sleep(3500);
            try { BeginInvoke(new Action(delegate { refresh.Interval = 1000; })); }
            catch { }
        });
    }

    string FormatSeconds(uint s)
    {
        if (s == 0) return T("从不", "Never");
        if (s < 60) return s + T(" 秒", "s");
        if (s % 60 == 0) return (s / 60) + T(" 分钟", " min");
        return (s / 60.0).ToString("0.#") + T(" 分钟", " min");
    }

    void SetPill(string text, Color fill, Color fore)
    {
        pill.Text = text;
        pill.FillColor = fill;
        pill.TextColor = fore;
        pill.Invalidate();
    }

    void RefreshStatus()
    {
        bool physical = false, virtualScreen = false;
        try { NativeDisplay.ActiveScreens(out physical, out virtualScreen); } catch { }
        string state = "normal";
        try
        {
            if (File.Exists(Paths.StateFile))
                state = File.ReadAllText(Paths.StateFile).Trim();
        }
        catch { }

        bool vddOk = VddInstaller.IsInstalled();
        bool vddMissing = !vddOk && state != "virtual" && !virtualScreen;
        if (vddMissing)
        {
            lblState.Text = T("未检测到虚拟显示驱动（VDD）", "Virtual display driver (VDD) not installed");
            lblState.ForeColor = isDark ? Color.FromArgb(253, 224, 71) : Color.FromArgb(180, 83, 9);
            SetPill(T("●  未安装", "●  Missing"), isDark ? Color.FromArgb(120, 53, 15) : Color.FromArgb(254, 243, 199), isDark ? Color.FromArgb(253, 224, 71) : Color.FromArgb(180, 83, 9));
        }
        else if (state == "virtual")
        {
            lblState.Text = T("虚拟屏模式 · 1920×1080", "Virtual Screen · 1920×1080");
            lblState.ForeColor = isDark ? Color.FromArgb(165, 180, 252) : Accent;
            SetPill(T("●  虚拟屏", "●  Virtual"), AccentSoft, isDark ? Color.White : Accent);
        }
        else if (physical && virtualScreen)
        {
            lblState.Text = T("扩展显示 · 虚拟屏亮着", "Extended · Virtual Screen On");
            lblState.ForeColor = isDark ? Color.FromArgb(253, 224, 71) : Color.FromArgb(180, 83, 9);
            SetPill(T("●  扩展", "●  Extend"), isDark ? Color.FromArgb(120, 53, 15) : Color.FromArgb(254, 243, 199), isDark ? Color.FromArgb(253, 224, 71) : Color.FromArgb(180, 83, 9));
        }
        else if (physical)
        {
            lblState.Text = T("实体屏 · 虚拟屏已关闭", "Physical · Virtual Screen Off");
            lblState.ForeColor = isDark ? Color.FromArgb(134, 239, 172) : Color.FromArgb(21, 128, 61);
            SetPill(T("●  实体屏", "●  Physical"), isDark ? Color.FromArgb(20, 83, 45) : Color.FromArgb(220, 252, 231), isDark ? Color.FromArgb(134, 239, 172) : Color.FromArgb(21, 128, 61));
        }
        else
        {
            lblState.Text = T("未检测到活动屏幕", "No active display detected");
            lblState.ForeColor = Muted;
            SetPill(T("●  未知", "●  Unknown"), isDark ? HoverBg : Color.FromArgb(241, 245, 249), Muted);
        }

        StringBuilder sb = new StringBuilder();
        if (vddMissing)
        {
            sb.Append(T("点击「打开虚拟屏」可一键安装内置驱动（需要管理员权限）",
                        "Click 'Virtual Screen On' to install the bundled driver (admin required)"));
        }
        else
        {
            sb.Append(T("活动屏幕：", "Active: "));
            Screen[] screens = Screen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
            {
                if (i > 0) sb.Append("　");
                sb.Append(screens[i].DeviceName.Replace("\\\\.\\", ""));
                sb.Append("  ").Append(screens[i].Bounds.Width).Append("×").Append(screens[i].Bounds.Height);
                if (screens[i].Primary) sb.Append(T("（主屏）", " (Primary)"));
            }
        }
        lblScreens.Text = sb.ToString();

        StringBuilder pw = new StringBuilder();
        uint acVideo, dcVideo, acSleep, dcSleep;
        if (Power.TryReadIdle(out acVideo, out dcVideo, out acSleep, out dcSleep))
        {
            pw.Append(T("息屏　插电 ", "Display  AC ")).Append(FormatSeconds(acVideo))
              .Append(T("  ·  电池 ", "  ·  DC ")).Append(FormatSeconds(dcVideo));
            pw.Append("\r\n").Append(T("睡眠　插电 ", "Sleep    AC ")).Append(FormatSeconds(acSleep))
              .Append(T("  ·  电池 ", "  ·  DC ")).Append(FormatSeconds(dcSleep));
            pw.Append("\r\n").Append(T("供电：", "Power: ")).Append(Power.OnAC() ? T("插电", "AC") : T("电池", "Battery"));
        }
        else
        {
            pw.Append(T("读取失败", "Read failed"));
        }

        string awake = "off";
        try
        {
            if (File.Exists(Paths.AwakeFile))
                awake = File.ReadAllText(Paths.AwakeFile).Trim();
        }
        catch { }
        bool on = awake == "on";
        pw.Append("\r\n").Append(T("保持亮屏：", "Keep Awake: ")).Append(on ? T("开（阻止息屏 / 睡眠）", "On (prevent sleep)") : T("关", "Off"));
        lblPower.Text = pw.ToString();

        if (on != awakeOn)
        {
            awakeOn = on;
            btnAwake.Text = on ? T("取消保持亮屏", "Disable Awake") : T("保持亮屏", "Keep Awake");
            btnAwake.Primary = on;
            btnAwake.Glyph = on ? sunWhite : sunInk;
            btnAwake.Invalidate();
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        if (refresh != null) refresh.Stop();
        base.OnFormClosed(e);
    }
}

static class Program
{
    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();

    [STAThread]
    static int Main(string[] args)
    {
        try { SetProcessDPIAware(); } catch { }
        Paths.Ensure();
        Assets.EnsureExtracted();
        string mode = args.Length > 0 ? args[0] : "";

        if (mode == "--gui")
        {
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
                {
                    Log.W("gui thread error: " + e.Exception);
                };
                Application.Run(new ControlForm());
                return 0;
            }
            catch (Exception ex)
            {
                Log.W("gui error: " + ex);
                return 1;
            }
        }

        if (mode == "--toggle")
        {
            try
            {
                using (EventWaitHandle e = EventWaitHandle.OpenExisting("Local\\VirtualScreenToggle.Toggle"))
                {
                    e.Set();
                    return 0;
                }
            }
            catch
            {
                MessageBox.Show("虚拟屏切换程序还没有运行。请重新登录，或双击程序目录里的 VirtualScreenToggle.exe。",
                    "虚拟屏切换", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 2;
            }
        }

        if (mode == "--off")
        {
            try
            {
                using (EventWaitHandle e = EventWaitHandle.OpenExisting("Local\\VirtualScreenToggle.Off"))
                {
                    e.Set();
                    Thread.Sleep(1500);
                    return 0;
                }
            }
            catch
            {
                try
                {
                    bool ok = NativeDisplay.DisableVddOnly();
                    File.WriteAllText(Paths.StateFile, "normal");
                    return ok ? 0 : 1;
                }
                catch { return 1; }
            }
        }

        if (mode == "--on")
        {
            try
            {
                using (EventWaitHandle e = EventWaitHandle.OpenExisting("Local\\VirtualScreenToggle.On"))
                {
                    e.Set();
                    Thread.Sleep(1500);
                    return 0;
                }
            }
            catch
            {
                try
                {
                    if (!NativeDisplay.EnableVirtualExtended(1920, 1080, 60)) return 4;
                    return 0;
                }
                catch { return 5; }
            }
        }

        if (mode == "--awake")
        {
            try
            {
                using (EventWaitHandle e = EventWaitHandle.OpenExisting("Local\\VirtualScreenToggle.Awake"))
                {
                    e.Set();
                    return 0;
                }
            }
            catch { return 2; }
        }

        if (mode == "--rescue")
        {
            try
            {
                using (EventWaitHandle e = EventWaitHandle.OpenExisting("Local\\VirtualScreenToggle.Rescue"))
                {
                    e.Set();
                    return 0;
                }
            }
            catch { }
            int n = WindowRescue.Pass("cli");
            Log.W("cli rescue rescued=" + n);
            return 0;
        }

        if (mode == "--extend")
        {
            bool ok = NativeDisplay.EnableVirtualExtended(1920, 1080, 60);
            return ok ? 0 : 1;
        }

        if (mode == "--validate" && args.Length > 1)
        {
            NativeDisplay.ValidateGood(args[1]);
            return 0;
        }

        if (mode == "--save-good")
        {
            bool ok = NativeDisplay.RefreshGood(Paths.GoodTopology);
            Log.W("save-good " + (ok ? "saved" : "skipped (no active VDD+physical pair)"));
            return ok ? 0 : 1;
        }

        if (mode == "--dump-all")
        {
            NativeDisplay.DumpAll();
            return 0;
        }

        if (mode == "--dump-current")
        {
            NativeDisplay.DumpCurrent();
            return 0;
        }

        if (mode == "--save-pair")
        {
            bool p = NativeDisplay.SaveSingle(Paths.PhysicalTopology, false);
            bool v = NativeDisplay.SaveSingle(Paths.VirtualTopology, true);
            Log.W("save-pair physical=" + p + " virtual=" + v);
            return (p && v) ? 0 : 1;
        }

        if (mode == "--apply-physical")
        {
            bool ok = NativeDisplay.ApplySingleFromFile(Paths.PhysicalTopology, false);
            Log.W("apply-physical " + ok);
            return ok ? 0 : 1;
        }

        if (mode == "--apply-virtual")
        {
            bool ok = NativeDisplay.ApplySingleFromFile(Paths.VirtualTopology, true);
            Log.W("apply-virtual " + ok);
            return ok ? 0 : 1;
        }

        if (mode == "--switch-virtual")
        {
            bool ok = NativeDisplay.SwitchToVirtual();
            Log.W("cli switch-virtual " + ok);
            return ok ? 0 : 1;
        }

        if (mode == "--switch-physical")
        {
            bool ok = NativeDisplay.RestorePhysical();
            Log.W("cli switch-physical " + ok);
            return ok ? 0 : 1;
        }

        if (mode == "--refresh-layouts")
        {
            bool ok = NativeDisplay.RefreshLayouts();
            Log.W("cli refresh-layouts " + ok);
            return ok ? 0 : 1;
        }

        if (mode == "--test-template")
        {
            bool ok = NativeDisplay.ForceTemplateVirtual();
            Log.W("cli test-template " + ok);
            return ok ? 0 : 1;
        }

        if (mode == "--exclusive-physical")
        {
            bool ok = NativeDisplay.ApplyExclusive(false);
            Log.W("cli exclusive-physical " + ok);
            return ok ? 0 : 1;
        }

        if (mode == "--exclusive-virtual")
        {
            bool ok = NativeDisplay.ApplyExclusive(true);
            Log.W("cli exclusive-virtual " + ok);
            return ok ? 0 : 1;
        }

        if (mode == "--virtual")
        {
            try
            {
                if (!Power.OnAC()) return 3;
                if (NativeDisplay.SaveUserLayout(Paths.LastTopology) != 0) return 6;
                NativeDisplay.SavePrimary(Paths.PrimaryFile);
                if (!NativeDisplay.SwitchToVirtual()) return 4;
                NativeDisplay.EnsureVirtualOnly();
                File.WriteAllText(Paths.StateFile, "virtual");
                return 0;
            }
            catch (Exception ex)
            {
                Log.W("CLI virtual error: " + ex.Message);
                return 5;
            }
        }

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        // No arguments: if the tray daemon is already running, just open the control panel.
        bool trayAlreadyRunning = false;
        try
        {
            using (EventWaitHandle e = EventWaitHandle.OpenExisting("Local\\VirtualScreenToggle.Toggle")) { trayAlreadyRunning = true; }
        }
        catch { }
        if (trayAlreadyRunning)
        {
            try { Application.Run(new ControlForm()); return 0; }
            catch (Exception ex) { Log.W("gui error: " + ex); return 1; }
        }
        using (TrayApp app = new TrayApp())
        {
            if (app.IsRunning)
                Application.Run(app);
        }
        return 0;
    }
}
