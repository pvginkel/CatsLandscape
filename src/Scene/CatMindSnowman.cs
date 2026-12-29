using System.Numerics;

namespace CatsLandscape.Scene;

// What a cat does when it builds a snowman together with another one. It does one piece of work at a
// time, with a rest after it, and then looks again what still has to be done.
public sealed partial class CatMind
{
    private enum Job
    {
        None,
        /// <summary>Makes a ball larger.</summary>
        Roll,
        /// <summary>Gets a ball on top.</summary>
        Lift,
        /// <summary>Keeps the snowman from falling over while the other one lifts.</summary>
        Hold,
        Face,
        Hat
    }

    // From the middle of a snowman to the middle of a cat that stands against it, in cat pixels.
    private const float AgainstIt = 18;
    // A ball that isn't large enough yet stays this far away from the snowman.
    public const float RollRoom = 46;
    // How high the hat hangs in its mouth when it stands upright with its paws up.
    private const float HatInAir = 14;

    private Job _job;
    // Which of the balls it is rolling, from the bottom up.
    private int _rolls;
    private bool _isInPlace;
    // It has a rest until then.
    private float _workFrom;
    private Hat? _hat;
    // Whether it has put the hat on this time.
    private bool _isHatDone;
    // Where the hat goes when it is almost there, and how far it is.
    private Vector2 _hatPlace;
    private float _hatPart;
    // The place that it had to leave, or doesn't want to see any more.
    private float _awayFrom;

    private SnowmanPlan Plan => _scene.Group.Plan;
    /// <summary>The other one that works on the same snowman.</summary>
    private IEnumerable<CatMind> Partners => Plan.Workers.Where(p => p != this);
    private bool IsAtHand => _urgency == Urgency.None && !_cat.IsAway && _cat.LaneIndex == Plan.Hill;

    /// <summary>How much it likes to help.</summary>
    public float Zeal => Math.Clamp(_character.Playful / _character.Lazy / _character.Grumpy, 0.4f, 2);
    /// <summary>Whether it is building right now, or has a rest from it.</summary>
    public bool IsAtWork => _urgency == Urgency.None && Plan.HasWorker(this) && _cat.LaneIndex == Plan.Hill;
    /// <summary>Whether it can start with it: it is there, awake, and has nothing better to do.</summary>
    public bool CanBuildOn(int hill) => _cat.LaneIndex == hill && CanGoAndBuild;
    public bool CanGoAndBuild => !IsGone && !_cat.IsAway && _urgency == Urgency.None && this is { IsLying: false, IsInHeap: false, _game: null, _isLeaving: false, _isGoingOut: false };
    /// <summary>The mouse may have taken it to another hill.</summary>
    public bool CanStillBuildOn(int hill) => _cat.LaneIndex == hill || IsGone || _urgency == Urgency.None;
    public int Hill => _cat.LaneIndex;
    /// <summary>Whether the mouse or the snow has its attention.</summary>
    public bool IsDistracted => _urgency != Urgency.None;
    /// <summary>Whether it is rolling this ball for the snowman, also while it has a short break.</summary>
    public bool IsRolling(Snowball ball) => _job == Job.Roll && _ball == ball;
    public bool IsMakingBall(int number) => _job == Job.Roll && _rolls == number;
    public bool IsBusyWith(Snowball ball) => _ball == ball || _unfinished == ball && _now < _unfinishedUntil;

    private bool IsPartner(CatMind other) => Plan.HasWorker(this) && Plan.HasWorker(other);

    /// <summary>Whether they are building right here, and it has nothing to do with that.</summary>
    private bool IsInTheirWay(float x) => Plan.Hill == _cat.LaneIndex && !Plan.HasWorker(this) && MathF.Abs(x - Plan.Place) < SnowmanPlan.WorkRoom * _cat.Pixel;

