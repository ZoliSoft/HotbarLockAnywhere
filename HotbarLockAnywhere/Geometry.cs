using System;
using System.Numerics;

namespace HotbarLockAnywhere;

/// <summary>Stateless position helpers shared by the native and overlay code.</summary>
internal static class Geometry
{
    private const float MaxOffset = 8192f;
    private const float PositionTolerance = 0.02f;

    public static bool IsFinite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);

    /// <summary>Equality for native node positions, which do not always round-trip exactly.</summary>
    public static bool Near(Vector2 a, Vector2 b) =>
        MathF.Abs(a.X - b.X) < PositionTolerance && MathF.Abs(a.Y - b.Y) < PositionTolerance;

    public static bool Contains(Vector2 point, Vector2 min, Vector2 max) =>
        point.X >= min.X && point.X < max.X && point.Y >= min.Y && point.Y < max.Y;

    /// <summary>Keeps saved offsets in a sane range; an unusable component becomes zero.</summary>
    public static Vector2 ClampOffset(Vector2 offset) => new(ClampOffset(offset.X), ClampOffset(offset.Y));

    private static float ClampOffset(float value) => float.IsFinite(value) ? Math.Clamp(value, -MaxOffset, MaxOffset) : 0f;
}
