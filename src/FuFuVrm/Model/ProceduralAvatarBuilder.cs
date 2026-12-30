using System.Numerics;

namespace FuFuVrm;

/// <summary>
/// Builds a zero-asset, procedurally sculpted humanoid test avatar (facing +Z, VRM 1.0 convention)
/// with full humanoid upper-body rig, morph targets (blink / happy / aa), and dual 6-segment
/// twin-tail + necktie SpringBone physics chains so rendering, toon shaders, LookAt, 2-Bone IK,
/// and SpringBone simulation can be exercised before a custom .vrm asset is plugged in.
/// </summary>
public static class ProceduralAvatarBuilder
{
    public static VrmDocument CreateCyberIdolTestAvatar()
    {
        var nodes = new List<VrmNode>();
        var childrenMap = new List<List<int>>();

        int AddNode(string name, int parent, Vector3 localPos, int meshIndex = -1, int skinIndex = -1)
        {
            var idx = nodes.Count;
            nodes.Add(new VrmNode
            {
                Index = idx,
                Name = name,
                ParentIndex = parent,
                LocalTranslation = localPos,
                LocalRotation = Quaternion.Identity,
                LocalScale = Vector3.One,
                MeshIndex = meshIndex,
                SkinIndex = skinIndex
            });
            childrenMap.Add([]);
            if (parent >= 0) childrenMap[parent].Add(idx);
            return idx;
        }

        // Skeleton root and humanoid hierarchy (meters, feet at y=0, eyes around y=1.42).
        var root = AddNode("AvatarRoot", -1, Vector3.Zero);
        var hips = AddNode("Hips", root, new Vector3(0f, 0.88f, 0f));
        var spine = AddNode("Spine", hips, new Vector3(0f, 0.12f, 0f));
        var chest = AddNode("Chest", spine, new Vector3(0f, 0.16f, 0f));
        var upperChest = AddNode("UpperChest", chest, new Vector3(0f, 0.12f, 0f));
        var neck = AddNode("Neck", upperChest, new Vector3(0f, 0.11f, 0f));
        var head = AddNode("Head", neck, new Vector3(0f, 0.08f, 0f));
        var leftEye = AddNode("LeftEye", head, new Vector3(0.046f, 0.04f, 0.095f));
        var rightEye = AddNode("RightEye", head, new Vector3(-0.046f, 0.04f, 0.095f));

        // Left arm (+X)
        var leftShoulder = AddNode("LeftShoulder", upperChest, new Vector3(0.06f, 0.07f, 0f));
        var leftUpperArm = AddNode("LeftUpperArm", leftShoulder, new Vector3(0.09f, -0.01f, 0f));
        var leftLowerArm = AddNode("LeftLowerArm", leftUpperArm, new Vector3(0.22f, -0.08f, 0.02f));
        var leftHand = AddNode("LeftHand", leftLowerArm, new Vector3(0.21f, -0.05f, 0.04f));

        // Right arm (-X)
        var rightShoulder = AddNode("RightShoulder", upperChest, new Vector3(-0.06f, 0.07f, 0f));
        var rightUpperArm = AddNode("RightUpperArm", rightShoulder, new Vector3(-0.09f, -0.01f, 0f));
        var rightLowerArm = AddNode("RightLowerArm", rightUpperArm, new Vector3(-0.22f, -0.08f, 0.02f));
        var rightHand = AddNode("RightHand", rightLowerArm, new Vector3(-0.21f, -0.05f, 0.04f));

        // Legs (base anchors for framing)
        var leftUpperLeg = AddNode("LeftUpperLeg", hips, new Vector3(0.085f, -0.06f, 0f));
        var leftLowerLeg = AddNode("LeftLowerLeg", leftUpperLeg, new Vector3(0f, -0.36f, 0f));
        var leftFoot = AddNode("LeftFoot", leftLowerLeg, new Vector3(0f, -0.36f, 0f));
        var rightUpperLeg = AddNode("RightUpperLeg", hips, new Vector3(-0.085f, -0.06f, 0f));
        var rightLowerLeg = AddNode("RightLowerLeg", rightUpperLeg, new Vector3(0f, -0.36f, 0f));
        var rightFoot = AddNode("RightFoot", rightLowerLeg, new Vector3(0f, -0.36f, 0f));

        // Dual 6-segment twin-tails attached to Head (SpringBone physics chains!).
        const int tailSegments = 6;
        var leftTail = new int[tailSegments];
        var rightTail = new int[tailSegments];
        for (var i = 0; i < tailSegments; i++)
        {
            var parentL = i == 0 ? head : leftTail[i - 1];
            var parentR = i == 0 ? head : rightTail[i - 1];
            var offL = i == 0 ? new Vector3(0.145f, 0.125f, -0.03f) : new Vector3(0.048f, -0.145f, -0.012f);
            var offR = i == 0 ? new Vector3(-0.145f, 0.125f, -0.03f) : new Vector3(-0.048f, -0.145f, -0.012f);
            leftTail[i] = AddNode($"TailL_{i}", parentL, offL);
            rightTail[i] = AddNode($"TailR_{i}", parentR, offR);
        }

        // Necktie 3-segment SpringBone chain attached to UpperChest.
        var tie0 = AddNode("Tie_0", upperChest, new Vector3(0f, 0.04f, 0.085f));
        var tie1 = AddNode("Tie_1", tie0, new Vector3(0f, -0.14f, 0.015f));
        var tie2 = AddNode("Tie_2", tie1, new Vector3(0f, -0.14f, 0.01f));
        var tieChain = new[] { tie0, tie1, tie2 };

        // Skinned mesh holder node.
        var meshNode = AddNode("AvatarMesh", root, Vector3.Zero, meshIndex: 0, skinIndex: 0);

        // Finalize children arrays.
        for (var i = 0; i < nodes.Count; i++)
        {
            nodes[i] = new VrmNode
            {
                Index = nodes[i].Index,
                Name = nodes[i].Name,
                ParentIndex = nodes[i].ParentIndex,
                Children = childrenMap[i].ToArray(),
                LocalTranslation = nodes[i].LocalTranslation,
                LocalRotation = nodes[i].LocalRotation,
                LocalScale = nodes[i].LocalScale,
                MeshIndex = nodes[i].MeshIndex,
                SkinIndex = nodes[i].SkinIndex
            };
        }

        // Compute rest-pose world positions for bind matrices and mesh authoring.
        var restWorld = new Matrix4x4[nodes.Count];
        for (var i = 0; i < nodes.Count; i++)
        {
            var local = VrmMath.ComposeTrs(nodes[i].LocalTranslation, nodes[i].LocalRotation, nodes[i].LocalScale);
            restWorld[i] = nodes[i].ParentIndex >= 0 ? local * restWorld[nodes[i].ParentIndex] : local;
        }

        // Collect all skin joints (exclude AvatarRoot & AvatarMesh).
        var jointNodes = new List<int>();
        var nodeToJoint = new Dictionary<int, ushort>();
        for (var i = 1; i < nodes.Count; i++)
        {
            if (i == meshNode) continue;
            nodeToJoint[i] = (ushort)jointNodes.Count;
            jointNodes.Add(i);
        }

        var ibms = new Matrix4x4[jointNodes.Count];
        for (var j = 0; j < jointNodes.Count; j++)
        {
            Matrix4x4.Invert(restWorld[jointNodes[j]], out ibms[j]);
        }

        // Materials (Miku-inspired pop-art palette; outline widths in metres for worldCoordinates).
        var materials = new List<VrmMaterial>
        {
            new() // 0: Skin
            {
                Name = "Skin",
                BaseColorFactor = new Vector4(0.99f, 0.90f, 0.85f, 1f),
                ShadeColorFactor = new Vector3(0.86f, 0.72f, 0.72f),
                RimColorFactor = new Vector3(0.224f, 0.773f, 0.733f),
                RimPower = 3.8f,
                OutlineWidthMode = FuFuVrm.MToon.MToonOutlineWidthMode.WorldCoordinates,
                OutlineWidth = 0.0042f * 0.85f
            },
            new() // 1: Hair Teal (#39C5BB)
            {
                Name = "HairTeal",
                BaseColorFactor = new Vector4(0.224f, 0.773f, 0.733f, 1f),
                ShadeColorFactor = new Vector3(0.11f, 0.44f, 0.56f),
                EmissiveFactor = new Vector3(0.02f, 0.08f, 0.09f),
                RimColorFactor = new Vector3(0.55f, 0.98f, 0.96f),
                RimPower = 2.6f,
                OutlineWidthMode = FuFuVrm.MToon.MToonOutlineWidthMode.WorldCoordinates,
                OutlineWidth = 0.0042f * 1.15f
            },
            new() // 2: Blouse Silver-White
            {
                Name = "Blouse",
                BaseColorFactor = new Vector4(0.87f, 0.91f, 0.96f, 1f),
                ShadeColorFactor = new Vector3(0.54f, 0.62f, 0.76f),
                RimColorFactor = new Vector3(0.224f, 0.773f, 0.733f),
                RimPower = 3.2f,
                OutlineWidthMode = FuFuVrm.MToon.MToonOutlineWidthMode.WorldCoordinates,
                OutlineWidth = 0.0042f * 1.0f
            },
            new() // 3: Dark Cyber Outfit (#1D2230)
            {
                Name = "CyberDark",
                BaseColorFactor = new Vector4(0.13f, 0.16f, 0.23f, 1f),
                ShadeColorFactor = new Vector3(0.06f, 0.08f, 0.14f),
                RimColorFactor = new Vector3(1.0f, 0.165f, 0.522f),
                RimPower = 2.8f,
                OutlineWidthMode = FuFuVrm.MToon.MToonOutlineWidthMode.WorldCoordinates,
                OutlineWidth = 0.0042f * 1.05f
            },
            new() // 4: Neon Magenta Accent (#FF2A85)
            {
                Name = "NeonMagenta",
                BaseColorFactor = new Vector4(1.0f, 0.165f, 0.522f, 1f),
                ShadeColorFactor = new Vector3(0.62f, 0.08f, 0.34f),
                EmissiveFactor = new Vector3(0.28f, 0.04f, 0.16f),
                RimColorFactor = new Vector3(1.0f, 0.65f, 0.85f),
                RimPower = 2.2f,
                OutlineWidthMode = FuFuVrm.MToon.MToonOutlineWidthMode.WorldCoordinates,
                OutlineWidth = 0.0042f * 0.9f
            },
            new() // 5: Glowing Cyan Accents (Eyes / Cuffs / Tie)
            {
                Name = "GlowCyan",
                BaseColorFactor = new Vector4(0.28f, 0.92f, 0.88f, 1f),
                ShadeColorFactor = new Vector3(0.10f, 0.54f, 0.66f),
                EmissiveFactor = new Vector3(0.08f, 0.28f, 0.30f),
                RimColorFactor = new Vector3(0.85f, 1.0f, 1.0f),
                RimPower = 2.0f,
                OutlineWidthMode = FuFuVrm.MToon.MToonOutlineWidthMode.WorldCoordinates,
                OutlineWidth = 0.0042f * 0.75f
            }
        };

        var skinBuilder = new PrimitiveBuilder(0);
        var hairBuilder = new PrimitiveBuilder(1);
        var blouseBuilder = new PrimitiveBuilder(2);
        var darkBuilder = new PrimitiveBuilder(3);
        var magentaBuilder = new PrimitiveBuilder(4);
        var cyanBuilder = new PrimitiveBuilder(5);

        Vector3 W(int node) => VrmMath.ExtractTranslation(restWorld[node]);
        ushort J(int node) => nodeToJoint[node];

        // --- Head & Neck (Skin) ---
        var headPos = W(head);
        var neckPos = W(neck);
        skinBuilder.AddCapsule(neckPos + new Vector3(0f, -0.02f, 0f), headPos + new Vector3(0f, -0.02f, 0f), 0.042f, J(neck), 12);
        skinBuilder.AddEllipsoid(headPos + new Vector3(0f, 0.055f, 0f), new Vector3(0.115f, 0.125f, 0.11f), J(head), 18, 14);

        // --- Hair Crown, Bangs & Side Locks ---
        hairBuilder.AddEllipsoid(headPos + new Vector3(0f, 0.082f, -0.015f), new Vector3(0.128f, 0.128f, 0.122f), J(head), 18, 12);
        // Sculpted front bangs (5 stylized tapered blades).
        for (var b = -2; b <= 2; b++)
        {
            var bx = b * 0.038f;
            var drop = 0.075f - MathF.Abs(b) * 0.008f;
            hairBuilder.AddTaperedBlade(
                headPos + new Vector3(bx, 0.14f, 0.095f),
                headPos + new Vector3(bx * 1.06f, 0.14f - drop, 0.112f),
                0.024f, 0.005f, 0.016f, J(head));
        }
        // Side cheek locks.
        hairBuilder.AddTaperedBlade(headPos + new Vector3(0.105f, 0.10f, 0.055f), headPos + new Vector3(0.118f, -0.07f, 0.052f), 0.026f, 0.007f, 0.020f, J(head));
        hairBuilder.AddTaperedBlade(headPos + new Vector3(-0.105f, 0.10f, 0.055f), headPos + new Vector3(-0.118f, -0.07f, 0.052f), 0.026f, 0.007f, 0.020f, J(head));

        // --- Iconic Hair-Ties & Headset ---
        var leftTieAnchor = W(leftTail[0]);
        var rightTieAnchor = W(rightTail[0]);
        darkBuilder.AddBox(leftTieAnchor, new Vector3(0.048f, 0.058f, 0.052f), J(head));
        darkBuilder.AddBox(rightTieAnchor, new Vector3(0.048f, 0.058f, 0.052f), J(head));
        magentaBuilder.AddBox(leftTieAnchor + new Vector3(0f, 0f, 0.004f), new Vector3(0.052f, 0.062f, 0.018f), J(head));
        magentaBuilder.AddBox(rightTieAnchor + new Vector3(0f, 0f, 0.004f), new Vector3(0.052f, 0.062f, 0.018f), J(head));

        // Earcups + mic boom.
        darkBuilder.AddEllipsoid(headPos + new Vector3(0.125f, 0.045f, 0.005f), new Vector3(0.024f, 0.044f, 0.044f), J(head), 12, 8);
        darkBuilder.AddEllipsoid(headPos + new Vector3(-0.125f, 0.045f, 0.005f), new Vector3(0.024f, 0.044f, 0.044f), J(head), 12, 8);
        magentaBuilder.AddBox(headPos + new Vector3(0.145f, 0.045f, 0.005f), new Vector3(0.008f, 0.032f, 0.022f), J(head));
        magentaBuilder.AddBox(headPos + new Vector3(-0.145f, 0.045f, 0.005f), new Vector3(0.008f, 0.032f, 0.022f), J(head));
        darkBuilder.AddCapsule(headPos + new Vector3(0.12f, 0.02f, 0.02f), headPos + new Vector3(0.045f, -0.025f, 0.115f), 0.005f, J(head), 6);

        // --- Twin-Tails (Skinned across 6 SpringBone joints per side!) ---
        AddRibbonChain(hairBuilder, leftTail, W, J, 0.042f, 0.012f);
        AddRibbonChain(hairBuilder, rightTail, W, J, 0.042f, 0.012f);

        // --- Expressive Eyes & Mouth (With real Morph Targets for Blink / Happy / Lip-Sync!) ---
        var faceBuilder = new PrimitiveBuilder(5); // Cyan glowing eyes
        var eyeL = W(leftEye);
        var eyeR = W(rightEye);
        var leftEyeStart = faceBuilder.VertexCount;
        faceBuilder.AddEllipsoid(eyeL + new Vector3(0f, 0.012f, 0.014f), new Vector3(0.022f, 0.027f, 0.009f), J(leftEye), 10, 8);
        var leftEyeEnd = faceBuilder.VertexCount;
        var rightEyeStart = faceBuilder.VertexCount;
        faceBuilder.AddEllipsoid(eyeR + new Vector3(0f, 0.012f, 0.014f), new Vector3(0.022f, 0.027f, 0.009f), J(rightEye), 10, 8);
        var rightEyeEnd = faceBuilder.VertexCount;

        // Mouth accent (on magenta material? Better: put mouth on faceBuilder with morph target 'aa' & 'happy').
        var mouthStart = faceBuilder.VertexCount;
        faceBuilder.AddEllipsoid(headPos + new Vector3(0f, -0.012f, 0.106f), new Vector3(0.020f, 0.006f, 0.006f), J(head), 8, 6);
        var mouthEnd = faceBuilder.VertexCount;

        // Build morph targets for face primitive.
        var blinkDeltas = new Vector3[faceBuilder.VertexCount];
        var blinkLeftDeltas = new Vector3[faceBuilder.VertexCount];
        var blinkRightDeltas = new Vector3[faceBuilder.VertexCount];
        var happyDeltas = new Vector3[faceBuilder.VertexCount];
        var aaDeltas = new Vector3[faceBuilder.VertexCount];

        for (var v = leftEyeStart; v < leftEyeEnd; v++)
        {
            var p = faceBuilder.Positions[v];
            var dy = (eyeL.Y + 0.012f - p.Y) * 0.88f;
            blinkDeltas[v] = new Vector3(0f, dy, 0f);
            blinkLeftDeltas[v] = new Vector3(0f, dy, 0f);
            happyDeltas[v] = new Vector3(0f, dy * 0.65f + 0.004f, 0f);
        }
        for (var v = rightEyeStart; v < rightEyeEnd; v++)
        {
            var p = faceBuilder.Positions[v];
            var dy = (eyeR.Y + 0.012f - p.Y) * 0.88f;
            blinkDeltas[v] = new Vector3(0f, dy, 0f);
            blinkRightDeltas[v] = new Vector3(0f, dy, 0f);
            happyDeltas[v] = new Vector3(0f, dy * 0.65f + 0.004f, 0f);
        }
        for (var v = mouthStart; v < mouthEnd; v++)
        {
            var p = faceBuilder.Positions[v];
            var relY = p.Y - (headPos.Y - 0.012f);
            aaDeltas[v] = new Vector3(0f, relY * 2.2f - 0.005f, 0.002f);
            happyDeltas[v] = new Vector3((p.X - headPos.X) * 0.35f, MathF.Abs(p.X - headPos.X) * 0.45f, 0.001f);
        }

        // --- Torso (Blouse + Cyber Skirt + Necktie) ---
        blouseBuilder.AddCapsule(W(hips) + new Vector3(0f, 0.04f, 0f), W(upperChest) + new Vector3(0f, 0.07f, 0f), 0.105f, J(chest), 16);
        // Collar accents.
        cyanBuilder.AddBox(W(upperChest) + new Vector3(0f, 0.085f, 0.03f), new Vector3(0.14f, 0.025f, 0.095f), J(upperChest));
        // Pleated cyber skirt cone around hips.
        darkBuilder.AddConeFrustum(W(hips) + new Vector3(0f, 0.03f, 0f), W(hips) + new Vector3(0f, -0.24f, 0f), 0.115f, 0.21f, J(hips), 18);
        cyanBuilder.AddConeFrustum(W(hips) + new Vector3(0f, -0.21f, 0f), W(hips) + new Vector3(0f, -0.245f, 0f), 0.20f, 0.215f, J(hips), 18);

        // Necktie skinned across 3 SpringBone joints.
        AddRibbonChain(cyanBuilder, tieChain, W, J, 0.026f, 0.036f);

        // --- Arms (UpperArm skin + Detached Cyber Sleeves on LowerArm + Hands) ---
        skinBuilder.AddCapsule(W(leftUpperArm), W(leftLowerArm), 0.036f, J(leftUpperArm), 10);
        darkBuilder.AddCapsule(W(leftLowerArm), W(leftHand), 0.044f, J(leftLowerArm), 10);
        cyanBuilder.AddCapsule(W(leftHand) + new Vector3(-0.025f, 0.005f, -0.005f), W(leftHand), 0.047f, J(leftLowerArm), 10);
        skinBuilder.AddEllipsoid(W(leftHand) + new Vector3(0.035f, -0.008f, 0.01f), new Vector3(0.034f, 0.026f, 0.040f), J(leftHand), 10, 8);

        skinBuilder.AddCapsule(W(rightUpperArm), W(rightLowerArm), 0.036f, J(rightUpperArm), 10);
        darkBuilder.AddCapsule(W(rightLowerArm), W(rightHand), 0.044f, J(rightLowerArm), 10);
        cyanBuilder.AddCapsule(W(rightHand) + new Vector3(0.025f, 0.005f, -0.005f), W(rightHand), 0.047f, J(rightLowerArm), 10);
        skinBuilder.AddEllipsoid(W(rightHand) + new Vector3(-0.035f, -0.008f, 0.01f), new Vector3(0.034f, 0.026f, 0.040f), J(rightHand), 10, 8);

        // --- Legs (for full-body framing) ---
        skinBuilder.AddCapsule(W(leftUpperLeg), W(leftLowerLeg), 0.052f, J(leftUpperLeg), 10);
        darkBuilder.AddCapsule(W(leftLowerLeg), W(leftFoot), 0.044f, J(leftLowerLeg), 10);
        skinBuilder.AddCapsule(W(rightUpperLeg), W(rightLowerLeg), 0.052f, J(rightUpperLeg), 10);
        darkBuilder.AddCapsule(W(rightLowerLeg), W(rightFoot), 0.044f, J(rightLowerLeg), 10);

        var facePrimitive = faceBuilder.Build([
            new VrmMorphTarget { Name = "blink", PositionDeltas = blinkDeltas },
            new VrmMorphTarget { Name = "blinkLeft", PositionDeltas = blinkLeftDeltas },
            new VrmMorphTarget { Name = "blinkRight", PositionDeltas = blinkRightDeltas },
            new VrmMorphTarget { Name = "happy", PositionDeltas = happyDeltas },
            new VrmMorphTarget { Name = "aa", PositionDeltas = aaDeltas }
        ]);

        var mesh = new VrmMesh
        {
            Name = "CyberIdolProcedural",
            Primitives =
            [
                skinBuilder.Build([]),
                hairBuilder.Build([]),
                blouseBuilder.Build([]),
                darkBuilder.Build([]),
                magentaBuilder.Build([]),
                cyanBuilder.Build([]),
                facePrimitive
            ],
            DefaultMorphWeights = [0f, 0f, 0f, 0f, 0f]
        };

        var humanoid = new Dictionary<HumanoidBone, int>
        {
            [HumanoidBone.Hips] = hips,
            [HumanoidBone.Spine] = spine,
            [HumanoidBone.Chest] = chest,
            [HumanoidBone.UpperChest] = upperChest,
            [HumanoidBone.Neck] = neck,
            [HumanoidBone.Head] = head,
            [HumanoidBone.LeftEye] = leftEye,
            [HumanoidBone.RightEye] = rightEye,
            [HumanoidBone.LeftShoulder] = leftShoulder,
            [HumanoidBone.LeftUpperArm] = leftUpperArm,
            [HumanoidBone.LeftLowerArm] = leftLowerArm,
            [HumanoidBone.LeftHand] = leftHand,
            [HumanoidBone.RightShoulder] = rightShoulder,
            [HumanoidBone.RightUpperArm] = rightUpperArm,
            [HumanoidBone.RightLowerArm] = rightLowerArm,
            [HumanoidBone.RightHand] = rightHand,
            [HumanoidBone.LeftUpperLeg] = leftUpperLeg,
            [HumanoidBone.LeftLowerLeg] = leftLowerLeg,
            [HumanoidBone.LeftFoot] = leftFoot,
            [HumanoidBone.RightUpperLeg] = rightUpperLeg,
            [HumanoidBone.RightLowerLeg] = rightLowerLeg,
            [HumanoidBone.RightFoot] = rightFoot
        };

        var expressions = new Dictionary<string, VrmExpression>(StringComparer.OrdinalIgnoreCase)
        {
            ["blink"] = new() { Name = "blink", MorphBindings = [new(0, 0, 1f)] },
            ["blinkLeft"] = new() { Name = "blinkLeft", MorphBindings = [new(0, 1, 1f)] },
            ["blinkRight"] = new() { Name = "blinkRight", MorphBindings = [new(0, 2, 1f)] },
            ["happy"] = new() { Name = "happy", MorphBindings = [new(0, 3, 1f)] },
            ["aa"] = new() { Name = "aa", MorphBindings = [new(0, 4, 1f)] }
        };

        // Colliders attached to Head and Chest so twin-tails glide smoothly outside shoulders.
        var colliders = new List<VrmCollider>
        {
            new(head, VrmColliderShape.Sphere, new Vector3(0f, 0.055f, 0f), new Vector3(0f, 0.055f, 0f), 0.135f),
            new(chest, VrmColliderShape.Sphere, new Vector3(0f, 0.04f, 0f), new Vector3(0f, 0.04f, 0f), 0.145f)
        };

        var springChains = new List<VrmSpringBoneChain>
        {
            new()
            {
                Name = "TwinTailLeft",
                JointNodeIndices = leftTail,
                Stiffness = 0.72f,
                GravityPower = 0.42f,
                GravityDirection = new Vector3(0.12f, -1f, -0.05f),
                DragForce = 0.34f,
                HitRadius = 0.032f,
                ColliderIndices = [0, 1]
            },
            new()
            {
                Name = "TwinTailRight",
                JointNodeIndices = rightTail,
                Stiffness = 0.72f,
                GravityPower = 0.42f,
                GravityDirection = new Vector3(-0.12f, -1f, -0.05f),
                DragForce = 0.34f,
                HitRadius = 0.032f,
                ColliderIndices = [0, 1]
            },
            new()
            {
                Name = "Necktie",
                JointNodeIndices = tieChain,
                Stiffness = 0.95f,
                GravityPower = 0.48f,
                GravityDirection = new Vector3(0f, -1f, 0.05f),
                DragForce = 0.42f,
                HitRadius = 0.018f,
                ColliderIndices = [1]
            }
        };

        return new VrmDocument
        {
            Metadata = new VrmMetadata(
                Title: "FuFuVrm Procedural Cyber-Idol Placeholder",
                Version: "0.1.0",
                Author: "FuFuVrm",
                License: "https://github.com/tacticodotai/apache2.0nc",
                SpecVersion: VrmSpecVersion.Vrm1),
            Nodes = nodes,
            RootNodeIndices = [root],
            Meshes = [mesh],
            Skins =
            [
                new VrmSkin
                {
                    Name = "AvatarSkin",
                    SkeletonRootNodeIndex = hips,
                    JointNodeIndices = jointNodes.ToArray(),
                    InverseBindMatrices = ibms
                }
            ],
            Materials = materials,
            Textures = [],
            HumanoidBones = humanoid,
            Expressions = expressions,
            Colliders = colliders,
            SpringBoneChains = springChains,
            LookAt = new VrmLookAtSpec(),
            Animations = []
        };
    }