    private Func<IEnumerator<object?>> ChooseWork()
    {
        if (Plan.Stacked < 3)
            _isHatDone = false;
        // This takes the place of playing alone.
        _playsLeft = 0;
        _playFrom = MathF.Max(_playFrom, _now + Between(50, 140) / _character.Playful);

        if (_cat.LaneIndex != Plan.Hill)
            return Plan.IsBringing(this) || Plan.TryBring(this) ? BringBall : JoinIn;
        if (Plan.IsFinished)
            return Plan.HasLookedAtIt(this) ? Wander : AdmireSnowman;
        if (Partners.Any(p => p._job == Job.Lift))
            return HoldSnowman;
        if (_now < _workFrom)
            return RestFromWork;
        if (Plan.Snowman is { NextSize: null } snowman)
        {
            if (snowman.Hat == null && !IsTaken(Job.Hat))
                return FetchHat;
            // Rather the one that didn't get the hat.
            var isForOther = _isHatDone && Partners.Any(p => p.IsAtHand);
            return !snowman.HasFace && !IsTaken(Job.Face) && !isForOther ? MakeFace : RestFromWork;
        }
        if (Plan.Stacked > 0 && Plan.IsLargeEnough(Plan.Stacked) && !Partners.Any(p => p._job == Job.Roll && p._rolls == Plan.Stacked))
            return LiftBall;
        return FindBallToRoll() != null ? RollForSnowman : RestFromWork;
    }

    private bool IsTaken(Job job) => Partners.Any(p => p._job == job);

    /// <summary>The first ball that isn't large enough yet, and that the other one isn't rolling.</summary>
    private int? FindBallToRoll()
    {
        // The lowest one first. After that both of them can roll one.
        for (var i = Plan.Stacked; i < (Plan.Stacked == 0 ? 1 : 3); i++)
        {
            if ((i == 0 || !Plan.IsLargeEnough(i)) && !Plan.IsOnItsWay(i) && !Partners.Any(p => p._job == Job.Roll && p._rolls == i) && (Plan.GetBall(i) != null || _scene.MayMakeBall(_cat.Lane)))
                return i;
        }
        return null;
    }

    /// <summary>After some work it has a real break. A shorter one when only the face and the hat are missing.</summary>
    private void NeedRest() => _workFrom = _now + (Plan.Stacked == 3 ? Between(12, 40) : Between(35, 75) + MathF.Min(Plan.SecondsAhead, Plan.MostRest) * Between(0.5f, 1)) * Math.Clamp(_character.Lazy, 0.8f, 1.3f);

    /// <summary>Walks out of the picture, and comes back on the hill where it is needed.</summary>
    private IEnumerator<object?> JoinIn()
    {
        if (Plan.Hill is not { } hill)
            yield break;
        yield return GoRound(hill, Plan.Place < _scene.Width / 2f ? -1 : 1, Stroll, Between(5, 15), () => Plan.HasWorker(this));
        if (_cat.IsAway)
            yield return ComeIn();
    }

    /// <summary>Gets the others that sit too close to go somewhere else.</summary>
    /// <param name="alsoPartner">Also the one that it works with, when that has a rest.</param>
    private void AskAside(float x, bool alsoPartner = false)
    {
        foreach (var other in Neighbours)
        {
            if (IsPartner(other) && (!alsoPartner || other._job != Job.None) || other._visit != null || other._urgency != Urgency.None || !other.IsStaying || other._cat.MoveSeconds < 0.17f || MathF.Abs(other.Spot - x) > SnowmanPlan.WorkRoom * _cat.Pixel)
                continue;
            other._awayFrom = x;
            other.Begin(other.StepAside, Urgency.Curious);
        }
    }

    private IEnumerator<object?> StepAside()
    {
        yield return StandUp();
        yield return GoTo(FindRoom(_awayFrom, 0, SnowmanPlan.WorkRoom + 5), Stroll);
    }

    #region Rolling

