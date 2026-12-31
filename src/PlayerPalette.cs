using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

internal sealed class PlayerPalette {
    public sealed class Catalog {
        public string[] roles { get; set; }
        public string[][] themes { get; set; }
    }

    internal string Id = "c2";
    internal Color Background = Color.FromArgb(11,25,64), Panel = Color.FromArgb(20,37,77),
        Hover = Color.FromArgb(37,56,104), Selected = Color.FromArgb(52,71,126),
        Line = Color.FromArgb(69,89,134), Track = Color.FromArgb(97,114,158),
        Accent = Color.FromArgb(154,165,255), Text = Color.FromArgb(238,240,255),
        Muted = Color.FromArgb(195,203,239), AccentHover = Color.FromArgb(188,196,255),
        OnAccent = Color.FromArgb(11,25,64);

    internal static PlayerPalette Load(string root, string effectiveTheme) {
        var defaults = new PlayerPalette();
        try {
            string config = Path.Combine(root, "portable_config");
            if (String.IsNullOrEmpty(effectiveTheme)) {
                string preferences = Path.Combine(config, "quick-preferences.conf");
                const string key = "script-opts-append=quick-ui-theme=";
                if (File.Exists(preferences))
                    effectiveTheme = File.ReadLines(preferences).Select(line => line.Trim())
                        .Where(line => line.StartsWith(key, StringComparison.Ordinal))
                        .Select(line => line.Substring(key.Length).Trim()).LastOrDefault();
            }
            var catalog = new JavaScriptSerializer().Deserialize<Catalog>(
                File.ReadAllText(Path.Combine(config, "quick-theme.json")));
            var values = Custom(effectiveTheme, catalog.roles.Length) ??
                catalog.themes.FirstOrDefault(row => row[0] == effectiveTheme) ??
                catalog.themes.First(row => row[0] == "c2");
            Func<string, Color> color = name => ColorTranslator.FromHtml("#" + values[Array.IndexOf(catalog.roles, name) + 2]);
            return new PlayerPalette {
                Id = values[0], Background = color("background"), Panel = color("panel"), Hover = color("hover"),
                Selected = color("selected"), Line = color("line"), Track = color("track"),
                Accent = color("accent"), Text = color("text"), Muted = color("muted"),
                AccentHover = color("accent_hover"), OnAccent = color("on_accent")
            };
        } catch (SystemException error) {
            Debug.WriteLine(error.Message);
            return defaults;
        }
    }

    static string[] Custom(string id, int roles) {
        if (id == null || !id.StartsWith("custom1-", StringComparison.Ordinal)) return null;
        var fields = id.Split('-');
        if (fields.Length != 3 || fields[1].Length != 6 || fields[2].Length != roles * 6 ||
            !fields[1].All(Uri.IsHexDigit) || !fields[2].All(Uri.IsHexDigit)) return null;
        var colors = new string[roles + 2];
        colors[0] = id;
        colors[1] = "Custom";
        for (int i = 0; i < roles; i++) colors[i + 2] = fields[2].Substring(i * 6, 6);
        return colors;
    }
}
