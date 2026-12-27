using System.Numerics;

namespace SnowLandscape.Scene;

/// <summary>A lying flake as it is saved. Height counts grid cells from the ground.</summary>
public readonly record struct LyingFlake(int Column, int Height, int Size);

/// <summary>
/// The snow lying on one hill: every flake that landed there, each in its own cell of a square
/// grid. A flake moves by claiming a neighbouring cell and gliding to it. Row 0 is the lowest,
/// at the bottom of the scene.
/// </summary>
public sealed class SnowPack
{
    // A pile gives way when its side drops about this many rows over that many columns. Every layer
    // beyond the light depth weighs down on it as well, so deep snow gives way sooner. After that it
    // comes to rest at a much gentler slope.
    private const float SteepFall = 11;
    private const int SteepReach = 14;
    private const float LightDepth = 3;
    private const float Weight = 1.2f;
    private const int RestFall = 2;
    private const int RestReach = 5;
    // How much of the slope of the ground doesn't count: snow clings to it a little, or the steep
    // parts of a hill would be swept bare.
    private const float Cling = 0.7f;
    // Part of the flakes that vanishes in the middle of a shift, in thin and in deep snow.
    private const float LeastLoss = 0.03f;
    private const float MostLoss = 0.2f;
    // Half the width of a pile that gives way, in columns.
    private const int NarrowShift = 30;
    private const int WideShift = 60;
    private const int LongestPush = 500;
    // Snow that a cat has piled up is packed and holds a lot longer, until it has loosened again.
    private const float FirmPerFlake = 0.25f;
    private const float FirmPerStep = 0.05f;
    private const float Firmest = 6;
    private const float FirmSeconds = 400;
    private const int FirmReach = 6;
    // How fast a shift comes to rest, per second.
    private const float SlideRate = 4;
    // How far the top flake under a paw goes aside and down, in columns. Half a column is one pixel of a cat.
    // Of every next layer that is a part of the layer above it.
    private const float PressedAside = 0.45f;
    private const float PressedDown = 0.1f;
    private const float PressedDeeper = 0.55f;
    private const int PressedLayers = 2;
    private const float PressSeconds = 0.07f;
    private const float ReturnSeconds = 1.1f;

    private struct Flake
    {
        public Vector2 Position;
        public float Speed;
        public int Size;
        public int Column;
        public int Row;
        public int Lean;
        public bool IsAwake;
        public bool IsSliding;
    }

    /// <summary>A flake that a shift takes away. It still moves along, but no longer has a place.</summary>
    private struct Vanishing
    {
        public Vector2 Position;
        public Vector2 Target;
        public int Size;
        public float Left;
        public float Duration;
    }

    /// <summary>A flake that a paw has pushed a bit aside, and that slowly comes back.</summary>
    private struct Pressed
    {
        public int Id;
        public Vector2 From;
        public Vector2 To;
        public float Time;
    }

    private readonly float _bottom;
    private readonly float _left;
    private readonly float _spacing;
    private readonly float _scale;
    private readonly float[] _ground;
    private readonly int[] _floor;
    private readonly int[] _top;
    private readonly int[] _cells;
    private readonly Random _random;

    private Flake[] _flakes = new Flake[4096];
    private int _flakesUsed;
    private readonly Stack<int> _free = new();
    private readonly List<int> _awake = [];

    private readonly List<Vanishing> _vanishing = [];

    // How far every flake is drawn from its real position. Only for the eye: nothing in the grid depends on it.
    private Vector2[] _aside = new Vector2[4096];
    private readonly List<Pressed> _pressed = new(256);

    // Not every place holds equally well, and a place that has just shifted holds for a while.
    private readonly float[] _strength;
    private readonly float[] _firmness;
    private readonly float[] _calmUntil;
    private readonly int[] _surfaceSum;
    private readonly int[] _floorSum;
    private readonly float[] _firmnessSum;
    private float _untilNextCheck;
    // A float would stop counting after a few days.
    private double _clock;
    private float _time => (float)_clock;

    private Vector2 _touch;
    private float _touchRadius;

    private readonly List<int> _path = [];
    private readonly List<int> _touched = [];
    private readonly List<int> _behind = [];
    private readonly PriorityQueue<int, float> _frontier = new();
    private readonly float[] _cost;
    private readonly int[] _cameFrom;
    private readonly int[] _visit;
    private int _visitNumber;

