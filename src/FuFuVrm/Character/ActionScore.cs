using System.Numerics;

namespace FuFuVrm;

// Mirrored coordinates: start in a T pose, +X outward, +Y up, +Z forward. All angles
// are degrees. Turn rolls the forearm, Wrist bends the hand, Curl closes the fingers.
internal readonly record struct ArmPose(float Elevation, float Forward, float Roll, float Flex,
    float Turn = 0, float Wrist = 0, float Curl = 0)
{
    internal static readonly ArmPose Rest = new(-73, -14, 1, 22, -6, -4, .18f);

    // Separate envelopes let the elbow and fingertips follow the shoulder rather than
    // treating an entire arm as one rigid pendulum.
    internal ArmPose Reach(float upper, float? lower = null, float? hand = null)
    {
        var elbow = lower ?? upper;
        var wrist = hand ?? elbow;
        return new(float.Lerp(Rest.Elevation, Elevation, upper), float.Lerp(Rest.Forward, Forward, upper),
            float.Lerp(Rest.Roll, Roll, upper), float.Lerp(Rest.Flex, Flex, elbow),
            float.Lerp(Rest.Turn, Turn, elbow), float.Lerp(Rest.Wrist, Wrist, wrist), float.Lerp(Rest.Curl, Curl, wrist));
    }
}

// Pitch down, turn toward the avatar's left, tilt toward its right. No root travel or
// visemes in this layer. Each score starts and ends at the same relaxed standing pose.
internal struct ActionScore
{
    public Vector3 Body, Head;
    public ArmPose Left, Right;
    public float Happy, Relaxed, Blink, Seat, ShoulderLift;

