using System.Buffers.Binary;
using System.Numerics;
using System.Text;

using FuFuVrm;
using FuFuVrm.Animator;
using FuFuVrm.Cli;
using FuFuVrm.Export;
using FuFuVrm.FirstPerson;
using FuFuVrm.Humanoid;
using FuFuVrm.MeshData;
using FuFuVrm.MToon;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;
using FuFuVrm.Textures;
using FuFuVrm.Vrma;
using VrmExpression = FuFuVrm.Spec.VrmExpression;

namespace FuFuVrm.Tests.Spec;

/// <summary>
/// Tests for the Mesh/Skin slice: glTF mesh + skin reading, morph target deltas and skinning matrices.
/// Fixture: a 4-vertex quad (2 triangles), 1 morph target ("Smile"), 2 joints / 1 skin.
/// </summary>
internal static class MeshSkinTests
{
    private const float Eps = 1e-4f;

    public static void RunAll(Action<string, Action> run)
    {
        run("MS-01 mesh primitive: 2 triangles / positions / indices / material", Test_PrimitiveGeometry);
        run("MS-02 vertex attributes: normals, uvs, normalized colors", Test_VertexAttributes);
        run("MS-03 skin data: joints + inverse bind matrices + JOINTS_0/WEIGHTS_0", Test_SkinData);
        run("MS-04 morph target: name, deltas and default weight", Test_MorphTarget);
        run("MS-05 skinning matrices are identity at the bind pose", Test_SkinningIdentity);
        run("MS-06 skinning matrix follows joint translation", Test_SkinningTranslation);
        run("MS-07 skinning matrix rotates about the joint pivot", Test_SkinningRotation);
        run("MS-08 missing inverseBindMatrices default to identity (and GLB path)", Test_MissingInverseBindsAndGlb);
    }

    // ---------- assertions ----------

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    private static void Near(float actual, float expected, string what, float eps = Eps) =>
        Check(MathF.Abs(actual - expected) <= eps, $"{what}: expected {expected}, got {actual}");

    private static void NearVec(Vector3 actual, Vector3 expected, string what, float eps = Eps) =>
        Check(Vector3.Distance(actual, expected) <= eps, $"{what}: expected {expected}, got {actual}");

    private static void NearMatrix(Matrix4x4 actual, Matrix4x4 expected, string what, float eps = Eps)
    {
        var a = FlattenMatrix(actual);
        var e = FlattenMatrix(expected);
        for (var i = 0; i < 16; i++)
        {
            Check(MathF.Abs(a[i] - e[i]) <= eps, $"{what}: element {i} expected {e[i]}, got {a[i]}");
        }
    }

    // ---------- tests ----------

    private static void Test_PrimitiveGeometry()
    {
        var mesh = BuildFixture().Set.Meshes[0];

        Check(mesh.Name == "Face", "mesh name");
        Check(mesh.Primitives.Count == 1, "primitive count");
        var primitive = mesh.Primitives[0];
        Check(primitive.VertexCount == 4, "vertex count");
        Check(primitive.TriangleCount == 2, "2 triangles");
        Check(primitive.Indices.SequenceEqual(new uint[] { 0, 1, 2, 2, 3, 0 }), "triangle indices");
        Check(primitive.MaterialIndex == 2, "material index");

        NearVec(primitive.Positions[0], new Vector3(0f, 0f, 0f), "position 0");
        NearVec(primitive.Positions[1], new Vector3(1f, 0f, 0f), "position 1");
        NearVec(primitive.Positions[2], new Vector3(1f, 1f, 0f), "position 2");
        NearVec(primitive.Positions[3], new Vector3(0f, 1f, 0f), "position 3");
    }

