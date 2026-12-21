using System.Windows.Automation;
using Saathi.Windows.Core;

namespace Saathi.Windows.Platform;

public sealed record AxSnapshot(
    string TableId,
    string? AppName,
    List<AxElement> Elements,
    Dictionary<int, AutomationElement> LiveByN,
    List<int[]> Windows,
    int[] Frame,
    List<Rect> PasswordRectsScreen,
    bool Truncated);

/// <summary>
/// Windows UI Automation backend.
/// - Reads ONLY the bound target's windows in Private mode (never other apps).
/// - Password fields and everything under them are NEVER read, listed, or acted on;
///   their bounding rects are collected so ScreenCapture blacks them out.
/// - Background mode acts via UIA patterns (Invoke, Toggle, Select, Expand, Value, SetFocus).
/// </summary>
public sealed class UiAutomationBackend
{
    private const int MaxNodes = 3000;
    private const int MaxDepth = 40;
    private const int MaxElements = 150;
    private long _tableCounter;
    private AxSnapshot? _last;

    private static string MapRole(ControlType? ct)
    {
        if (ct == null) return "group";
        if (ct == ControlType.Button || ct == ControlType.SplitButton) return "button";
        if (ct == ControlType.Edit || ct == ControlType.Document) return "field";
        if (ct == ControlType.CheckBox) return "checkbox";
        if (ct == ControlType.RadioButton) return "radio";
        if (ct == ControlType.ComboBox) return "popup";
        if (ct == ControlType.Hyperlink) return "link";
        if (ct == ControlType.MenuItem) return "menuitem";
        if (ct == ControlType.Menu || ct == ControlType.MenuBar) return "menu";
        if (ct == ControlType.TabItem) return "tab";
        if (ct == ControlType.ListItem || ct == ControlType.TreeItem) return "row";
        if (ct == ControlType.Slider) return "slider";
        if (ct == ControlType.Text) return "text";
        if (ct == ControlType.Window) return "window";
        if (ct == ControlType.ToolBar) return "toolbar";
        if (ct == ControlType.List || ct == ControlType.Tree || ct == ControlType.DataGrid) return "list";
        if (ct == ControlType.Image) return "image";
        return "group";
    }

    private static bool IsActionableRole(string role) =>
        role is "button" or "field" or "checkbox" or "radio" or "popup" or "link" or "menuitem" or "tab" or "row" or "slider";

    private static bool IsTextField(string role) => role == "field";

