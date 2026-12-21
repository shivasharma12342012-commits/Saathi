using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Saathi.Windows.Core;

/// <summary>
/// Wire types matching protocol/saathi-protocol.v1.json exactly.
/// </summary>
public static class Protocol
{
    public const string DefaultBrainUrl = "ws://127.0.0.1:8765/v1/session";
    public const string ClientName = "Saathi-Windows/0.3";
    public const string Platform = "windows";

    public static readonly string[] DefaultCapabilities =
        ["ax.query", "ax.elements", "live", "voice.out", "draw", "draw.visible", "routines"];

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    public static string EncodeEnvelope(string type, string? session, double ts, object data, string? id = null)
    {
        var env = new JsonObject
        {
            ["type"] = type,
            ["ts"] = Math.Max(0, ts),
            ["data"] = JsonSerializer.SerializeToNode(data, JsonOptions) ?? new JsonObject()
        };
        if (id != null) env["id"] = id;
        if (session != null) env["session"] = session;
        return env.ToJsonString();
    }

    public static (string Type, string? Id, string? Session, double Ts, JsonElement Data)? DecodeEnvelope(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (!root.TryGetProperty("type", out var typeProp) || typeProp.ValueKind != JsonValueKind.String) return null;
        if (!root.TryGetProperty("data", out var dataProp) || dataProp.ValueKind != JsonValueKind.Object) return null;
        string? id = root.TryGetProperty("id", out var idP) && idP.ValueKind == JsonValueKind.String ? idP.GetString() : null;
        string? session = root.TryGetProperty("session", out var sP) && sP.ValueKind == JsonValueKind.String ? sP.GetString() : null;
        double ts = root.TryGetProperty("ts", out var tsP) && tsP.ValueKind == JsonValueKind.Number ? tsP.GetDouble() : 0;
        return (typeProp.GetString()!, id, session, ts, dataProp.Clone());
    }
}

public enum MediaKind : byte
{
    Jpeg = 0x01,
    Pcm16 = 0x02,
    Voice = 0x03
}

/// <summary>
/// Binary media frame: [1 byte kind][8 bytes float64 ts][4 bytes uint32 seq][payload],
/// big-endian header (Python struct.pack(">BdI", ...)), little-endian PCM16 payload.
/// </summary>
public readonly record struct MediaFrame(MediaKind Kind, double Ts, uint Seq, byte[] Payload)
{
    public const int HeaderSize = 13;

    public byte[] Encode()
    {
        var buf = new byte[HeaderSize + Payload.Length];
        buf[0] = (byte)Kind;
        BinaryPrimitives.WriteDoubleBigEndian(buf.AsSpan(1, 8), Ts);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(9, 4), Seq);
        Buffer.BlockCopy(Payload, 0, buf, HeaderSize, Payload.Length);
        return buf;
    }

    public static bool TryDecode(ReadOnlySpan<byte> data, out MediaFrame frame)
    {
        frame = default;
        if (data.Length < HeaderSize) return false;
        byte k = data[0];
        if (k is not (1 or 2 or 3)) return false;
        double ts = BinaryPrimitives.ReadDoubleBigEndian(data.Slice(1, 8));
        uint seq = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(9, 4));
        frame = new MediaFrame((MediaKind)k, ts, seq, data.Slice(HeaderSize).ToArray());
        return true;
    }
}

public sealed class DisplayInfo
{
    [JsonPropertyName("id")] public uint Id { get; set; }
    [JsonPropertyName("width_pt")] public double WidthPt { get; set; }
    [JsonPropertyName("height_pt")] public double HeightPt { get; set; }
    [JsonPropertyName("scale")] public double Scale { get; set; } = 1.0;
    [JsonPropertyName("origin")] public double[] Origin { get; set; } = [0, 0];

    [JsonIgnore] public int Left { get; set; }
    [JsonIgnore] public int Top { get; set; }
    [JsonIgnore] public int WidthPx { get; set; }
    [JsonIgnore] public int HeightPx { get; set; }
    [JsonIgnore] public bool IsPrimary { get; set; }
    [JsonIgnore] public IntPtr Handle { get; set; }
}