    private IEnumerator<object?> RollForSnowman()
    {
        if (FindBallToRoll() is not { } number)
            yield break;
        (_job, _rolls) = (Job.Roll, number);
        // For when it doesn't work out.
        _workFrom = _now + Between(6, 12);
        yield return StandUp();
        var ball = _ball = Plan.GetBall(number);
        if (ball == null)
        {
            if (FindStart(number) is not { } start)
            {
                Plan.Fail();
                yield break;
            }
            yield return MakeBall(start.X, start.Side);
            ball = _ball;
            if (ball == null)
            {
                Plan.Fail();
                yield break;
            }
            Plan.Use(number, ball);
        }

        // One from another hill that isn't there yet.
        if (ball.StaysIn && MathF.Abs(ball.Position.X - Plan.Place) > (RollRoom + 40) * _cat.Pixel)
        {
            yield return RollCloser(ball);
            yield break;
        }
        if (number == 0 && Plan.IsLargeEnough(0))
        {
            yield return PutInPlace(ball);
        }
        else
        {
            var (right, left) = (GetWay(ball.Position.X, 1, number), GetWay(ball.Position.X, -1, number));
            var way = Rate(ball.Position.X, 1, right) > Rate(ball.Position.X, -1, left) ? right : -left;
            if (MathF.Abs(way) < 12)
            {
                // Somebody sits right next to it.
                AskAside(ball.Position.X, true);
                _workFrom = _now + Between(5, 8);
                Plan.GetStuck(number);
                yield break;
            }
            yield return PushBall(ball, ball.Position.X + MathF.Sign(way) * MathF.Min(MathF.Abs(way), Between(40, 75)) * _cat.Pixel);
        }
        NeedRest();
        if (ball.IsGone)
            yield break;
        yield return SitDown();
        yield return LookAtBall(ball, Between(3, 9));
    }

    /// <summary>Where to begin with a new ball, and to which side.</summary>
    private (float X, int Side)? FindStart(int number)
    {
        var (left, right) = _cat.GetWalkingRoom();
        // The two others come from both sides, if that is possible.
        var other = number == 0 || Plan.IsOnItsWay(3 - number) ? null : Plan.GetBall(3 - number) is { Snowman: null } ball ? ball : null;
        var best = (Rating: 0f, X: 0f, Side: 0);
        for (var i = 0; i < 24; i++)
        {
            var x = Plan.Place + (i % 2 == 0 ? 1 : -1) * Between(number == 0 ? 25 : RollRoom + 10, 130 + 3 * i) * _cat.Pixel;
            if (x < left || x > right || !IsFree(x) || !CanBeSeen(_cat.LaneIndex, x))
                continue;
            foreach (var side in (ReadOnlySpan<int>)[1, -1])
            {
                var length = GetWay(x, side, number);
                var rating = Rate(x, side, length) - 0.05f * MathF.Abs(x - _cat.Position.X) / _cat.Pixel + (other != null && (other.Position.X - Plan.Place) * (x - Plan.Place) < 0 ? 15 : 0) + 12;
                if (length > 18 && rating > best.Rating)
                    best = (rating, x, side);
            }
        }
        return best.Side == 0 ? null : (best.X, best.Side);
    }

    /// <summary>How far a ball can go, in cat pixels, and not yet against the snowman.</summary>
    private float GetWay(float x, int side, int number)
    {
        var way = MathF.Max(0, MeasureWay(x, side));
        return number > 0 && (Plan.Place - x) * side > 0 ? MathF.Max(0, MathF.Min(way, MathF.Abs(Plan.Place - x) / _cat.Pixel - RollRoom)) : way;
    }

    /// <summary>How much snow a ball finds on its way.</summary>
    private float Rate(float x, int side, float way) => _cat.Lane.Balls.CountToTake(x, x + side * MathF.Min(way, 80) * _cat.Pixel);

    /// <summary>Rolls the lowest ball to a level place, and that is where the snowman comes.</summary>
    private IEnumerator<object?> PutInPlace(Snowball ball)
    {
        if (!Plan.TryMoveTo(ball.Position.X))
        {
            Plan.Fail();
            yield break;
        }
        AskAside(Plan.Place);
        if (MathF.Abs(Plan.Place - ball.Position.X) > 2 * _cat.Pixel)
            yield return PushBall(ball, Plan.Place);
        for (var until = _now + 4; _now < until && !ball.IsAtRest;)
            yield return null;
        if (_scene.StartSnowman(_cat.Lane, ball) != null)
            yield break;
        // One that lies against it on the lower side can keep it rolling for ever.
        var reach = ball.Radius + 2 * _cat.Pixel;
        if (!ball.IsAtRest && Plan.Hill == _cat.LaneIndex)
            Plan.ClearWay(ball, ball.Position.X - reach, ball.Position.X + reach);
        Plan.Fail();
    }

