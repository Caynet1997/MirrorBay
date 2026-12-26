using System;
using FlaxEngine;

namespace InteractiveWater;

/// <summary>Surface properties at one world XZ. Height is world Y in cm, velocity in cm/s.</summary>
public readonly struct WaterSample
{
    public readonly float Height;
    public readonly Vector3 Normal, Velocity;

    internal WaterSample(float level, Float4 field, Vector3 drift)
    {
        Height = level + field.Z;
        Normal = new Vector3(field.X, 1, field.Y).Normalized;
        Velocity = new Vector3(drift.X, field.W, drift.Z);
    }
}

/// <summary>The renderer receives these exact world-space wave vectors, amplitudes and phases.</summary>
internal readonly struct Swell
{
    public readonly Float4 A, B, C;
    private const float Tau = 2 * Mathf.Pi;
    private const float OmegaA = 1.38f, OmegaB = 2.04f, OmegaC = 2.85f;

    public Swell(float amplitude, double time)
    {
        A = Mode(.8f, .6f, 1450, amplitude * .53f, OmegaA, time, 0);
        B = Mode(-.6f, .8f, 810, amplitude * .30f, OmegaB, time, 1.7f);
        C = Mode(12f / 13, -5f / 13, 435, amplitude * .17f, OmegaC, time, 3.8f);
    }

    private static Float4 Mode(float x, float z, float wavelength, float amplitude,
        float frequency, double time, float phase)
    {
        float k = Tau / wavelength;
        return new Float4(x * k, z * k, amplitude, (float)((phase - frequency * time) % (2 * Math.PI)));
    }

    private static void Add(Float4 mode, float frequency, Vector3 point, ref Float4 field, ref Vector3 drift)
    {
        float theta = point.X * mode.X + point.Z * mode.Y + mode.W;
        float height = mode.Z * Mathf.Sin(theta);
        float derivative = mode.Z * Mathf.Cos(theta);
        field.X -= derivative * mode.X;
        field.Y -= derivative * mode.Y;
        field.Z += height;
        field.W -= frequency * derivative;
        float flow = height * frequency / Mathf.Sqrt(mode.X * mode.X + mode.Y * mode.Y);
        drift.X += flow * mode.X;
        drift.Z += flow * mode.Y;
    }

    public WaterSample Sample(Vector3 point, float level, Float4 field)
    {
        var drift = Vector3.Zero;
        if (A.Z > 0)
        {
            Add(A, OmegaA, point, ref field, ref drift);
            Add(B, OmegaB, point, ref field, ref drift);
            Add(C, OmegaC, point, ref field, ref drift);
        }
        return new WaterSample(level, field, drift);
    }
}
