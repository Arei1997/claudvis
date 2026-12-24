using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Xml.Linq;
using Microsoft.Win32;

namespace ClaudeBuddy
{
    public class App
    {
        public string Name, Id, Command;
    }

    // What the robot can do on this PC. Every id is checked against what Windows says is installed,
    // so a made-up id can't start or remove anything.
    public static class Pc
    {
        const string UninstallKey = @"Microsoft\Windows\CurrentVersion\Uninstall";

        public static List<App> Openable()
        {
            var apps = new List<App>();
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
            foreach (dynamic item in shell.NameSpace("shell:AppsFolder").Items())
                apps.Add(new App { Name = item.Name, Id = item.Path });
            foreach (App game in SteamGames())
                if (!apps.Any(a => a.Id == game.Id)) apps.Add(game);
            // Start menu links to uninstallers look like apps, but removing things goes through Uninstall, which asks first.
            return apps.Where(a => !Regex.IsMatch(a.Name, @"^(uninstall|remove)\b", RegexOptions.IgnoreCase)).OrderBy(a => a.Name).ToList();
        }

        // The app named in a request such as "open Steam", or null unless it's clearly one app.
        public static App Named(string request, List<App> apps)
        {
            Match m = OpenRequest.Match(request);
            if (!m.Success) return null;
            string[] wanted = Words(m.Groups[1].Value);
            if (wanted.Length == 0) return null;
            App exact = apps.FirstOrDefault(a => string.Concat(Words(a.Name)) == string.Concat(wanted));
            if (exact != null) return exact;
            // One word short is fine: "chrome" for Google Chrome, "slay the spire" for Slay the Spire 2.
            var near = apps.Where(a => Words(a.Name).Length == wanted.Length + 1 && !wanted.Except(Words(a.Name)).Any()).ToList();
            // So is one misheard word in a longer name: "sleigh the spire 2".
            if (near.Count == 0 && wanted.Length > 2)
                near = apps.Where(a => Words(a.Name).Length == wanted.Length && Words(a.Name).Zip(wanted, (x, y) => x == y).Count(same => !same) == 1).ToList();
            return near.Count == 1 ? near[0] : null;
        }

        public static readonly Regex OpenRequest = new Regex(
            @"^\W*(?:please |can you |could you )*(?:open|launch|start|play|load)(?: up)? (?:the |my )?(.+?)(?: app| game)?(?: for me)?(?:,? please)?\W*$", RegexOptions.IgnoreCase);

        static readonly string[] Digits = { "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine" };

        static string[] Words(string name)
        {
            string[] words = Regex.Matches(name.ToLowerInvariant(), @"[\p{L}\p{N}]+").Cast<Match>().Select(m => m.Value).ToArray();
            for (int i = 0; i < words.Length; i++)
            {
                int digit = Array.IndexOf(Digits, words[i]);
                if (digit >= 0) words[i] = digit.ToString();
                else if (i > 0 && i == words.Length - 1 && (words[i] == "too" || words[i] == "to")) words[i] = "2"; // How a spoken "2" is often written down.
            }
            return words;
        }

        static IEnumerable<App> SteamGames()
        {
            string steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
            string index = steam == null ? "" : Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(index)) yield break;
            foreach (Match lib in Regex.Matches(File.ReadAllText(index), "\"path\"\\s+\"([^\"]+)\""))
            {
                string dir = Path.Combine(lib.Groups[1].Value.Replace("\\\\", "\\"), "steamapps");
                if (!Directory.Exists(dir)) continue;
                foreach (string file in Directory.GetFiles(dir, "appmanifest_*.acf"))
                {
                    string text = File.ReadAllText(file);
                    Match id = Regex.Match(text, "\"appid\"\\s+\"(\\d+)\""), name = Regex.Match(text, "\"name\"\\s+\"([^\"]+)\"");
                    if (id.Success && name.Success && !name.Groups[1].Value.StartsWith("Steamworks"))
                        yield return new App { Name = name.Groups[1].Value, Id = "steam://rungameid/" + id.Groups[1].Value };
                }
            }
        }

