using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace ClaudeBuddy
{
    public class Session
    {
        public string Id, Name, Status, Host, Entry, Cwd;
        public int Pid;
        public double Changed;
    }

    // Reads the small status files Claude Code keeps for each running session. Read-only, nothing leaves the PC.
    public class SessionWatcher
    {
        // CLAUDE_CONFIG_DIR is Claude Code's own override for where ~/.claude lives.
        readonly string dir = Path.Combine(
            Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude"),
            "sessions");
        readonly JavaScriptSerializer json = new JavaScriptSerializer();
        readonly Dictionary<string, Session> lastGood = new Dictionary<string, Session>();

        public List<Session> Read()
        {
            var found = new List<Session>();
            if (!Directory.Exists(dir)) return found;

            var alive = new HashSet<int>();
            foreach (var p in Process.GetProcesses())
            {
                string n = p.ProcessName.ToLowerInvariant();
                if (n.StartsWith("claude") || n == "node" || n == "bun") alive.Add(p.Id);
                p.Dispose();
            }

            foreach (string file in Directory.GetFiles(dir, "*.json"))
            {
                int pid;
                if (!int.TryParse(Path.GetFileNameWithoutExtension(file), out pid) || !alive.Contains(pid)) continue;
                Session s;
                try
                {
                    s = Parse(file, pid);
                    lastGood[file] = s;
                }
                catch (Exception)
                {
                    // Caught mid-write: keep the previous reading until the next poll.
                    if (!lastGood.TryGetValue(file, out s)) continue;
                }
                found.Add(s);
            }
            foreach (string gone in lastGood.Keys.Where(k => !File.Exists(k)).ToList()) lastGood.Remove(gone);
            return found;
        }

        Session Parse(string file, int pid)
        {
            string text;
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream))
                text = reader.ReadToEnd();

            var d = json.Deserialize<Dictionary<string, object>>(text);
            string name = Text(d, "name");
            string cwd = Text(d, "cwd");
            if (name == "" && cwd != "") name = Path.GetFileName(cwd.TrimEnd('\\', '/'));
            string id = Text(d, "sessionId");
            return new Session
            {
                Id = id == "" ? pid.ToString() : id,
                Name = name == "" ? "Claude Code" : name,
                Status = Text(d, "status"),
                Host = Text(d, "hostSessionId"),
                Entry = Text(d, "entrypoint"),
                Cwd = cwd,
                Pid = pid,
                Changed = d.ContainsKey("statusUpdatedAt") ? Convert.ToDouble(d["statusUpdatedAt"]) : 0
            };
        }

        static string Text(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) && v is string ? (string)v : "";
        }
    }
}