    /// <param name="left">X of the left edge of the first column.</param>
    /// <param name="bottom">Y of the lower edge of the lowest row.</param>
    /// <param name="ground">Y of the bare ground in the middle of each column.</param>
    /// <param name="scale">Size of everything relative to a 4K screen, for speeds.</param>
    public SnowPack(float left, float bottom, float spacing, float[] ground, float scale, Random random)
    {
        _left = left;
        _bottom = bottom;
        _spacing = spacing;
        _scale = scale;
        _ground = ground;
        _random = random;
        Columns = ground.Length;
        Rows = (int)(bottom / spacing) + 1;

        _floor = ground.Select(p => Math.Max(0, (int)MathF.Ceiling((bottom - p) / spacing))).ToArray();
        _top = [.. _floor];
        _cells = new int[Columns * Rows];
        _cost = new float[_cells.Length];
        _cameFrom = new int[_cells.Length];
        _visit = new int[_cells.Length];
        _firmness = new float[Columns];
        _calmUntil = new float[Columns];
        _surfaceSum = new int[Columns + 1];
        _floorSum = new int[Columns + 1];
        _firmnessSum = new float[Columns + 1];
        for (var column = 0; column < Columns; column++)
            _floorSum[column + 1] = _floorSum[column] + _floor[column];
        var chunks = Enumerable.Range(0, Columns / NarrowShift + 1).Select(_ => NextStrength()).ToArray();
        _strength = Enumerable.Range(0, Columns).Select(p => chunks[p / NarrowShift]).ToArray();
        Cover = [.. ground];
    }

    public int Columns { get; }
    public int Rows { get; }

    /// <summary>Y of the top of the snow per column, moving smoothly. Without snow, the bare ground.</summary>
    public float[] Cover { get; }

    public int Count => _flakesUsed - _free.Count;
    public int AwakeCount => _awake.Count;

    /// <summary>How many times snow has shifted, and between which columns the last time.</summary>
    public int ShiftCount { get; private set; }
    public (int From, int To) LastShift { get; private set; }

    /// <summary>Average number of layers.</summary>
    public float Depth => Count / (float)Columns;

    public void Update(float dt)
    {
        _clock += dt;
        for (var i = _awake.Count - 1; i >= 0; i--)
        {
            var id = _awake[i];
            if (_flakes[id].Column < 0)
                _free.Push(id);
            else if (Move(id, dt))
                continue;
            _flakes[id].IsAwake = false;
            _awake[i] = _awake[^1];
            _awake.RemoveAt(_awake.Count - 1);
        }
        ShiftPiles(dt);
        MoveVanishing(dt);
        MovePressed(dt);
        UpdateCover(dt);
    }

    /// <summary>Whether a falling flake has reached the snow or the ground here.</summary>
    public bool IsLanding(Vector2 position)
    {
        var column = (int)MathF.Floor((position.X - _left) / _spacing);
        if (column < 0 || column >= Columns)
            return false;
        var row = (int)MathF.Floor((_bottom - position.Y) / _spacing);
        return row < _top[column] || row == _top[column] && position.Y >= CentreY(row);
    }

    /// <summary>Takes over a falling flake if it has reached the snow or the ground.</summary>
    public bool TryLand(Vector2 position, float speed, int size)
    {
        if (!IsLanding(position))
            return false;

        // Blown into the side of a pile, it takes the first free place upwards.
        var column = (int)MathF.Floor((position.X - _left) / _spacing);
        var row = Math.Max((int)MathF.Floor((_bottom - position.Y) / _spacing), _floor[column]);
        while (row < Rows && _cells[Cell(column, row)] != 0)
            row++;
        if (row < Rows)
            Add(column, row, position, speed, size);
        return true;
    }

    /// <summary>Puts a saved flake back. Skips it if its place doesn't exist or is taken.</summary>
    public void Restore(LyingFlake flake)
    {
        if (flake.Column < 0 || flake.Column >= Columns || flake.Height < 0)
            return;
        var row = _floor[flake.Column] + flake.Height;
        if (row >= Rows || _cells[Cell(flake.Column, row)] != 0)
            return;
        Add(flake.Column, row, new Vector2(CentreX(flake.Column), CentreY(row)), 0, Math.Clamp(flake.Size, FlakeSize.Smallest, FlakeSize.Largest));
        Cover[flake.Column] = CoverTarget(flake.Column);
    }

    /// <summary>How firmly packed the snow is per column, 0 for snow that just fell.</summary>
    public IReadOnlyList<float> GetFirmness() => _firmness;

