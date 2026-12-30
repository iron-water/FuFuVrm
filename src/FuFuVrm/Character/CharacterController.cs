using System.Numerics;
using System.Security.Cryptography;

namespace FuFuVrm;

/// <summary>
/// High-level, host-agnostic character facade for driving characters without touching rig internals.
/// </summary>
public interface ICharacterController
{
    AvatarRuntime Runtime { get; }
    CharacterMotionMixer MotionMixer { get; }
    ExpressionController Expressions { get; }
    LipSyncController LipSync { get; }

    void RegisterClipSlot(string slotName, VrmAnimationClip clip);
    bool TryPlayBaseSlot(string slotName, float fadeSeconds = 0.25f, bool loop = true, float speed = 1f);
    bool TryPlayOverlaySlot(string slotName, float fadeInSeconds = 0.12f, float fadeOutSeconds = 0.20f, float speed = 1f);

    void SetBaseMood(CharacterMood mood);
    void TriggerMoodReaction(CharacterMood mood, float durationSeconds = 1.6f);
    void SetFacingYawDegrees(float yawDegrees, bool immediate = false);

    void LookAtWorld(Vector3 worldTarget);
    void LookAtNormalized(float normalizedX, float normalizedY);
    void ClearLookAt();

    void SetArmReach(ArmSide side, Vector3 worldTarget, float weight = 1f, Vector3? poleHintWorld = null);
    void ReleaseArm(ArmSide side);

    /// <summary>Feeds streaming bot reply text to drive real-time lip-sync visemes.</summary>
    void FeedSpeechText(ReadOnlySpan<char> textChunk);
    /// <summary>Feeds live TTS audio samples or normalized envelope for lip-sync.</summary>
    void PushSpeechAudio(ReadOnlySpan<float> pcmSamples, float gain = 3.2f);
    void SetSpeechAmplitude(float amplitude);
    void StopSpeech();

    /// <summary>Injects world-space movement velocity or drag impulse into SpringBone inertia (e.g. dragging desktop pet).</summary>
    void SetMovementVelocity(Vector3 velocity);
    void ApplyPhysicsImpulse(Vector3 impulse);

    void Step(float deltaSeconds);
}

/// <summary>
/// Default implementation of <see cref="ICharacterController"/> unifying <see cref="AvatarRuntime"/>,
/// <see cref="CharacterMotionMixer"/>, <see cref="ExpressionController"/>, and <see cref="LipSyncController"/>.
/// </summary>
public sealed class CharacterController : ICharacterController
{
    private readonly Dictionary<string, VrmAnimationClip> _clipSlots = new(StringComparer.OrdinalIgnoreCase);

    public CharacterController(VrmDocument document)
    {
        Runtime = new AvatarRuntime(document);
        MotionMixer = new CharacterMotionMixer();
        Expressions = new ExpressionController();
        LipSync = new LipSyncController();

        // Register embedded glTF/VRM clips by name automatically.
        foreach (var clip in document.Animations)
            _clipSlots[clip.Name] = clip;

        // Wire layered mixer + expression stack + lip-sync into AvatarRuntime's simulation loop.
        Runtime.AttachSubsystems(MotionMixer, Expressions, LipSync);
        Drive = new AvatarDrive(Runtime, LipSync);
        Runtime.Drive = Drive;
    }

    public AvatarRuntime Runtime { get; }
    public CharacterMotionMixer MotionMixer { get; }
    public ExpressionController Expressions { get; }
    public LipSyncController LipSync { get; }

    /// <summary>Optional, rig-fitted everyday actions. No action is played or compiled on load.</summary>
    public CharacterActionPlayer Actions => field ??= new CharacterActionPlayer(Runtime.Document, MotionMixer);
    public AvatarDrive Drive { get; }
    public CharacterAssetReport AssetReport { get; private set; } = new(null, null, false, []);
    public IReadOnlyDictionary<string, VrmAnimationClip> RegisteredSlots => _clipSlots;

    /// <summary>Compatibility loader. Inspect AssetReport for fallback and omitted slots.</summary>
    public static CharacterController LoadFromManifest(string manifestPath) => LoadManifest(manifestPath, false);

    /// <summary>Never substitutes a procedural model or silently drops a declared animation slot.</summary>
    public static CharacterController LoadFromManifestStrict(string manifestPath) => LoadManifest(manifestPath, true);

