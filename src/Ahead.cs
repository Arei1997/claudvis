using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace ClaudeBuddy
{
    // Looks up what a request will obviously need before Claude sees it, which saves waiting for Claude to ask.
    public static class Ahead
    {
        const string When = @"(?:(?:right )?now|today|tonight|tomorrow|currently|please|this \w+|next \w+|at the moment|(?:on )?(?:mon|tues|wednes|thurs|fri|satur|sun)day|(?:on )?(?:christmas|boxing) day|later|latest)";
        static readonly Regex Weather = new Regex(@"\b(weather|forecast|rain(ing|y)?|snow(ing)?|sunny|umbrella)\b", RegexOptions.IgnoreCase);
        static readonly Regex News = new Regex(@"\b(news|headlines)\b|\bwhat'?s (happening|going on) (in|around)\b", RegexOptions.IgnoreCase);
        static readonly Regex Place = new Regex(@"\b(?:in|for|near|around|from) (?:the )?(?!" + When + @"\b)([\p{L}][\p{L}' -]*?)(?:,? " + When + @")*\W*$", RegexOptions.IgnoreCase);
        static readonly Regex Subject = new Regex(@"\b(?:news|headlines) (?:about|on) (.+?)(?:,? " + When + @")*\W*$", RegexOptions.IgnoreCase);

        // What was found on the web for this request, or "" to leave it all to Claude.
        public static string Look(string request)
        {
            try
            {
                Match place = Place.Match(request), subject = Subject.Match(request);
                if (Weather.IsMatch(request)) return place.Success ? Forecast(place.Groups[1].Value) : "";
                if (!News.IsMatch(request)) return "";
                if (subject.Success) return Pc.News(subject.Groups[1].Value);
                if (!place.Success || Regex.IsMatch(place.Groups[1].Value, "^(world|uk|country)( news)?$", RegexOptions.IgnoreCase)) return Pc.News("");
                string local = Pc.LocalNews(place.Groups[1].Value);
                return local.StartsWith("No local news") ? Pc.News(place.Groups[1].Value) : local;
            }
            catch (Exception) { return ""; } // Offline or changed: Claude can still use its own tools.
        }

        // Things people ask about their PC that take no time to read.
        public static string Facts()
        {
            var up = TimeSpan.FromMilliseconds(GetTickCount64());
            var memory = new MemoryStatus { Length = 64 };
            GlobalMemoryStatusEx(ref memory);
            var facts = new StringBuilder("Time: " + DateTime.Now.ToString("dddd d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture));
            facts.Append(". PC on for " + (int)up.TotalHours + " h " + up.Minutes + " min, since " + (DateTime.Now - up).ToString("ddd HH:mm", CultureInfo.InvariantCulture));
            facts.Append(". Memory: " + Gb(memory.Total - memory.Free) + " of " + Gb(memory.Total) + " in use");
            foreach (DriveInfo d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
                facts.Append(". Drive " + d.Name.Substring(0, 2) + " " + Gb((ulong)d.AvailableFreeSpace) + " free of " + Gb((ulong)d.TotalSize));
            // The adapter with a gateway is the one in use, not a virtual one.
            foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any))))
                foreach (var a in n.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork))
                    facts.Append(". Local IP address " + a.Address + " (" + n.Name + ")");
            return facts + ".";
        }

        static string Gb(ulong bytes) { return (bytes / 1073741824.0).ToString("0", CultureInfo.InvariantCulture) + " GB"; }

        // From Open-Meteo, which is free and needs no account.
        public static string Forecast(string place)
        {
            var found = Get("https://geocoding-api.open-meteo.com/v1/search?count=10&language=en&format=json&name=" + Uri.EscapeDataString(place));
            var places = found.ContainsKey("results") ? ((ArrayList)found["results"]).Cast<Dictionary<string, object>>().ToList() : new List<Dictionary<string, object>>();
            string home = RegionInfo.CurrentRegion.TwoLetterISORegionName;
            // The user's own country counts for more, but New York isn't the village in Lincolnshire.
            var spot = places.OrderByDescending(p => (p.ContainsKey("population") ? Convert.ToDouble(p["population"]) : 1)
                * (p.ContainsKey("country_code") && (string)p["country_code"] == home ? 10 : 1)).FirstOrDefault();
            if (spot == null) return "";
            var w = Get(string.Format(CultureInfo.InvariantCulture, "https://api.open-meteo.com/v1/forecast?latitude={0}&longitude={1}", spot["latitude"], spot["longitude"])
                + "&timezone=auto&forecast_days=7&wind_speed_unit=mph&current=temperature_2m,apparent_temperature,weather_code,wind_speed_10m"
                + "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max,precipitation_sum,wind_speed_10m_max"
                + "&hourly=precipitation_probability&forecast_hours=24");
            var now = (Dictionary<string, object>)w["current"];
            var days = (Dictionary<string, object>)w["daily"];
            var hours = (Dictionary<string, object>)w["hourly"];
            Func<Dictionary<string, object>, string, int, string> at = (d, key, i) => Convert.ToString(((ArrayList)d[key])[i], CultureInfo.InvariantCulture);
            var text = new StringBuilder("Weather for " + spot["name"] + ", " + (spot.ContainsKey("country") ? spot["country"] : "") + ". Now " + Sky(Convert.ToString(now["weather_code"]))
                + string.Format(CultureInfo.InvariantCulture, ", {0}°C, feels like {1}°C, wind {2} mph.", now["temperature_2m"], now["apparent_temperature"], now["wind_speed_10m"]));
            for (int i = 0; i < ((ArrayList)days["time"]).Count; i++)
                text.Append("\n" + DateTime.Parse(at(days, "time", i), CultureInfo.InvariantCulture).ToString("dddd d MMMM", CultureInfo.InvariantCulture) + ": " + Sky(at(days, "weather_code", i))
                    + ", " + at(days, "temperature_2m_min", i) + " to " + at(days, "temperature_2m_max", i) + "°C, " + at(days, "precipitation_probability_max", i) + "% chance of rain or snow, "
                    + at(days, "precipitation_sum", i) + " mm, wind up to " + at(days, "wind_speed_10m_max", i) + " mph");
            text.Append("\nChance of rain by hour: ");
            for (int i = 0; i < ((ArrayList)hours["time"]).Count; i += 2)
                text.Append(at(hours, "time", i).Substring(11) + " " + at(hours, "precipitation_probability", i) + "%, ");
            return text.ToString().TrimEnd(',', ' ');
        }

        static string Sky(string code)
        {
            int c = int.Parse(code, CultureInfo.InvariantCulture);
            return c == 0 ? "clear" : c <= 2 ? "partly cloudy" : c == 3 ? "overcast" : c <= 48 ? "fog" : c <= 57 ? "drizzle" : c <= 67 ? "rain"
                : c <= 77 ? "snow" : c <= 82 ? "rain showers" : c <= 86 ? "snow showers" : "thunderstorms";
        }

        static Dictionary<string, object> Get(string url)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            WebRequest request = WebRequest.Create(url);
            request.Timeout = 4000;
            using (WebResponse response = request.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(reader.ReadToEnd());
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MemoryStatus { public uint Length, Load; public ulong Total, Free, TotalPage, FreePage, TotalVirtual, FreeVirtual, FreeExtended; }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus m);
        [DllImport("kernel32.dll")] static extern ulong GetTickCount64();
    }
}