    private static void Test_VertexAttributes()
    {
        var primitive = BuildFixture().Set.Meshes[0].Primitives[0];

        Check(primitive.Normals is not null && primitive.Normals.Length == 4, "normal count");
        NearVec(primitive.Normals![2], new Vector3(0f, 0f, 1f), "normal 2");

        Check(primitive.Uvs is not null && primitive.Uvs.Length == 4, "uv count");
        Near(primitive.Uvs![2].X, 0.75f, "uv 2.x");
        Near(primitive.Uvs![2].Y, 1f, "uv 2.y");

        // COLOR_0 is unsigned-byte normalized RGBA: 0..255 maps to 0..1.
        Check(primitive.Colors is not null && primitive.Colors.Length == 4, "color count");
        Near(primitive.Colors![0].X, 1f, "color 0 red");
        Near(primitive.Colors![0].Y, 0f, "color 0 green");
        Near(primitive.Colors![2].Z, 1f, "color 2 blue");
        Near(primitive.Colors![2].W, 128f / 255f, "color 2 alpha (normalized byte)");
    }

    private static void Test_SkinData()
    {
        var fixture = BuildFixture();
        var primitive = fixture.Set.Meshes[0].Primitives[0];

        Check(primitive.Joints4 is not null && primitive.Joints4.Length == 4, "JOINTS_0 count");
        Check(primitive.Weights4 is not null && primitive.Weights4.Length == 4, "WEIGHTS_0 count");
        Check(primitive.Joints4![0] == new VrmSkinJoints(0, 1, 0, 0), "joints vertex 0");
        Check(primitive.Joints4![2] == new VrmSkinJoints(1, 0, 0, 0), "joints vertex 2");
        Near(primitive.Weights4![0].X, 0.75f, "weights vertex 0 x");
        Near(primitive.Weights4![0].Y, 0.25f, "weights vertex 0 y");
        Near(primitive.Weights4![2].X, 0.5f, "weights vertex 2 x");
        Near(primitive.Weights4![2].Y, 0.5f, "weights vertex 2 y");

        Check(fixture.Set.Skins.Count == 1, "skin count");
        var skin = fixture.Set.Skins[0];
        Check(skin.Name == "Armature", "skin name");
        Check(skin.Joints.SequenceEqual(new[] { 1, 2 }), "skin joint node indices");
        Check(skin.SkeletonNode == 0, "skin skeleton node");
        Check(skin.InverseBindMatrices.Length == 2, "inverse bind matrix count");

        for (var i = 0; i < 2; i++)
        {
            Check(Matrix4x4.Invert(fixture.Skeleton.GetWorldMatrix(i + 1), out var expected), "bind pose invertible");
            NearMatrix(skin.InverseBindMatrices[i], expected, $"inverse bind {i}");
        }
    }

    private static void Test_MorphTarget()
    {
        var mesh = BuildFixture().Set.Meshes[0];

        Check(mesh.MorphTargets.Count == 1, "morph target count");
        var target = mesh.MorphTargets[0];
        Check(target.Name == "Smile", "morph target name from extras.targetNames");
        Check(target.PositionDeltas.Length == 4, "position delta count");
        NearVec(target.PositionDeltas[1], new Vector3(0f, 0.25f, 0f), "position delta 1");
        NearVec(target.PositionDeltas[2], new Vector3(0f, 0.5f, 0f), "position delta 2");
        NearVec(target.PositionDeltas[3], new Vector3(0f, 0.75f, 0f), "position delta 3");
        Check(target.NormalDeltas is not null && target.NormalDeltas.Length == 4, "normal delta count");
        NearVec(target.NormalDeltas![3], new Vector3(0.3f, 0f, 0f), "normal delta 3");

        Check(mesh.Weights.Length == 1, "mesh default weights");
        Near(mesh.Weights[0], 0.5f, "default weight 0");

        // delta * default weight (0.5)
        var morphed = mesh.ComputeMorphedPositions();
        NearVec(morphed[0], new Vector3(0f, 0f, 0f), "morphed 0");
        NearVec(morphed[1], new Vector3(1f, 0.125f, 0f), "morphed 1 at weight 0.5");
        NearVec(morphed[2], new Vector3(1f, 1.25f, 0f), "morphed 2 at weight 0.5");

        // explicit weight 1 applies the raw delta
        var full = mesh.ComputeMorphedPositions(new[] { 1f });
        NearVec(full[2], new Vector3(1f, 1.5f, 0f), "morphed 2 at weight 1");
        NearVec(full[3], new Vector3(0f, 1.75f, 0f), "morphed 3 at weight 1");

        // weight 0 leaves the base mesh untouched
        var none = mesh.ComputeMorphedPositions(new[] { 0f });
        NearVec(none[3], new Vector3(0f, 1f, 0f), "morphed 3 at weight 0");
    }