    public AxSnapshot ReadTree(TargetBinding? target, double[] region, int frameW, int frameH, bool storeTable = true)
    {
        var tableId = $"t{Interlocked.Increment(ref _tableCounter)}";
        var elements = new List<AxElement>();
        var live = new Dictionary<int, AutomationElement>();
        var passwordRects = new List<Rect>();
        var windowRects = new List<int[]>();
        int visited = 0;
        bool truncated = false;
        string? appName = target?.Name;

        var targetWindows = new List<WindowEntry>();
        if (target != null)
        {
            targetWindows = WindowList.WindowsForTarget(target).Where(WindowList.IsAxWindow).ToList();
        }
        else
        {
            var fg = Win32.GetForegroundWindow();
            if (fg != IntPtr.Zero)
            {
                var cls = WindowList.GetClassName(fg);
                var (pid, inputHwnd) = WindowList.ResolveOwner(fg, cls);
                var start = WindowList.GetProcessStartTime(pid);
                if (start != null)
                {
                    var entry = WindowList.EnumerateVisible().FirstOrDefault(w => w.Hwnd == fg || w.InputHwnd == inputHwnd);
                    if (entry != null && WindowList.IsAxWindow(entry))
                    {
                        targetWindows.Add(entry);
                        appName = entry.ExeName;
                    }
                }
            }
        }

        var cacheReq = new CacheRequest();
        cacheReq.Add(AutomationElement.ControlTypeProperty);
        cacheReq.Add(AutomationElement.NameProperty);
        cacheReq.Add(AutomationElement.AutomationIdProperty);
        cacheReq.Add(AutomationElement.HelpTextProperty);
        cacheReq.Add(AutomationElement.IsEnabledProperty);
        cacheReq.Add(AutomationElement.IsPasswordProperty);
        cacheReq.Add(AutomationElement.ProcessIdProperty);
        cacheReq.Add(AutomationElement.BoundingRectangleProperty);
        cacheReq.Add(AutomationElement.ClassNameProperty);
        cacheReq.TreeScope = TreeScope.Element | TreeScope.Children;
        cacheReq.TreeFilter = Automation.ControlViewCondition;

        foreach (var w in targetWindows)
        {
            if (target != null && WindowList.GetProcessStartTime(target.Pid) != target.StartTime)
                break;
            windowRects.Add([
                MapX(w.Bounds.Left, region, frameW),
                MapY(w.Bounds.Top, region, frameH),
                MapW(w.Bounds.Width, region, frameW),
                MapH(w.Bounds.Height, region, frameH)
            ]);
            try
            {
                var root = AutomationElement.FromHandle(w.InputHwnd);
                if (root == null) continue;
                Walk(root, target?.Pid, false, 0, null, null, null);
            }
            catch { }
        }

        // Collect focused password rect as best-effort blackout in full-screen mode too
        if (target == null)
        {
            try
            {
                var focused = AutomationElement.FocusedElement;
                if (focused != null && focused.Current.IsPassword)
                {
                    var r = focused.Current.BoundingRectangle;
                    if (!r.IsEmpty && r.Width > 0 && r.Height > 0)
                        passwordRects.Add(r);
                }
            }
            catch { }
        }

        void Walk(AutomationElement el, uint? allowedPid, bool underPassword, int depth, string? ancestor, string? dialog, string? layer)
        {
            if (visited >= MaxNodes || depth > MaxDepth) { truncated = true; return; }
            visited++;

            ControlType? ct;
            bool isPassword;
            int elPid;
            bool enabled;
            Rect rect;
            string name, autoId, help, cls;
            try
            {
                var c = el.Current;
                elPid = c.ProcessId;
                if (allowedPid.HasValue && elPid != (int)allowedPid.Value) return;
                ct = c.ControlType;
                isPassword = c.IsPassword;
                enabled = c.IsEnabled;
                rect = c.BoundingRectangle;
                name = c.Name ?? "";
                autoId = c.AutomationId ?? "";
                help = c.HelpText ?? "";
                cls = c.ClassName ?? "";
            }
            catch
            {
                return;
            }

            if (isPassword || underPassword)
            {
                // NEVER read value, name, or children of a password field! Only mask its bounding rect.
                if (isPassword && !rect.IsEmpty && rect.Width > 0 && rect.Height > 0)
                    passwordRects.Add(rect);
                return;
            }

            var role = MapRole(ct);
            var nextLayer = layer;
            var nextDialog = dialog;
            if (role == "menu" || cls.Contains("Popup", StringComparison.OrdinalIgnoreCase)) nextLayer ??= "menu";
            if (cls.Contains("Dialog", StringComparison.OrdinalIgnoreCase) || cls.Contains("#32770", StringComparison.Ordinal))
            {
                nextLayer ??= "dialog";
                if (nextDialog == null && name.Length > 0) nextDialog = name.Length > 120 ? name[..120] : name;
            }

            if (IsActionableRole(role) && !rect.IsEmpty && rect.Width > 2 && rect.Height > 2 && elements.Count < MaxElements)
            {
                string? val = null;
                if (IsTextField(role))
                {
                    try
                    {
                        if (el.TryGetCurrentPattern(ValuePattern.Pattern, out var vpObj) && vpObj is ValuePattern vp)
                        {
                            var v = vp.Current.Value ?? "";
                            val = v.Length > 200 ? v[..200] : v;
                        }
                    }
                    catch { }
                }

                int fx = MapX(rect.Left, region, frameW);
                int fy = MapY(rect.Top, region, frameH);
                int fw = MapW(rect.Width, region, frameW);
                int fh = MapH(rect.Height, region, frameH);
                if (fx + fw > 0 && fy + fh > 0 && fx < frameW && fy < frameH)
                {
                    int n = elements.Count + 1;
                    elements.Add(new AxElement
                    {
                        N = n,
                        Role = role,
                        Title = name.Length > 0 ? Clip(name, 200) : null,
                        Id = autoId.Length > 0 ? Clip(autoId, 120) : null,
                        Help = help.Length > 0 ? Clip(help, 160) : null,
                        Value = val,
                        Enabled = enabled,
                        Ancestor = string.IsNullOrEmpty(name) ? ancestor : null,
                        Dialog = nextDialog,
                        Layer = nextLayer,
                        X = Math.Max(0, fx),
                        Y = Math.Max(0, fy),
                        W = Math.Max(1, fw),
                        H = Math.Max(1, fh)
                    });
                    live[n] = el;
                }
            }
            else if (elements.Count >= MaxElements)
            {
                truncated = true;
            }

            var nextAncestor = !string.IsNullOrWhiteSpace(name) && role != "window" ? Clip(name, 100) : ancestor;
            try
            {
                var children = el.FindAll(TreeScope.Children, Automation.ControlViewCondition);
                for (int i = 0; i < children.Count; i++)
                {
                    if (visited >= MaxNodes) { truncated = true; break; }
                    Walk(children[i], allowedPid, false, depth + 1, nextAncestor, nextDialog, nextLayer);
                }
            }
            catch { }
        }

        // Put open menus/dialogs first while preserving numbering
        var snapshot = new AxSnapshot(tableId, appName, elements, live, windowRects, [frameW, frameH], passwordRects, truncated);
        if (storeTable) _last = snapshot;
        return snapshot;
    }