    public void RestoreFirmness(IReadOnlyList<float> firmness)
    {
        for (var column = 0; column < Columns && firmness.Count == Columns; column++)
            _firmness[column] = Math.Clamp(firmness[column], 0, Firmest);
    }

    /// <summary>The column at this X, or the nearest one.</summary>
    public int GetColumn(float x) => Math.Clamp((int)MathF.Floor((x - _left) / _spacing), 0, Columns - 1);

    public int GetLayers(int column) => _top[column] - _floor[column];

    /// <summary>Takes the top flake of a column away. Whoever takes it has to put it somewhere else.</summary>
    public bool TryTake(int column, out Vector2 position, out int size)
    {
        (position, size) = (default, 0);
        var row = _top[column] - 1;
        if (row < _floor[column])
            return false;
        var id = _cells[Cell(column, row)] - 1;
        (position, size) = (_flakes[id].Position, _flakes[id].Size);
        Vacate(column, row);
        _flakes[id].Column = -1;
        Wake(id);
        WakeAround(column, row);
        return true;
    }

    /// <summary>
    /// Puts a flake at the lowest place between two columns, under something that lies there. On a
    /// slope that is measured from the line between both ends.
    /// </summary>
    public void PutUnder(int from, int to, Vector2 position, int size)
    {
        var (best, least) = (from, float.MaxValue);
        // Not always from the same side.
        var start = _random.Next(to - from + 1);
        for (var i = 0; i <= to - from; i++)
        {
            var column = from + (start + i) % (to - from + 1);
            var bulge = _top[column] - (_top[from] + (_top[to] - _top[from]) * (column - from) / MathF.Max(1, to - from));
            if (bulge < least)
                (best, least) = (column, bulge);
        }
        if (_top[best] < Rows)
            Add(best, _top[best], position, 0, size);
    }

    /// <summary>Packs the snow in a column a bit more, by what a cat throws on it.</summary>
    public void MakeFirmer(int column) => _firmness[column] = MathF.Min(_firmness[column] + FirmPerFlake, Firmest);

    /// <summary>A cat on its own pile packs it a bit more. Snow that just fell stays as it is.</summary>
    public void Trample(int from, int to)
    {
        for (var column = Math.Max(from, 0); column <= Math.Min(to, Columns - 1); column++)
        {
            if (IsFirm(column))
                _firmness[column] = MathF.Min(_firmness[column] + FirmPerStep, Firmest);
        }
    }

    /// <summary>
    /// A paw comes down on a column: the upper flakes are seen to give way a little and to come
    /// back. They keep their places. Flakes that are on their way to another place don't join in.
    /// </summary>
    /// <param name="side">-1 or 1 for the side that they go to.</param>
    public void Press(int column, int side)
    {
        for (var layer = 0; layer < PressedLayers; layer++)
        {
            var row = _top[column] - 1 - layer;
            if (row < _floor[column])
                return;
            var id = _cells[Cell(column, row)] - 1;
            if (id < 0 || !IsInPlace(_flakes[id]))
                continue;
            // Large flakes are heavier, so that not all of them move the same.
            var part = MathF.Pow(PressedDeeper, layer) * (1 - 0.12f * _flakes[id].Size) * _spacing;
            var pressed = new Pressed { Id = id, From = _aside[id], To = new Vector2(side * PressedAside, PressedDown) * part };
            var index = 0;
            while (index < _pressed.Count && _pressed[index].Id != id)
                index++;
            if (index < _pressed.Count)
                _pressed[index] = pressed;
            else
                _pressed.Add(pressed);
        }
    }

    /// <summary>
    /// Something stands on these columns: the flake that sticks out most rolls to the lowest place
    /// next to it. On a slope that is measured from the line between both ends.
    /// </summary>
    public void Flatten(int from, int to, float speed)
    {
        (from, to) = (Math.Max(from, 0), Math.Min(to, Columns - 1));
        if (to - from < 2)
            return;
        float Bulge(int column) => _top[column] - (_top[from] + (_top[to] - _top[from]) * (column - from) / (float)(to - from));
        var (high, low) = (from, from);
        for (var column = from; column <= to; column++)
        {
            if (Bulge(column) > Bulge(high))
                high = column;
            if (Bulge(column) < Bulge(low))
                low = column;
        }
        if (Bulge(high) - Bulge(low) < 2 || _top[high] <= _top[low] + 1 || _top[high] == _floor[high])
            return;

        var (oldRow, id) = (_top[high] - 1, _cells[Cell(high, _top[high] - 1)] - 1);
        Vacate(high, oldRow);
        Occupy(id, low, _top[low]);
        _flakes[id].Speed = MathF.Max(_flakes[id].Speed, speed);
        Wake(id);
        WakeAround(high, oldRow);
    }

