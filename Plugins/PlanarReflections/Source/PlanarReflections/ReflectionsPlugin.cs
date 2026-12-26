using System;
using FlaxEngine;

namespace PlanarReflections;

public sealed class ReflectionsPlugin : GamePlugin
{
    internal static readonly Guid SurfaceShader =
        FlaxEngine.Json.JsonSerializer.ParseID("000005148cd21fcc0000005000000065");

#if FLAX_EDITOR
    // Include the built-in presenter even when no host asset mentions the shader.
    public override Guid[] GetReferences() => new[] { SurfaceShader };
#endif

    public ReflectionsPlugin()
    {
        _description = new PluginDescription
        {
            Name = "Planar Reflections",
            Version = new Version(1, 0, 0),
            Author = "Caynet",
            Category = "Rendering",
            Description = "Planar reflection capture with oblique clipping, sky and shadows. Optional depth-tested mirror surface."
        };
    }
}