        public static List<App> Removable()
        {
            var apps = new List<App>();
            AddRemovable(apps, "machine", Registry.LocalMachine, @"SOFTWARE\" + UninstallKey);
            AddRemovable(apps, "machine32", Registry.LocalMachine, @"SOFTWARE\WOW6432Node\" + UninstallKey);
            AddRemovable(apps, "user", Registry.CurrentUser, @"SOFTWARE\" + UninstallKey);
            return apps.OrderBy(a => a.Name).ToList();
        }

        static void AddRemovable(List<App> apps, string prefix, RegistryKey hive, string path)
        {
            using (RegistryKey root = hive.OpenSubKey(path))
            {
                if (root == null) return;
                foreach (string key in root.GetSubKeyNames())
                    using (RegistryKey k = root.OpenSubKey(key))
                    {
                        string name = k.GetValue("DisplayName") as string, command = k.GetValue("UninstallString") as string;
                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(command)) continue;
                        if (Convert.ToString(k.GetValue("SystemComponent")) == "1") continue;
                        apps.Add(new App { Name = name.Trim(), Id = prefix + ":" + key, Command = command });
                    }
            }
        }

        public static string Find(string query)
        {
            string[] words = (query ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            Func<App, bool> match = a => words.All(w => a.Name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
            var text = new StringBuilder();
            text.AppendLine("Can be opened (name | open id):");
            foreach (App a in Openable().Where(match)) text.AppendLine(a.Name + " | " + a.Id);
            text.AppendLine().AppendLine("Can be uninstalled (name | uninstall id):");
            foreach (App a in Removable().Where(match)) text.AppendLine(a.Name + " | " + a.Id);
            return text.ToString();
        }

        public static string Open(string id)
        {
            App app = Openable().FirstOrDefault(a => a.Id == id);
            if (app == null) throw new ArgumentException("No installed app has that open id. Use find_apps first.");
            Start(app);
            return "Asked Windows to open " + app.Name + ".";
        }

        public static void Start(App app)
        {
            string id = app.Id;
            // Explorer starts it, so the app belongs to Windows and stays open when the robot quits.
            if (Regex.IsMatch(id, "^[a-z][a-z0-9+.-]+://", RegexOptions.IgnoreCase)) Process.Start(new ProcessStartInfo(id) { UseShellExecute = true });
            else Process.Start("explorer.exe", "\"shell:AppsFolder\\" + id + "\"");
        }

        public static App FindRemovable(string id)
        {
            return Removable().FirstOrDefault(a => a.Id == id);
        }

        public static string Uninstall(string id)
        {
            App app = FindRemovable(id);
            if (app == null) throw new ArgumentException("No installed app has that uninstall id. Use find_apps first.");
            string file, args;
            SplitCommand(app.Command, out file, out args);
            Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true });
            return "Started the uninstaller for " + app.Name + ". It may still need the user to finish it in its own window, so don't say it's gone yet.";
        }

        // Uninstall commands come as "C:\a b\x.exe" /args, C:\a b\x.exe /args, or MsiExec.exe /I{GUID}.
        public static void SplitCommand(string command, out string file, out string args)
        {
            command = Environment.ExpandEnvironmentVariables(command.Trim());
            Match m = Regex.Match(command, "^\"([^\"]+)\"\\s*(.*)$", RegexOptions.Singleline);
            if (!m.Success) m = Regex.Match(command, "^(.+?\\.(?:exe|cmd|bat))(?:\\s+(.*))?$", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (!m.Success) m = Regex.Match(command, "^(\\S+)\\s*(.*)$", RegexOptions.Singleline);
            file = m.Groups[1].Value;
            args = m.Groups[2].Value;
            // Some installers register "/I" (change), which wouldn't remove anything.
            if (Path.GetFileNameWithoutExtension(file).Equals("msiexec", StringComparison.OrdinalIgnoreCase))
                args = Regex.Replace(args, "/I(?=\\s*\\{)", "/X", RegexOptions.IgnoreCase);
        }

        // Headlines from Google News. An empty topic gives the top stories.
        public static string News(string topic)
        {
            string found = topic == "" ? Headlines("?", 12) : Headlines("/search?q=" + Uri.EscapeDataString(topic + " when:1d") + "&", 12);
            if (found == "" && topic != "") found = Headlines("/search?q=" + Uri.EscapeDataString(topic) + "&", 12);
            return found == "" ? "No headlines found." : found;
        }

        public static string LocalNews(string place)
        {
            string found = Headlines("/headlines/section/geo/" + Uri.EscapeDataString(place) + "?", 25);
            return found == "" ? "No local news for that name. Try the nearest town or city, or use news." : found;
        }

        static string Headlines(string feed, int most)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            CultureInfo c = CultureInfo.CurrentCulture;
            string region = new RegionInfo(c.Name).TwoLetterISORegionName;
            WebRequest request = WebRequest.Create("https://news.google.com/rss" + feed + "hl=" + c.Name + "&gl=" + region + "&ceid=" + region + ":" + c.TwoLetterISOLanguageName);
            request.Timeout = 6000;
            using (WebResponse response = request.GetResponse())
            using (Stream s = response.GetResponseStream())
                return string.Join("\n", XDocument.Load(s).Descendants("item").Where(i => i.Element("pubDate") != null).Take(most)
                    .Select(i => (string)i.Element("title") + " (" + (string)i.Element("pubDate") + ")"));
        }

        public static string OpenWebsite(string url)
        {
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u) || (u.Scheme != "https" && u.Scheme != "http"))
                throw new ArgumentException("Only http and https addresses can be opened.");
            Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
            return "Opened " + u.Host + ".";
        }
    }

    // A small MCP server on stdin/stdout: this is how Claude reaches the actions above.
    public static class PcServer
    {
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        static string privateWords;

        // The words name windows to black out in pictures of the screen; null means the screen is off limits.
        public static void Run(string screenPrivate)
        {
            privateWords = screenPrivate;
            var utf8 = new UTF8Encoding(false);
            var input = new StreamReader(Console.OpenStandardInput(), utf8);
            var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = "\n" };
            string line;
            while ((line = input.ReadLine()) != null)
            {
                if (line.Trim() == "") continue;
                var request = Json.Deserialize<Dictionary<string, object>>(line.TrimStart('\uFEFF'));
                object id;
                if (!request.TryGetValue("id", out id)) continue; // Notifications need no answer.
                var reply = new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", id } };
                object result = Handle((string)request["method"], request.ContainsKey("params") ? request["params"] as Dictionary<string, object> : null);
                if (result != null) reply["result"] = result;
                else reply["error"] = new { code = -32601, message = "Method not found" };
                output.WriteLine(Json.Serialize(reply));
            }
        }

        static object Handle(string method, Dictionary<string, object> p)
        {
            switch (method)
            {
                case "initialize":
                    return new
                    {
                        protocolVersion = p != null && p.ContainsKey("protocolVersion") ? p["protocolVersion"] : "2025-06-18",
                        capabilities = new { tools = new { } },
                        serverInfo = new { name = "pc", version = "1.0" }
                    };
                case "ping": return new { };
                case "tools/list":
                    return new
                    {
                        tools = (privateWords == null ? new object[0] : new object[]
                        {
                            Tool("look_at_screen", "Get a picture of the user's screen as it is now.", "why", "What you're looking for, in a few words"),
                            new
                            {
                                name = "point_at",
                                description = "Put a ring on the user's screen around something, with a short label. It never clicks.",
                                inputSchema = new
                                {
                                    type = "object",
                                    properties = new
                                    {
                                        x = new { type = "number", description = "Pixels from the left of the latest picture, to the middle of the thing" },
                                        y = new { type = "number", description = "Pixels from the top of the latest picture" },
                                        label = new { type = "string", description = "Two to five words, such as Click Export" }
                                    },
                                    required = new[] { "x", "y", "label" }
                                }
                            }
                        }).Concat(new object[]
                        {
                            Tool("find_apps", "Look up installed apps and games by name. Returns the ids the other tools need. An empty query lists everything.", "query", "Words from the app's name"),
                            Tool("open_app", "Open an installed app or game.", "id", "The open id from find_apps"),
                            Tool("uninstall_app", "Start an installed app's own uninstaller. The user is asked to approve first.", "id", "The uninstall id from find_apps"),
                            Tool("open_website", "Open a web address in the user's browser.", "url", "A full http or https address"),
                            Tool("news", "Get today's news headlines, with who published them and when.", "topic", "A subject, or empty for the top stories"),
                            Tool("local_news", "Get headlines from a town, city or area. They aren't in order, so pick the newest and most important.", "place", "Just the name, such as Leeds"),
                            Tool("weather", "Get the weather now and for the next seven days.", "place", "A town or city, such as Leeds")
                        }).ToArray()
                    };
                case "tools/call":
                    try
                    {
                        if ((string)p["name"] == "look_at_screen" && privateWords != null)
                            return new { content = new object[] { new { type = "image", data = Eyes.Look(privateWords).Jpeg, mimeType = "image/jpeg" } }, isError = false };
                    }
                    catch (Exception e) { return Text("Couldn't see the screen: " + e.Message, true); }
                    try { return Text(Call((string)p["name"], (Dictionary<string, object>)p["arguments"]), false); }
                    catch (Exception e) { return Text(e.Message, true); }
                default: return null;
            }
        }

        static string Call(string tool, Dictionary<string, object> a)
        {
            switch (tool)
            {
                case "point_at": return "The user can see the ring now."; // The robot itself draws it; see Agent.ShowProgress.
                case "find_apps": return Pc.Find(a.ContainsKey("query") ? (string)a["query"] : "");
                case "open_app": return Pc.Open((string)a["id"]);
                case "uninstall_app": return Pc.Uninstall((string)a["id"]);
                case "open_website": return Pc.OpenWebsite((string)a["url"]);
                case "news": return Pc.News(a.ContainsKey("topic") ? ((string)a["topic"]).Trim() : "");
                case "weather":
                    string forecast = Ahead.Forecast(((string)a["place"]).Trim());
                    return forecast == "" ? "No place with that name." : forecast;
                case "local_news": return Pc.LocalNews(((string)a["place"]).Trim());
                default: throw new ArgumentException("Unknown tool " + tool);
            }
        }

        static object Text(string text, bool error)
        {
            return new { content = new[] { new { type = "text", text = text } }, isError = error };
        }

        static object Tool(string name, string description, string arg, string argDescription)
        {
            return new
            {
                name = name,
                description = description,
                inputSchema = new
                {
                    type = "object",
                    properties = new Dictionary<string, object> { { arg, new { type = "string", description = argDescription } } },
                    required = new[] { arg }
                }
            };
        }
    }
}
