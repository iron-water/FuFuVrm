using System.Numerics;

namespace FuFuVrm;

[Flags]
public enum DrivePart
{
    None = 0, Root = 1, Torso = 2, Head = 4, Face = 8, Gaze = 16,
    LeftArm = 32, RightArm = 64, LeftLeg = 128, RightLeg = 256,
    Arms = LeftArm | RightArm, Legs = LeftLeg | RightLeg,
    All = Root | Torso | Head | Face | Gaze | Arms | Legs
}

/// <summary>Absolute local orientation in the target rig's parent space, quaternion XYZW.</summary>
[method: System.Text.Json.Serialization.JsonConstructor]
public readonly record struct DriveBone(HumanoidBone Bone, Quaternion Rotation);
[method: System.Text.Json.Serialization.JsonConstructor]
public readonly record struct DriveExpression(string Name, float Weight);
/// <summary>Planar world velocity (m/s) and desired facing, controlled as a single root lease.</summary>
[method: System.Text.Json.Serialization.JsonConstructor]
public readonly record struct DriveWalk(Vector3 Velocity, float FacingDegrees);

/// <summary>
/// Sparse, versioned update. Times are microseconds on the receiving session's monotonic timeline.
/// Missing fields retain their previous lease; an explicit zero sets zero. Release removes only this
/// source's leases for those parts. World space is right-handed, Y up, distances in meters.
/// </summary>
public sealed record DriveFrame(long Session, long Turn, string Source, long Sequence, long AtUs)
{
    public int Version { get; init; } = 1;
    public int HoldUs { get; init; } = 250_000;
    public int Priority { get; init; }
    public float Weight { get; init; } = 1f;
    public DrivePart Parts { get; init; } = DrivePart.All;
    public DrivePart Release { get; init; }
    public DriveBone[] Bones { get; init; } = [];
    public DriveExpression[] Expressions { get; init; } = [];
    public Vector3? GazeWorld { get; init; }
    public Vector3? RootWorld { get; init; }
    public float? YawDegrees { get; init; }
    public DriveWalk? Walk { get; init; }
    public float? LeftContact { get; init; }
    public float? RightContact { get; init; }
}

public enum DriveStatus
{
    Began, Queued, Applied, Partial, Completed, Cancelled, Disconnected,
    WrongTurn, Stale, Expired, Unsupported, Invalid, Full, TimedOut
}

public readonly record struct DriveReceipt(long Session, long Turn, string Source, long Sequence,
    long TimeUs, DriveStatus Status, int SkippedChannels = 0);

public readonly record struct DriveState(long Session, long Turn, bool Open, long TimeUs, int Pending,
    int ActiveChannels, long Applied, long Dropped, long LostReceipts, Vector3 RootWorld,
    float YawDegrees, Vector3? HeadWorld, Vector3? LeftHandWorld, Vector3? RightHandWorld,
    long PlaybackFailures, double SpeechSeconds, long SkippedTimeUs);

/// <summary>Translate sender stamps using a request/response clock sample, not wall-clock dates.</summary>
public readonly record struct DriveClockSample(long SentUs, long ReceivedUs, long ReceiverTimeUs)
{
    public long UncertaintyUs => checked(ReceivedUs - SentUs + 1) / 2;
    public long ToReceiver(long senderStampUs)
    {
        if (SentUs < 0 || ReceivedUs < SentUs || ReceiverTimeUs < 0 || senderStampUs < 0)
            throw new ArgumentOutOfRangeException(nameof(senderStampUs));
        return checked(senderStampUs - (SentUs + (ReceivedUs - SentUs) / 2) + ReceiverTimeUs);
    }
}
