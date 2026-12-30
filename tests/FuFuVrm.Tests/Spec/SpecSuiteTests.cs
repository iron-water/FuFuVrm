namespace FuFuVrm.Tests.Spec;

internal static class SpecSuiteTests
{
    public static void RunAll(Action<string, Action> run)
    {
        SpringAndConstraintTests.RunAll(run);
        RemainingTests.RunAll(run);
        HumanoidTests.RunAll(run);
        AnimationTests.RunAll(run);
        FirstPersonTests.RunAll(run);
        TextureTests.RunAll(run);
        JobsRenderingTests.RunAll(run);
        MeshSkinTests.RunAll(run);
        ExportTests.RunAll(run);
        CliShadingAnimatorTests.RunAll(run);
        FirstPersonFixTests.RunAll(run);
        HumanoidRootTests.RunAll(run);
        TextureCodecTests.RunAll(run);
        UnityDiffTests.RunAll(run);
    }
}