    #endregion

    #region Bringing a ball from another hill

    /// <summary>Rolls a ball that lies on another hill out of the picture, and in again on the hill of the snowman.</summary>
    private IEnumerator<object?> BringBall()
    {
        if (Plan.Brought is not { } brought)
            yield break;
        brought.Cat = this;
        (_job, _rolls, _ball) = (Job.Roll, brought.Number, brought.Ball);
        if (!brought.IsOutside)
        {
            brought.Tries++;
            if (_cat.LaneIndex != brought.From || _cat.IsAway)
            {
                // It comes in over there first.
                if (!_cat.IsAway)
                {
                    yield return WalkOut(Stroll, () => Plan.Brought == brought);
                    if (!_cat.IsAway)
                        yield break;
                    yield return Wait(Between(5, 15));
                }
                _cat.ComeBack(brought.From, brought.Ball.Position.X < _scene.Width / 2f ? -1 : 1);
                _isGoingOut = false;
            }
            yield return StandUp();
            _cat.MayLeave();
            yield return PushBall(brought.Ball, brought.Side < 0 ? -50 * _cat.Pixel : _scene.Width + 50 * _cat.Pixel);
            _cat.Margin = UsualMargin;
            if (!brought.IsOutside)
            {
                // Somebody is in the way. After a while it tries again.
                yield return SitDown();
                yield return LookAtBall(brought.Ball, Between(5, 12));
                yield break;
            }
        }
        if (!_cat.IsAway)
        {
            yield return WalkOut(Stroll, () => true, _cat.LaneIndex == brought.From ? brought.Side : 0);
            if (!_cat.IsAway)
                yield break;
        }
        yield return Wait(Between(3, 8));
        yield return BringIn();
    }

    /// <summary>Comes in on the hill of the snowman, and pushes the ball in front of it.</summary>
    private IEnumerator<object?> BringIn()
    {
        if (Plan.Brought is not { IsOutside: true } brought)
        {
            // It is in already.
            yield return ComeIn();
            yield break;
        }
        (_job, _rolls) = (Job.Roll, brought.Number);
        var ball = _ball = Plan.BringIn(out var side);
        _cat.ComeBack(brought.To, side, ball.Position.X + side * GetPushDistance(ball, _scene.Lanes[brought.To].PixelSize));
        _isGoingOut = false;
        AskAside(ball.Position.X - side * 40 * _cat.Pixel, true);
        yield return RollCloser(ball);
    }

    /// <summary>Rolls a ball that comes from the edge of the picture to where one waits that isn't used yet.</summary>
    private IEnumerator<object?> RollCloser(Snowball ball)
    {
        var side = ball.Position.X < Plan.Place ? 1 : -1;
        var place = Plan.Place - side * RollRoom * _cat.Pixel;
        for (var tries = 3; tries > 0 && !ball.IsGone && (place - ball.Position.X) * side > 5 * _cat.Pixel; tries--)
        {
            yield return PushBall(ball, place);
            // Somebody sits there.
            AskAside(ball.Position.X + side * 30 * _cat.Pixel, true);
        }
        NeedRest();
        if (ball.IsGone)
            yield break;
        yield return SitDown();
        yield return LookAtBall(ball, Between(3, 9));
    }

    #endregion

    #region Lifting