public sealed class SessionCreate
{
    [JsonPropertyName("client")] public string Client { get; set; } = Protocol.ClientName;
    [JsonPropertyName("displays")] public List<DisplayInfo> Displays { get; set; } = [];
    [JsonPropertyName("modes")] public List<string> Modes { get; set; } = ["dry-run", "background", "drive", "guide"];
    [JsonPropertyName("mode")] public string Mode { get; set; } = "dry-run";
    [JsonPropertyName("input_backend")] public string InputBackend { get; set; } = "win32";
    [JsonPropertyName("target_app")] public string? TargetApp { get; set; }
    [JsonPropertyName("capabilities")] public List<string> Capabilities { get; set; } = [.. Protocol.DefaultCapabilities];
    [JsonPropertyName("drive_consent")] public bool DriveConsent { get; set; }
    [JsonPropertyName("capture")] public string Capture { get; set; } = "screen";
    [JsonPropertyName("confirmations")] public bool Confirmations { get; set; } = true;
    [JsonPropertyName("platform")] public string Platform { get; set; } = Protocol.Platform;
    [JsonPropertyName("app_notes")] public bool AppNotes { get; set; } = true;
    [JsonPropertyName("owner_nonce")] public string? OwnerNonce { get; set; }
    [JsonPropertyName("owner_proof")] public string? OwnerProof { get; set; }
}

public sealed class SessionCreated
{
    [JsonPropertyName("session")] public string Session { get; set; } = "";
    [JsonPropertyName("brain")] public string Brain { get; set; } = "";
    [JsonPropertyName("provider")] public string? Provider { get; set; }
    [JsonPropertyName("decider")] public string? Decider { get; set; }
    [JsonPropertyName("stt")] public string? Stt { get; set; }
    [JsonPropertyName("routines")] public bool? Routines { get; set; }
    [JsonPropertyName("voice_local")] public bool? VoiceLocal { get; set; }
    [JsonPropertyName("owner_proof")] public string? OwnerProof { get; set; }
}

public sealed class CommandTarget
{
    [JsonPropertyName("x")] public double X { get; set; }
    [JsonPropertyName("y")] public double Y { get; set; }
    [JsonPropertyName("display")] public uint? Display { get; set; }
}

public sealed class ElementRef
{
    [JsonPropertyName("table")] public string Table { get; set; } = "";
    [JsonPropertyName("n")] public int N { get; set; }
}

public sealed class CommandImage
{
    [JsonPropertyName("png")] public string Png { get; set; } = "";
    [JsonPropertyName("width")] public int? Width { get; set; }
    [JsonPropertyName("height")] public int? Height { get; set; }
}

public sealed class WireCommand
{
    [JsonPropertyName("cmd_id")] public string CmdId { get; set; } = "";
    [JsonPropertyName("line")] public string Line { get; set; } = "";
    [JsonPropertyName("seq")] public uint? Seq { get; set; }
    [JsonPropertyName("frame_seq")] public uint? FrameSeq { get; set; }
    [JsonPropertyName("mode")] public string? Mode { get; set; }
    [JsonPropertyName("target")] public CommandTarget? Target { get; set; }
    [JsonPropertyName("element")] public ElementRef? Element { get; set; }
    [JsonPropertyName("ax_only")] public bool? AxOnly { get; set; }
    [JsonPropertyName("image")] public CommandImage? Image { get; set; }
}

public sealed class CommandsEvent
{
    [JsonPropertyName("cmds")] public List<WireCommand> Cmds { get; set; } = [];
    [JsonPropertyName("turn")] public string? Turn { get; set; }
    [JsonPropertyName("frame_seq")] public uint? FrameSeq { get; set; }
}

public sealed class CommandResult
{
    [JsonPropertyName("cmd_id")] public string CmdId { get; set; } = "";
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("at")] public double At { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
    [JsonPropertyName("observed")] public Dictionary<string, object?>? Observed { get; set; }
}

public sealed class SafetyEvent
{
    [JsonPropertyName("cmd_id")] public string CmdId { get; set; } = "";
    [JsonPropertyName("risk")] public double? Risk { get; set; }
    [JsonPropertyName("outcome")] public string? Outcome { get; set; }
    [JsonPropertyName("reason")] public string? Reason { get; set; }
    [JsonPropertyName("target")] public CommandTarget? Target { get; set; }
    [JsonPropertyName("frame_seq")] public uint? FrameSeq { get; set; }
    [JsonPropertyName("withdrawn")] public bool? Withdrawn { get; set; }
}

