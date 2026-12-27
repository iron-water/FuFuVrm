using System.Numerics;
using FuFuVrm;

internal static class CharacterActionTests
{
    private const float Dt = 1f / 60f;

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static CharacterController Create(VrmDocument? document = null)
    {
        var controller = new CharacterController(document ?? ProceduralAvatarBuilder.CreateCyberIdolTestAvatar());
        controller.Runtime.EnableSubtleBreathing = false;
        controller.Runtime.EnableAutoBlink = false;
        return controller;
    }

    private static Vector3 Position(AvatarPose pose, HumanoidBone bone) =>
        pose.GetNodeWorldPosition(pose.Document.HumanoidBones[bone]);

    private static Vector3 HeadForward(AvatarPose pose) =>
        Vector3.TransformNormal(Vector3.UnitZ, pose.WorldMatrices[pose.Document.HumanoidBones[HumanoidBone.Head]]);

    private static int Play(CharacterController controller, CharacterAction action, bool repeat = false)
    {
        var player = controller.Actions;
        Check(player.TryPlay(action, fadeSeconds: 0f, repeat: repeat) && player.Current == action,
            $"Could not start {action}.");
        Check(player.Progress == 0f && player.DurationSeconds is > 0f and < float.PositiveInfinity &&
              player.IsLooping == (repeat || action == CharacterAction.Idle), $"Invalid initial state for {action}.");
        return checked((int)MathF.Round(player.DurationSeconds / Dt));
    }

    private static void Advance(CharacterController controller, int ticks)
    {
        for (var i = 0; i < ticks; i++) controller.Step(Dt);
    }

    private readonly record struct Frame(Vector3 Left, Vector3 Right, Vector3 HeadForward, Vector3 Head, Vector3 Hips, Vector2 KneeReach);

