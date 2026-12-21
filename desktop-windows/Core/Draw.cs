namespace Saathi.Windows.Core;

public static class DrawParser
{
    private static readonly HashSet<string> KnownColors = new(StringComparer.OrdinalIgnoreCase)
    {
        "red", "orange", "yellow", "green", "mint", "teal", "cyan", "blue", "indigo",
        "purple", "pink", "brown", "gray", "grey", "white", "black"
    };

    private static readonly Dictionary<string, int> SpeedPresets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["slow"] = 300,
        ["normal"] = 700,
        ["fast"] = 1600
    };

    public static (DrawSpec? Spec, string? Error) Parse(string verb, string rest)
    {
        if (!Enum.TryParse<DrawShape>(verb, ignoreCase: true, out var shape))
            return (null, $"bad_command: unknown draw shape {verb}");

        var tokens = CommandParser.Tokenize(rest);
        if (tokens == null) return (null, "bad_command: unclosed quote in draw line");

        string? id = null, color = null, icon = null, text = null;
        bool keep = false, straight = false;
        int? width = null, speed = null, element = null, step = null;
        var nums = new List<int>();
        var positional = new List<string>();

        foreach (var tok in tokens)
        {
            if (tok.StartsWith('"') || tok.StartsWith('\''))
            {
                text = CommandParser.Unquote(tok);
                continue;
            }
            if (tok.StartsWith('@') && tok.Length > 1)
            {
                id = tok[1..];
                continue;
            }
            if (tok.Equals("keep", StringComparison.OrdinalIgnoreCase)) { keep = true; continue; }
            if (tok.Equals("straight", StringComparison.OrdinalIgnoreCase)) { straight = true; continue; }
            if (tok.StartsWith("color=", StringComparison.OrdinalIgnoreCase)) { color = tok[6..]; continue; }
            if (tok.StartsWith("icon=", StringComparison.OrdinalIgnoreCase)) { icon = tok[5..]; continue; }
            if (tok.StartsWith("width=", StringComparison.OrdinalIgnoreCase) && int.TryParse(tok[6..], out var w))
            {
                width = Math.Clamp(w, 1, 24);
                continue;
            }
            if (tok.StartsWith("speed=", StringComparison.OrdinalIgnoreCase))
            {
                var sv = tok[6..];
                if (SpeedPresets.TryGetValue(sv, out var preset)) speed = preset;
                else if (int.TryParse(sv, out var sn)) speed = Math.Clamp(sn, 50, 4000);
                continue;
            }
            if (KnownColors.Contains(tok) || (tok.StartsWith('#') && (tok.Length is 7 or 9) && !CommandParser.TryParseElementRef(tok, out _)))
            {
                color = tok;
                continue;
            }
            if (CommandParser.TryParseElementRef(tok, out var el))
            {
                element = el;
                continue;
            }
            if (CommandParser.TryParseInt(tok, out var n))
            {
                nums.Add(n);
                continue;
            }
            positional.Add(tok);
        }

        if (shape == DrawShape.Step && nums.Count > 0)
        {
            step = Math.Clamp(nums[0], 1, 99);
            nums.RemoveAt(0);
        }

        if (shape == DrawShape.Answer && text == null && positional.Count > 0)
            text = string.Join(" ", positional);

        return (new DrawSpec
        {
            Shape = shape,
            Nums = [.. nums],
            Element = element,
            Step = step,
            Text = text,
            Id = id,
            Color = color,
            Keep = keep,
            Icon = icon,
            Width = width,
            Speed = speed,
            Straight = straight
        }, null);
    }
}
