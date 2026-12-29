using System.Numerics;

namespace CatsLandscape.Scene;

// What a cat does with snowballs: it makes one and rolls it over the hill, and plays with one that lies there.
public sealed partial class CatMind
{
    // From a ball to the middle of a cat that has nothing to do with it, in cat pixels.
    private const float BallRoom = 15;
    private const float BallSpeed = 12;
    // A ball with less flakes than this can still get a lot larger.
    private const int SmallBall = 70;

    // The ball that it is busy with. The others leave that alone.
    private Snowball? _ball;
    // The ball that it was rolling when something else came up. It goes on with that for a while.
    private Snowball? _unfinished;
    private float _unfinishedUntil;

    private bool HasUnfinishedBall => _unfinished is { IsGone: false, Snowman: null } ball && _now < _unfinishedUntil
        && _cat.Lane.Balls.All.Contains(ball) && !Neighbours.Any(p => p._ball == ball);

    /// <summary>Where the middle of a cat is that has its nose and paws against a ball.</summary>
    /// <param name="side">1 when the ball is to the right of it.</param>
    private float GetBehind(Snowball ball, int side) => ball.Position.X - side * GetPushDistance(ball);

    private float GetPushDistance(Snowball ball) => GetPushDistance(ball, _cat.Pixel);
    public static float GetPushDistance(Snowball ball, float pixel) => 8.5f * pixel + 0.95f * ball.Radius;

    /// <summary>Whether it is busy with this ball, or with the snowman that the ball is a part of.</summary>
    private bool IsMine(Snowball ball) => _ball != null && (ball == _ball || ball.Snowman != null && ball.Snowman == _ball.Snowman);

    /// <summary>The lowest ball of a snowman on this hill that has stood there long enough. Nobody jumps on one that it built itself.</summary>
    private Snowball? FindSnowman() =>
        _cat.Lane.Balls.Snowman is { IsFinished: true, } snowman && snowman.Untouched > Plan.Stands && !Plan.WasBuiltBy(this) && IsFreeToPlayWith(snowman.Base) ? snowman.Base : null;

    /// <summary>The nearest ball on this hill that is free to play with, and that nobody touched for some seconds. Not one of a snowman.</summary>
    private Snowball? FindBall(float untouched = 5) =>
        _cat.Lane.Balls.All.Where(p => p.Snowman == null && p.Count >= Snowball.Smallest && p.Untouched >= untouched && IsFreeToPlayWith(p))
            .MinBy(p => MathF.Abs(p.Position.X - _cat.Position.X));

    private bool IsFreeToPlayWith(Snowball ball) =>
        MathF.Abs(ball.Position.X - _cat.Position.X) < 260 * _cat.Pixel && CanBeSeen(_cat.LaneIndex, ball.Position.X)
        && !Plan.IsOurs(ball) && !Neighbours.Any(q => q._ball == ball || MathF.Abs(q.Spot - ball.Position.X) < UsualRoom * _cat.Pixel);

    /// <summary>A ball doesn't roll back over the cat that stands or sits against it.</summary>
    private void HoldBall()
    {
        if (_ball is not { IsGone: false } ball || !IsStaying)
            return;
        // Also not when it happens to look the other way.
        var side = ball.Position.X < _cat.Position.X ? -1 : 1;
        ball.Push(_cat.Position.X + side * (GetPushDistance(ball) - _cat.Pixel), side);
    }

    /// <summary>
    /// Pushes a ball along. When that rolls ahead by itself it walks faster the farther it is behind, and
    /// not in turns: then it would change its pace all the time on a gentle slope.
    /// </summary>
    private void Follow(Snowball ball, int side, float slowest, float fastest)
    {
        var behind = (GetBehind(ball, side) - _cat.Position.X) * side / _cat.Pixel;
        _cat.Lean = behind > (_cat.Lean > 0 ? 3 : 1) ? 0 : 0.12f;
        _cat.Go(Math.Clamp(slowest + 4 * behind, slowest, fastest));
        ball.Push(_cat.Position.X + side * GetPushDistance(ball), side);
    }

    #region Making one