    private static void AddRibbonChain(
        PrimitiveBuilder builder,
        int[] chainNodes,
        Func<int, Vector3> worldPos,
        Func<int, ushort> jointIdx,
        float startRadius,
        float endRadius)
    {
        for (var i = 0; i < chainNodes.Length - 1; i++)
        {
            var t0 = i / (float)(chainNodes.Length - 1);
            var t1 = (i + 1) / (float)(chainNodes.Length - 1);
            var r0 = startRadius + (endRadius - startRadius) * t0;
            var r1 = startRadius + (endRadius - startRadius) * t1;
            builder.AddSkinnedSegment(
                worldPos(chainNodes[i]),
                worldPos(chainNodes[i + 1]),
                r0,
                r1,
                jointIdx(chainNodes[i]),
                jointIdx(chainNodes[i + 1]),
                10);
        }
    }

    private sealed class PrimitiveBuilder(int materialIndex)
    {
        public List<Vector3> Positions { get; } = [];
        private readonly List<Vector3> _normals = [];
        private readonly List<Vector2> _uvs = [];
        private readonly List<ushort> _joints = [];
        private readonly List<Vector4> _weights = [];
        private readonly List<uint> _indices = [];

        public int VertexCount => Positions.Count;

        private uint AddVertex(Vector3 pos, Vector3 normal, Vector2 uv, ushort j0, ushort j1 = 0, float w0 = 1f, float w1 = 0f)
        {
            var idx = (uint)Positions.Count;
            Positions.Add(pos);
            _normals.Add(VrmMath.SafeNormalize(normal, Vector3.UnitY));
            _uvs.Add(uv);
            _joints.Add(j0);
            _joints.Add(j1);
            _joints.Add(0);
            _joints.Add(0);
            _weights.Add(new Vector4(w0, w1, 0f, 0f));
            return idx;
        }