    public static void Catalog()
    {
        var controller = Create();
        var player = controller.Actions;
        var pose = controller.Runtime.Pose;
        Check(player.Current is null && controller.MotionMixer.ActiveBaseClip is null, "Reading the catalog started playback.");
        var shoulderY = Position(pose, HumanoidBone.RightUpperArm).Y;
        var standingY = Position(pose, HumanoidBone.Hips).Y;
        CharacterAction[] expected =
        [
            CharacterAction.Idle, CharacterAction.Wave, CharacterAction.Nod, CharacterAction.ShakeHead,
            CharacterAction.Bow, CharacterAction.Think, CharacterAction.Cheer, CharacterAction.Shy,
            CharacterAction.Present, CharacterAction.Shrug, CharacterAction.Stretch, CharacterAction.Listen, CharacterAction.Sit
        ];
        Check(player.Available.Distinct().Count() == player.Available.Count && expected.All(player.Available.Contains),
            "The procedural rig is missing actions or lists duplicate entries.");

        Frame[] Capture(CharacterAction action)
        {
            // Sample the gesture itself, excluding the first frame back in idle.
            var ticks = Play(controller, action);
            Check(ticks > 2, $"{action} is too short to sample at 60 Hz.");
            var frames = new Frame[ticks - 1];
            for (var i = 0; i < frames.Length; i++)
            {
                controller.Step(Dt);
                Check(player.Current == action && player.Progress is >= 0f and <= 1f, $"Invalid {action} playback at tick {i + 1}.");
                var hips = Position(pose, HumanoidBone.Hips);
                var kneeZ = new Vector2(Position(pose, HumanoidBone.LeftLowerLeg).Z, Position(pose, HumanoidBone.RightLowerLeg).Z);
                frames[i] = new(Position(pose, HumanoidBone.LeftHand), Position(pose, HumanoidBone.RightHand),
                    HeadForward(pose), Position(pose, HumanoidBone.Head), hips, kneeZ - new Vector2(hips.Z));
            }
            Advance(controller, 2);
            Check(player.Current == CharacterAction.Idle && player.IsLooping, $"{action} did not finish in looping idle.");
            var start = frames[0];
            var tolerance = action == CharacterAction.Idle ? .0005f : .01f;
            Check(frames.Any(f => Vector3.Distance(f.Left, start.Left) > tolerance || Vector3.Distance(f.Right, start.Right) > tolerance ||
                                  Vector3.Distance(f.HeadForward, start.HeadForward) > tolerance || Vector3.Distance(f.Head, start.Head) > tolerance ||
                                  Vector3.Distance(f.Hips, start.Hips) > tolerance),
                $"{action} produced no visible motion.");
            return frames;
        }

        var cycles = expected.ToDictionary(action => action, Capture);
        Check(cycles[CharacterAction.Idle].All(f => MathF.Max(f.Left.Y, f.Right.Y) < shoulderY - .30f),
            "Both hands should hang down in idle.");
        var raised = cycles[CharacterAction.Wave].Where(f => f.Right.Y > shoulderY - .08f && f.Right.Y > f.Left.Y + .20f).ToArray();
        Check(raised.Length > 0 && raised.Max(f => f.Right.X) - raised.Min(f => f.Right.X) > .03f,
            "Wave must raise the right hand independently and swing it while raised.");
        Check(cycles[CharacterAction.Nod].Any(f => f.HeadForward.Y < -.08f), "Nod did not pitch the face down.");
        var shake = cycles[CharacterAction.ShakeHead];
        Check(shake.Min(f => f.HeadForward.X) < -.06f && shake.Max(f => f.HeadForward.X) > .06f, "ShakeHead did not turn both ways.");
        Check(cycles[CharacterAction.Bow].Any(f => f.Head.Z - f.Hips.Z > .10f), "Bow did not incline the torso forward.");
        var sit = cycles[CharacterAction.Sit];
        bool Standing(Frame f) => MathF.Abs(f.Hips.Y - standingY) < .04f && f.KneeReach.Length() < .06f;
        Check(Standing(sit[0]) && Standing(sit[^1]), "Sit must start and finish standing before switching back to idle.");
        var lowest = sit.Min(f => f.Hips.Y);
        int held = 0, longest = 0;
        for (var i = 1; i < sit.Length; i++)
        {
            var f = sit[i];
            Check(MathF.Abs(f.Hips.Y - sit[i - 1].Hips.Y) < .06f, $"Pelvis jumped during Sit at tick {i + 1}.");
            var seated = f.Hips.Y <= lowest + .01f && f.KneeReach.X > .12f && f.KneeReach.Y > .12f;
            held = seated ? held + 1 : 0;
            longest = Math.Max(longest, held);
        }
        Check(lowest < standingY - .12f && longest >= sit.Length / 6f,
            $"Sit did not hold the lowered pelvis with both knees forward (longest hold {longest}/{sit.Length} ticks).");
    }

