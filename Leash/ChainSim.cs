using System;
using System.Collections.Generic;
using System.Numerics;

namespace Leash;

public readonly record struct Sphere(Vector3 Center, float Radius);

public sealed class ChainSim
{
    private const float Substep = 1f / 120;
    private const int MaxSubsteps = 8;
    private const float CollisionFreeLength = 0.12f;
    private const float TeleportDistance = 2f;
    private const int LinksPerPassBlock = 30;

    private Vector3[] _points;
    private Vector3[] _previous;
    private readonly float _spacing;
    private readonly int _margin;
    private Vector3 _start;
    private Vector3 _end;

    public ChainSim(IReadOnlyList<Vector3> initial, float spacing)
    {
        if(initial.Count < 2 || spacing <= 0)
            throw new ArgumentException("A chain needs two or more points a positive distance apart.");
        _points = [.. initial];
        _previous = [.. initial];
        _spacing = spacing;
        _margin = (int)MathF.Ceiling(CollisionFreeLength / spacing);
        _start = _points[0];
        _end = _points[^1];
    }

    public IReadOnlyList<Vector3> Points => _points;

    public int Count => _points.Length;

    public bool NeedsReset(Vector3 start, Vector3 end) =>
        Vector3.Distance(start, _start) > TeleportDistance || Vector3.Distance(end, _end) > TeleportDistance;

    public void Reset(IReadOnlyList<Vector3> positions)
    {
        for(var i = 0; i < _points.Length; i++)
            _points[i] = _previous[i] = positions[i];
        _start = _points[0];
        _end = _points[^1];
    }

    public void Resize(int count)
    {
        if(count == _points.Length || count < 2)
            return;
        _points = Resample(_points, count, _spacing);
        _previous = Resample(_previous, count, _spacing);
    }

    private static Vector3[] Resample(Vector3[] points, int count, float spacing)
    {
        var result = new Vector3[count];
        var segment = 0;
        var walked = 0f;
        for(var i = 0; i < count; i++)
        {
            var target = i * spacing;
            while(segment < points.Length - 2 && walked + Vector3.Distance(points[segment], points[segment + 1]) < target)
            {
                walked += Vector3.Distance(points[segment], points[segment + 1]);
                segment++;
            }
            var a = points[segment];
            var b = points[segment + 1];
            var length = Vector3.Distance(a, b);
            result[i] = length > 1e-6f ? a + (b - a) * ((target - walked) / length) : b;
        }
        return result;
    }

    public void Step(float dt, Vector3 start, Vector3 end, float floor, IReadOnlyList<Sphere> colliders, PhysicsSettings settings)
    {
        var steps = Math.Clamp((int)MathF.Ceiling(dt / Substep), 1, MaxSubsteps);
        var h = Math.Min(dt, Substep * MaxSubsteps) / steps;
        var gravity = new Vector3(0, -settings.Gravity * h * h, 0);
        var keep = 1 - Math.Clamp(settings.Damping, 0, 1);
        var (fromStart, fromEnd) = (_start, _end);

        for(var s = 1; s <= steps; s++)
        {
            var t = (float)s / steps;
            _points[0] = _previous[0] = Vector3.Lerp(fromStart, start, t);
            _points[^1] = _previous[^1] = Vector3.Lerp(fromEnd, end, t);

            for(var i = 1; i < _points.Length - 1; i++)
            {
                var velocity = (_points[i] - _previous[i]) * keep;
                _previous[i] = _points[i];
                _points[i] += velocity + gravity;
            }

            var passes = settings.Iterations * Math.Max(1, _points.Length / LinksPerPassBlock);
            for(var k = 0; k < passes; k++)
            {
                Constrain(k % 2 == 0);
                if(settings.Collide)
                    Collide(colliders);
                Floor(floor);
            }
        }
        _start = start;
        _end = end;
    }

    private void Constrain(bool forward)
    {
        var last = _points.Length - 1;
        for(var n = 0; n < last; n++)
        {
            var i = forward ? n : last - 1 - n;
            var delta = _points[i + 1] - _points[i];
            var length = delta.Length();
            if(length < 1e-9f)
                continue;
            var correction = delta * ((length - _spacing) / length);
            var (pinnedA, pinnedB) = (i == 0, i + 1 == last);
            if(pinnedA && pinnedB)
                continue;
            if(pinnedA)
                _points[i + 1] -= correction;
            else if(pinnedB)
                _points[i] += correction;
            else
            {
                _points[i] += correction * 0.5f;
                _points[i + 1] -= correction * 0.5f;
            }
        }
    }

    private void Floor(float floor)
    {
        for(var i = 1; i < _points.Length - 1; i++)
            if(_points[i].Y < floor)
                _points[i].Y = floor;
    }

    private void Collide(IReadOnlyList<Sphere> colliders)
    {
        for(var i = _margin; i < _points.Length - _margin; i++)
        {
            foreach(var sphere in colliders)
            {
                var away = _points[i] - sphere.Center;
                var distance = away.Length();
                if(distance < sphere.Radius && distance > 1e-6f)
                    _points[i] = sphere.Center + away * (sphere.Radius / distance);
            }
        }
    }
}