        private void AddTri(uint a, uint b, uint c)
        {
            _indices.Add(a);
            _indices.Add(b);
            _indices.Add(c);
        }

        public void AddEllipsoid(Vector3 center, Vector3 radii, ushort joint, int slices, int stacks)
        {
            var start = (uint)Positions.Count;
            for (var s = 0; s <= stacks; s++)
            {
                var v = s / (float)stacks;
                var phi = v * MathF.PI;
                var sinPhi = MathF.Sin(phi);
                var cosPhi = MathF.Cos(phi);
                for (var i = 0; i <= slices; i++)
                {
                    var u = i / (float)slices;
                    var theta = u * MathF.PI * 2f;
                    var dir = new Vector3(sinPhi * MathF.Cos(theta), cosPhi, sinPhi * MathF.Sin(theta));
                    var pos = center + dir * radii;
                    var norm = new Vector3(dir.X / Math.Max(radii.X, 1e-4f), dir.Y / Math.Max(radii.Y, 1e-4f), dir.Z / Math.Max(radii.Z, 1e-4f));
                    AddVertex(pos, norm, new Vector2(u, v), joint);
                }
            }

            var row = (uint)(slices + 1);
            for (var s = 0; s < stacks; s++)
            {
                for (var i = 0; i < slices; i++)
                {
                    var a = start + (uint)s * row + (uint)i;
                    var b = a + row;
                    AddTri(a, a + 1, b);
                    AddTri(a + 1, b + 1, b);
                }
            }
        }