    private IEnumerator<object?> RollBall()
    {
        var isNew = !HasUnfinishedBall;
        var ball = isNew ? FindBall(20) : _unfinished;
        _unfinished = null;
        if (isNew && ball?.Count > SmallBall)
            ball = null;

        // Where it can go on for longest. For an old ball, from there.
        _ball = ball;
        var (left, right) = _cat.GetWalkingRoom();
        // Plain loops, because LINQ with numbers can't be compiled early and made this step a slow one.
        var starts = new List<float>();
        if (ball != null)
            starts.Add(ball.Position.X);
        for (var i = 0; i < 6 && ball == null && _scene.MayMakeBall(_cat.Lane); i++)
        {
            var place = i == 0 ? _cat.Position.X : PickPlace(30, 160);
            if (place > left && place < right && IsFree(place))
                starts.Add(place);
        }
        var way = (Start: 0f, Side: 0, Length: 70f);
        foreach (var start in starts)
        {
            for (var direction = 1; direction >= -1; direction -= 2)
            {
                if (MeasureWay(start, direction) is var length && length > way.Length)
                    way = (start, direction, length);
            }
        }
        if (way.Side == 0)
        {
            // No room. That doesn't count as a game.
            if (isNew)
                _playsLeft++;
            yield break;
        }

        if (isNew)
            _scene.Group.StartBall();
        yield return StandUp();
        if (ball == null)
        {
            yield return MakeBall(way.Start, way.Side);
            ball = _ball;
            if (ball == null)
                yield break;
        }
        if (isNew)
            _unfinishedUntil = _now + 90;
        _unfinished = ball;
        yield return PushBall(ball, way.Start + way.Side * MathF.Min(way.Length, Between(200, 330)) * _cat.Pixel);
        _unfinished = null;
        if (ball.IsGone)
            yield break;

        if (GetWayDown(ball) is var side && side == _cat.Facing || Chance(0.25f))
            yield return ShoveBall(ball);
        yield return SitDown();
        yield return LookAtBall(ball, Between(3, 9));
    }

    /// <summary>Goes somewhere and makes a small ball there. After that it is busy with it, unless it didn't work out.</summary>
    private IEnumerator<object?> MakeBall(float place, int side)
    {
        yield return GoTo(place, Stroll);
        yield return TurnTo(_cat.Position.X + side * 20 * _cat.Pixel);
        yield return Sniff();
        if (!_scene.MayMakeBall(_cat.Lane) || !IsFree(_cat.Position.X + side * 11 * _cat.Pixel))
            yield break;
        var ball = _ball = _cat.Lane.Balls.Make(_cat.Position.X + _cat.Facing * 11 * _cat.Pixel);
        yield return Scrape(ball);
        if (ball.Count < Snowball.Smallest)
            _ball = null;
        else
            yield return Keep(CatMove.Idle, 8, Between(0.4f, 1));
    }

    /// <summary>How far a ball can be rolled from a place, in cat pixels.</summary>
    private float MeasureWay(float from, int side)
    {
        var length = 0f;
        var (left, right) = _cat.GetWalkingRoom();
        for (var x = from; x > left && x < right && CanBeSeen(_cat.LaneIndex, x) && IsFree(x) && _cat.GetGround(x).Slope * side > -0.45f; x += side * 5 * _cat.Pixel)
            length += 5;
        // The ball is ahead of the cat.
        return length - 15;
    }

    /// <summary>Scrapes the snow in front of its paws together, until it is a small ball.</summary>
    private IEnumerator<object?> Scrape(Snowball ball)
    {
        _cat.Do(CatMove.Dig, 9);
        var next = _now + 0.2f;
        for (var until = _now + 7; _now < until && ball.Count < Snowball.Smallest + 2;)
        {
            if (_now > next)
            {
                next = _now + 0.2f;
                ball.Touch();
                if (_cat.Lane.Balls.TryTake(_cat.Lane.Snow.GetColumn(ball.Position.X + Between(-10, 10) * _cat.Pixel), out var from, out var size))
                    ball.Add(from, size);
            }
            yield return null;
        }
        _cat.Do(CatMove.Idle, 8);
    }