public sealed class ConfirmRequest
{
    [JsonPropertyName("confirm_id")] public string ConfirmId { get; set; } = "";
    [JsonPropertyName("cmd_id")] public string? CmdId { get; set; }
    [JsonPropertyName("summary")] public string Summary { get; set; } = "";
    [JsonPropertyName("countdown_s")] public double CountdownS { get; set; } = 10;
}

public sealed class ConfirmReply
{
    [JsonPropertyName("confirm_id")] public string ConfirmId { get; set; } = "";
    [JsonPropertyName("approved")] public bool Approved { get; set; }
}

public sealed class LabelUpdated
{
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("detail")] public string? Detail { get; set; }
}

public sealed class SayEvent
{
    [JsonPropertyName("text")] public string Text { get; set; } = "";
}

public sealed class InkDraw
{
    [JsonPropertyName("shape")] public string Shape { get; set; } = "";
    [JsonPropertyName("params")] public JsonObject Params { get; set; } = [];
    [JsonPropertyName("color")] public string? Color { get; set; }
    [JsonPropertyName("ttl_ms")] public int? TtlMs { get; set; }
}

public sealed class TaskUpdated
{
    [JsonPropertyName("task_id")] public JsonElement TaskId { get; set; }
    [JsonPropertyName("state")] public string State { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("notes")] public JsonElement? Notes { get; set; }
    [JsonPropertyName("origin")] public string? Origin { get; set; }

    [JsonIgnore]
    public string TaskIdString => TaskId.ValueKind switch
    {
        JsonValueKind.String => TaskId.GetString() ?? "",
        JsonValueKind.Number => TaskId.GetRawText(),
        _ => ""
    };

    [JsonIgnore]
    public List<string> NotesList
    {
        get
        {
            if (Notes is not { } n) return [];
            if (n.ValueKind == JsonValueKind.String)
            {
                var s = n.GetString();
                return string.IsNullOrEmpty(s) ? [] : [s];
            }
            if (n.ValueKind == JsonValueKind.Array)
                return n.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList();
            return [];
        }
    }
}

public sealed class ClockReport
{
    [JsonPropertyName("cmd_id")] public string CmdId { get; set; } = "";
    [JsonPropertyName("obs")] public double? Obs { get; set; }
    [JsonPropertyName("net")] public double? Net { get; set; }
    [JsonPropertyName("inf")] public double? Inf { get; set; }
    [JsonPropertyName("line")] public double? Line { get; set; }
    [JsonPropertyName("disp")] public double? Disp { get; set; }
    [JsonPropertyName("app")] public double? App { get; set; }
    [JsonPropertyName("fb")] public double? Fb { get; set; }
}

public sealed class ErrorEvent
{
    [JsonPropertyName("code")] public string Code { get; set; } = "";
    [JsonPropertyName("message")] public string Message { get; set; } = "";
    [JsonPropertyName("speech_fallback")] public bool? SpeechFallback { get; set; }
}

public sealed class LiveState
{
    [JsonPropertyName("on")] public bool On { get; set; }
    [JsonPropertyName("provider")] public string? Provider { get; set; }
    [JsonPropertyName("fps")] public double? Fps { get; set; }
    [JsonPropertyName("audio_rate")] public int? AudioRate { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
}

public sealed class LiveTranscript
{
    [JsonPropertyName("role")] public string Role { get; set; } = "";
    [JsonPropertyName("text")] public string Text { get; set; } = "";
    [JsonPropertyName("final")] public bool? Final { get; set; }
}

public sealed class LiveActivity
{
    [JsonPropertyName("who")] public string Who { get; set; } = "";
    [JsonPropertyName("active")] public bool Active { get; set; }
    [JsonPropertyName("interrupted")] public bool? Interrupted { get; set; }
}

public sealed class AxQuery
{
    [JsonPropertyName("query_id")] public string QueryId { get; set; } = "";
    [JsonPropertyName("app")] public string? App { get; set; }
}

public sealed class AxElement
{
    [JsonPropertyName("n")] public int? N { get; set; }
    [JsonPropertyName("role")] public string Role { get; set; } = "";
    [JsonPropertyName("title")] public string? Title { get; set; }
    [JsonPropertyName("label")] public string? Label { get; set; }
    [JsonPropertyName("placeholder")] public string? Placeholder { get; set; }
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("value")] public string? Value { get; set; }
    [JsonPropertyName("enabled")] public bool? Enabled { get; set; }
    [JsonPropertyName("help")] public string? Help { get; set; }
    [JsonPropertyName("ancestor")] public string? Ancestor { get; set; }
    [JsonPropertyName("dialog")] public string? Dialog { get; set; }
    [JsonPropertyName("layer")] public string? Layer { get; set; }
    [JsonPropertyName("x")] public int X { get; set; }
    [JsonPropertyName("y")] public int Y { get; set; }
    [JsonPropertyName("w")] public int W { get; set; }
    [JsonPropertyName("h")] public int H { get; set; }
}

