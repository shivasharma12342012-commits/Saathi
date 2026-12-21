using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Saathi.Windows.Core;

public enum MouseButton { Left, Right, Middle }

public enum DrawShape
{
    Box, Highlight, Circle, Ellipse, Line, Arrow, Stroke, Step, Label, Card, Text, Pen, Marker, Erase, Answer
}

public sealed record DrawSpec
{
    public DrawShape Shape { get; init; }
    public int[] Nums { get; init; } = [];
    public int? Element { get; init; }
    public int? Step { get; init; }
    public string? Text { get; init; }
    public string? Id { get; init; }
    public string? Color { get; init; }
    public bool Keep { get; init; }
    public string? Icon { get; init; }
    public int? Width { get; init; }
    public int? Speed { get; init; }
    public bool Straight { get; init; }
}

public abstract record ParsedCommand(string Verb)
{
    public bool IsGuideSafe => this is SayCmd or DoneCmd or NoteCmd or TaskAddCmd or TaskActivateCmd
        or TaskDoneCmd or WaitCmd or InspectCmd or PointAtCmd or PointElementCmd or DrawCmd or ClearInkCmd;

    public bool IsShow => this is PointAtCmd or PointElementCmd or DrawCmd or ClearInkCmd;

    public bool IsMutating => this is ClickCmd or DoubleCmd or DragCmd or ScrollCmd or TypeCmd
        or PressCmd or HoldKeyCmd or HoldMouseCmd or FocusElementCmd or PressElementCmd or TypeElementCmd
        or OpenCmd or CopyRegionCmd;

    public int? Element => this switch
    {
        PressElementCmd p => p.N,
        TypeElementCmd t => t.N,
        FocusElementCmd f => f.N,
        PointElementCmd pt => pt.N,
        DrawCmd d => d.Spec.Element,
        _ => null
    };

    public (int X, int Y)? Point => this switch
    {
        MoveCmd m => (m.X, m.Y),
        ClickCmd c => (c.X, c.Y),
        DoubleCmd d => (d.X, d.Y),
        ScrollCmd s => (s.X, s.Y),
        DragCmd dr => (dr.X1, dr.Y1),
        InspectCmd i => (i.X + i.W / 2, i.Y + i.H / 2),
        PointAtCmd p => (p.X, p.Y),
        _ => null
    };
}

public sealed record MoveCmd(int X, int Y) : ParsedCommand("move");
public sealed record ClickCmd(int X, int Y, MouseButton Button, int Count) : ParsedCommand("click");
public sealed record DoubleCmd(int X, int Y) : ParsedCommand("double");
public sealed record DragCmd(int X1, int Y1, int X2, int Y2) : ParsedCommand("drag");
public sealed record ScrollCmd(int X, int Y, int Dx, int Dy) : ParsedCommand("scroll");
public sealed record TypeCmd(string Text) : ParsedCommand("type");
public sealed record PressCmd(string[] Keys) : ParsedCommand("press");
public sealed record HoldKeyCmd(string Key) : ParsedCommand("hold");
public sealed record ReleaseKeyCmd(string Key) : ParsedCommand("release");
public sealed record HoldMouseCmd(MouseButton Button) : ParsedCommand("hold");
public sealed record ReleaseMouseCmd() : ParsedCommand("release");
public sealed record WaitCmd(int Ms) : ParsedCommand("wait");
public sealed record InspectCmd(int X, int Y, int W, int H) : ParsedCommand("inspect");
public sealed record SayCmd(string Text) : ParsedCommand("say");
public sealed record DoneCmd(string Text) : ParsedCommand("done");
public sealed record NoteCmd(string Text) : ParsedCommand("note");
public sealed record TaskAddCmd(string Text) : ParsedCommand("task");
public sealed record TaskActivateCmd(int Id) : ParsedCommand("task");
public sealed record TaskDoneCmd(int Id) : ParsedCommand("task");
public sealed record PressElementCmd(int N) : ParsedCommand("press");
public sealed record TypeElementCmd(int N, string Text) : ParsedCommand("type");
public sealed record FocusElementCmd(int N) : ParsedCommand("focus");
public sealed record OpenCmd(string Target) : ParsedCommand("open");
public sealed record CopyRegionCmd(int X, int Y, int W, int H) : ParsedCommand("copy");
public sealed record PointAtCmd(int X, int Y, string Label) : ParsedCommand("point");
public sealed record PointElementCmd(int N, string Label) : ParsedCommand("point");
public sealed record DrawCmd(DrawSpec Spec) : ParsedCommand(Spec.Shape.ToString().ToLowerInvariant());
public sealed record ClearInkCmd() : ParsedCommand("clear");

