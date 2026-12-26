using Flax.Build;

public class InteractiveWaterEditorTarget : GameProjectEditorTarget
{
    public override void Init()
    {
        base.Init();
        Modules.Add("InteractiveWater");
    }
}
