namespace CatsLandscape.Scene;

// A ball that lies on another hill can be good for the snowman as well. A cat rolls it out of the picture over there, and in again here.
public sealed partial class SnowmanPlan
{
    // How many times for one snowman, at most.
    private const int MostBrought = 2;
    // In cat pixels: how far it may have to be rolled on both hills together.
    private const float FarthestToRoll = 560;
    // From the ball to a cat on the same hill that is going to bring it. One that comes from outside the picture counts as a bit farther.
    private const float FarthestCat = 260;
    private const float FromOutside = 300;
    // In cat pixels: how much of the way on one hill may be behind a nearer hill.
    private const float MostHidden = 110;
    // Steeper than this up they don't roll it. More than for a new ball, because one that lies about has rolled into a valley.
    private const float Steepest = 0.6f;
    // It takes this long to bring it and to put it in place, and this much longer for every flake that is still missing. After that it is safe in the snowman.
    private const float LeastSecondsLeft = 2.5f * 60;
    private const float SecondsPerFlake = 1.5f;
    // How long it keeps its place in the snowman while no cat is busy with it.
    private const float KeepPlace = 150;
    private const int MostTries = 4;
    // After this long another cat goes on with it, when the first one is still busy with something else.
    private const float WaitForCat = 20;
    // When the cat doesn't come back for it, it doesn't wait outside the picture for longer than this.
    private const float LongestOutside = 40;
    // Less than this isn't worth it. From the bottom up.
    private static readonly int[] LeastToBring = [45, 25, 14];

    // How much longer a rest can be when they are ahead, in seconds. A ball that is brought saves them a lot of rolling.
    private const float UsualRest = 180;
    private const float LongerRest = 220;

    private int _broughtCount;
    private float _lookForBall;

    /// <summary>The ball that a cat is bringing right now, or null.</summary>
    public BroughtBall? Brought { get; private set; }
    public float MostRest => _broughtCount > 0 ? LongerRest : UsualRest;
    /// <summary>Whether it is outside the picture, and the cat that should bring it in has something else to do.</summary>
    public bool IsBallWaiting => Brought is { IsOutside: true, HasCat: false };

    /// <summary>Whether a ball is still on another hill, or in between.</summary>
    public bool IsOnItsWay(int number) => Brought is { } brought && brought.Ball == _balls[number];

    /// <summary>Whether this one has to go on with the ball from another hill.</summary>
    public bool IsBringing(CatMind cat) => Brought is { } brought && (brought.Cat == cat || IsBallWaiting);

    /// <summary>Whether a ball that isn't there yet takes up room on a hill.</summary>
    public bool IsExpectedOn(Lane lane) => Brought is { } brought && _scene.Lanes[brought.To] == lane;

    /// <summary>Looks for a ball on another hill that they need here, and for a cat that has time to bring it.</summary>
    /// <param name="only">Or only with this one, that has to come here anyway.</param>
    public bool TryBring(CatMind? only = null)
    {
        if (Hill is not { } hill || Brought != null || _broughtCount >= MostBrought || _scene.Lanes[hill].Balls.LooseCount >= Snowballs.Most)
            return false;
        BroughtBall? best = null;
        var shortest = float.MaxValue;
        for (var number = Stacked; number < (Stacked == 0 ? 1 : _balls.Length); number++)
        {
            if (_balls[number] != null || IsBeingMade(number) || FindSideIn(hill) is not { } sideIn)
                continue;
            var wayIn = GetWayIn(hill, sideIn);
            for (var from = 0; from < SnowScene.LaneCount; from++)
            {
                if (from == hill)
                    continue;
                foreach (var ball in _scene.Lanes[from].Balls.All)
                {
                    if (!IsWorthBringing(ball, number) || FindCat(from, ball, only) is not var (cat, distance))
                        continue;
                    for (var side = -1; side <= 1; side += 2)
                    {
                        var edge = side < 0 ? 0 : _scene.Width;
                        var way = MathF.Abs(edge - ball.Position.X) / _scene.Lanes[from].PixelSize;
                        if (way + wayIn > FarthestToRoll || way + wayIn + distance >= shortest || !CanRoll(from, ball.Position.X, edge, ball) || !IsWayFree(from, ball.Position.X, edge, cat))
                            continue;
                        shortest = way + wayIn + distance;
                        best = new BroughtBall(ball, number, from, hill, side) { Cat = cat, LastTouched = _now };
                    }
                }
            }
        }
        if (best == null)
            return false;
        Brought = best;
        _broughtCount++;
        Use(best.Number, best.Ball);
        AddWorker(best.Cat!);
        return true;
    }

