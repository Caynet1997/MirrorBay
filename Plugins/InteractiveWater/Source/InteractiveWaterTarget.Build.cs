using Flax.Build;

public class InteractiveWaterTarget : GameProjectTarget
{
    public override void Init()
    {
        base.Init();
        Modules.Add("InteractiveWater");
    }
}