    /// <summary>Rolls a ball against the snowman, and gets it on top with a few shoves. The other one helps, if it has time.</summary>
    private IEnumerator<object?> LiftBall()
    {
        if (Plan.Snowman is not { } snowman || Plan.GetBall(snowman.Balls.Count) is not { } ball)
            yield break;
        (_job, _ball) = (Job.Lift, ball);
        _workFrom = _now + Between(6, 12);
        AskAside(snowman.Base.Position.X);
        var number = snowman.Balls.Count;
        var side = ball.Position.X < snowman.Base.Position.X ? 1 : -1;
        var touching = snowman.Base.Radius + ball.Radius;
        Plan.ClearWay(ball, ball.Position.X, snowman.Base.Position.X);
        if ((snowman.Base.Position.X - ball.Position.X) * side > touching + 18 * _cat.Pixel)
            yield return PushBall(ball, snowman.Base.Position.X - side * (touching + 14 * _cat.Pixel));
        yield return PushAgainst(snowman, ball, side);

        // Not without the other one, unless that takes too long.
        if (Partners.Any(p => p.IsAtHand && !p._isInPlace))
        {
            yield return Keep(CatMove.Meow, 6, 0.65f);
            _cat.Do(CatMove.Idle, 8);
            for (var until = _now + 14; _now < until && Partners.Any(p => p.IsAtHand && !p._isInPlace);)
                yield return null;
        }
        for (var i = 0; i < 14 && snowman.Balls.Count == number && !ball.IsGone; i++)
        {
            // It rolled down again.
            if (ball.Snowman == null && !snowman.CanLift(ball))
            {
                yield return PushAgainst(snowman, ball, side);
                if (!snowman.CanLift(ball))
                    break;
            }
            yield return StepTo(snowman.GetPlaceToShove(ball), side);
            yield return Shove(snowman, ball);
            for (var until = _now + 2; _now < until && snowman.Balls.Count == number && !snowman.IsReadyForShove;)
                yield return null;
        }
        if (snowman.Balls.Count == number)
        {
            Plan.Fail();
            yield break;
        }
        NeedRest();
        _cat.Pose(CatMove.Alert, 1);
        yield return Wait(Between(1, 2.5f));
    }

    /// <summary>The last bit, until it touches the lowest ball.</summary>
    private IEnumerator<object?> PushAgainst(Snowman snowman, Snowball ball, int side)
    {
        if (ball.Snowman != null || snowman.CanLift(ball))
            yield break;
        yield return StepTo(GetBehind(ball, side), side);
        var stuckSince = _now;
        var farthest = ball.Position.X;
        // At least a step.
        var least = _now + 0.2f;
        for (var until = _now + 7; _now < until && !ball.IsGone && (_now < least || !snowman.CanLift(ball));)
        {
            if ((ball.Position.X - farthest) * side > _cat.Pixel)
                (farthest, stuckSince) = (ball.Position.X, _now);
            // Against something else. It doesn't walk on through that.
            if (_now > stuckSince + 1)
                break;
            Follow(ball, side, Creep, Stroll);
            yield return null;
        }
        _cat.Lean = 0;
        _cat.Stop();
        _cat.Do(CatMove.Idle, 8);
        yield return Wait(Between(0.3f, 0.7f));
    }

    /// <summary>One shove: from its hind legs as long as the ball is low, and later with a jump.</summary>
    private IEnumerator<object?> Shove(Snowman snowman, Snowball ball)
    {
        var height = (_cat.Position.Y - ball.Position.Y) / _cat.Pixel;
        if (height < 14)
        {
            yield return Keep(CatMove.Crouch, 10, Between(0.3f, 0.7f));
            snowman.Shove(ball);
            _cat.Kick(-4, new Vector2(-25 * _cat.Facing, -35), 2);
            _cat.Pose(CatMove.Bat, 0);
            yield return Wait(0.12f);
            _cat.Pose(CatMove.Bat, 2);
            yield return Wait(0.4f);
            _cat.Do(CatMove.Idle, 8);
            yield break;
        }
        var isDone = false;
        for (var jump = JumpUp(Math.Clamp(height - 19, 4, 17)); jump.MoveNext();)
        {
            // At the highest point.
            if (!isDone && _cat.IsInAir && _cat.Velocity.Y > -25 * _cat.Pixel)
                isDone = snowman.Shove(ball);
            yield return jump.Current;
        }
    }

    /// <summary>Stands against the other side, while the other one lifts.</summary>
    private IEnumerator<object?> HoldSnowman()
    {
        if (Plan.Snowman is not { } snowman || Partners.FirstOrDefault(p => p._job == Job.Lift)?._ball is not { } ball)
            yield break;
        (_job, _ball) = (Job.Hold, snowman.Base);
        var number = snowman.Balls.Count;
        var side = ball.Position.X < snowman.Base.Position.X ? -1 : 1;
        bool IsLifting() => IsTaken(Job.Lift) && snowman.Balls.Count == number && !snowman.IsGone;
        yield return StandUp();
        yield return StandAgainst(snowman, -side);
        yield return Wait(0.3f);
        _isInPlace = true;
        for (var isUp = false; IsLifting();)
        {
            if (isUp == snowman.IsReadyForShove)
            {
                // It gets a push every time, and the cat pushes back.
                isUp = !isUp;
                _cat.Pose(isUp ? CatMove.Bat : CatMove.Alert, isUp ? 2 : 1);
                yield return Wait(0.3f);
            }
            yield return null;
        }
        _cat.Pose(CatMove.Alert, 1);
        yield return Wait(Between(1, 2.5f));
        NeedRest();
    }