    public IEnumerable<LyingFlake> GetLying()
    {
        for (var i = 0; i < _flakesUsed; i++)
        {
            var flake = _flakes[i];
            if (flake.Column >= 0)
                yield return new LyingFlake(flake.Column, flake.Row - _floor[flake.Column], flake.Size);
        }
    }

    /// <summary>
    /// Drags something small and round through the snow, from where it was at the last call. The
    /// flakes in its way move ahead and up, and the snow above falls into the place behind it.
    /// Radius 0 takes it away.
    /// </summary>
    public void Drag(Vector2 to, float radius, Vector2 velocity)
    {
        if (radius <= 0 || _touchRadius <= 0)
        {
            MoveTouch(to, radius, velocity);
            return;
        }

        // In small steps, so that a quick move doesn't skip any flakes.
        var from = _touch;
        var steps = Math.Clamp((int)MathF.Ceiling(Vector2.Distance(from, to) / (0.5f * _spacing)), 1, 8);
        for (var i = 1; i <= steps; i++)
            MoveTouch(Vector2.Lerp(from, to, i / (float)steps), radius, velocity);
    }

    private void MoveTouch(Vector2 centre, float radius, Vector2 velocity)
    {
        _behind.Clear();
        if (_touchRadius > 0)
            ForCellsAround(_touch, _touchRadius, _behind.Add);
        var (oldCentre, oldRadius) = (_touch, _touchRadius);
        _touch = centre;
        _touchRadius = radius;

        _touched.Clear();
        if (radius > 0)
        {
            ForCellsAround(centre, radius, cell =>
            {
                if (_cells[cell] != 0 && IsTouched(cell))
                    _touched.Add(cell);
            });
        }
        // From the outside in, so that the outer ones make room.
        _touched.Sort((a, b) => Vector2.DistanceSquared(Centre(b), centre).CompareTo(Vector2.DistanceSquared(Centre(a), centre)));

        var forward = velocity / MathF.Max(velocity.Length(), 60 * _scale);
        var speed = velocity.Length() + 240 * _scale;
        foreach (var cell in _touched)
        {
            var outward = Centre(cell) - centre;
            var direction = 0.5f * outward / MathF.Max(outward.Length(), 0.01f) + 2 * forward;
            var length = direction.Length();
            if (FindRoom(cell, length > 0.05f ? direction / length : -Vector2.UnitY))
                Shift(speed);
        }

        if (oldRadius > 0)
        {
            foreach (var cell in _behind)
                FillFromAbove(cell, speed);
            WakeAround(oldCentre, oldRadius);
        }
    }

    /// <summary>Lets the snow above an empty cell drop into it, all at once.</summary>
    private void FillFromAbove(int cell, float speed)
    {
        var (column, row) = (cell % Columns, cell / Columns);
        if (!IsRoom(column, row) || row >= _top[column])
            return;
        _path.Clear();
        _path.Add(cell);
        while (++row < _top[column] && _cells[Cell(column, row)] != 0)
            _path.Add(Cell(column, row));
        if (_path.Count == 1)
            return;
        _path.Reverse();
        Shift(speed);
    }

    /// <summary>Whether something round at this place would touch the snow or the ground.</summary>
    public bool IsReached(Vector2 centre, float radius) => centre.Y + radius > GetCover(centre.X);

    /// <summary>Y of the top of the snow at this X.</summary>
    public float GetCover(float x)
    {
        var position = Math.Clamp((x - _left) / _spacing - 0.5f, 0, Columns - 1.001f);
        var column = (int)position;
        return Cover[column] + (Cover[column + 1] - Cover[column]) * (position - column);
    }

    public int WriteDots(Span<Dot> target, Func<Vector2, int, Dot> toDot)
    {
        var count = 0;
        for (var i = 0; i < _flakesUsed && count < target.Length; i++)
        {
            ref readonly var flake = ref _flakes[i];
            if (flake.Column >= 0)
                target[count++] = toDot(flake.Position + _aside[i], flake.Size);
        }
        foreach (var flake in _vanishing)
        {
            if (count == target.Length)
                break;
            var part = flake.Left / flake.Duration;
            var dot = toDot(flake.Position, flake.Size);
            target[count++] = dot with { Radius = dot.Radius * (0.4f + 0.6f * part), Opacity = dot.Opacity * part };
        }
        return count;
    }