    private static void Test_SkinningIdentity()
    {
        var fixture = BuildFixture();
        var matrices = VrmSkinning.ComputeSkinningMatrices(fixture.Skeleton, fixture.Set.Skins[0]);

        Check(matrices.Length == 2, "skinning matrix count");
        for (var i = 0; i < matrices.Length; i++)
        {
            Check(VrmSkinning.IsIdentity(matrices[i]), $"skinning matrix {i} identity at bind pose");
        }

        Check(VrmSkinning.CountNonIdentity(matrices) == 0, "no non-identity matrices at bind pose");
        Check(!VrmSkinning.IsIdentity(Matrix4x4.CreateTranslation(0.01f, 0f, 0f)), "translation is not identity");
    }

    private static void Test_SkinningTranslation()
    {
        var fixture = BuildFixture();
        var skeleton = fixture.Skeleton;
        var skin = fixture.Set.Skins[0];

        // Move Hips +1 on Z: the whole chain translates rigidly.
        skeleton.Node(1).LocalPosition = new Vector3(1f, 0f, 1f);
        skeleton.MarkDirty();

        var matrices = VrmSkinning.ComputeSkinningMatrices(skeleton, skin);
        for (var i = 0; i < matrices.Length; i++)
        {
            NearMatrix(matrices[i], Matrix4x4.CreateTranslation(0f, 0f, 1f), $"joint {i} skinning matrix = +1 on Z");
            var moved = Vector3.Transform(new Vector3(2f, 1f, 0f), matrices[i]);
            NearVec(moved, new Vector3(2f, 1f, 1f), $"joint {i} transformed point");
        }

        Check(VrmSkinning.CountNonIdentity(matrices) == 2, "both matrices left the identity after the move");
    }

    private static void Test_SkinningRotation()
    {
        var fixture = BuildFixture();
        var skeleton = fixture.Skeleton;
        var skin = fixture.Set.Skins[0];

        // Rotate Hips 90 degrees about Z: the chain pivots about the Hips joint at (1, 0, 0).
        skeleton.SetLocalRotation(1, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f));

        var pivot = new Vector3(1f, 0f, 0f);
        var expected = Matrix4x4.CreateTranslation(-pivot)
            * Matrix4x4.CreateRotationZ(MathF.PI / 2f)
            * Matrix4x4.CreateTranslation(pivot);
        var matrices = VrmSkinning.ComputeSkinningMatrices(skeleton, skin);
        for (var i = 0; i < matrices.Length; i++)
        {
            NearMatrix(matrices[i], expected, $"joint {i} skinning matrix = 90 deg about the hips pivot");
            NearVec(Vector3.Transform(new Vector3(2f, 0f, 0f), matrices[i]), new Vector3(1f, 1f, 0f), $"joint {i} rotated point");
            NearVec(Vector3.Transform(pivot, matrices[i]), pivot, $"joint {i} keeps the pivot");
        }