    /// <summary>Pushes a ball to a place, with a break now and then. It gets larger on the way, up to what it is allowed to.</summary>
    private IEnumerator<object?> PushBall(Snowball ball, float place)
    {
        _ball = ball;
        var side = place < ball.Position.X ? -1 : 1;
        // It can lie so close to the edge that a cat only gets behind it outside the picture.
        if (ball.StaysIn)
            _cat.MayLeave();
        yield return StepTo(GetBehind(ball, side), side);
        var nextBreak = _now + Between(4, 9);
        var stuckSince = _now;
        var farthest = ball.Position.X;
        var patience = 4;
        for (var until = _now + 90; _now < until && !ball.IsGone && (place - ball.Position.X) * side > 0;)
        {
            if ((ball.Position.X - farthest) * side > _cat.Pixel)
                (farthest, stuckSince) = (ball.Position.X, _now);
            // At the edge of the picture, or against something.
            if (_now > stuckSince + 1)
                break;
            // Another cat may only be passing by.
            var isWayFree = IsWayFree(ball.Position.X, ball.Position.X + side * 14 * _cat.Pixel);
            if (!isWayFree && --patience == 0)
                break;
            if (_now > nextBreak || !isWayFree)
            {
                nextBreak = _now + Between(5, 10);
                yield return TakeBreak(ball);
                yield return StepTo(GetBehind(ball, side), side);
                stuckSince = _now;
                continue;
            }
            Follow(ball, side, BallSpeed, Trot);
            yield return null;
        }
        _cat.Lean = 0;
        if (ball.StaysIn)
            _cat.Margin = UsualMargin;
        // It goes on after a ball for the snowman that rolled out of the picture.
        if (Plan.Brought is { IsOutside: true } brought && brought.Ball == ball)
            yield break;
        _cat.Stop();
        _cat.Do(CatMove.Idle, 8);
        yield return Wait(Between(0.3f, 0.8f));
    }

    private IEnumerator<object?> TakeBreak(Snowball ball)
    {
        _cat.Lean = 0;
        _cat.Stop();
        if (Chance(0.6f))
        {
            yield return SitDown();
            yield return LookAtBall(ball, Between(1.5f, 4));
            yield return StandUp();
        }
        else
        {
            yield return Keep(CatMove.Idle, 8, Between(0.4f, 1));
            yield return Sniff();
        }
    }

    /// <summary>To which side it rolls down if it gets a push: 1 for the right, -1 for the left, or 0 when it is too level.</summary>
    private int GetWayDown(Snowball ball)
    {
        var fall = _cat.Lane.Snow.GetCover(ball.Position.X + 20 * _cat.Pixel) - _cat.Lane.Snow.GetCover(ball.Position.X - 20 * _cat.Pixel);
        return MathF.Abs(fall) < 7 * _cat.Pixel ? 0 : MathF.Sign(fall);
    }

    /// <summary>One last hard push, and after it.</summary>
    private IEnumerator<object?> ShoveBall(Snowball ball)
    {
        var side = _cat.Facing;
        yield return StepTo(GetBehind(ball, side), side);
        yield return Keep(CatMove.Crouch, 10, Between(0.4f, 0.8f));
        for (var until = _now + 0.35f; _now < until && HasRoomAhead();)
        {
            _cat.Go(50);
            ball.Push(_cat.Position.X + side * GetPushDistance(ball), side);
            yield return null;
        }
        ball.Hit(side * Between(45, 65));
        yield return GoAfter(ball, side);
    }

    /// <summary>Runs after a ball that rolls away.</summary>
    private IEnumerator<object?> GoAfter(Snowball ball, int side)
    {
        for (var until = _now + 5; _now < until && !ball.IsGone && HasRoomAhead() && ((GetBehind(ball, side) - _cat.Position.X) * side > 2 * _cat.Pixel || ball.Speed * side > 10);)
        {
            // Not past it.
            _cat.Go(Math.Clamp(Creep + 2 * ((GetBehind(ball, side) - _cat.Position.X) * side / _cat.Pixel - 5), Creep, Trot));
            yield return null;
        }
        _cat.Stop();
        _cat.Do(CatMove.Idle, 8);
    }

    #endregion

    #region Playing with one

