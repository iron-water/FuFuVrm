using System.Numerics;

using FuFuVrm;

namespace FuFuVrm.SpringBone;

/// <summary>One node of a tiny TRS scene graph. Parent must have a smaller index than its children.</summary>
public sealed class SkeletonNode
{
    public int ParentIndex = -1;
    public Vector3 LocalPosition;
    public Quaternion LocalRotation = Quaternion.Identity;
    public Vector3 LocalScale = Vector3.One;
}

/// <summary>
/// Minimal scene graph: local TRS in, cached world matrices / world rotation / lossy scale out.
/// (The clean-room replacement for the Unity Transform / BlittableTransform data.)
/// </summary>
public sealed class Skeleton
{
    private readonly SkeletonNode[] _nodes;
    private readonly Matrix4x4[] _worldMatrix;
    private readonly Vector3[] _worldPosition;
    private readonly Quaternion[] _worldRotation;
    private readonly Vector3[] _lossyScale;
    private bool _dirty = true;

    public Skeleton(IEnumerable<SkeletonNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        _nodes = nodes.ToArray();
        _worldMatrix = new Matrix4x4[_nodes.Length];
        _worldPosition = new Vector3[_nodes.Length];
        _worldRotation = new Quaternion[_nodes.Length];
        _lossyScale = new Vector3[_nodes.Length];
        for (var i = 0; i < _nodes.Length; i++)
        {
            if (_nodes[i].ParentIndex >= i)
            {
                throw new InvalidOperationException("Parent must precede child in the node array.");
            }
        }
    }

    public int Count => _nodes.Length;

    public SkeletonNode Node(int index) => _nodes[index];

    public Vector3 LocalPosition(int index) => _nodes[index].LocalPosition;

    public Quaternion LocalRotation(int index) => _nodes[index].LocalRotation;

    public void SetLocalRotation(int index, Quaternion localRotation)
    {
        _nodes[index].LocalRotation = localRotation;
        _dirty = true;
    }

    public void MarkDirty() => _dirty = true;

    public void UpdateWorld()
    {
        if (!_dirty)
        {
            return;
        }

        for (var i = 0; i < _nodes.Length; i++)
        {
            var node = _nodes[i];
            var local =
                Matrix4x4.CreateScale(node.LocalScale) *
                Matrix4x4.CreateFromQuaternion(node.LocalRotation) *
                Matrix4x4.CreateTranslation(node.LocalPosition);

            if (node.ParentIndex < 0)
            {
                _worldMatrix[i] = local;
                _worldRotation[i] = VrmMath.NormalizeSafe(node.LocalRotation);
            }
            else
            {
                var parent = node.ParentIndex;
                _worldMatrix[i] = local * _worldMatrix[parent];
                _worldRotation[i] = VrmMath.NormalizeSafe(_worldRotation[parent] * node.LocalRotation);
            }

            _worldPosition[i] = _worldMatrix[i].Translation;
            _lossyScale[i] = GetLossyScale(_worldMatrix[i]);
        }

        _dirty = false;
    }

    public Matrix4x4 GetWorldMatrix(int index)
    {
        UpdateWorld();
        return _worldMatrix[index];
    }

    public Vector3 GetWorldPosition(int index)
    {
        UpdateWorld();
        return _worldPosition[index];
    }

    public Quaternion GetWorldRotation(int index)
    {
        UpdateWorld();
        return _worldRotation[index];
    }

    /// <summary>Column-length approximation of Unity's Transform.lossyScale.</summary>
    public Vector3 GetLossyScale(int index)
    {
        UpdateWorld();
        return _lossyScale[index];
    }

    private static Vector3 GetLossyScale(in Matrix4x4 m) => new(
        new Vector3(m.M11, m.M12, m.M13).Length(),
        new Vector3(m.M21, m.M22, m.M23).Length(),
        new Vector3(m.M31, m.M32, m.M33).Length());
}