    /// <summary>Goes to one side of the snowman, with its nose to it.</summary>
    /// <param name="side">1 for the right side.</param>
    private IEnumerator<object?> StandAgainst(Snowman snowman, int side)
    {
        var place = snowman.Base.Position.X + side * AgainstIt * _cat.Pixel;
        if (MathF.Abs(place - _cat.Position.X) > 30 * _cat.Pixel)
            yield return GoTo(place + side * 5 * _cat.Pixel, Stroll);
        yield return StepTo(place, -side);
    }

    #endregion

    #region The face and the hat

    /// <summary>The side of the snowman where the other one isn't. 1 for the right one.</summary>
    private int FindSide(Snowman snowman)
    {
        var x = snowman.Base.Position.X;
        return Partners.FirstOrDefault(p => p.IsAtHand && MathF.Abs(p.Spot - x) < SnowmanPlan.WorkRoom * _cat.Pixel) is { } other
            ? (other.Spot < x ? 1 : -1)
            : _cat.Position.X < x ? -1 : 1;
    }

    /// <summary>Pats the head with its paws, until it has a face.</summary>
    private IEnumerator<object?> MakeFace()
    {
        if (Plan.Snowman is not { NextSize: null } snowman)
            yield break;
        (_job, _ball) = (Job.Face, snowman.Base);
        _workFrom = _now + Between(6, 12);
        AskAside(snowman.Base.Position.X);
        yield return StandUp();
        yield return StandAgainst(snowman, FindSide(snowman));
        _cat.Pose(CatMove.Alert, 1);
        yield return Wait(Between(1, 2.5f));
        for (var i = _random.Next(2, 4); i > 0 && !snowman.IsGone; i--)
        {
            var isDone = i > 1;
            var rise = (_cat.Position.Y - snowman.Balls[^1].Position.Y) / _cat.Pixel - HighPaw;
            for (var jump = JumpUp(Math.Clamp(rise, 4, 18)); jump.MoveNext();)
            {
                if (!isDone && _cat.IsInAir && _cat.Velocity.Y > -10 * _cat.Pixel)
                    isDone = snowman.MakeFace();
                yield return jump.Current;
            }
            _cat.Pose(CatMove.Alert, 1);
            yield return Wait(Between(0.6f, 1.6f));
        }
        if (!snowman.HasFace)
            Plan.Fail();
        _workFrom = _now + Between(12, 25);
    }

