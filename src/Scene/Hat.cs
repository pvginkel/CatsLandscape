using System.Numerics;

namespace CatsLandscape.Scene;

/// <summary>
/// The hat of a snowman. A cat can carry it, it can fall, and then it lies on the snow for a while.
/// One that nobody wears is in <see cref="Lane.Hats"/>.
/// </summary>
public sealed class Hat(Lane lane, Vector2 position, Random random)
{
    private enum State
    {
        Falling,
        Carried,
        Worn,
        Lying
    }

    // Quarter turns per second while it flies.
    private const float Tumbling = 9;
    // Seconds in which it sinks one pixel deeper into the snow, in the end.
    private const float SinkSeconds = 4;

    private readonly float _keepSeconds = 60 + 60 * random.NextSingle();
    private State _state;
    private Vector2 _velocity;
    private float _stateSeconds;
    private int _facing = 1;

    /// <summary>The middle of the brim, at the bottom.</summary>
    public Vector2 Position { get; private set; } = position;
    public bool IsCarried => _state == State.Carried;
    public bool IsLying => _state == State.Lying;
    /// <summary>Whether it has sunk away in the snow.</summary>
    public bool IsGone => SunkBy >= CatArt.HatHeight;

    private int SunkBy => _state == State.Lying ? Math.Max(0, (int)((_stateSeconds - _keepSeconds) / SinkSeconds)) : 0;

    /// <summary>Holds it at a place. It has to be called for every step, or it falls.</summary>
    public void Carry(Vector2 position, int facing)
    {
        SetState(State.Carried);
        (Position, _facing, _stateSeconds) = (position, facing, 0);
    }

    /// <summary>For the snowman that has it on.</summary>
    public void Wear(Vector2 position)
    {
        SetState(State.Worn);
        Position = position;
    }

    /// <param name="velocity">In cat pixels per second.</param>
    public void Throw(Vector2 velocity)
    {
        SetState(State.Falling);
        _velocity = velocity * lane.PixelSize;
    }

    /// <summary>Only for one that nobody wears.</summary>
    public void Update(float dt)
    {
        _stateSeconds += dt;
        if (_state == State.Carried && _stateSeconds > 0.1f)
            Throw(default);
        // Not quite on top of the snow.
        var ground = lane.Snow.GetCover(Position.X) + lane.PixelSize;
        if (_state == State.Falling)
        {
            _velocity.Y += lane.Flying.Gravity * dt;
            var place = Position + _velocity * dt;
            Position = place with { X = Math.Clamp(place.X, lane.Left, lane.Right) };
            if (_velocity.Y > 0 && Position.Y >= ground)
                SetState(State.Lying);
        }
        else if (_state == State.Lying)
        {
            Position += new Vector2(0, (ground - Position.Y) * (1 - MathF.Exp(-dt / 0.05f)));
        }
    }

    public Sprite ToSprite()
    {
        if (_state == State.Falling)
            return CatArt.ToSprite(lane, Position, CatArt.GetTurnedHat(_velocity.X == 0 ? 0 : (int)(_stateSeconds * Tumbling)), _facing);
        var reach = CatArt.HatWidth / 2 * lane.PixelSize;
        var slope = _state == State.Lying ? (lane.Snow.GetCover(Position.X + reach) - lane.Snow.GetCover(Position.X - reach)) / (2 * reach) : 0;
        return CatArt.ToSprite(lane, Position, CatArt.GetSunkHat(SunkBy), _facing, Math.Clamp(slope, -0.4f, 0.4f));
    }

    private void SetState(State state)
    {
        if (_state != state)
            (_state, _stateSeconds) = (state, 0);
    }
}