    private bool IsWorthBringing(Snowball ball, int number) =>
        ball is { Snowman: null, IsGone: false, IsAtRest: true, Untouched: > 3 } && ball.SecondsLeft > LeastSecondsLeft + SecondsPerFlake * MathF.Max(0, Enough[number] - ball.Count)
        && ball.Count >= LeastToBring[number] && ball.Count <= Snowman.GetSize(number)!.Value.Most && !_scene.Cats.Any(p => p.Mind.IsBusyWith(ball));

    /// <summary>
    /// The free cat that is closest to a ball on another hill, and how far away it is. Without one, a cat that is outside the
    /// picture or on yet another hill: to help here it has to come in from outside anyway, and it does that over there first.
    /// </summary>
    private (CatMind Cat, float Distance)? FindCat(int hill, Snowball ball, CatMind? only = null)
    {
        (CatMind, float)? closest = null;
        var least = FarthestCat;
        foreach (var cat in _scene.Cats)
        {
            var mind = cat.Mind;
            if (only != null && mind != only || mind.IsFrightened || !HasWorker(mind) && _workers.Count >= MostWorkers)
                continue;
            if (mind.CanBuildOn(hill) && MathF.Abs(cat.Position.X - ball.Position.X) / cat.Pixel is var distance && distance < least)
                (closest, least) = ((mind, distance), distance);
        }
        if (closest != null)
            return closest;
        var others = _scene.Cats.Select(p => p.Mind).Where(p => (only == null || p == only) && !p.IsFrightened && (HasWorker(p) || _workers.Count < MostWorkers)).ToList();
        return (PickWorker(others.Where(p => p.IsGone)) ?? PickWorker(others.Where(p => p.CanGoAndBuild && p.Hill != Hill))) is { } far ? (far, FromOutside) : null;
    }

    /// <summary>The nearest edge from where a ball can be rolled to the snowman: -1 for the left one, 1 for the right one.</summary>
    private int? FindSideIn(int hill)
    {
        var nearest = Place < _scene.Width / 2f ? -1 : 1;
        for (var i = 0; i < 2; i++)
        {
            var side = i == 0 ? nearest : -nearest;
            if (CanRoll(hill, side < 0 ? 0 : _scene.Width, GetWaitingPlace(hill, side)))
                return side;
        }
        return null;
    }

    /// <summary>Where a ball waits that comes from this side.</summary>
    private float GetWaitingPlace(int hill, int side) => Place + side * CatMind.RollRoom * _scene.Lanes[hill].PixelSize;

    /// <summary>In cat pixels.</summary>
    private float GetWayIn(int hill, int side) => MathF.Abs((side < 0 ? 0 : _scene.Width) - GetWaitingPlace(hill, side)) / _scene.Lanes[hill].PixelSize;

    /// <summary>Whether a ball can be rolled between two places: not too steep, most of it in sight, and no other ball in the way.</summary>
    private bool CanRoll(int hill, float from, float to, Snowball? ball = null)
    {
        var lane = _scene.Lanes[hill];
        var pixel = lane.PixelSize;
        var side = from < to ? 1 : -1;
        var hidden = 0;
        for (var x = from; (to - x) * side > 0; x += side * 5 * pixel)
        {
            if (lane.Snow.GetCover(x) - lane.Snow.GetCover(x + side * 12 * pixel) > Steepest * 12 * pixel)
                return false;
            if (_scene.GetNearerCover(hill, x) < lane.Snow.GetCover(x) + 4 * pixel)
                hidden += 5;
        }
        var (left, right) = (MathF.Min(from, to) - 15 * pixel, MathF.Max(from, to) + 15 * pixel);
        foreach (var other in lane.Balls.All)
        {
            if (other != ball && other.Position.X > left && other.Position.X < right)
                return false;
        }
        return hidden <= MostHidden;
    }