    public static void Transitions()
    {
        var controller = Create();
        var player = controller.Actions;
        var pose = controller.Runtime.Pose;
        var ticks = Play(controller, CharacterAction.Wave);
        var eighth = ticks / 8;
        Advance(controller, 2 * eighth);
        var progress = player.Progress;
        var hand = Position(pose, HumanoidBone.RightHand);
        Check(progress is > .20f and < .30f, "Wave progress did not track elapsed time.");
        foreach (var speed in new[] { 0f, -1f, float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            Check(!player.TryPlay(CharacterAction.Bow, speed: speed) && player.Current == CharacterAction.Wave && player.Progress == progress,
                $"Invalid speed {speed} was accepted or interrupted playback.");

        Check(player.TryPlay(CharacterAction.Wave, fadeSeconds: 0f, speed: 2f) && player.Progress == 0f, "Wave did not restart.");
        Advance(controller, eighth);
        Check(MathF.Abs(player.Progress - progress) < .01f && Vector3.Distance(hand, Position(pose, HumanoidBone.RightHand)) < .002f,
            "Replaying at double speed did not reproduce the same pose in half the time.");
        Advance(controller, ticks / 2);
        Check(player.Current == CharacterAction.Idle && player.IsLooping, "A one-shot must return to looping idle.");
        player.SetRepeat(false);
        Check(player.IsLooping, "Idle must always loop.");

        ticks = Play(controller, CharacterAction.Nod);
        Advance(controller, ticks / 4);
        progress = player.Progress;
        player.SetRepeat(true);
        Advance(controller, ticks);
        Check(player.Current == CharacterAction.Nod && player.IsLooping && MathF.Abs(player.Progress - progress) < .03f,
            "Enabling repeat should preserve phase across a loop.");
        player.SetRepeat(false);
        Check(player.Current == CharacterAction.Nod && !player.IsLooping, "Disabling repeat cut off the current cycle.");
        Advance(controller, ticks);
        Check(player.Current == CharacterAction.Idle, "Disabled repeat continued past the end of the cycle.");

        ticks = Play(controller, CharacterAction.Wave, repeat: true);
        Advance(controller, ticks + ticks / 2);
        Check(player.Current == CharacterAction.Wave && player.Progress is > .45f and < .55f, "Repeat did not wrap the wave.");
        foreach (var action in new[] { CharacterAction.Bow, CharacterAction.Cheer, CharacterAction.Sit, CharacterAction.Idle })
        {
            hand = Position(pose, HumanoidBone.RightHand);
            Check(player.TryPlay(action, fadeSeconds: .3f) && player.Current == action, $"Could not switch to {action}.");
            controller.Step(1f / 240f);
            Check(Vector3.Distance(hand, Position(pose, HumanoidBone.RightHand)) < .04f, $"Hand jumped on interruption by {action}.");
            Advance(controller, 5);
        }
        Advance(controller, 20);
        Check(Position(pose, HumanoidBone.RightHand).Y < Position(pose, HumanoidBone.RightUpperArm).Y - .30f,
            "The final fade never released the raised hand.");
    }

    public static void RotatedBindFrames()
    {
        // Re-express the same skeleton with an independent basis at every joint and
        // the 0.x half-turn in the root. The two world-space performances must agree.
        var a = Create();
        var source = a.Runtime.Document;
        var flip = Quaternion.CreateFromAxisAngle(Vector3.UnitY, source.DefaultForwardYawRadians - MathF.PI);
        var basis = source.Nodes.Select(n => Quaternion.CreateFromYawPitchRoll(.07f * n.Index, .32f, -.41f)).ToArray();
        var nodes = source.Nodes.Select(n =>
        {
            var parent = n.ParentIndex < 0 ? flip : Quaternion.Inverse(basis[n.ParentIndex]);
            return new VrmNode
            {
                Index = n.Index, ParentIndex = n.ParentIndex, Children = n.Children,
                LocalTranslation = Vector3.Transform(n.LocalTranslation, parent),
                LocalRotation = Quaternion.Normalize(parent * n.LocalRotation * basis[n.Index])
            };
        }).ToArray();
        var b = Create(new VrmDocument
        {
            Metadata = source.Metadata with { SpecVersion = VrmSpecVersion.Vrm0 }, Nodes = nodes,
            RootNodeIndices = source.RootNodeIndices, HumanoidBones = source.HumanoidBones,
            Meshes = [], Skins = [], Materials = [], Textures = [], Expressions = source.Expressions,
            Colliders = [], SpringBoneChains = []
        });
        var tour = new[] { CharacterAction.Wave, CharacterAction.Shrug, CharacterAction.Bow, CharacterAction.Sit };
        Check(a.Actions.TryPlaySequence(tour) && b.Actions.TryPlaySequence(tour), "Rolled rig was rejected.");
        HumanoidBone[] probes = [HumanoidBone.Head, HumanoidBone.LeftHand, HumanoidBone.RightHand,
            HumanoidBone.RightLowerLeg, HumanoidBone.LeftFoot, HumanoidBone.RightFoot];
        for (var frame = 0; frame < 1000 && a.Actions.SequenceRemaining > 0; frame++)
        {
            a.Step(Dt);
            b.Step(Dt);
            foreach (var bone in probes)
            {
                var difference = Vector3.Distance(Position(a.Runtime.Pose, bone), Position(b.Runtime.Pose, bone));
                Check(difference < .001f, $"{bone} changed by {difference} m at {frame} under a change of bind basis.");
            }
        }
        Check(b.Actions.Current == CharacterAction.Idle, "Rotated rig didn't finish.");
    }

    public static void Sequences()
    {
        var controller = Create();
        var a = controller.Actions;
        CharacterAction[] play = [CharacterAction.Wave, CharacterAction.Nod, CharacterAction.Bow];
        Check(a.TryPlaySequence(play, speed: 2), "Failed to start a supported sequence.");
        var waveDuration = a.DurationSeconds;
        play[1] = CharacterAction.Sit;
        Advance(controller, 12);
        var phase = a.Progress;
        Check(!a.TryPlaySequence([]) && !a.TryPlaySequence([CharacterAction.Idle]) &&
              !a.TryPlaySequence([CharacterAction.Nod, (CharacterAction)999]) &&
              !a.TryPlaySequence(Enumerable.Repeat(CharacterAction.Nod, CharacterActionPlayer.MaxSequenceLength + 1).ToArray()) &&
              !a.TryPlaySequence(play, speed: 4.1f) && !a.TryPlaySequence(play, fadeSeconds: float.NaN) &&
              a.Current == CharacterAction.Wave && a.Progress == phase && a.SequenceRemaining == 3,
            "Invalid request changed a running sequence.");
        Advance(controller, (int)MathF.Ceiling(waveDuration / (Dt * 2)) - 10);
        Check(a.Current == CharacterAction.Nod && a.SequenceRemaining == 2, "Sequence retained caller storage or lost speed.");
        var nodDuration = a.DurationSeconds;
        a.SetRepeat(true);
        Check(a.SequenceRemaining == 0 && a.IsLooping, "Repeat did not cancel the queue.");
        Advance(controller, 80);
        Check(a.Current == CharacterAction.Nod, "Repeat lost to an old sequence.");
        Check(a.TryPlaySequence([CharacterAction.Wave, CharacterAction.Nod, CharacterAction.Bow], 0), "Unable to restart.");
        var pose = controller.Runtime.Pose;
        pose.ResetToRestPose();
        controller.MotionMixer.StepAndApply(pose, waveDuration + nodDuration + .2f);
        Check(a.Current == CharacterAction.Bow && a.SequenceRemaining == 1 && Math.Abs(a.Progress * a.DurationSeconds - .2f) < 1e-5,
            "Mixer lost excess time across action boundaries.");
        Advance(controller, (int)Math.Ceiling(a.DurationSeconds / Dt));
        Check(a.Current == CharacterAction.Idle && a.SequenceRemaining == 0, "Sequence failed to finish in idle.");
        Check(a.TryPlaySequence(play) && a.TryPlay(CharacterAction.Idle) && a.SequenceRemaining == 0,
            "Immediate command failed to cancel the sequence.");
        Check(a.TryPlaySequence(play), "Could not restart before external takeover.");
        controller.MotionMixer.CrossFadeBase(null, 0);
        Advance(controller, 300);
        Check(a.Current is null && a.SequenceRemaining == 0, "External clip release resurrected a pending action.");
    }

    public static void PlantedInterruptions()
    {
        var controller = Create();
        controller.Runtime.EnableSubtleBreathing = true;
        var pose = controller.Runtime.Pose;
        // World offsets and a rotated display root must not enter the baked joint keys.
        pose.RootPosition = new(3, .5f, -1);
        controller.SetFacingYawDegrees(57, immediate: true);
        pose.EvaluateWorldMatrices();
        var left = Position(pose, HumanoidBone.LeftFoot);
        var right = Position(pose, HumanoidBone.RightFoot);
        void CheckFeet(int ticks)
        {
            for (var i = 0; i < ticks; i++)
            {
                controller.Step(Dt);
                Check(Vector3.Distance(left, Position(pose, HumanoidBone.LeftFoot)) < .001f &&
                      Vector3.Distance(right, Position(pose, HumanoidBone.RightFoot)) < .001f,
                    $"Feet slipped during {controller.Actions.Current} at step {i}.");
            }
        }

        int cycle = Play(controller, CharacterAction.Sit);
        CheckFeet(cycle / 2);
        controller.Runtime.Locomotion.SetTarget(Vector3.UnitZ, 0);
        CheckFeet(1);
        Check(!controller.Runtime.Locomotion.IsEngaged, "Locomotion competed for seated legs.");
        Check(controller.Actions.TryPlay(CharacterAction.Wave, .6f), "Could not release seat.");
        CheckFeet(15);
        Check(controller.Actions.TryPlay(CharacterAction.Nod), "Could not redirect a stand-up.");
        CheckFeet(35);
        Check(controller.Actions.TryPlay(CharacterAction.Sit, .65f), "Could not re-enter seat.");
        CheckFeet(cycle + 5);
        Check(controller.Actions.Current == CharacterAction.Idle, "Sit did not yield to idle.");
        controller.Runtime.Locomotion.SetTarget(Vector3.UnitZ, 57);
        Advance(controller, 60);
        Check(controller.Runtime.Locomotion.IsEngaged && controller.Runtime.Locomotion.TravelledDistanceMeters > .1f,
            "Idle did not yield to a new gait.");
    }

    public static void RigAdaptation()
    {
        var source = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        CharacterController UpperBody(params HumanoidBone[] extra) => Create(new VrmDocument
        {
            Metadata = source.Metadata, Nodes = source.Nodes, RootNodeIndices = source.RootNodeIndices,
            Meshes = source.Meshes, Skins = source.Skins, Materials = source.Materials, Textures = source.Textures,
            Expressions = source.Expressions, Colliders = [], SpringBoneChains = [],
            HumanoidBones = source.HumanoidBones.Where(pair => extra.Contains(pair.Key) || pair.Key is HumanoidBone.Hips or
                HumanoidBone.Spine or HumanoidBone.Chest or HumanoidBone.UpperChest or HumanoidBone.Neck or HumanoidBone.Head).ToDictionary()
        });

        var oneArm = UpperBody(HumanoidBone.LeftUpperArm, HumanoidBone.LeftLowerArm, HumanoidBone.LeftHand);
        var wave = Play(oneArm, CharacterAction.Wave);
        var pose = oneArm.Runtime.Pose;
        var shoulderY = Position(pose, HumanoidBone.LeftUpperArm).Y;
        var raised = false;
        for (var i = 0; i < wave; i++)
        {
            oneArm.Step(Dt);
            raised |= Position(pose, HumanoidBone.LeftHand).Y > shoulderY - .08f;
        }
        Check(raised, "Wave did not use the remaining left arm.");

        var controller = UpperBody();
        var player = controller.Actions;
        Check(player.Available.Contains(CharacterAction.Nod) && !player.Available.Contains(CharacterAction.Wave) &&
              !player.Available.Contains(CharacterAction.Sit), "Available actions ignored missing arm and leg mappings.");
        var ticks = Play(controller, CharacterAction.Nod);
        var nodClip = controller.MotionMixer.ActiveBaseClip;
        Check(!player.TryPlay(CharacterAction.Wave) && !player.TryPlay(CharacterAction.Sit) && player.Current == CharacterAction.Nod,
            "Unavailable actions displaced a supported one.");
        var nodded = false;
        for (var i = 0; i < ticks; i++)
        {
            controller.Step(Dt);
            nodded |= HeadForward(controller.Runtime.Pose).Y < -.08f;
        }
        Check(nodded, "Nod lost its head motion on a rig without limbs.");

        var external = new VrmAnimationClip { Name = "Nod", Duration = 1f, Channels = [] };
        // Selecting the very same clip through the mixer also transfers ownership.
        foreach (var clip in new VrmAnimationClip?[] { external, nodClip, null })
        {
            ticks = Play(controller, CharacterAction.Nod);
            Advance(controller, ticks / 4);
            if (clip is null) controller.MotionMixer.Clear();
            else controller.MotionMixer.CrossFadeBase(clip);
            Check(player.Current is null, "The action player still claims an externally changed base.");
            Advance(controller, ticks);
            Check(player.Current is null && ReferenceEquals(controller.MotionMixer.ActiveBaseClip, clip),
                "An old action took back the base after external replacement or clear.");
        }
    }
}
