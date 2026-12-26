using Flax.Build;

public class PlanarReflectionsTarget : GameProjectTarget
{
    public override void Init()
    {
        base.Init();
        Modules.Add("PlanarReflections");
    }
}