    private int Cell(int column, int row) => row * Columns + column;
    private float CentreX(int column) => _left + (column + 0.5f) * _spacing;
    private float CentreY(int row) => _bottom - (row + 0.5f) * _spacing;
    private Vector2 Centre(int cell) => new(CentreX(cell % Columns), CentreY(cell / Columns));
    private float NextStrength() => 0.8f + 0.4f * _random.NextSingle();

    private bool IsInPlace(in Flake flake) => Vector2.DistanceSquared(Centre(Cell(flake.Column, flake.Row)), flake.Position) < 0.01f;

    private bool IsFirm(int column) => _firmness[column] > 0.5f;

    private bool IsTouched(int cell) => _touchRadius > 0 && Vector2.DistanceSquared(Centre(cell), _touch) < _touchRadius * _touchRadius;

    private bool IsRoom(int column, int row) =>
        column >= 0 && column < Columns && row >= _floor[column] && row < Rows
        && _cells[Cell(column, row)] == 0 && !IsTouched(Cell(column, row));

    private void Add(int column, int row, Vector2 position, float speed, int size)
    {
        if (!_free.TryPop(out var id))
        {
            if (_flakesUsed == _flakes.Length)
            {
                Array.Resize(ref _flakes, _flakes.Length * 2);
                Array.Resize(ref _aside, _flakes.Length);
            }
            id = _flakesUsed++;
        }
        _flakes[id] = new Flake { Position = position, Speed = speed, Size = size };
        Occupy(id, column, row);
        Wake(id);
    }

    private void Occupy(int id, int column, int row)
    {
        _cells[Cell(column, row)] = id + 1;
        _flakes[id].Column = column;
        _flakes[id].Row = row;
        _top[column] = Math.Max(_top[column], row + 1);
    }

    private void Vacate(int column, int row)
    {
        _cells[Cell(column, row)] = 0;
        while (_top[column] > _floor[column] && _cells[Cell(column, _top[column] - 1)] == 0)
            _top[column]--;
    }

    private void Wake(int id)
    {
        if (_flakes[id].IsAwake)
            return;
        _flakes[id].IsAwake = true;
        _awake.Add(id);
    }

    /// <summary>Wakes every flake that could move because this cell came free.</summary>
    private void WakeAround(int column, int row)
    {
        for (var r = row; r <= Math.Min(row + 1, Rows - 1); r++)
        {
            for (var c = Math.Max(column - 2, 0); c <= Math.Min(column + 2, Columns - 1); c++)
            {
                if (_cells[Cell(c, r)] is var id && id != 0)
                    Wake(id - 1);
            }
        }
    }

    private void WakeAround(Vector2 centre, float radius) =>
        ForCellsAround(centre, radius + 2.5f * _spacing, cell =>
        {
            if (_cells[cell] is var id && id != 0)
                Wake(id - 1);
        });

    private void ForCellsAround(Vector2 centre, float radius, Action<int> action)
    {
        var left = Math.Max(0, (int)((centre.X - radius - _left) / _spacing));
        var right = Math.Min(Columns - 1, (int)((centre.X + radius - _left) / _spacing));
        var low = Math.Max(0, (int)((_bottom - centre.Y - radius) / _spacing));
        var high = Math.Min(Rows - 1, (int)((_bottom - centre.Y + radius) / _spacing));
        for (var row = low; row <= high; row++)
        {
            for (var column = left; column <= right; column++)
                action(Cell(column, row));
        }
    }

    /// <summary>Moves a flake for one step. Returns false once it lies still.</summary>
    private bool Move(int id, float dt)
    {
        ref var flake = ref _flakes[id];
        if (flake.IsSliding)
        {
            // A shift starts abruptly, and all of it slows down together.
            var left = Vector2.Distance(Centre(Cell(flake.Column, flake.Row)), flake.Position);
            flake.Speed = MathF.Min(SlideRate * left + 50 * _scale, 1300 * _scale);
        }
        flake.Speed = MathF.Max(flake.Speed, 70 * _scale);
        var distance = flake.Speed * dt;
        while (true)
        {
            var toGo = new Vector2(CentreX(flake.Column), CentreY(flake.Row)) - flake.Position;
            var length = toGo.Length();
            if (length > distance)
            {
                flake.Position += toGo * (distance / length);
                return true;
            }
            flake.Position += toGo;
            flake.IsSliding = false;
            distance -= length;

            if (!TryFindWayDown(ref flake, out var column, out var row))
            {
                flake.Speed = 0;
                flake.Lean = 0;
                return false;
            }

            // Falling speeds up, rolling settles at a steady pace.
            flake.Speed = column == flake.Column
                ? MathF.Min(flake.Speed + 2400 * _scale * dt, 900 * _scale)
                : MathF.Max(flake.Speed * 0.85f, 190 * _scale);
            flake.Lean = column - flake.Column;
            var (oldColumn, oldRow) = (flake.Column, flake.Row);
            Vacate(oldColumn, oldRow);
            Occupy(id, column, row);
            WakeAround(oldColumn, oldRow);
        }
    }

