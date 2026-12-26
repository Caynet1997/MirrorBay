using Flax.Build;

public class PlanarReflectionsEditorTarget : GameProjectEditorTarget
{
    public override void Init()
    {
        base.Init();
        Modules.Add("PlanarReflections");
    }
}
