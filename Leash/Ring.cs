using System;
using System.Numerics;

namespace Leash;

public static class Ring
{
    public static Vector3 Exit(Vector3 bone, Quaternion rotation, Vector3 offset, Vector3 tilt, float radius, Vector3 toward)
    {
        var center = bone + Vector3.Transform(offset, rotation);
        if(radius <= 0)
            return center;

        var axis = Vector3.Normalize(Vector3.Transform(Vector3.Transform(Vector3.UnitZ, Tilt(tilt)), rotation));
        var side = toward - center;
        side -= axis * Vector3.Dot(side, axis);
        if(side.LengthSquared() < 1e-10f)
        {
            side = Vector3.Cross(axis, MathF.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
        }
        return center + Vector3.Normalize(side) * radius;
    }

    private static Quaternion Tilt(Vector3 degrees)
    {
        var r = degrees * (MathF.PI / 180);
        return Quaternion.CreateFromAxisAngle(Vector3.UnitZ, r.Z)
            * Quaternion.CreateFromAxisAngle(Vector3.UnitY, r.Y)
            * Quaternion.CreateFromAxisAngle(Vector3.UnitX, r.X);
    }
}