    public AxFocusState? ReadFocus(TargetBinding? bound, string? afterCmd)
    {
        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused == null) return null;
            var cur = focused.Current;
            if (bound != null && cur.ProcessId != (int)bound.Pid) return null;
            if (cur.IsPassword)
                return new AxFocusState { Role = "password", Title = "password field", AfterCmd = afterCmd };
            return new AxFocusState
            {
                Role = MapRole(cur.ControlType),
                Title = Clip(cur.Name ?? "", 120),
                AfterCmd = afterCmd
            };
        }
        catch
        {
            return null;
        }
    }

    public AxElement? LookupElement(int n) => _last?.Elements.FirstOrDefault(e => e.N == n);

    public (bool Ok, string? Via, string? Error) ActOnElement(
        int n,
        string action,
        string? text,
        TargetBinding? target,
        bool background)
    {
        if (_last == null || !_last.LiveByN.TryGetValue(n, out var el))
            return (false, null, "stale_target");

        try
        {
            var cur = el.Current;
            if (target != null && cur.ProcessId != (int)target.Pid)
                return (false, null, "off_target_element");
            if (cur.IsPassword)
                return (false, null, "bad_command: refusing to act on a password field");
            if (!cur.IsEnabled)
                return (false, null, "element_disabled");

            switch (action)
            {
                case "focus":
                    if (background) return (false, null, "background_focus: focusing steals the active window; switch to Drive mode");
                    el.SetFocus();
                    return (true, "ax-focus", null);

                case "press":
                    if (el.TryGetCurrentPattern(InvokePattern.Pattern, out var inv) && inv is InvokePattern ip)
                    {
                        ip.Invoke();
                        return (true, "ax-press", null);
                    }
                    if (el.TryGetCurrentPattern(TogglePattern.Pattern, out var tog) && tog is TogglePattern tp)
                    {
                        tp.Toggle();
                        return (true, "ax-press", null);
                    }
                    if (el.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var sel) && sel is SelectionItemPattern sp)
                    {
                        sp.Select();
                        return (true, "ax-press", null);
                    }
                    if (el.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var exp) && exp is ExpandCollapsePattern ep)
                    {
                        ep.Expand();
                        return (true, "ax-press", null);
                    }
                    if (!background)
                    {
                        el.SetFocus();
                        return (true, "ax-focus", null);
                    }
                    return (false, null, "background_focus: element has no background invoke pattern");

                case "type":
                    if (el.TryGetCurrentPattern(ValuePattern.Pattern, out var valObj) && valObj is ValuePattern vp)
                    {
                        if (vp.Current.IsReadOnly) return (false, null, "bad_command: the field is read-only");
                        vp.SetValue(text ?? "");
                        return (true, "ax-value", null);
                    }
                    return (false, null, "stale_target");

                default:
                    return (false, null, "bad_command");
            }
        }
        catch (ElementNotAvailableException)
        {
            return (false, null, "stale_target");
        }
        catch (Exception ex)
        {
            return (false, null, $"uia: {ex.Message}");
        }
    }

    public List<Rect> GetPasswordRects(TargetBinding? target)
    {
        var rects = new List<Rect>();
        try
        {
            if (target != null)
            {
                var cond = new PropertyCondition(AutomationElement.IsPasswordProperty, true);
                foreach (var w in WindowList.WindowsForTarget(target))
                {
                    var root = AutomationElement.FromHandle(w.InputHwnd);
                    var found = root.FindAll(TreeScope.Subtree, cond);
                    for (int i = 0; i < found.Count; i++)
                    {
                        var r = found[i].Current.BoundingRectangle;
                        if (!r.IsEmpty && r.Width > 0 && r.Height > 0) rects.Add(r);
                    }
                }
            }
            else
            {
                var focused = AutomationElement.FocusedElement;
                if (focused != null && focused.Current.IsPassword)
                {
                    var r = focused.Current.BoundingRectangle;
                    if (!r.IsEmpty && r.Width > 0 && r.Height > 0) rects.Add(r);
                }
            }
        }
        catch { }
        return rects;
    }

    private static int MapX(double sx, double[] region, int fw) =>
        region[2] <= 0 ? 0 : (int)Math.Round((sx - region[0]) / region[2] * fw);
    private static int MapY(double sy, double[] region, int fh) =>
        region[3] <= 0 ? 0 : (int)Math.Round((sy - region[1]) / region[3] * fh);
    private static int MapW(double sw, double[] region, int fw) =>
        region[2] <= 0 ? 0 : (int)Math.Round(sw / region[2] * fw);
    private static int MapH(double sh, double[] region, int fh) =>
        region[3] <= 0 ? 0 : (int)Math.Round(sh / region[3] * fh);
    private static string Clip(string s, int max) => s.Length > max ? s[..max] : s;
}
