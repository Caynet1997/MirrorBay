using System;
using FlaxEngine;

namespace InteractiveWater;

public sealed class WaterPlugin : GamePlugin
{
    internal static readonly Guid ShaderId =
        FlaxEngine.Json.JsonSerializer.ParseID("00000578720af6960000005700000072");

#if FLAX_EDITOR
    public override Guid[] GetReferences() => new[] { ShaderId };
#endif

    public WaterPlugin()
    {
        _description = new PluginDescription
        {
            Name = "Interactive Water",
            Version = new Version(1, 0, 0),
            Author = "Caynet",
            Category = "Rendering",
            Description = "GPU waves, water interaction and optional depth-aware shading."
        };
    }
}