    /// <summary>Whether no other cat stays between two places. At the snowman they get those to go away, but nobody bothers a cat somewhere else for it.</summary>
    private bool IsWayFree(int hill, float from, float to, CatMind cat)
    {
        foreach (var other in _scene.Cats)
        {
            if (other.Mind != cat && other.LaneIndex == hill && other is { IsAway: false, Speed: 0 } && (other.Position.X - from) * (other.Position.X - to) < 0)
                return false;
        }
        return true;
    }

    private void UpdateBrought()
    {
        if (Brought is not { } brought)
            return;
        if (brought.HasCat)
            brought.LastTouched = _now;
        if (brought.IsOutside)
        {
            // Rather with a cat, but it doesn't stay away for long. Then it rolls in as if somebody gave it a push there.
            if (_now > brought.LastTouched + LongestOutside)
                BringIn(out var side).Hit(-side * 40);
            return;
        }
        var isOut = brought.Ball.Position.X < 0 || brought.Ball.Position.X > _scene.Width;
        if (brought.HasCat || isOut && !brought.Ball.IsGone)
            return;
        if (brought.Ball.IsGone || Hill != brought.To || !IsOnItsWay(brought.Number) || brought.Tries >= MostTries || _now > brought.LastTouched + KeepPlace)
            LetGo(brought);
        else if (brought.Cat is not { } cat || !HasWorker(cat) || cat.Hill == brought.To || cat.IsDistracted && _now > brought.LastTouched + WaitForCat)
        {
            if (brought.Cat is { } before && before.Hill != brought.To)
                _workers.Remove(before);
            brought.Cat = FindCat(brought.From, brought.Ball)?.Cat is { } next && AddWorker(next) ? next : null;
        }
    }

    /// <summary>It stays where it is, like any other ball.</summary>
    private void LetGo(BroughtBall brought)
    {
        brought.Ball.MostFlakes = Snowball.Largest;
        if (IsOnItsWay(brought.Number))
            _balls[brought.Number] = null;
        Brought = null;
    }

    /// <summary>Keeps the ball that a cat has rolled out of the picture. Any other one is lost.</summary>
    /// <returns>Whether there was one on this hill.</returns>
    public bool TakeOut(Lane lane)
    {
        if (Brought is not { IsOutside: false, Ball.HasLeft: true } brought)
            return false;
        lane.Balls.Remove(brought.Ball);
        brought.IsOutside = true;
        brought.LastTouched = _now;
        return true;
    }

    /// <summary>The ball is on the hill of the snowman from now on, just outside the picture.</summary>
    /// <param name="side">The edge where it comes in: -1 for the left one, 1 for the right one.</param>
    public Snowball BringIn(out int side)
    {
        var brought = Brought!;
        var lane = _scene.Lanes[brought.To];
        side = GetSideIn(brought);
        var ball = brought.Ball.MoveTo(lane, side, _random);
        lane.Balls.Add(ball);
        if (Hill == brought.To && IsOnItsWay(brought.Number))
            _balls[brought.Number] = ball;
        else
            ball.MostFlakes = Snowball.Largest;
        Brought = null;
        return ball;
    }

    private int GetSideIn(BroughtBall brought) => FindSideIn(brought.To) ?? (Place < _scene.Width / 2f ? -1 : 1);

    /// <summary>
    /// The ball that is between two hills, as it is saved: it has arrived already, right at the edge. Also when it only just
    /// isn't out of the picture yet, but nothing can stop it any more.
    /// </summary>
    public (Snowball Ball, int Hill, SavedBall Saved)? GetInBetween()
    {
        if (Brought is not { } brought || !brought.IsOutside && brought.Ball.Position.X > 0 && brought.Ball.Position.X < _scene.Width)
            return null;
        // A hill that is full wouldn't take it.
        var hill = brought.To;
        for (var i = 0; i < SnowScene.LaneCount && _scene.Lanes[hill].Balls.LooseCount >= Snowballs.Most; i++)
            hill = i;
        return (brought.Ball, hill, brought.Ball.ToSaved(_scene.Lanes[hill], GetSideIn(brought)));
    }
}