    private bool TryFindWayDown(ref Flake flake, out int column, out int row)
    {
        column = flake.Column;
        row = flake.Row - 1;
        if (IsRoom(column, row))
            return true;

        // A rolling flake keeps going the same way if it can.
        var side = flake.Lean != 0 ? flake.Lean : _random.Next(2) * 2 - 1;
        for (var i = 0; i < 2; i++, side = -side)
        {
            column = flake.Column + side;
            if (IsRoom(column, flake.Row) && IsRoom(column, row))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Piles hold a bit longer than they should, and then a lot of snow comes down at once. That
    /// also gets rid of snow: some of the flakes that move vanish on the way.
    /// </summary>
    private void ShiftPiles(float dt)
    {
        _untilNextCheck -= dt;
        if (_untilNextCheck > 0)
            return;
        _untilNextCheck = 0.25f;
        for (var column = 0; column < Columns; column++)
            _firmness[column] *= 1 - 0.25f / FirmSeconds;
        if (FindWeakestPile() is var pile && pile >= 0)
            LetGo(pile, _random.Next(NarrowShift, WideShift + 1));
    }

    /// <summary>Returns the column that is most overdue, or -1 if everything holds.</summary>
    private int FindWeakestPile()
    {
        for (var column = 0; column < Columns; column++)
        {
            _surfaceSum[column + 1] = _surfaceSum[column] + _top[column];
            _firmnessSum[column + 1] = _firmnessSum[column] + _firmness[column];
        }
        float Average(int[] sum, int column)
        {
            var (from, to) = (Math.Max(0, column - 2), Math.Min(Columns, column + 3));
            return (sum[to] - sum[from]) / (float)(to - from);
        }
        float Fall(int from, int to) => to < 0 || to >= Columns ? 0
            : Average(_surfaceSum, from) - Average(_surfaceSum, to) - Cling * MathF.Max(0, Average(_floorSum, from) - Average(_floorSum, to));
        // Packed snow holds together: one weak spot at the side doesn't bring all of it down.
        float Firmness(int column)
        {
            var (from, to) = (Math.Max(0, column - FirmReach), Math.Min(Columns, column + FirmReach + 1));
            return (_firmnessSum[to] - _firmnessSum[from]) / (to - from);
        }

        var weakest = -1;
        var most = 1f;
        for (var column = 0; column < Columns; column++)
        {
            if (_calmUntil[column] > _time)
                continue;
            var fall = MathF.Max(0, MathF.Max(Fall(column, column - SteepReach), Fall(column, column + SteepReach)));
            var depth = Average(_surfaceSum, column) - Average(_floorSum, column);
            var load = (fall + Weight * MathF.Max(0, depth - LightDepth)) / (SteepFall * (_strength[column] + Firmness(column)));
            if (load > most)
                (weakest, most) = (column, load);
        }
        return weakest;
    }

    /// <summary>
    /// Lets the snow around a column come loose. It slides down until the slope is gentle, taking
    /// along the snow it runs into, and part of it vanishes on the way. No flake ever ends up higher.
    /// Firm snow stays where it is and only catches what slides onto it, unless it gives way itself.
    /// </summary>
    private void LetGo(int middle, int half)
    {
        for (var side = -1; side <= 1; side += 2)
        {
            for (var column = middle; column >= 0 && column < Columns && IsFirm(column); column += side)
                _firmness[column] = column == middle && side < 0 ? _firmness[column] : 0;
        }

        var stacks = new List<int>?[Columns];
        var (from, to) = (Math.Max(0, middle - half), Math.Min(Columns - 1, middle + half));
        (LastShift, ShiftCount) = ((from, to), ShiftCount + 1);
        for (var column = from; column <= to; column++)
        {
            if (!IsFirm(column))
                stacks[column] = TakeUp(column);
        }
        Spread(stacks, ref from, ref to);

        for (var column = from; column <= to; column++)
        {
            if (stacks[column] is not { } stack || IsFirm(column))
                continue;
            // Most in the middle, so that no edge remains where the shift ends.
            var distance = (column - middle) / (float)(column < middle ? middle - from + 1 : to - middle + 1);
            var loss = MathF.Cos(MathF.PI / 2 * distance)
                     * (LeastLoss + (MostLoss - LeastLoss) * Math.Clamp((stack.Count - 3) / 8f, 0, 1));
            for (var i = stack.Count - 1; i >= 0; i--)
            {
                if (_random.NextSingle() >= loss)
                    continue;
                Vanish(stack[i], Centre(Cell(column, _floor[column] + i)));
                stack.RemoveAt(i);
            }
        }
        Spread(stacks, ref from, ref to);

        var strength = NextStrength();
        var calmUntil = _time + 1.5f + 3 * _random.NextSingle();
        for (var column = from; column <= to; column++)
        {
            if (stacks[column] is not { } stack)
                continue;
            for (var i = 0; i < stack.Count; i++)
                PutDown(stack[i], column, _floor[column] + i);
            if (IsFirm(column))
                continue;
            _strength[column] = strength;
            _calmUntil[column] = calmUntil;
        }

        // What stays standing beside it can roll down now.
        for (var column = Math.Max(1, from - 1); column <= Math.Min(Columns - 2, to + 1); column++)
        {
            for (var row = Math.Min(_top[column - 1], _top[column + 1]); row < _top[column]; row++)
            {
                if (_cells[Cell(column, row)] is var id && id != 0)
                    Wake(id - 1);
            }
        }
    }

    /// <summary>
    /// Moves flakes from loose columns to lower ones until every slope is gentle. A column that
    /// gets a flake comes loose too.
    /// </summary>
    private void Spread(List<int>?[] stacks, ref int from, ref int to)
    {
        int Surface(int column) => column < 0 || column >= Columns ? int.MaxValue
            : stacks[column] is { } stack ? _floor[column] + stack.Count : _top[column];
        float Fall(int from, int to) => to < 0 || to >= Columns ? 0
            : Surface(from) - Surface(to) - Cling * Math.Max(0, _floor[from] - _floor[to]);

        var isMoving = true;
        for (var round = 0; isMoving && round < 1000; round++)
        {
            isMoving = false;
            var (first, last) = (from, to);
            for (var i = first; i <= last; i++)
            {
                var column = round % 2 == 0 ? i : first + last - i;
                if (stacks[column] is not { Count: > 0 } stack || IsFirm(column))
                    continue;
                var (left, right) = (Fall(column, column - RestReach), Fall(column, column + RestReach));
                if (MathF.Max(left, right) < RestFall)
                    continue;

                var side = left > right || left == right && _random.Next(2) == 0 ? -1 : 1;
                var target = column + side * _random.Next(1, RestReach + 1);
                if (Fall(column, target) < RestFall)
                    target = column + side * RestReach;
                // Not always the top one: a thick layer moves, and what lies above sinks.
                var lowest = Math.Max(0, Surface(target) - _floor[column]);
                var place = Math.Max(lowest, stack.Count - 1 - _random.Next(4));
                (stacks[target] ??= TakeUp(target)).Add(stack[place]);
                stack.RemoveAt(place);
                (from, to) = (Math.Min(from, target), Math.Max(to, target));
                isMoving = true;
            }
        }
    }

    /// <summary>Takes all flakes of a column out of the grid, from the bottom up.</summary>
    private List<int> TakeUp(int column)
    {
        var stack = new List<int>();
        for (var row = _floor[column]; row < _top[column]; row++)
        {
            if (_cells[Cell(column, row)] is not (var id and not 0))
                continue;
            stack.Add(id - 1);
            _cells[Cell(column, row)] = 0;
        }
        _top[column] = _floor[column];
        return stack;
    }

    private void PutDown(int id, int column, int row)
    {
        ref var flake = ref _flakes[id];
        if (flake.Column != column || flake.Row != row)
            flake.IsSliding = true;
        Occupy(id, column, row);
        Wake(id);
    }

    private void Vanish(int id, Vector2 target)
    {
        ref var flake = ref _flakes[id];
        var duration = 0.5f + 0.6f * _random.NextSingle();
        _vanishing.Add(new Vanishing { Position = flake.Position + _aside[id], Target = target, Size = flake.Size, Left = duration, Duration = duration });
        flake.Column = -1;
        Wake(id);
    }

    private void MoveVanishing(float dt)
    {
        var part = 1 - MathF.Exp(-SlideRate * dt);
        for (var i = _vanishing.Count - 1; i >= 0; i--)
        {
            var flake = _vanishing[i];
            flake.Position += (flake.Target - flake.Position) * part;
            flake.Left -= dt;
            _vanishing[i] = flake;
            if (flake.Left > 0)
                continue;
            _vanishing[i] = _vanishing[^1];
            _vanishing.RemoveAt(_vanishing.Count - 1);
        }
    }

    /// <summary>Lets the flakes that a paw has pushed aside go there quickly, and come back calmly.</summary>
    private void MovePressed(float dt)
    {
        for (var i = _pressed.Count - 1; i >= 0; i--)
        {
            var pressed = _pressed[i];
            ref readonly var flake = ref _flakes[pressed.Id];
            var isGone = flake.Column < 0;
            // A real move goes first: then it comes back a lot sooner.
            pressed.Time += isGone || pressed.Time < PressSeconds || IsInPlace(flake) ? dt : 4 * dt;
            _pressed[i] = pressed;
            var back = (pressed.Time - PressSeconds) / ReturnSeconds;
            if (!isGone && back < 1)
            {
                _aside[pressed.Id] = back < 0 ? Vector2.Lerp(pressed.From, pressed.To, pressed.Time / PressSeconds) : pressed.To * (1 - back * back * (3 - 2 * back));
                continue;
            }
            _aside[pressed.Id] = default;
            _pressed[i] = _pressed[^1];
            _pressed.RemoveAt(_pressed.Count - 1);
        }
    }

    /// <summary>Moves every flake on the path one place along. The path ends in an empty cell.</summary>
    private void Shift(float speed)
    {
        for (var i = _path.Count - 2; i >= 0; i--)
        {
            var id = _cells[_path[i]] - 1;
            Vacate(_path[i] % Columns, _path[i] / Columns);
            Occupy(id, _path[i + 1] % Columns, _path[i + 1] / Columns);
            _flakes[id].Speed = MathF.Max(_flakes[id].Speed, speed);
            Wake(id);
        }
        WakeAround(_path[0] % Columns, _path[0] / Columns);
    }

    /// <summary>
    /// Finds the cheapest way to make room for a flake that is pushed: a path over other flakes to
    /// an empty cell, preferring the direction of the push, and level ground over climbing.
    /// </summary>
    private bool FindRoom(int start, Vector2 direction)
    {
        _visitNumber++;
        _frontier.Clear();
        _frontier.Enqueue(start, 0);
        _cost[start] = 0;
        _visit[start] = _visitNumber;
        _cameFrom[start] = -1;

        for (var looked = 0; looked < LongestPush && _frontier.TryDequeue(out var cell, out var cost); looked++)
        {
            if (cost > _cost[cell])
                continue;
            var (column, row) = (cell % Columns, cell / Columns);
            if (cell != start && IsRoom(column, row))
            {
                _path.Clear();
                _path.Add(cell);
                // Cells the object has already emptied are skipped: there is nobody there to push on.
                for (cell = _cameFrom[cell]; cell >= 0; cell = _cameFrom[cell])
                {
                    if (_cells[cell] != 0)
                        _path.Add(cell);
                }
                _path.Reverse();
                return true;
            }

            for (var dy = -1; dy <= 1; dy++)
            {
                for (var dx = -1; dx <= 1; dx++)
                {
                    var (c, r) = (column + dx, row + dy);
                    if (dx == 0 && dy == 0 || c < 0 || c >= Columns || r >= Rows || r < _floor[c])
                        continue;
                    var next = Cell(c, r);
                    var step = new Vector2(dx, -dy);
                    var nextCost = _cost[cell] + 1.3f * step.Length() - Vector2.Dot(step, direction)
                                 + (dy > 0 ? 0.3f : 0) + (IsTouched(next) ? 2 : 0);
                    if (_visit[next] == _visitNumber && _cost[next] <= nextCost)
                        continue;
                    _visit[next] = _visitNumber;
                    _cost[next] = nextCost;
                    _cameFrom[next] = cell;
                    _frontier.Enqueue(next, nextCost);
                }
            }
        }
        return false;
    }

    private float CoverTarget(int column) =>
        _top[column] == _floor[column] ? _ground[column] : _bottom - _top[column] * _spacing;

    private void UpdateCover(float dt)
    {
        var part = 1 - MathF.Exp(-dt / 0.12f);
        for (var column = 0; column < Columns; column++)
            Cover[column] += (CoverTarget(column) - Cover[column]) * part;
    }
}