    /// <summary>Goes to a ball and stands right in front of it.</summary>
    /// <param name="distance">How far away from it, in cat pixels.</param>
    private IEnumerator<object?> GoToBall(Snowball ball, float distance = 0)
    {
        var (left, right) = _cat.GetWalkingRoom();
        var side = ball.Position.X < _cat.Position.X ? -1 : 1;
        if (GetBehind(ball, side) - side * distance * _cat.Pixel is var stand && (stand < left || stand > right))
            side = -side;
        yield return StandUp();
        yield return StepTo(GetBehind(ball, side) - side * distance * _cat.Pixel, side);
    }

    private IEnumerator<object?> SitByBall()
    {
        _ball = FindBall();
        if (_ball is not { } ball)
            yield break;
        yield return GoToBall(ball, Between(1, 8));
        yield return SitDown();
        yield return LookAtBall(ball, Between(8, 22));
    }

    /// <summary>Sits by a ball, and looks at it most of the time.</summary>
    private IEnumerator<object?> LookAtBall(Snowball ball, float seconds)
    {
        for (var until = _now + seconds; _now < until && !ball.IsGone;)
        {
            if (Chance(0.12f))
                yield return Keep(CatMove.Wash, 6, Between(1.5f, 4));
            else if (Chance(0.3f))
                yield return GlanceAround();
            _cat.Pose(CatMove.Sit, (ball.Position.X - _cat.Position.X) * _cat.Facing > 0 ? 3 : 2);
            yield return Wait(Between(0.8f, 2.5f));
        }
    }

    /// <summary>Gives a ball a few knocks with its paw, so that it rolls a bit each time.</summary>
    private IEnumerator<object?> BatBall()
    {
        _ball = FindBall();
        if (_ball is not { } ball)
            yield break;
        for (var i = _random.Next(2, 5); i > 0 && !ball.IsGone; i--)
        {
            yield return GoToBall(ball);
            for (var frame = 0; frame < 5; frame++)
            {
                _cat.Pose(CatMove.LieDown, frame);
                yield return Wait(0.06f);
            }
            // The paw comes down on it at the end of the move.
            _cat.Do(CatMove.Tap, 9);
            for (var until = _now + 2; _now < until && _cat.Rounds < 1.7f;)
                yield return null;
            ball.Hit(_cat.Facing * Between(28, 55));
            while (_cat.Rounds < 2)
                yield return null;
            _cat.Pose(CatMove.LieDown, 4);
            yield return Wait(Between(0.6f, 1.6f));
        }
    }

    /// <summary>Jumps on a ball or on a snowman, and that is the end of it.</summary>
    private IEnumerator<object?> PounceOnBall()
    {
        _ball = FindSnowman() ?? FindBall();
        if (_ball is not { } ball)
            yield break;
        yield return GoToBall(ball, Between(14, 24));
        yield return Keep(CatMove.Crouch, 10, Between(0.7f, 1.8f));
        if (ball.IsGone || !IsWayFree(_cat.Position.X, ball.Position.X))
            yield break;
        var snowman = ball.Snowman;
        for (var leap = Leap(ball.Position.X, snowman != null ? Between(24, 28) : Between(15, 21), true); leap.MoveNext();)
        {
            // Its paws come down on it before it is on the ground. It flies into the side of a snowman.
            if (snowman != null ? MathF.Abs(ball.Position.X - _cat.Position.X) < 14 * _cat.Pixel : _cat.Velocity.Y > 0 && _cat.Position.Y > ball.Position.Y - 0.6f * ball.Radius)
                Break();
            yield return null;
        }
        Break();
        _cat.Pose(CatMove.Crouch, 0);
        yield return Wait(0.15f);
        _cat.TakeOnBack(4);
        _cat.Pose(CatMove.Alert, 0);
        yield return Wait(Between(0.8f, 1.6f));
        yield return ShakeSnow();
        yield return Keep(CatMove.Idle, 8, Between(0.5f, 1.5f));

        void Break()
        {
            if (snowman is { IsFinished: true })
            {
                snowman.FallApart(new Vector2(_cat.Facing * 45, -45));
                OffendBuilders(ball.Position.X);
            }
            else if (snowman == null && !ball.IsGone)
                ball.FallApart(new Vector2(_cat.Facing * 20, -45), 60);
        }
    }

    #endregion
}