public sealed record ParseResult(string Raw, ParsedCommand? Command, string? Error);

/// <summary>
/// Command line grammar mirror of src/saathi/commands.py and app/Sources/SaathiCore/Commands.swift.
/// </summary>
public static partial class CommandParser
{
    public const int MaxWaitMs = 10_000;
    public const int MaxTypeChars = 2_000;
    public const int MaxOpenChars = 200;

    private static readonly Dictionary<string, string> VerbAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["doubleclick"] = "double", ["double_click"] = "double", ["dblclick"] = "double",
        ["rightclick"] = "click", ["right_click"] = "click", ["mouse_move"] = "move", ["hover"] = "move",
        ["key"] = "press", ["hotkey"] = "press", ["keypress"] = "press", ["sleep"] = "wait",
        ["finish"] = "done", ["write"] = "type",
        ["rect"] = "box", ["rectangle"] = "box", ["oval"] = "ellipse", ["polyline"] = "stroke",
        ["highlighter"] = "marker", ["badge"] = "step", ["eraser"] = "erase", ["callout"] = "card"
    };

    private static readonly HashSet<string> DrawVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "box", "highlight", "circle", "ellipse", "line", "arrow", "stroke", "step",
        "label", "card", "text", "pen", "marker", "erase", "answer", "clear"
    };

    private static readonly Dictionary<string, string> KeyAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctl"] = "control", ["ctrl"] = "control", ["control"] = "control",
        ["rctrl"] = "rightcontrol", ["rightcontrol"] = "rightcontrol", ["right_control"] = "rightcontrol",
        ["alt"] = "option", ["opt"] = "option", ["option"] = "option",
        ["ralt"] = "rightoption", ["rightoption"] = "rightoption", ["right_alt"] = "rightoption",
        ["shift"] = "shift", ["rshift"] = "rightshift", ["rightshift"] = "rightshift",
        ["cmd"] = "cmd", ["command"] = "cmd", ["win"] = "cmd", ["windows"] = "cmd", ["super"] = "cmd", ["meta"] = "cmd",
        ["rwin"] = "rightcmd", ["rcmd"] = "rightcmd", ["rightcmd"] = "rightcmd",
        ["enter"] = "return", ["return"] = "return", ["ret"] = "return",
        ["esc"] = "escape", ["escape"] = "escape",
        ["backspace"] = "delete", ["bksp"] = "delete", ["bs"] = "delete",
        ["del"] = "forwarddelete", ["delete"] = "forwarddelete", ["forwarddelete"] = "forwarddelete",
        ["spacebar"] = "space", ["space"] = "space",
        ["pgup"] = "pageup", ["pageup"] = "pageup", ["page_up"] = "pageup",
        ["pgdn"] = "pagedown", ["pagedown"] = "pagedown", ["page_down"] = "pagedown",
        ["leftarrow"] = "left", ["rightarrow"] = "right", ["uparrow"] = "up", ["downarrow"] = "down",
        ["plus"] = "=", ["tab"] = "tab", ["home"] = "home", ["end"] = "end", ["capslock"] = "capslock",
        ["ins"] = "insert", ["insert"] = "insert"
    };

    public static string CanonicalKey(string raw)
    {
        var k = raw.Trim().ToLowerInvariant();
        return KeyAliases.TryGetValue(k, out var canon) ? canon : k;
    }

    public static string Unquote(string text)
    {
        var s = text.Trim();
        if (s.Length < 2 || (s[0] != '"' && s[0] != '\'') || s[^1] != s[0]) return s;
        var sb = new StringBuilder(s.Length - 2);
        for (int i = 1; i < s.Length - 1; i++)
        {
            if (s[i] == '\\' && i + 1 < s.Length - 1)
            {
                char n = s[++i];
                sb.Append(n switch { 'n' => '\n', 't' => '\t', '"' => '"', '\'' => '\'', '\\' => '\\', _ => "\\" + n });
            }
            else sb.Append(s[i]);
        }
        return sb.ToString();
    }

    public static List<string>? Tokenize(string rest)
    {
        var outList = new List<string>();
        int i = 0;
        while (true)
        {
            while (i < rest.Length && rest[i] is ' ' or '\t' or ',' or '\n' or '\r') i++;
            if (i >= rest.Length) return outList;
            if (rest[i] is '"' or '\'')
            {
                char q = rest[i];
                int j = i + 1;
                bool closed = false;
                while (j < rest.Length)
                {
                    if (rest[j] == '\\') { j += 2; continue; }
                    if (rest[j] == q) { closed = true; break; }
                    j++;
                }
                if (!closed || j >= rest.Length) return null;
                outList.Add(rest[i..(j + 1)]);
                i = j + 1;
            }
            else
            {
                int j = i;
                while (j < rest.Length && rest[j] is not (' ' or '\t' or '\n' or '\r' or ',' or '"' or '\'')) j++;
                outList.Add(rest[i..j]);
                i = j;
            }
        }
    }

    public static bool TryParseInt(string token, out int val)
    {
        val = 0;
        if (!NumberRx().IsMatch(token)) return false;
        if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return false;
        if (d < int.MinValue || d > int.MaxValue || !double.IsFinite(d)) return false;
        val = (int)Math.Round(d, MidpointRounding.ToEven);
        return true;
    }

    public static bool TryParseElementRef(string token, out int n)
    {
        n = 0;
        if (token.Length < 2 || token[0] != '#' || token.Length > 7) return false;
        return int.TryParse(token.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out n) && n >= 1;
    }

    private static string Clean(string line)
    {
        var s = line
            .Replace('\u201C', '"').Replace('\u201D', '"').Replace('\u201E', '"')
            .Replace('\u2018', '\'').Replace('\u2019', '\'')
            .Trim();
        s = PrefixRx().Replace(s, "");
        while (s.EndsWith('`')) s = s[..^1];
        s = s.Trim();
        var callMatch = CallRx().Match(s);
        if (callMatch.Success)
            s = callMatch.Groups[1].Value + " " + callMatch.Groups[2].Value;
        return s;
    }

    public static ParseResult? Parse(string line, int? width = null, int? height = null)
    {
        var s = Clean(line);
        if (s.Length == 0 || s.StartsWith('#') || s.StartsWith("//", StringComparison.Ordinal)) return null;
        var vm = VerbRx().Match(s);
        if (!vm.Success) return null;
        var rawVerb = vm.Groups[1].Value;
        if (vm.Index + vm.Length < s.Length && char.IsDigit(s[vm.Index + vm.Length])) return null;
        var rest = s[(vm.Index + vm.Length)..].Trim();
        var verb = VerbAliases.TryGetValue(rawVerb, out var alias) ? alias : rawVerb.ToLowerInvariant();
        if (verb == "ink")
        {
            var sub = VerbRx().Match(rest);
            if (!sub.Success) return new ParseResult(s, null, "bad_command: ink needs a shape");
            var subVerb = VerbAliases.TryGetValue(sub.Groups[1].Value, out var sa) ? sa : sub.Groups[1].Value.ToLowerInvariant();
            if (!DrawVerbs.Contains(subVerb)) return new ParseResult(s, null, $"bad_command: unknown ink shape {subVerb}");
            verb = subVerb;
            rest = rest[(sub.Index + sub.Length)..].Trim();
        }

        if (DrawVerbs.Contains(verb))
        {
            if (verb == "clear") return new ParseResult(s, new ClearInkCmd(), null);
            var (spec, err) = DrawParser.Parse(verb, rest);
            return spec != null ? new ParseResult(s, new DrawCmd(spec), null) : new ParseResult(s, null, err ?? "bad_command");
        }

        bool InBounds(int x, int y) =>
            width.HasValue && height.HasValue ? (x >= 0 && x < width.Value && y >= 0 && y < height.Value) : (x >= 0 && y >= 0);

        ParseResult Ok(ParsedCommand c) => new(s, c, null);
        ParseResult Bad(string e) => new(s, null, $"bad_command: {e}");

        var tokens = Tokenize(rest);

        switch (verb)
        {
            case "move":
                if (tokens is not { Count: >= 2 } || !TryParseInt(tokens[0], out var mx) || !TryParseInt(tokens[1], out var my))
                    return Bad("move expects X Y");
                return InBounds(mx, my) ? Ok(new MoveCmd(mx, my)) : Bad("coordinates out of bounds");

            case "click":
                if (tokens is { Count: >= 1 } && TryParseElementRef(tokens[0], out var cn))
                    return Ok(new PressElementCmd(cn));
                if (tokens is not { Count: >= 2 } || !TryParseInt(tokens[0], out var cx) || !TryParseInt(tokens[1], out var cy))
                    return Bad("click expects X Y or #N");
                if (!InBounds(cx, cy)) return Bad("coordinates out of bounds");
                var btn = rawVerb.Equals("rightclick", StringComparison.OrdinalIgnoreCase) || rawVerb.Equals("right_click", StringComparison.OrdinalIgnoreCase)
                    ? MouseButton.Right : MouseButton.Left;
                int count = 1;
                foreach (var tok in tokens.Skip(2))
                {
                    var tl = tok.ToLowerInvariant();
                    if (tl is "left" or "right" or "middle") btn = tl == "right" ? MouseButton.Right : tl == "middle" ? MouseButton.Middle : MouseButton.Left;
                    else if (tl.StartsWith('x') && int.TryParse(tl[1..], out var rep) && rep is >= 1 and <= 5) count = rep;
                }
                return Ok(new ClickCmd(cx, cy, btn, count));

            case "double":
                if (tokens is not { Count: >= 2 } || !TryParseInt(tokens[0], out var dx) || !TryParseInt(tokens[1], out var dy))
                    return Bad("double expects X Y");
                return InBounds(dx, dy) ? Ok(new DoubleCmd(dx, dy)) : Bad("coordinates out of bounds");

            case "drag":
                if (tokens is not { Count: >= 4 } || !TryParseInt(tokens[0], out var x1) || !TryParseInt(tokens[1], out var y1) ||
                    !TryParseInt(tokens[2], out var x2) || !TryParseInt(tokens[3], out var y2))
                    return Bad("drag expects X1 Y1 X2 Y2");
                return InBounds(x1, y1) && InBounds(x2, y2) ? Ok(new DragCmd(x1, y1, x2, y2)) : Bad("coordinates out of bounds");

            case "scroll":
                if (tokens is not { Count: >= 4 } || !TryParseInt(tokens[0], out var sx) || !TryParseInt(tokens[1], out var sy) ||
                    !TryParseInt(tokens[2], out var sdx) || !TryParseInt(tokens[3], out var sdy))
                    return Bad("scroll expects X Y DX DY");
                return InBounds(sx, sy) ? Ok(new ScrollCmd(sx, sy, sdx, sdy)) : Bad("coordinates out of bounds");

            case "type":
                if (tokens is { Count: >= 2 } && TryParseElementRef(tokens[0], out var tn))
                {
                    var elText = Unquote(rest[tokens[0].Length..].Trim());
                    return elText.Length <= MaxTypeChars ? Ok(new TypeElementCmd(tn, elText)) : Bad("type text too long");
                }
                var typed = Unquote(rest);
                return typed.Length <= MaxTypeChars ? Ok(new TypeCmd(typed)) : Bad("type text too long");

            case "press":
                if (tokens is { Count: >= 1 } && TryParseElementRef(tokens[0], out var pn))
                    return Ok(new PressElementCmd(pn));
                if (tokens is not { Count: >= 1 }) return Bad("press expects KEY[+KEY] or #N");
                var combo = ParseCombo(tokens[0]);
                return combo.Length > 0 ? Ok(new PressCmd(combo)) : Bad("invalid key combo");

            case "hold":
                if (tokens is not { Count: >= 1 }) return Bad("hold expects KEY or mouse");
                if (tokens[0].Equals("mouse", StringComparison.OrdinalIgnoreCase))
                {
                    var mb = tokens.Count >= 2 && tokens[1].Equals("right", StringComparison.OrdinalIgnoreCase) ? MouseButton.Right
                        : tokens.Count >= 2 && tokens[1].Equals("middle", StringComparison.OrdinalIgnoreCase) ? MouseButton.Middle
                        : MouseButton.Left;
                    return Ok(new HoldMouseCmd(mb));
                }
                return Ok(new HoldKeyCmd(CanonicalKey(tokens[0])));

            case "release":
                if (tokens is not { Count: >= 1 }) return Bad("release expects KEY, mouse or all");
                if (tokens[0].Equals("mouse", StringComparison.OrdinalIgnoreCase)) return Ok(new ReleaseMouseCmd());
                return Ok(new ReleaseKeyCmd(CanonicalKey(tokens[0])));

            case "wait":
                if (tokens is not { Count: >= 1 } || !TryParseInt(tokens[0], out var ms)) return Bad("wait expects MS");
                return Ok(new WaitCmd(Math.Clamp(ms, 0, MaxWaitMs)));

            case "inspect":
                if (tokens is not { Count: >= 4 } || !TryParseInt(tokens[0], out var ix) || !TryParseInt(tokens[1], out var iy) ||
                    !TryParseInt(tokens[2], out var iw) || !TryParseInt(tokens[3], out var ih))
                    return Bad("inspect expects X Y W H");
                return Ok(new InspectCmd(ix, iy, iw, ih));

            case "copy":
                if (tokens is not { Count: >= 4 } || !TryParseInt(tokens[0], out var kx) || !TryParseInt(tokens[1], out var ky) ||
                    !TryParseInt(tokens[2], out var kw) || !TryParseInt(tokens[3], out var kh))
                    return Bad("copy expects X Y W H");
                return Ok(new CopyRegionCmd(kx, ky, kw, kh));

            case "focus":
                if (tokens is { Count: >= 1 } && TryParseElementRef(tokens[0], out var fn))
                    return Ok(new FocusElementCmd(fn));
                return Bad("focus expects #N");

            case "say":
                return Ok(new SayCmd(Unquote(rest)));

            case "done":
                return Ok(new DoneCmd(Unquote(rest)));

            case "note":
                return Ok(new NoteCmd(Unquote(rest)));

            case "open":
                var target = Unquote(rest).Trim();
                if (target.Length == 0 || target.Length > MaxOpenChars) return Bad("open expects a name or URL");
                return Ok(new OpenCmd(target));

            case "task":
                if (tokens is not { Count: >= 2 }) return Bad("task expects add/activate/done");
                var sub = tokens[0].ToLowerInvariant();
                if (sub == "add") return Ok(new TaskAddCmd(Unquote(rest[tokens[0].Length..].Trim())));
                if (sub == "activate" && TryParseInt(tokens[1], out var ta)) return Ok(new TaskActivateCmd(ta));
                if (sub == "done" && TryParseInt(tokens[1], out var td)) return Ok(new TaskDoneCmd(td));
                return Bad("unknown task action");

            case "point":
                if (tokens is { Count: >= 1 } && TryParseElementRef(tokens[0], out var ptn))
                    return Ok(new PointElementCmd(ptn, tokens.Count >= 2 ? Unquote(tokens[1]) : ""));
                if (tokens is { Count: >= 2 } && TryParseInt(tokens[0], out var ptx) && TryParseInt(tokens[1], out var pty))
                    return Ok(new PointAtCmd(ptx, pty, tokens.Count >= 3 ? Unquote(tokens[2]) : ""));
                return Bad("point expects X Y [\"label\"] or #N [\"label\"]");

            default:
                return null;
        }
    }

    public static string[] ParseCombo(string combo)
    {
        var s = Unquote(combo).Trim();
        if (s == "+") return ["="];
        var parts = s.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (s.EndsWith("++", StringComparison.Ordinal))
            parts = [.. parts, "="];
        return parts.Select(CanonicalKey).Where(p => p.Length > 0).ToArray();
    }

    [GeneratedRegex(@"^-?\d+(?:\.\d+)?$")]
    private static partial Regex NumberRx();

    [GeneratedRegex(@"^(?:[-*•>]+\s*|\d+[.)]\s+|`+)")]
    private static partial Regex PrefixRx();

    [GeneratedRegex(@"^([A-Za-z_]+)\((.*)\)\s*;?$")]
    private static partial Regex CallRx();

    [GeneratedRegex(@"^([A-Za-z_]+)")]
    private static partial Regex VerbRx();
}
