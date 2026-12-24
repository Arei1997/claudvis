using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace ClaudeBuddy
{
    // Takes the user to a session wherever it is running: the Claude app, VS Code or a terminal.
    public static class Links
    {
        // Windows can cut off very long links, so longer prompts travel by clipboard instead.
        public const int MaxLink = 2000;

        public static string NewSession(string prompt)
        {
            return prompt == "" ? "claude://code/new" : "claude://code/new?q=" + Uri.EscapeDataString(prompt);
        }

        public static string ForSession(Session s)
        {
            if (Regex.IsMatch(s.Host, "^local_[A-Za-z0-9-]{1,64}$")) return "claude://code/continue?session=" + s.Host;
            if (s.Entry == "claude-vscode" && Regex.IsMatch(s.Id, "^[A-Za-z0-9-]{1,64}$"))
                return "vscode://anthropic.claude-code/open?session=" + s.Id;
            return null;
        }

        public static bool Open(string link)
        {
            try
            {
                Process.Start(new ProcessStartInfo(link) { UseShellExecute = true });
                return true;
            }
            catch (Exception) { return false; }
        }

        public static bool Open(Session s)
        {
            string link = ForSession(s);
            if (link == null) return FocusTerminal(s.Pid);
            // VS Code hands links to its last used window, so bring the right project's window forward first.
            if (link.StartsWith("vscode:") && s.Cwd != "")
            {
                string folder = Path.GetFileName(s.Cwd.TrimEnd('\\', '/'));
                Focus(FindWindow((pid, title) => title.Contains(folder) && title.EndsWith("Visual Studio Code")));
            }
            return Open(link);
        }

        static bool FocusTerminal(int pid)
        {
            Dictionary<int, int> parents = Parents();
            for (int i = 0; i < 8 && pid > 0; i++)
            {
                int current = pid;
                if (Focus(FindWindow((p, title) => p == current))) return true;
                if (!parents.TryGetValue(pid, out pid) || NameOf(pid) == "explorer") return false;
            }
            return false;
        }

        static string NameOf(int pid)
        {
            try { using (Process p = Process.GetProcessById(pid)) return p.ProcessName.ToLowerInvariant(); }
            catch (ArgumentException) { return ""; }
        }

        static bool Focus(IntPtr h)
        {
            if (h == IntPtr.Zero) return false;
            if (IsIconic(h)) ShowWindow(h, 9);
            return SetForegroundWindow(h);
        }

        static IntPtr FindWindow(Func<int, string, bool> match)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, l) =>
            {
                if (!IsWindowVisible(h)) return true;
                var title = new StringBuilder(512);
                if (GetWindowText(h, title, title.Capacity) == 0) return true;
                int pid;
                GetWindowThreadProcessId(h, out pid);
                if (!match(pid, title.ToString())) return true;
                found = h;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        static Dictionary<int, int> Parents()
        {
            var map = new Dictionary<int, int>();
            IntPtr snap = CreateToolhelp32Snapshot(2, 0);
            var e = new PROCESSENTRY32 { Size = Marshal.SizeOf(typeof(PROCESSENTRY32)) };
            for (bool ok = Process32First(snap, ref e); ok; ok = Process32Next(snap, ref e)) map[e.Pid] = e.ParentPid;
            CloseHandle(snap);
            return map;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct PROCESSENTRY32
        {
            public int Size, Usage, Pid;
            public IntPtr Heap;
            public int Module, Threads, ParentPid, Priority, Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Exe;
        }

        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc e, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int max);
        [DllImport("kernel32.dll")] static extern IntPtr CreateToolhelp32Snapshot(int flags, int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")] static extern bool Process32First(IntPtr s, ref PROCESSENTRY32 e);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")] static extern bool Process32Next(IntPtr s, ref PROCESSENTRY32 e);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    }
}