    /// <summary>Gets a hat from outside the picture, or one that lies in the snow, and puts it on the head.</summary>
    private IEnumerator<object?> FetchHat()
    {
        if (Plan.Snowman is not { NextSize: null } snowman)
            yield break;
        (_job, _ball) = (Job.Hat, snowman.Base);
        _workFrom = _now + Between(6, 12);
        _isHatDone = false;
        yield return StandUp();
        // Also one that fell right at the edge of the picture, or there would be two.
        var reach = CatArt.HatWidth / 2 * _cat.Pixel;
        if (_cat.Lane.Hats.FirstOrDefault(p => p.IsLying && p.Position.X > -reach && p.Position.X < _scene.Width + reach) is { } lost)
        {
            var side = lost.Position.X < _cat.Position.X ? -1 : 1;
            if (MathF.Abs(lost.Position.X - _cat.Position.X) > 40 * _cat.Pixel)
                yield return GoTo(lost.Position.X - side * 20 * _cat.Pixel, Stroll);
            yield return StepTo(lost.Position.X - side * 13 * _cat.Pixel, side);
            yield return Sniff();
            if (!lost.IsLying || lost.IsGone)
                yield break;
            _hat = lost;
        }
        else
        {
            var side = _cat.Position.X < _scene.Width / 2f ? -1 : 1;
            yield return WalkOut(Stroll, () => true);
            if (!_cat.IsAway)
            {
                Plan.Fail();
                yield break;
            }
            yield return Wait(Between(6, 15));
            _cat.ComeBack(_cat.LaneIndex, side);
            _isGoingOut = false;
            _hat = new Hat(_cat.Lane, _cat.Position, _random);
            _cat.Lane.Hats.Add(_hat);
        }
        _hatPart = 0;

        var near = _cat.Position.X < snowman.Base.Position.X ? -1 : 1;
        yield return GoTo(snowman.Base.Position.X + near * 38 * _cat.Pixel, Stroll);
        // The other one is still busy with the face.
        for (var until = _now + 12; _now < until && IsTaken(Job.Face);)
            yield return null;
        AskAside(snowman.Base.Position.X);
        yield return StandAgainst(snowman, FindSide(snowman));
        yield return Keep(CatMove.Idle, 8, Between(0.6f, 1.4f));
        for (var tries = 3; tries > 0 && _hat != null && !snowman.IsGone; tries--)
        {
            var head = snowman.Balls[^1];
            _hatPlace = head.Position - new Vector2(0, head.Radius - _cat.Pixel);
            var rise = (_cat.Position.Y - _hatPlace.Y) / _cat.Pixel - HatInAir;
            for (var jump = JumpUp(Math.Clamp(rise, 6, HighestJump)); jump.MoveNext();)
            {
                // It lets go of it with a swing, just before the highest point.
                _hatPart = _cat.IsInAir ? Math.Clamp(1 + _cat.Velocity.Y / (45 * _cat.Pixel), 0, 1) : 0;
                if (_hat != null && _hatPart >= 1 && snowman.PutOn(_hat))
                    (_hat, _isHatDone) = (null, true);
                yield return jump.Current;
            }
        }
        if (snowman.Hat == null)
            Plan.Fail();
        _workFrom = _now + Between(12, 25);
        _cat.Pose(CatMove.Alert, 1);
        yield return Wait(Between(0.8f, 1.6f));
    }

    /// <summary>Holds the hat in its mouth. This has to come after its own step.</summary>
    public void CarryHat()
    {
        if (_hat == null)
            return;
        var (ahead, height) = _cat.Move switch
        {
            CatMove.Walk => (15, 6),
            CatMove.Run or CatMove.Leap => (14, 6),
            CatMove.Bat => (9, (int)HatInAir),
            CatMove.Crouch => (12, 2),
            CatMove.Alert when _cat.Frame == 0 => (13, 3),
            _ => (13, 6)
        };
        var sprite = _cat.ToSprite();
        var aside = ahead * _cat.Facing;
        var mouth = new Vector2(sprite.X + aside * _cat.Pixel, sprite.Y + (MathF.Round(sprite.Slope * aside) - height) * _cat.Pixel);
        _hat.Carry(Vector2.Lerp(mouth, _hatPlace, _hatPart), _cat.Facing);
    }

    #endregion

    #region Around it

    /// <summary>Stays close by, and looks at what the other one does. Ends early when it is needed.</summary>
    private IEnumerator<object?> RestFromWork()
    {
        var until = _now < _workFrom ? MathF.Max(_workFrom, _now + 4) : _now + Between(8, 20);
        bool GoOn() => _now < until && !IsTaken(Job.Lift) && !Plan.IsFinished;
        IEnumerator<object?> For(float seconds)
        {
            // Never so short that it flickers.
            var least = _now + 0.4f;
            for (var end = _now + seconds; _now < least || _now < end && GoOn();)
                yield return null;
        }

        if (!IsGoodSeat(_cat.Position.X))
        {
            yield return StandUp();
            yield return GoTo(FindSeat(), Stroll);
        }
        yield return TurnTo(Plan.Place);
        if (Chance(0.18f * _character.Playful) && IsFree(_cat.Position.X, DigRoom))
        {
            // Scrapes some snow together.
            yield return StandUp();
            yield return Dig(Between(1.5f, 3), () => AtSnow(_cat.Position.X - _cat.Facing * 11 * _cat.Lane.Spacing));
            yield return Sniff();
        }
        if (until - _now > 20 && Chance(0.3f * _character.Lazy))
        {
            yield return LieDown();
            yield return For(Between(15, 60));
            yield return StandUp();
        }
        if (!GoOn())
            yield break;
        yield return SitDown();
        yield return For(1);
        while (GoOn())
        {
            if (Chance(0.15f))
            {
                _cat.Do(CatMove.Wash, 6);
                yield return For(Between(2, 6));
            }
            else if (Chance(0.25f))
            {
                yield return GlanceAround();
            }
            // Mostly at the other one.
            var x = Partners.FirstOrDefault(p => p.IsAtHand)?._cat.Position.X ?? Plan.Place;
            _cat.Pose(CatMove.Sit, (x - _cat.Position.X) * _cat.Facing > 0 ? 3 : 2);
            yield return For(Between(1, 3.5f));
        }
    }