        public void AddBox(Vector3 center, Vector3 size, ushort joint)
        {
            var h = size * 0.5f;
            void AddFace(Vector3 n, Vector3 u, Vector3 v)
            {
                var b = (uint)Positions.Count;
                AddVertex(center + n - u - v, n, new Vector2(0, 0), joint);
                AddVertex(center + n + u - v, n, new Vector2(1, 0), joint);
                AddVertex(center + n + u + v, n, new Vector2(1, 1), joint);
                AddVertex(center + n - u + v, n, new Vector2(0, 1), joint);
                AddTri(b, b + 1, b + 2);
                AddTri(b, b + 2, b + 3);
            }

            AddFace(new Vector3(0, 0, h.Z), new Vector3(h.X, 0, 0), new Vector3(0, h.Y, 0));
            AddFace(new Vector3(0, 0, -h.Z), new Vector3(-h.X, 0, 0), new Vector3(0, h.Y, 0));
            AddFace(new Vector3(h.X, 0, 0), new Vector3(0, 0, -h.Z), new Vector3(0, h.Y, 0));
            AddFace(new Vector3(-h.X, 0, 0), new Vector3(0, 0, h.Z), new Vector3(0, h.Y, 0));
            AddFace(new Vector3(0, h.Y, 0), new Vector3(h.X, 0, 0), new Vector3(0, 0, -h.Z));
            AddFace(new Vector3(0, -h.Y, 0), new Vector3(h.X, 0, 0), new Vector3(0, 0, h.Z));
        }