        Check(VrmSkinning.CountNonIdentity(matrices) == 2, "rotation leaves the identity");
    }

    private static void Test_MissingInverseBindsAndGlb()
    {
        const string skinOnlyJson = """
        {
          "asset": {"version": "2.0"},
          "skins": [{"joints": [0, 1, 2]}]
        }
        """;

        var set = VrmMeshReader.Read(skinOnlyJson);
        Check(set.Skins.Count == 1, "skin without inverseBindMatrices still reads");
        var skin = set.Skins[0];
        Check(skin.Joints.SequenceEqual(new[] { 0, 1, 2 }), "joints read");
        Check(skin.InverseBindMatrices.Length == 3, "identity matrices fill the joint count");
        for (var i = 0; i < skin.InverseBindMatrices.Length; i++)
        {
            Check(VrmSkinning.IsIdentity(skin.InverseBindMatrices[i]), $"default inverse bind {i} is identity");
        }

        Check(skin.SkeletonNode == -1, "skeleton node defaults to -1");

        var fixture = BuildFixture();
        var glb = BuildGlb(fixture.Json, fixture.Bin);
        var fromGlb = VrmMeshReader.ReadFromGlb(glb);
        Check(fromGlb.Meshes.Count == 1 && fromGlb.Meshes[0].Name == "Face", "GLB path reads the mesh");
        Check(fromGlb.Skins.Count == 1 && fromGlb.Skins[0].Joints.Length == 2, "GLB path reads the skin");
        NearVec(fromGlb.Meshes[0].Primitives[0].Positions[2], new Vector3(1f, 1f, 0f), "GLB path position 2");
    }

    // ---------- fixture data (4-vertex quad, 2 triangles, 1 morph target, 2 joints) ----------

    private static readonly Vector3[] QuadPositions =
    {
        new(0f, 0f, 0f), new(1f, 0f, 0f), new(1f, 1f, 0f), new(0f, 1f, 0f),
    };

    private static readonly Vector3[] QuadNormals =
    {
        new(0f, 0f, 1f), new(0f, 0f, 1f), new(0f, 0f, 1f), new(0f, 0f, 1f),
    };

    private static readonly Vector2[] QuadUvs =
    {
        new(0.25f, 0.5f), new(0.75f, 0.5f), new(0.75f, 1f), new(0.25f, 1f),
    };

    private static readonly byte[] QuadColorsRgba8 =
    {
        255, 0, 0, 255,
        0, 255, 0, 255,
        0, 0, 255, 128,
        255, 255, 255, 255,
    };

    private static readonly ushort[] QuadJoints =
    {
        0, 1, 0, 0,
        1, 1, 0, 0,
        1, 0, 0, 0,
        0, 1, 0, 0,
    };

    private static readonly Vector4[] QuadWeights =
    {
        new(0.75f, 0.25f, 0f, 0f),
        new(1f, 0f, 0f, 0f),
        new(0.5f, 0.5f, 0f, 0f),
        new(0.6f, 0.4f, 0f, 0f),
    };

    private static readonly ushort[] QuadIndices = { 0, 1, 2, 2, 3, 0 };

    private static readonly Vector3[] SmilePositionDeltas =
    {
        new(0f, 0f, 0f), new(0f, 0.25f, 0f), new(0f, 0.5f, 0f), new(0f, 0.75f, 0f),
    };

    private static readonly Vector3[] SmileNormalDeltas =
    {
        new(0f, 0f, 0f), new(0.1f, 0f, 0f), new(0.2f, 0f, 0f), new(0.3f, 0f, 0f),
    };

    // ---------- fixture builder ----------

    private sealed class Fixture
    {
        public string Json = string.Empty;
        public byte[] Bin = Array.Empty<byte>();
        public VrmMeshSet Set = new();
        public Skeleton Skeleton = null!;
    }

    private static Skeleton BuildBindSkeleton() => new(new[]
    {
        new SkeletonNode(), // 0 Root
        new SkeletonNode { ParentIndex = 0, LocalPosition = new Vector3(1f, 0f, 0f) }, // 1 Hips  (joint 0)
        new SkeletonNode
        {
            ParentIndex = 1,
            LocalPosition = new Vector3(0f, 1f, 0f),
            LocalRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f),
        }, // 2 Spine (joint 1)
    });

    private static Fixture BuildFixture()
    {
        var skeleton = BuildBindSkeleton();
        var inverseBind = new Matrix4x4[2];
        for (var joint = 0; joint < inverseBind.Length; joint++)
        {
            if (!Matrix4x4.Invert(skeleton.GetWorldMatrix(joint + 1), out inverseBind[joint]))
            {
                throw new Exception("bind pose matrix is not invertible");
            }
        }

        var builder = new GltfBuilder();
        var position = builder.AddFloatAccessor(Flatten(QuadPositions), "VEC3", 4);
        var normal = builder.AddFloatAccessor(Flatten(QuadNormals), "VEC3", 4);
        var uv = builder.AddFloatAccessor(Flatten(QuadUvs), "VEC2", 4);
        var color = builder.AddByteAccessor(QuadColorsRgba8, "VEC4", 4, normalized: true);
        var joints = builder.AddUInt16Accessor(QuadJoints, "VEC4", 4);
        var weights = builder.AddFloatAccessor(Flatten(QuadWeights), "VEC4", 4);
        var indices = builder.AddUInt16Accessor(QuadIndices, "SCALAR", 6);
        var smilePosition = builder.AddFloatAccessor(Flatten(SmilePositionDeltas), "VEC3", 4);
        var smileNormal = builder.AddFloatAccessor(Flatten(SmileNormalDeltas), "VEC3", 4);
        var inverseBindAccessor = builder.AddMatrixAccessor(inverseBind);
        var bin = builder.ToArray();

        var json = $$"""
        {
          "asset": {"version": "2.0"},
          "buffers": [{"byteLength": {{bin.Length}}}],
          "bufferViews": [{{builder.ViewsJson}}],
          "accessors": [{{builder.AccessorsJson}}],
          "meshes": [{
            "name": "Face",
            "weights": [0.5],
            "extras": {"targetNames": ["Smile"]},
            "primitives": [{
              "attributes": {"POSITION": {{position}}, "NORMAL": {{normal}}, "TEXCOORD_0": {{uv}},
                             "COLOR_0": {{color}}, "JOINTS_0": {{joints}}, "WEIGHTS_0": {{weights}}},
              "indices": {{indices}},
              "material": 2,
              "mode": 4,
              "targets": [{"POSITION": {{smilePosition}}, "NORMAL": {{smileNormal}}}]
            }]
          }],
          "materials": [{"name": "M0"}, {"name": "M1"}, {"name": "M2"}],
          "skins": [{
            "name": "Armature",
            "joints": [1, 2],
            "inverseBindMatrices": {{inverseBindAccessor}},
            "skeleton": 0
          }],
          "nodes": [
            {"name": "Root"},
            {"name": "Hips", "translation": [1, 0, 0], "children": [2]},
            {"name": "Spine", "translation": [0, 1, 0], "rotation": [0, 0, 0.70710678, 0.70710678]}
          ]
        }
        """;

        return new Fixture
        {
            Json = json,
            Bin = bin,
            Set = VrmMeshReader.Read(json, bin),
            Skeleton = skeleton,
        };
    }

    private static float[] Flatten(Vector2[] values)
    {
        var result = new float[values.Length * 2];
        for (var i = 0; i < values.Length; i++)
        {
            result[i * 2] = values[i].X;
            result[i * 2 + 1] = values[i].Y;
        }

        return result;
    }

    private static float[] Flatten(Vector3[] values)
    {
        var result = new float[values.Length * 3];
        for (var i = 0; i < values.Length; i++)
        {
            result[i * 3] = values[i].X;
            result[i * 3 + 1] = values[i].Y;
            result[i * 3 + 2] = values[i].Z;
        }

        return result;
    }

    private static float[] Flatten(Vector4[] values)
    {
        var result = new float[values.Length * 4];
        for (var i = 0; i < values.Length; i++)
        {
            result[i * 4] = values[i].X;
            result[i * 4 + 1] = values[i].Y;
            result[i * 4 + 2] = values[i].Z;
            result[i * 4 + 3] = values[i].W;
        }

        return result;
    }

    /// <summary>Row-major (M11..M44) order, which is what the glTF column-major MAT4 accessor holds for a row-vector matrix.</summary>
    private static float[] FlattenMatrix(Matrix4x4 m) => new[]
    {
        m.M11, m.M12, m.M13, m.M14,
        m.M21, m.M22, m.M23, m.M24,
        m.M31, m.M32, m.M33, m.M34,
        m.M41, m.M42, m.M43, m.M44,
    };

    /// <summary>Tiny glTF JSON + BIN assembler: bufferViews and accessors get consecutive indices.</summary>
    private sealed class GltfBuilder
    {
        private readonly List<byte> _bin = new();
        private readonly List<string> _views = new();
        private readonly List<string> _accessors = new();

        public string ViewsJson => string.Join(", ", _views);

        public string AccessorsJson => string.Join(", ", _accessors);

        public byte[] ToArray() => _bin.ToArray();

        public int AddFloatAccessor(ReadOnlySpan<float> values, string type, int count, bool normalized = false)
        {
            Align4();
            var offset = _bin.Count;
            var buffer = new byte[4];
            foreach (var value in values)
            {
                BinaryPrimitives.WriteSingleLittleEndian(buffer, value);
                _bin.Add(buffer[0]);
                _bin.Add(buffer[1]);
                _bin.Add(buffer[2]);
                _bin.Add(buffer[3]);
            }

            return AddAccessor(offset, values.Length * 4, 5126, count, type, normalized);
        }

        public int AddUInt16Accessor(ReadOnlySpan<ushort> values, string type, int count)
        {
            Align4();
            var offset = _bin.Count;
            foreach (var value in values)
            {
                _bin.Add((byte)(value & 0xFF));
                _bin.Add((byte)(value >> 8));
            }

            return AddAccessor(offset, values.Length * 2, 5123, count, type, normalized: false);
        }

        public int AddByteAccessor(ReadOnlySpan<byte> values, string type, int count, bool normalized)
        {
            Align4();
            var offset = _bin.Count;
            foreach (var value in values)
            {
                _bin.Add(value);
            }

            return AddAccessor(offset, values.Length, 5121, count, type, normalized);
        }

        public int AddMatrixAccessor(Matrix4x4[] matrices)
        {
            var floats = new float[matrices.Length * 16];
            for (var i = 0; i < matrices.Length; i++)
            {
                var flattened = FlattenMatrix(matrices[i]);
                Array.Copy(flattened, 0, floats, i * 16, 16);
            }

            return AddFloatAccessor(floats, "MAT4", matrices.Length);
        }

        private void Align4()
        {
            while ((_bin.Count & 3) != 0)
            {
                _bin.Add(0);
            }
        }

        private int AddAccessor(int offset, int byteLength, int componentType, int count, string type, bool normalized)
        {
            _views.Add("{\"buffer\":0,\"byteOffset\":" + offset + ",\"byteLength\":" + byteLength + "}");
            var viewIndex = _views.Count - 1;
            var normalizedJson = normalized ? ",\"normalized\":true" : string.Empty;
            _accessors.Add("{\"bufferView\":" + viewIndex
                + ",\"componentType\":" + componentType
                + ",\"count\":" + count
                + ",\"type\":\"" + type + "\""
                + normalizedJson + "}");
            return _accessors.Count - 1;
        }
    }

    /// <summary>Wraps JSON + BIN into a GLB container (same layout as the IO-01 test).</summary>
    private static byte[] BuildGlb(string json, byte[] bin)
    {
        var jsonBytes = Encoding.UTF8.GetBytes(json);
        var jsonPadded = (jsonBytes.Length + 3) & ~3;
        var binPadded = (bin.Length + 3) & ~3;
        var total = 12 + 8 + jsonPadded + 8 + binPadded;
        var buffer = new byte[total];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0), 0x46546C67);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(4), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(8), (uint)total);

        var offset = 12;
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset), (uint)jsonPadded);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset + 4), 0x4E4F534A);
        offset += 8;
        jsonBytes.CopyTo(buffer.AsSpan(offset));
        for (var i = jsonBytes.Length; i < jsonPadded; i++)
        {
            buffer[offset + i] = (byte)' ';
        }

        offset += jsonPadded;
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset), (uint)binPadded);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset + 4), 0x004E4942);
        offset += 8;
        bin.CopyTo(buffer.AsSpan(offset));
        return buffer;
    }
}