public sealed class AxResult
{
    [JsonPropertyName("query_id")] public string QueryId { get; set; } = "";
    [JsonPropertyName("app")] public string? App { get; set; }
    [JsonPropertyName("elements")] public List<AxElement> Elements { get; set; } = [];
    [JsonPropertyName("windows")] public List<int[]>? Windows { get; set; }
    [JsonPropertyName("frame")] public int[]? Frame { get; set; }
}

public sealed class AxElements
{
    [JsonPropertyName("table")] public string Table { get; set; } = "";
    [JsonPropertyName("frame_seq")] public uint FrameSeq { get; set; }
    [JsonPropertyName("frame")] public int[] Frame { get; set; } = [0, 0];
    [JsonPropertyName("elements")] public List<AxElement>? Elements { get; set; }
    [JsonPropertyName("truncated")] public bool? Truncated { get; set; }
    [JsonPropertyName("unchanged")] public bool? Unchanged { get; set; }
}

public sealed class PointerState
{
    [JsonPropertyName("x")] public double X { get; set; }
    [JsonPropertyName("y")] public double Y { get; set; }
}

public sealed class AxFocusState
{
    [JsonPropertyName("role")] public string Role { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("context")] public string? Context { get; set; }
    [JsonPropertyName("after_cmd")] public string? AfterCmd { get; set; }
}

public sealed class ClientState
{
    [JsonPropertyName("held")] public List<string> Held { get; set; } = [];
    [JsonPropertyName("frontmost_app")] public string? FrontmostApp { get; set; }
    [JsonPropertyName("pointer")] public PointerState Pointer { get; set; } = new();
    [JsonPropertyName("drive_consent")] public bool? DriveConsent { get; set; }
    [JsonPropertyName("ax_focus")] public AxFocusState? AxFocus { get; set; }
    [JsonPropertyName("frames_held")] public string? FramesHeld { get; set; }
    [JsonPropertyName("frames_held_since")] public double? FramesHeldSince { get; set; }
}

public sealed class FrameMeta
{
    [JsonPropertyName("seq")] public uint Seq { get; set; }
    [JsonPropertyName("width")] public int Width { get; set; }
    [JsonPropertyName("height")] public int Height { get; set; }
    [JsonPropertyName("display")] public uint Display { get; set; }
    [JsonPropertyName("scale")] public double Scale { get; set; } = 1.0;
    [JsonPropertyName("changed_rect")] public int[]? ChangedRect { get; set; }
    [JsonPropertyName("region")] public double[]? Region { get; set; }
    [JsonPropertyName("windows")] public int? Windows { get; set; }
    [JsonPropertyName("captured")] public double? Captured { get; set; }
}

public sealed class InputTextAppend
{
    [JsonPropertyName("text")] public string Text { get; set; } = "";
    [JsonPropertyName("routine_only")] public bool? RoutineOnly { get; set; }
    [JsonPropertyName("replay")] public bool? Replay { get; set; }
    [JsonPropertyName("spoken")] public bool? Spoken { get; set; }
}

public sealed class LiveStart
{
    [JsonPropertyName("provider")] public string? Provider { get; set; }
    [JsonPropertyName("speak")] public bool? Speak { get; set; }
}

public sealed class MemorySet
{
    [JsonPropertyName("text")] public string Text { get; set; } = "";
}

public sealed class AnswerInsert
{
    [JsonPropertyName("text")] public string Text { get; set; } = "";
}

public sealed class DrawEvent
{
    [JsonPropertyName("kind")] public string Kind { get; set; } = "";
    [JsonPropertyName("ids")] public List<string>? Ids { get; set; }
    [JsonPropertyName("by")] public string? By { get; set; }
}

public sealed class InputNack
{
    [JsonPropertyName("scope")] public string Scope { get; set; } = "";
    [JsonPropertyName("cmd_ids")] public List<string> CmdIds { get; set; } = [];
    [JsonPropertyName("released")] public List<string> Released { get; set; } = [];
}
