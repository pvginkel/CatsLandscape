using System.Numerics;

namespace CatsLandscape.Scene;

/// <summary>
/// A coarse grid of air covering the screen. The mouse pushes air into it; the push then
/// travels, swirls and fades. Making the field divergence-free is what turns a straight
/// push into eddies on either side of the mouse.
/// </summary>
public sealed class WindField
{
    private const float FadeSeconds = 1.5f;
    private const int PressureIterations = 14;

    private readonly int _columns;
    private readonly int _rows;
    private readonly float _cell;
    private Vector2[] _air;
    private Vector2[] _next;
    private readonly float[] _pressure;
    private readonly float[] _divergence;
    private bool _still = true;

    public WindField(float width, float height, float cellSize)
    {
        _cell = cellSize;
        _columns = (int)MathF.Ceiling(width / cellSize) + 2;
        _rows = (int)MathF.Ceiling(height / cellSize) + 2;
        _air = new Vector2[_columns * _rows];
        _next = new Vector2[_columns * _rows];
        _pressure = new float[_columns * _rows];
        _divergence = new float[_columns * _rows];
    }

    /// <summary>Drags the air along a mouse movement from one point to another.</summary>
    public void Push(Vector2 from, Vector2 to, Vector2 velocity, float radius)
    {
        var steps = Math.Clamp((int)(Vector2.Distance(from, to) / (radius * 0.5f)) + 1, 1, 64);
        for (var step = 1; step <= steps; step++)
            PushAt(Vector2.Lerp(from, to, step / (float)steps), velocity, radius);
        _still = false;
    }

    private void PushAt(Vector2 centre, Vector2 velocity, float radius)
    {
        var reach = radius * 2;
        var x0 = Math.Max(1, (int)((centre.X - reach) / _cell));
        var x1 = Math.Min(_columns - 2, (int)((centre.X + reach) / _cell) + 1);
        var y0 = Math.Max(1, (int)((centre.Y - reach) / _cell));
        var y1 = Math.Min(_rows - 2, (int)((centre.Y + reach) / _cell) + 1);

        for (var y = y0; y <= y1; y++)
        for (var x = x0; x <= x1; x++)
        {
            var distance = Vector2.DistanceSquared(new Vector2(x * _cell, y * _cell), centre);
            var weight = 0.6f * MathF.Exp(-distance / (radius * radius));
            ref var air = ref _air[y * _columns + x];
            air += (velocity - air) * weight;
        }
    }

    public Vector2 Sample(float x, float y) => _still ? Vector2.Zero : Sample(_air, x / _cell, y / _cell);

    public void Update(float dt)
    {
        if (_still)
            return;

        Advect(dt);
        Project();
    }

    private void Advect(float dt)
    {
        var fade = MathF.Exp(-dt / FadeSeconds);
        var back = dt / _cell;
        var strongest = 0f;

        for (var y = 1; y < _rows - 1; y++)
        for (var x = 1; x < _columns - 1; x++)
        {
            var i = y * _columns + x;
            var from = new Vector2(x, y) - _air[i] * back;
            var air = Sample(_air, from.X, from.Y) * fade;
            _next[i] = air;
            strongest = MathF.Max(strongest, air.LengthSquared());
        }

        (_air, _next) = (_next, _air);

        if (strongest < 1f)
        {
            Array.Clear(_air);
            Array.Clear(_pressure);
            _still = true;
        }
    }

    private void Project()
    {
        for (var y = 1; y < _rows - 1; y++)
        for (var x = 1; x < _columns - 1; x++)
        {
            var i = y * _columns + x;
            _divergence[i] = 0.5f * (_air[i + 1].X - _air[i - 1].X + _air[i + _columns].Y - _air[i - _columns].Y);
        }

        // Starting from the previous frame's pressure keeps the iteration count low.
        for (var iteration = 0; iteration < PressureIterations; iteration++)
        for (var y = 1; y < _rows - 1; y++)
        for (var x = 1; x < _columns - 1; x++)
        {
            var i = y * _columns + x;
            _pressure[i] = 0.25f * (_pressure[i - 1] + _pressure[i + 1] + _pressure[i - _columns] + _pressure[i + _columns] - _divergence[i]);
        }

        for (var y = 1; y < _rows - 1; y++)
        for (var x = 1; x < _columns - 1; x++)
        {
            var i = y * _columns + x;
            _air[i] -= 0.5f * new Vector2(_pressure[i + 1] - _pressure[i - 1], _pressure[i + _columns] - _pressure[i - _columns]);
        }
    }

    private Vector2 Sample(Vector2[] field, float gx, float gy)
    {
        gx = Math.Clamp(gx, 0, _columns - 1.001f);
        gy = Math.Clamp(gy, 0, _rows - 1.001f);
        var x = (int)gx;
        var y = (int)gy;
        var fx = gx - x;
        var i = y * _columns + x;
        var top = Vector2.Lerp(field[i], field[i + 1], fx);
        var bottom = Vector2.Lerp(field[i + _columns], field[i + _columns + 1], fx);
        return Vector2.Lerp(top, bottom, gy - y);
    }
}
