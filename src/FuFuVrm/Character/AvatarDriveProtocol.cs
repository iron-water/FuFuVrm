using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FuFuVrm;

/// <summary>
/// UTF-8 JSON lines over caller-owned redirected streams. No listener or implicit wall clock.
/// Send ticks for headless replay only. A window host calls Handle with allowTicks=false instead.
/// </summary>
public sealed class AvatarDriveProtocol(CharacterController controller, bool allowTicks = false)
{
    public const int MaxLineBytes = 64 * 1024;
    private readonly CharacterController _controller = controller ?? throw new ArgumentNullException(nameof(controller));
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        IncludeFields = true,
        MaxDepth = 16,
        NumberHandling = JsonNumberHandling.Strict,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new WireBoneConverter(), new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    // Skip an unfamiliar joint without dropping the rest of a sparse frame. Missing names and
    // numeric node IDs are malformed, never a request for the first enum member (hips).
    private sealed class WireBoneConverter : JsonConverter<HumanoidBone>
    {
        public override HumanoidBone Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String || reader.GetString() is not { Length: > 0 and <= 128 } name ||
                string.IsNullOrWhiteSpace(name)) throw new JsonException("Expected a bone name.");
            return HumanoidBoneNames.TryParse(name, out var bone) ? bone : (HumanoidBone)(-1);
        }

        public override void Write(Utf8JsonWriter writer, HumanoidBone value, JsonSerializerOptions options) =>
            writer.WriteStringValue(HumanoidBoneNames.ToVrmCamelCase(value));
    }

    private sealed record Request(string Op, long Session = 0, long Turn = 0, DriveFrame? Frame = null,
        int Steps = 1, Vector3? Origin = null, Vector3? Direction = null, int Version = 1);

    public string Handle(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > MaxLineBytes) return Error("tooLarge");
        Request? request;
        try { request = JsonSerializer.Deserialize<Request>(utf8, Json); }
        catch (JsonException) { return Error("invalidJson"); }
        if (request is null || request.Version != 1) return Error("unsupported");
        var drive = _controller.Drive;
        object? payload = null;
        var ok = true;
        switch (request.Op)
        {
            case "capabilities":
                var doc = _controller.Runtime.Document;
                payload = new { bones = doc.HumanoidBones.Keys, expressions = doc.Expressions.Keys,
                    allowTicks, rate = 60, maxHoldUs = AvatarDrive.MaxHoldUs, maxPending = AvatarDrive.MaxPending };
                break;
            case "begin": ok = drive.BeginTurn(request.Session, request.Turn); break;
            case "cancel": ok = drive.Cancel(request.Session, request.Turn); break;
            case "complete": ok = drive.Complete(request.Session, request.Turn); break;
            case "disconnect": ok = drive.Disconnect(request.Session, request.Turn); break;
            case "frame" when request.Frame is { } frame:
                var status = drive.Submit(frame);
                payload = status;
                ok = status == DriveStatus.Queued;
                break;
            case "tick" when allowTicks && request.Steps is >= 1 and <= 600:
                for (int i = 0; i < request.Steps; i++) _controller.Step(1f / 60);
                break;
            case "state": break;
            case "hit" when request.Origin is { } origin && request.Direction is { } direction &&
                VrmMath.IsFinite(origin) && VrmMath.IsFinite(direction) && direction.LengthSquared() > 1e-12f:
                var result = CharacterHitTester.HitTestRay(_controller.Runtime.Pose, origin, direction);
                // The legacy miss sentinel uses infinity. Do not put it on a JSON wire.
                payload = new { result.Hit, result.Part, result.WorldPoint, distance = result.Hit ? (float?)result.RayDistance : null };
                break;
            default: return Error("invalidCommand");
        }
        var receipts = new List<DriveReceipt>();
        while (drive.TryReadReceipt(out var receipt)) receipts.Add(receipt);
        return JsonSerializer.Serialize(new { version = 1, ok, state = drive.Snapshot(), receipts, payload }, Json);
    }

    private static string Error(string code) => JsonSerializer.Serialize(new { version = 1, ok = false, code }, Json);

    public static int Run(Stream input, TextWriter output, CharacterController controller)
    {
        var bridge = new AvatarDriveProtocol(controller, allowTicks: true);
        try
        {
            PumpAsync(input, output, frame => new ValueTask<string>(bridge.Handle(frame.Span))).GetAwaiter().GetResult();
            return 0;
        }
        finally
        {
            var drive = controller.Drive;
            drive.Disconnect(drive.Session, drive.Turn);
        }
    }

    /// <summary>Wait for each reply before accepting another command. marshal must execute Handle on the host thread.</summary>
    public static async Task PumpAsync(Stream input, TextWriter output, Func<ReadOnlyMemory<byte>, ValueTask<string>> marshal,
        CancellationToken token = default)
    {
        var line = new byte[MaxLineBytes];
        var chunk = new byte[4096];
        var count = 0;
        var over = false;
        async ValueTask Reply()
        {
            if (over || count > 0)
            {
                var reply = over ? Error("tooLarge") : await marshal(line.AsMemory(0, count)).ConfigureAwait(false);
                await output.WriteLineAsync(reply.AsMemory(), token).ConfigureAwait(false);
                await output.FlushAsync(token).ConfigureAwait(false);
            }
            count = 0;
            over = false;
        }
        int read;
        while ((read = await input.ReadAsync(chunk.AsMemory(), token).ConfigureAwait(false)) != 0)
            for (var i = 0; i < read; i++)
            {
                if (chunk[i] == '\n') await Reply().ConfigureAwait(false);
                else if (count == line.Length) over = true;
                else line[count++] = chunk[i];
            }
        await Reply().ConfigureAwait(false);
    }
}