        public void AddCapsule(Vector3 a, Vector3 b, float radius, ushort joint, int sides)
        {
            AddSkinnedSegment(a, b, radius, radius, joint, joint, sides);
            AddEllipsoid(a, new Vector3(radius), joint, Math.Max(8, sides), 6);
            AddEllipsoid(b, new Vector3(radius), joint, Math.Max(8, sides), 6);
        }

        public void AddConeFrustum(Vector3 top, Vector3 bottom, float topRadius, float bottomRadius, ushort joint, int sides) =>
            AddSkinnedSegment(top, bottom, topRadius, bottomRadius, joint, joint, sides);

        public void AddTaperedBlade(Vector3 top, Vector3 tip, float topWidth, float tipWidth, float depth, ushort joint)
        {
            var dir = VrmMath.SafeNormalize(tip - top, -Vector3.UnitY);
            var side = VrmMath.SafeNormalize(Vector3.Cross(dir, Vector3.UnitZ), Vector3.UnitX);
            var fwd = Vector3.Cross(side, dir);

            var v0 = AddVertex(top - side * topWidth + fwd * depth * 0.5f, fwd, new Vector2(0, 0), joint);
            var v1 = AddVertex(top + side * topWidth + fwd * depth * 0.5f, fwd, new Vector2(1, 0), joint);
            var v2 = AddVertex(tip + side * tipWidth + fwd * depth * 0.2f, fwd, new Vector2(0.8f, 1), joint);
            var v3 = AddVertex(tip - side * tipWidth + fwd * depth * 0.2f, fwd, new Vector2(0.2f, 1), joint);
            var v4 = AddVertex(top - side * topWidth - fwd * depth * 0.5f, -fwd, new Vector2(0, 0), joint);
            var v5 = AddVertex(top + side * topWidth - fwd * depth * 0.5f, -fwd, new Vector2(1, 0), joint);
            var v6 = AddVertex(tip + side * tipWidth - fwd * depth * 0.2f, -fwd, new Vector2(0.8f, 1), joint);
            var v7 = AddVertex(tip - side * tipWidth - fwd * depth * 0.2f, -fwd, new Vector2(0.2f, 1), joint);

            AddTri(v0, v1, v2); AddTri(v0, v2, v3);
            AddTri(v5, v4, v7); AddTri(v5, v7, v6);
            AddTri(v1, v5, v6); AddTri(v1, v6, v2);
            AddTri(v4, v0, v3); AddTri(v4, v3, v7);
        }