    internal static float Duration(CharacterAction action) => action switch
    {
        CharacterAction.Idle => 8,
        CharacterAction.Wave => 2.6f,
        CharacterAction.Nod => 1.52f,
        CharacterAction.ShakeHead => 1.86f,
        CharacterAction.Bow => 2.65f,
        CharacterAction.Think => 4.2f,
        CharacterAction.Cheer => 2.48f,
        CharacterAction.Shy => 3.3f,
        CharacterAction.Present => 3.15f,
        CharacterAction.Shrug => 2.25f,
        CharacterAction.Stretch => 4.6f,
        CharacterAction.Listen => 3.25f,
        CharacterAction.Sit => 6.4f,
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    internal static ActionScore At(CharacterAction action, float t)
    {
        var pose = new ActionScore { Left = ArmPose.Rest, Right = ArmPose.Rest };
        if (t <= 0 || t >= 1) return pose;
        float Up(float a, float b) => VrmMath.SmoothStep(a, b, t);
        float Hold(float a, float b, float c, float d) => Up(a, b) * (1 - Up(c, d));
        float Pulse(float a, float peak, float b) => Hold(a, peak, peak, b);
        var phase = MathF.Tau * t;
        switch (action)
        {
            case CharacterAction.Idle:
            {
                var sway = MathF.Sin(phase);
                var glance = Hold(.11f, .23f, .30f, .43f) - .8f * Hold(.56f, .67f, .78f, .93f);
                pose.Body = new(.6f * MathF.Sin(phase * 2), 2 * sway, 1.35f * sway);
                pose.Head = new(.95f * MathF.Sin(phase * 3), 5.5f * glance, -1.7f * sway + 1.6f * glance);
                pose.Left = pose.Left with { Elevation = -73 + 1.6f * sway, Flex = 22 + 2 * MathF.Sin(2 * phase) };
                pose.Right = pose.Right with { Elevation = -73 - 1.6f * sway, Flex = 22 - 2 * MathF.Sin(2 * phase) };
                break;
            }
            case CharacterAction.Wave:
            {
                var rise = Hold(0, .25f, .72f, .97f);
                var flick = Hold(.18f, .29f, .69f, .8f);
                var beat = MathF.Tau * 4.6f * (t - .22f);
                var swing = MathF.Sin(beat);
                pose.Right = new ArmPose(-20 + 2 * swing * flick, 24, 79, 108 + 13 * swing * flick,
                    -8, 4 + 14 * MathF.Sin(beat - .6f) * flick).Reach(rise, Hold(.03f, .26f, .73f, .96f), Hold(.04f, .3f, .76f, 1));
                pose.Body = new(2 * rise, 5 * rise, -3 * rise);
                pose.Head = new(-3 * rise + 4 * Pulse(.18f, .33f, .51f), -6 * rise, 10 * rise);
                // A short smile at the greeting, then reopen the eyes while waving.
                pose.Happy = .23f * Hold(.03f, .22f, .78f, 1) + .77f * Hold(.13f, .21f, .28f, .38f);
                break;
            }
            case CharacterAction.Nod:
            {
                var nod = -3 * Pulse(0, .10f, .25f) + 17 * Pulse(.1f, .29f, .49f) + 10 * Pulse(.46f, .64f, .91f);
                pose.Body.X = nod * .13f;
                pose.Head.X = nod;
                pose.Blink = .78f * Pulse(.15f, .215f, .29f);
                pose.Happy = .20f * Hold(.1f, .4f, .62f, 1);
                break;
            }
            case CharacterAction.ShakeHead:
            {
                var turn = 20 * Pulse(0, .19f, .32f) - 21 * Pulse(.32f, .46f, .62f) + 12 * Pulse(.62f, .73f, .94f);
                pose.Head = new(3 * Hold(.05f, .35f, .7f, 1), turn, -.13f * turn);
                pose.Body.Y = .14f * turn;
                break;
            }
            case CharacterAction.Bow:
            {
                var bend = Hold(.06f, .40f, .59f, .96f);
                pose.Body.X = 32 * bend;
                pose.Head.X = 12 * Hold(0, .34f, .61f, 1);
                pose.Left = pose.Right = new ArmPose(-49, 59, -28, 14, 10, 1, .08f).Reach(bend);
                pose.Blink = Hold(.18f, .28f, .61f, .74f);
                pose.Relaxed = .24f * bend;
                break;
            }
            case CharacterAction.Think:
            {
                var hold = Hold(.08f, .30f, .71f, .98f);
                var tilt = Hold(.23f, .47f, .67f, .92f);
                pose.Body = new(3 * hold, -5 * hold, -3 * hold);
                pose.Head = new(6 * hold - 13 * tilt, 15 * tilt, 11 * hold);
                pose.Right = new ArmPose(-46, 58, 34, 126 + 4 * tilt, -15, 7, .68f)
                    .Reach(hold, Hold(.09f, .31f, .72f, .93f), Hold(.04f, .24f, .77f, 1));
                pose.Left = new ArmPose(-70, 38, -13, 97, -8, 6, .28f).Reach(Hold(0, .27f, .77f, 1));
                break;
            }
            case CharacterAction.Cheer:
            {
                var lift = Hold(.1f, .30f, .68f, .97f);
                var pump = Pulse(.27f, .4f, .55f) + .65f * Pulse(.58f, .68f, .80f);
                var ready = Pulse(0, .11f, .26f);
                var fists = Hold(.01f, .14f, .76f, 1);
                pose.Body.X = 6 * ready - 6 * lift + 3 * pump;
                pose.Head = new(-3 * lift + 6 * pump, 0, 4 * lift);
                var arms = new ArmPose(45 - 25 * pump, 25, 58, 30 + 39 * pump, -30, 0, .97f);
                pose.Right = arms.Reach(lift, lift + ready * .55f, fists);
                pose.Left = (arms with { Elevation = arms.Elevation - 6 }).Reach(Hold(.13f, .33f, .70f, 1), lift, fists);
                pose.Happy = .86f * fists;
                break;
            }
            case CharacterAction.Shy:
            {
                var hide = Hold(.04f, .29f, .70f, .98f);
                var peek = Hold(.41f, .59f, .70f, .91f);
                pose.Body = new(6 * hide, -9 * hide, 3 * hide);
                pose.Head = new(12 * hide - 12 * peek, -5 * hide + 17 * peek, -14 * hide);
                var hands = new ArmPose(-50, 47, 44, 131, -15, -8, .60f);
                pose.Left = hands.Reach(hide, Hold(.06f, .3f, .70f, .93f));
                pose.Right = (hands with { Flex = 126 }).Reach(Hold(.1f, .36f, .77f, 1), Hold(.11f, .35f, .72f, .96f));
                pose.Relaxed = .48f * hide;
                pose.Blink = .68f * Hold(.23f, .28f, .41f, .48f);
                break;
            }
            case CharacterAction.Present:
            {
                var open = Hold(.1f, .38f, .71f, .98f);
                var look = Hold(0, .24f, .42f, .69f);
                pose.Body = new(2 * open, 11 * open, 2 * open);
                pose.Head = new(5 * look, 15 * look - 8 * open, -6 * open);
                pose.Left = new ArmPose(-35, 31, 66, 49, 97, -5, .07f)
                    .Reach(open, Hold(.04f, .29f, .74f, .96f), Hold(.22f, .43f, .71f, .94f));
                pose.Right = new ArmPose(-68, 25, -9, 61, -18, 0, .33f).Reach(Hold(.04f, .26f, .72f, 1));
                pose.Happy = .33f * open;
                break;
            }
            case CharacterAction.Shrug:
            {
                var ask = Hold(.04f, .33f, .61f, .96f);
                pose.ShoulderLift = 11 * Hold(.08f, .28f, .51f, .87f);
                var arms = new ArmPose(-58, 14, 62, 83, 101, -10, .14f);
                pose.Left = arms.Reach(ask, Hold(.07f, .29f, .59f, .89f));
                pose.Right = (arms with { Elevation = -48 }).Reach(Hold(0, .28f, .69f, 1), ask);
                pose.Body = new(-3 * ask, 4 * ask, -3 * ask);
                pose.Head = new(2 * ask, -8 * ask, 15 * ask);
                break;
            }
            case CharacterAction.Stretch:
            {
                var up = Hold(0, .29f, .70f, 1);
                var lean = Pulse(.23f, .37f, .51f) - Pulse(.49f, .64f, .78f);
                pose.Body = new(-5 * up, 0, 8 * lean);
                pose.Head = new(-6 * up, 0, -5 * lean);
                var arms = new ArmPose(64, 19, 41, 9, -38, -4, .08f);
                pose.Left = arms.Reach(up);
                pose.Right = arms.Reach(Hold(.03f, .31f, .68f, .97f));
                pose.Relaxed = .5f * up;
                break;
            }
            case CharacterAction.Listen:
            {
                var ear = Hold(.06f, .30f, .70f, .98f);
                pose.Right = new ArmPose(-46, 15, 78, 142, -33, -19, .14f)
                    .Reach(ear, Hold(.08f, .32f, .71f, .94f));
                pose.Body = new(6 * ear, 11 * ear, 3 * ear);
                pose.Head = new(3 * Pulse(.5f, .62f, .74f), 6 * ear, 11 * Hold(.13f, .42f, .7f, 1));
                break;
            }
            case CharacterAction.Sit:
            {
                pose.Seat = Hold(.04f, .29f, .69f, .96f);
                var lean = 20 * (Pulse(0, .15f, .34f) + Pulse(.60f, .78f, .98f));
                pose.Body.X = lean + 6 * pose.Seat;
                pose.Head = new(-.68f * pose.Body.X, 10 * Pulse(.33f, .52f, .67f), 0);
                pose.Left = pose.Right = new ArmPose(-73, 45, 28, 56, -38, 5, .13f)
                    .Reach(pose.Seat, Hold(0, .26f, .75f, 1));
                pose.Relaxed = .32f * pose.Seat;
                break;
            }
        }
        return pose;
    }
}
