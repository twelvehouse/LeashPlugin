using System.Numerics;

namespace Leash;

public static class ChainShape
{
    public static Vector3[] Hang(Vector3 start, Vector3 end, int count, float spacing)
    {
        var curve = new Catenary(start, end, (count - 1) * spacing);
        var points = new Vector3[count];
        for(var i = 0; i < count; i++)
            points[i] = curve.At(i * spacing);
        return points;
    }
}