        public void AddSkinnedSegment(Vector3 p0, Vector3 p1, float r0, float r1, ushort j0, ushort j1, int sides)
        {
            var axis = VrmMath.SafeNormalize(p1 - p0, -Vector3.UnitY);
            var refUp = MathF.Abs(Vector3.Dot(axis, Vector3.UnitZ)) < 0.9f ? Vector3.UnitZ : Vector3.UnitX;
            var tangent = VrmMath.SafeNormalize(Vector3.Cross(refUp, axis), Vector3.UnitX);
            var bitangent = Vector3.Cross(axis, tangent);

            const int rings = 3;
            var baseVert = (uint)Positions.Count;
            for (var r = 0; r <= rings; r++)
            {
                var t = r / (float)rings;
                var center = Vector3.Lerp(p0, p1, t);
                var radius = r0 + (r1 - r0) * t;
                var w1 = t;
                var w0 = 1f - t;
                for (var i = 0; i <= sides; i++)
                {
                    var u = i / (float)sides;
                    var ang = u * MathF.PI * 2f;
                    var radial = tangent * MathF.Cos(ang) + bitangent * MathF.Sin(ang);
                    AddVertex(center + radial * radius, radial, new Vector2(u, t), j0, j1, w0, w1);
                }
            }

            var stride = (uint)(sides + 1);
            for (var r = 0; r < rings; r++)
            {
                for (var i = 0; i < sides; i++)
                {
                    var a = baseVert + (uint)r * stride + (uint)i;
                    var b = a + stride;
                    AddTri(a, a + 1, b);
                    AddTri(a + 1, b + 1, b);
                }
            }
        }

        public VrmPrimitive Build(IReadOnlyList<VrmMorphTarget> morphTargets) => new()
        {
            Positions = Positions.ToArray(),
            Normals = _normals.ToArray(),
            TexCoords = _uvs.ToArray(),
            JointIndices = _joints.ToArray(),
            JointWeights = _weights.ToArray(),
            Indices = _indices.ToArray(),
            MaterialIndex = materialIndex,
            MorphTargets = morphTargets
        };
    }
}
