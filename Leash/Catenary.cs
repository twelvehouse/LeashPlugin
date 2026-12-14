using System;
using System.Numerics;

namespace Leash;

public readonly struct Catenary
{
    private readonly Vector3 _start;
    private readonly Vector3 _across;
    private readonly Vector3 _tautDirection;
    private readonly bool _taut;
    private readonly double _a, _x0, _sinhStart;

    public Catenary(Vector3 start, Vector3 end, float length)
    {
        _start = start;
        var delta = end - start;
        var horizontal = new Vector3(delta.X, 0, delta.Z);
        var h = (double)horizontal.Length();
        var v = (double)delta.Y;
        _across = h > 1e-5 ? horizontal / (float)h : Vector3.UnitX;
        _tautDirection = delta.LengthSquared() > 1e-10 ? Vector3.Normalize(delta) : -Vector3.UnitY;

        _taut = Math.Sqrt(h * h + v * v) >= length * 0.9999;
        if(_taut)
        {
            _a = _x0 = _sinhStart = 0;
            return;
        }

        h = Math.Max(h, 1e-5);
        var xi = SolveSinhOverX(Math.Sqrt(length * (double)length - v * v) / h);
        _a = h / (2 * xi);
        _x0 = h / 2 - _a * Math.Atanh(v / length);
        _sinhStart = Math.Sinh(-_x0 / _a);
    }

    // The x > 0 with sinh(x) / x == ratio, by bisection; ratio > 1.
    private static double SolveSinhOverX(double ratio)
    {
        double low = 1e-9, high = 1;
        while(Math.Sinh(high) / high < ratio)
            high *= 2;
        for(var i = 0; i < 80; i++)
        {
            var mid = (low + high) / 2;
            if(Math.Sinh(mid) / mid < ratio)
                low = mid;
            else
                high = mid;
        }
        return (low + high) / 2;
    }

    public bool IsTaut => _taut;

    public Vector3 At(float s)
    {
        if(_taut)
            return _start + _tautDirection * s;

        var x = _x0 + _a * Math.Asinh(s / _a + _sinhStart);
        var y = _a * (Math.Cosh((x - _x0) / _a) - Math.Cosh(-_x0 / _a));
        return _start + _across * (float)x + Vector3.UnitY * (float)y;
    }
}
