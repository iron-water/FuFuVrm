using System.Globalization;
using System.Numerics;

namespace FuFuVrm;

/// <summary>
/// Pure-.NET Biovision Hierarchy (.bvh) motion capture loader aligned with UniHumanoid/VRM10Viewer.
/// Parses HIERARCHY + MOTION blocks and produces a humanoid-retargetable <see cref="VrmAnimationClip"/>.
/// </summary>
public static class BvhLoader
{
    private enum BvhChannelKind { Xpos, Ypos, Zpos, Xrot, Yrot, Zrot }

    private sealed class BvhJoint
    {
        public string Name { get; init; } = string.Empty;
        public int ParentIndex { get; init; } = -1;
        public Vector3 Offset { get; set; }
        public List<BvhChannelKind> Channels { get; } = [];
        public int ChannelStartIndex { get; set; }
        public HumanoidBone? MappedBone { get; set; }
    }

    public static VrmAnimationClip LoadFromFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var text = File.ReadAllText(path);
        return LoadFromText(text, Path.GetFileNameWithoutExtension(path));
    }

    public static VrmAnimationClip LoadFromText(string bvhText, string clipName = "bvh_motion")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bvhText);
        var tokens = Tokenize(bvhText);
        var pos = 0;

        Expect(tokens, ref pos, "HIERARCHY");
        var joints = new List<BvhJoint>();
        var totalChannels = 0;

        void ParseNode(int parentIndex)
        {
            var kw = Next(tokens, ref pos);
            var isEnd = kw.Equals("End", StringComparison.OrdinalIgnoreCase);
            if (isEnd)
            {
                _ = Next(tokens, ref pos); // "Site"
                Expect(tokens, ref pos, "{");
                while (pos < tokens.Count && tokens[pos] != "}")
                {
                    if (tokens[pos].Equals("OFFSET", StringComparison.OrdinalIgnoreCase))
                    {
                        pos++;
                        _ = ReadFloat(tokens, ref pos);
                        _ = ReadFloat(tokens, ref pos);
                        _ = ReadFloat(tokens, ref pos);
                    }
                    else pos++;
                }
                Expect(tokens, ref pos, "}");
                return;
            }

            if (!kw.Equals("ROOT", StringComparison.OrdinalIgnoreCase) &&
                !kw.Equals("JOINT", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Unexpected BVH token '{kw}' in HIERARCHY.");

            var name = Next(tokens, ref pos);
            Expect(tokens, ref pos, "{");
            var idx = joints.Count;
            var joint = new BvhJoint
            {
                Name = name,
                ParentIndex = parentIndex,
                ChannelStartIndex = totalChannels,
                MappedBone = TryMapBone(name, parentIndex < 0)
            };
            joints.Add(joint);

            while (pos < tokens.Count && tokens[pos] != "}")
            {
                var sub = tokens[pos];
                if (sub.Equals("OFFSET", StringComparison.OrdinalIgnoreCase))
                {
                    pos++;
                    var ox = ReadFloat(tokens, ref pos);
                    var oy = ReadFloat(tokens, ref pos);
                    var oz = ReadFloat(tokens, ref pos);
                    joint.Offset = new Vector3(ox, oy, oz);
                }
                else if (sub.Equals("CHANNELS", StringComparison.OrdinalIgnoreCase))
                {
                    pos++;
                    var count = (int)ReadFloat(tokens, ref pos);
                    joint.ChannelStartIndex = totalChannels;
                    for (var c = 0; c < count; c++)
                    {
                        var chName = Next(tokens, ref pos).ToLowerInvariant();
                        var kind = chName switch
                        {
                            "xposition" => BvhChannelKind.Xpos,
                            "yposition" => BvhChannelKind.Ypos,
                            "zposition" => BvhChannelKind.Zpos,
                            "xrotation" => BvhChannelKind.Xrot,
                            "yrotation" => BvhChannelKind.Yrot,
                            "zrotation" => BvhChannelKind.Zrot,
                            _ => throw new InvalidDataException($"Unsupported BVH channel '{chName}'.")
                        };
                        joint.Channels.Add(kind);
                        totalChannels++;
                    }
                }
                else if (sub.Equals("JOINT", StringComparison.OrdinalIgnoreCase) ||
                         sub.Equals("End", StringComparison.OrdinalIgnoreCase))
                {
                    ParseNode(idx);
                }
                else
                {
                    pos++;
                }
            }
            Expect(tokens, ref pos, "}");
        }

        ParseNode(-1);

        Expect(tokens, ref pos, "MOTION");
        Expect(tokens, ref pos, "Frames:");
        var frameCount = Math.Max(0, (int)ReadFloat(tokens, ref pos));
        Expect(tokens, ref pos, "Frame");
        Expect(tokens, ref pos, "Time:");
        var frameTime = MathF.Max(1e-4f, ReadFloat(tokens, ref pos));

        if (frameCount == 0 || totalChannels == 0)
            return new VrmAnimationClip { Name = clipName, Duration = 0f, Channels = [], IsVrma = true };

        // Estimate metre scale: typical human hips height is ~0.95m. BVH often uses cm (~95) or inches (~37) or m (~0.95).
        var rootHipsY = EstimateSkeletonHeight(joints);
        var positionScale = rootHipsY > 10f ? 0.01f : (rootHipsY > 2.5f ? 0.0254f : 1f);
        var hipsHeightMetres = MathF.Max(0.2f, MathF.Abs(joints[0].Offset.Y) * positionScale);
        if (hipsHeightMetres < 0.25f && rootHipsY > 0.2f)
            hipsHeightMetres = rootHipsY * positionScale * 0.53f;

        var frames = new float[frameCount][];
        for (var f = 0; f < frameCount; f++)
        {
            var row = new float[totalChannels];
            for (var c = 0; c < totalChannels; c++)
                row[c] = pos < tokens.Count ? ReadFloat(tokens, ref pos) : 0f;
            frames[f] = row;
        }

        var times = new float[frameCount];
        for (var f = 0; f < frameCount; f++) times[f] = f * frameTime;
        var duration = (frameCount - 1) * frameTime;

        // Deduplicate mapped bones so first match wins.
        var usedBones = new HashSet<HumanoidBone>();
        var channels = new List<VrmAnimationChannel>();

        foreach (var joint in joints)
        {
            if (joint.MappedBone is not { } bone || !usedBones.Add(bone)) continue;
            var hasRot = joint.Channels.Any(c => c is BvhChannelKind.Xrot or BvhChannelKind.Yrot or BvhChannelKind.Zrot);
            var hasPos = bone == HumanoidBone.Hips && joint.Channels.Any(c => c is BvhChannelKind.Xpos or BvhChannelKind.Ypos or BvhChannelKind.Zpos);

            if (hasRot)
            {
                var rotOut = new float[frameCount * 4];
                for (var f = 0; f < frameCount; f++)
                {
                    var q = Quaternion.Identity;
                    for (var c = 0; c < joint.Channels.Count; c++)
                    {
                        var val = frames[f][joint.ChannelStartIndex + c] * VrmMath.DegToRad;
                        q = joint.Channels[c] switch
                        {
                            BvhChannelKind.Xrot => q * Quaternion.CreateFromAxisAngle(Vector3.UnitX, val),
                            BvhChannelKind.Yrot => q * Quaternion.CreateFromAxisAngle(Vector3.UnitY, val),
                            BvhChannelKind.Zrot => q * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, val),
                            _ => q
                        };
                    }
                    q = VrmMath.SafeNormalize(q);
                    rotOut[f * 4 + 0] = q.X;
                    rotOut[f * 4 + 1] = q.Y;
                    rotOut[f * 4 + 2] = q.Z;
                    rotOut[f * 4 + 3] = q.W;
                }

                channels.Add(new VrmAnimationChannel
                {
                    TargetHumanoidBone = bone,
                    Kind = VrmAnimationChannelKind.Humanoid,
                    SourceNodeName = joint.Name,
                    Path = VrmAnimationPath.Rotation,
                    Interpolation = VrmAnimationInterpolation.Linear,
                    InputTimes = times,
                    OutputValues = rotOut,
                    ComponentStride = 4,
                    SourceRestLocalRotation = Quaternion.Identity,
                    SourceRestWorldRotation = Quaternion.Identity,
                    SourceRestParentWorldRotation = Quaternion.Identity,
                    SourceHipsHeight = hipsHeightMetres,
                    SourceSpecVersion = VrmSpecVersion.Vrm1
                });
            }

            if (hasPos)
            {
                var posOut = new float[frameCount * 3];
                var firstPos = ReadJointPosition(joint, frames[0]) * positionScale;
                var restPos = new Vector3(firstPos.X, hipsHeightMetres, firstPos.Z);
                for (var f = 0; f < frameCount; f++)
                {
                    var p = ReadJointPosition(joint, frames[f]) * positionScale;
                    posOut[f * 3 + 0] = p.X - firstPos.X;
                    posOut[f * 3 + 1] = p.Y;
                    posOut[f * 3 + 2] = p.Z - firstPos.Z;
                }

                channels.Add(new VrmAnimationChannel
                {
                    TargetHumanoidBone = HumanoidBone.Hips,
                    Kind = VrmAnimationChannelKind.Humanoid,
                    SourceNodeName = joint.Name,
                    Path = VrmAnimationPath.Translation,
                    Interpolation = VrmAnimationInterpolation.Linear,
                    InputTimes = times,
                    OutputValues = posOut,
                    ComponentStride = 3,
                    SourceRestLocalTranslation = restPos,
                    SourceHipsHeight = hipsHeightMetres,
                    SourceSpecVersion = VrmSpecVersion.Vrm1
                });
            }
        }

        return new VrmAnimationClip
        {
            Name = clipName,
            Duration = duration,
            Channels = channels,
            IsVrma = true
        };
    }

    private static Vector3 ReadJointPosition(BvhJoint joint, float[] frame)
    {
        float x = joint.Offset.X, y = joint.Offset.Y, z = joint.Offset.Z;
        for (var c = 0; c < joint.Channels.Count; c++)
        {
            var v = frame[joint.ChannelStartIndex + c];
            switch (joint.Channels[c])
            {
                case BvhChannelKind.Xpos: x = v; break;
                case BvhChannelKind.Ypos: y = v; break;
                case BvhChannelKind.Zpos: z = v; break;
            }
        }
        return new Vector3(x, y, z);
    }

    private static float EstimateSkeletonHeight(List<BvhJoint> joints)
    {
        if (joints.Count == 0) return 1f;
        var world = new Vector3[joints.Count];
        float minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
        for (var i = 0; i < joints.Count; i++)
        {
            world[i] = joints[i].ParentIndex >= 0 ? world[joints[i].ParentIndex] + joints[i].Offset : joints[i].Offset;
            minY = MathF.Min(minY, world[i].Y);
            maxY = MathF.Max(maxY, world[i].Y);
        }
        return MathF.Max(0.1f, maxY - minY);
    }

    private static HumanoidBone? TryMapBone(string rawName, bool isRoot)
    {
        var colon = rawName.LastIndexOf(':');
        var clean = (colon >= 0 ? rawName[(colon + 1)..] : rawName).Trim();
        if (HumanoidBoneNames.TryParse(clean, out var exact)) return exact;

        var norm = new string(clean.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        if (isRoot && (norm is "root" or "hip" or "hips" or "pelvis" or "center")) return HumanoidBone.Hips;

        return norm switch
        {
            "hips" or "hip" or "pelvis" => HumanoidBone.Hips,
            "spine" or "spine0" or "abdomen" => HumanoidBone.Spine,
            "spine1" or "chest" or "torso" => HumanoidBone.Chest,
            "spine2" or "upperchest" or "chest2" => HumanoidBone.UpperChest,
            "neck" or "neck1" => HumanoidBone.Neck,
            "head" => HumanoidBone.Head,
            "jaw" => HumanoidBone.Jaw,
            "lefteye" or "leye" => HumanoidBone.LeftEye,
            "righteye" or "reye" => HumanoidBone.RightEye,
            "leftshoulder" or "lshoulder" or "lcollar" or "leftcollar" or "claviclel" => HumanoidBone.LeftShoulder,
            "leftupperarm" or "leftarm" or "lupperarm" or "larm" or "lshldr" or "upperarml" => HumanoidBone.LeftUpperArm,
            "leftlowerarm" or "leftforearm" or "llowerarm" or "lforearm" or "lforear" or "lowerarml" => HumanoidBone.LeftLowerArm,
            "lefthand" or "lhand" or "handl" => HumanoidBone.LeftHand,
            "rightshoulder" or "rshoulder" or "rcollar" or "rightcollar" or "clavicler" => HumanoidBone.RightShoulder,
            "rightupperarm" or "rightarm" or "rupperarm" or "rarm" or "rshldr" or "upperarmr" => HumanoidBone.RightUpperArm,
            "rightlowerarm" or "rightforearm" or "rlowerarm" or "rforearm" or "rforear" or "lowerarmr" => HumanoidBone.RightLowerArm,
            "righthand" or "rhand" or "handr" => HumanoidBone.RightHand,
            "leftupleg" or "leftupperleg" or "lthigh" or "leftthigh" or "lupleg" or "thighl" => HumanoidBone.LeftUpperLeg,
            "leftleg" or "leftlowerleg" or "lshin" or "leftshin" or "lcalf" or "shinl" => HumanoidBone.LeftLowerLeg,
            "leftfoot" or "lfoot" or "footl" => HumanoidBone.LeftFoot,
            "lefttoebase" or "lefttoes" or "ltoes" or "ltoe" => HumanoidBone.LeftToes,
            "rightupleg" or "rightupperleg" or "rthigh" or "rightthigh" or "rupleg" or "thighr" => HumanoidBone.RightUpperLeg,
            "rightleg" or "rightlowerleg" or "rshin" or "rightshin" or "rcalf" or "shinr" => HumanoidBone.RightLowerLeg,
            "rightfoot" or "rfoot" or "footr" => HumanoidBone.RightFoot,
            "righttoebase" or "righttoes" or "rtoes" or "rtoe" => HumanoidBone.RightToes,
            _ => null
        };
    }

    private static List<string> Tokenize(string text)
    {
        var list = new List<string>();
        var i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length) break;
            if (text[i] is '{' or '}')
            {
                list.Add(text[i].ToString());
                i++;
                continue;
            }
            var start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] is not '{' and not '}') i++;
            list.Add(text[start..i]);
        }
        return list;
    }

    private static string Next(List<string> tokens, ref int pos) =>
        pos < tokens.Count ? tokens[pos++] : throw new InvalidDataException("Unexpected end of BVH stream.");

    private static void Expect(List<string> tokens, ref int pos, string expected)
    {
        var actual = Next(tokens, ref pos);
        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Expected BVH token '{expected}' but found '{actual}'.");
    }

    private static float ReadFloat(List<string> tokens, ref int pos)
    {
        var s = Next(tokens, ref pos);
        return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v)
            ? v
            : throw new InvalidDataException($"Invalid numeric token '{s}' in BVH.");
    }
}