    /// <summary>Not too far away, and not where a ball still has to be rolled.</summary>
    private bool IsGoodSeat(float x) =>
        MathF.Abs(x - Plan.Place) / _cat.Pixel is > 32 and < 100 && IsFree(x) && CanBeSeen(_cat.LaneIndex, x)
        && !_cat.Lane.Balls.All.Any(p => p.Snowman == null && MathF.Abs(p.Position.X - x) < p.Radius + 32 * _cat.Pixel);

    private float FindSeat()
    {
        var (left, right) = _cat.GetWalkingRoom();
        var side = _cat.Position.X < Plan.Place ? -1 : 1;
        for (var i = 0; i < 16; i++)
        {
            var x = Plan.Place + (i < 8 ? side : -side) * Between(34, 98) * _cat.Pixel;
            if (x > left && x < right && IsGoodSeat(x))
                return x;
        }
        return FindRoom(Plan.Place + side * 80 * _cat.Pixel);
    }

    /// <summary>It is finished. Both of them sit in front of it for a while.</summary>
    private IEnumerator<object?> AdmireSnowman()
    {
        if (Plan.Snowman is not { } snowman)
            yield break;
        _ball = snowman.Base;
        yield return StandUp();
        var x = snowman.Base.Position.X;
        var side = FindSide(snowman);
        // From a bit further away it can see all of it.
        var place = x + side * Between(27, 36) * _cat.Pixel;
        if (MathF.Abs(place - _cat.Position.X) > 6 * _cat.Pixel)
            yield return GoTo(place, Stroll);
        yield return TurnTo(x);
        yield return SitDown();
        for (var until = _now + Between(22, 45); _now < until && !snowman.IsGone;)
        {
            if (Chance(0.1f))
                yield return Keep(CatMove.Wash, 6, Between(2, 4));
            _cat.Pose(CatMove.Sit, Chance(0.6f) ? 4 : 3);
            yield return Wait(Between(1.2f, 4));
            if (Chance(0.4f))
            {
                _cat.Pose(CatMove.Sit, 1);
                yield return Wait(0.15f);
            }
        }
        Plan.LookAtIt(this);
    }

    /// <summary>All that work, and another cat jumps on it.</summary>
    private void OffendBuilders(float x)
    {
        foreach (var other in Neighbours.Where(p => Plan.WasBuiltBy(p) && p._urgency == Urgency.None && !p.IsAsleep && p.IsStaying && MathF.Abs(p._cat.Position.X - x) < 200 * _cat.Pixel).ToList())
        {
            other._awayFrom = x;
            other.Begin(other.WalkOffOffended, Urgency.Curious);
        }
    }

    private IEnumerator<object?> WalkOffOffended()
    {
        yield return StandUp(true);
        yield return TurnTo(_awayFrom);
        _cat.Pose(CatMove.Alert, 2);
        yield return Wait(Between(1.2f, 2.5f));
        var side = _awayFrom < _cat.Position.X ? 1 : -1;
        yield return GoTo(FindRoom(_cat.Position.X + side * Between(50, 110) * _cat.Pixel), Stroll);
        yield return SitDown();
        yield return Keep(CatMove.Wash, 6, Between(2, 5));
    }

    #endregion
}