    private static CharacterController LoadManifest(string manifestPath, bool strict)
    {
        var fullManifestPath = Path.GetFullPath(manifestPath);
        var dir = Path.GetDirectoryName(fullManifestPath) ?? Environment.CurrentDirectory;
        var manifest = CharacterAssetManifest.LoadFromFile(fullManifestPath);
        var modelFile = manifest.ResolveRelativePath(dir, manifest.ModelPath);

        if (manifest.SchemaVersion != 1 || !float.IsFinite(manifest.Scale) || !float.IsFinite(manifest.DefaultYawDegrees)
            || manifest.AnimationSlots is null)
            throw new InvalidDataException("Unsupported or invalid character manifest.");
        var warnings = new List<string>();
        byte[]? bytes = null;
        if (File.Exists(modelFile))
        {
            var fi = new FileInfo(modelFile);
            if (fi.Length > GlbContainer.DefaultMaxStreamBytes)
                throw new InvalidDataException($"Model file exceeds maximum allowed size ({GlbContainer.DefaultMaxStreamBytes} bytes).");
            bytes = File.ReadAllBytes(modelFile);
        }
        if (bytes is null)
        {
            if (strict) throw new FileNotFoundException("Manifest model not found.", modelFile);
            warnings.Add($"Model not found: '{modelFile}'. Using procedural placeholder.");
        }
        var doc = bytes is null ? ProceduralAvatarBuilder.CreateCyberIdolTestAvatar() : VrmLoader.LoadFromBytes(bytes);

        var controller = new CharacterController(doc);
        controller.Runtime.Pose.RootScale = Math.Clamp(manifest.Scale, 0.05f, 10f);
        controller.SetFacingYawDegrees(manifest.DefaultYawDegrees, immediate: true);
        controller.Expressions.SetAliases(manifest.ExpressionAliases);

        foreach (var (slot, relPath) in manifest.AnimationSlots)
        {
            var clipPath = manifest.ResolveRelativePath(dir, relPath);
            var clips = File.Exists(clipPath) ? VrmLoader.LoadAnimationsFromFile(clipPath) : null;
            if (clips is null || clips.Count == 0 || clips[0].Channels.Count == 0)
            {
                var reason = $"No playable animation for slot '{slot}' at '{clipPath}'.";
                if (strict) throw new InvalidDataException(reason);
                warnings.Add(reason);
                continue;
            }
            controller.RegisterClipSlot(slot, clips[0]);
        }

        controller.AssetReport = new(bytes is null ? null : modelFile,
            bytes is null ? null : Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes is null, warnings.AsReadOnly());
        return controller;
    }

    public void RegisterClipSlot(string slotName, VrmAnimationClip clip)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slotName);
        ArgumentNullException.ThrowIfNull(clip);
        _clipSlots[slotName] = clip;
    }

    public bool TryPlayBaseSlot(string slotName, float fadeSeconds = 0.25f, bool loop = true, float speed = 1f)
    {
        if (!float.IsFinite(fadeSeconds) || !float.IsFinite(speed) || !_clipSlots.TryGetValue(slotName, out var clip)) return false;
        MotionMixer.CrossFadeBase(clip, fadeSeconds, loop, speed);
        return true;
    }

    public bool TryPlayOverlaySlot(string slotName, float fadeInSeconds = 0.12f, float fadeOutSeconds = 0.20f, float speed = 1f)
    {
        if (!float.IsFinite(fadeInSeconds) || !float.IsFinite(fadeOutSeconds) || !float.IsFinite(speed)
            || !_clipSlots.TryGetValue(slotName, out var clip)) return false;
        MotionMixer.PlayOverlayOneShot(clip, fadeInSeconds, fadeOutSeconds, speed);
        return true;
    }

    public void SetBaseMood(CharacterMood mood) => Expressions.SetBaseMood(mood);

    public void TriggerMoodReaction(CharacterMood mood, float durationSeconds = 1.6f) =>
        Expressions.TriggerTransientMood(mood, durationSeconds);

    public void SetFacingYawDegrees(float yawDegrees, bool immediate = false)
    {
        if (immediate) Runtime.SetTurnYawDegreesImmediate(yawDegrees);
        else Runtime.TargetTurnYawDegrees = yawDegrees;
    }

    public void LookAtWorld(Vector3 worldTarget) => Runtime.LookAt.SetWorldTarget(Runtime.Pose, worldTarget);

    public void LookAtNormalized(float normalizedX, float normalizedY) =>
        Runtime.LookAt.SetNormalizedTarget(normalizedX, normalizedY, Runtime.Document.LookAt);

    public void ClearLookAt() => Runtime.LookAt.Reset();

    public void SetArmReach(ArmSide side, Vector3 worldTarget, float weight = 1f, Vector3? poleHintWorld = null)
    {
        var arm = side == ArmSide.Left ? Runtime.LeftArmReach : Runtime.RightArmReach;
        arm.SetTarget(worldTarget, weight, poleHintWorld);
    }

    public void ReleaseArm(ArmSide side)
    {
        var arm = side == ArmSide.Left ? Runtime.LeftArmReach : Runtime.RightArmReach;
        arm.Release();
    }

    public void FeedSpeechText(ReadOnlySpan<char> textChunk) => LipSync.FeedTextChunk(textChunk);

    public void PushSpeechAudio(ReadOnlySpan<float> pcmSamples, float gain = 3.2f) =>
        LipSync.PushAudioSamples(pcmSamples, gain);

    public void SetSpeechAmplitude(float amplitude) => LipSync.SetAudioAmplitude(amplitude);

    public void StopSpeech() => Drive.StopSpeech();

    public void SetMovementVelocity(Vector3 velocity) => Runtime.ExternalVelocity = velocity;

    public void ApplyPhysicsImpulse(Vector3 impulse) => Runtime.ApplySpringImpulse(impulse);

    public void Step(float deltaSeconds) => Runtime.Step(deltaSeconds);
}
