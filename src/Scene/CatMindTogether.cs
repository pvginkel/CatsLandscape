using System.Numerics;

namespace CatsLandscape.Scene;

// What the cats do with each other: they chase and surprise each other, and sleep against and on top of each other.
public sealed partial class CatMind
{
    private enum Stage
    {
        /// <summary>One runs after the other.</summary>
        Race,
        /// <summary>Face to face, each hitting out in turn.</summary>
        Bout,
        Tumble,
        /// <summary>Out of the picture, one after the other.</summary>
        RunOut,
        Over
    }

    /// <summary>A game of two cats. As soon as one of them does something else, it is over for both.</summary>
    private sealed class Game(CatMind chaser, Stage stage)
    {
        public CatMind Chaser = chaser;
        public Stage Stage = stage;
        /// <summary>How many more times the one in front picks a place to run to.</summary>
        public int Runs;
        /// <summary>From and until when they hit out. Before that they aren't ready yet.</summary>
        public float From = float.MaxValue;
        public float Until = float.MaxValue;
        /// <summary>The one that has had enough of it.</summary>
        public CatMind? Cross;
        /// <summary>Where they come back after they ran out of the picture.</summary>
        public int Hill;
        public int Side;
    }

    // Between the middles of two cats, in cat pixels: face to face, and rolling over each other.
    private const float HitDistance = 21;
    private const float HugDistance = 10;
    private const float HitSeconds = 0.55f;
    // A sleeping cat is longer in front of its middle than behind it. The one with its head towards the
    // other one lies closer when its head is on top, and otherwise so that the head can still be seen.
    private const float HeadOnTop = 15;
    private const float HeadBehind = 19;
    private const int LargestHeap = 3;
    // Of the cats that could lie against a sleeping one or on top of it, how many choose its back. Where the snow is too steep they
    // can only lie against it, so that in the end about two out of three lie on top. And how eager they are, on the same scale, to
    // be the third one on top of two others.
    private const float OnTopShare = 0.75f;
    private const float ThirdShare = 1.7f;
    // Any steeper and the one on top would slide off, or the third one.
    private const float SteepestBed = 0.33f;
    private const float SteepestPile = 0.25f;
    // From the middle of a sleeping cat to where another one hops on its back, and to where it gets down again.
    private const float HopFrom = 22;
    private const float HopTo = 28;
    // From where a cat leaps on the back of one that is awake, how far behind the middle of that one it lands, and how much the snow may slope there.
    private const float JumpFrom = 36;
    private const int JumpBehind = 3;
    private const float SteepestBack = 0.25f;

    private Game? _game;
    private float _togetherAgain;
    // The sleeping cat that it lies against or on top of, or is on its way to.
    private CatMind? _against;
    private bool _isOnTop;
    private bool _isGettingDown;
    private float _sleepUntil;

    /// <summary>The one it plays with, as long as both of them do.</summary>
    private CatMind? Friend => _game == null ? null : FindNeighbour(static (other, me) => other._game == me._game);
    private bool IsInHeap => _against != null || _cat.Below != null || _cat.Above != null || FindNeighbour(static (other, me) => other._against == me) != null;
    /// <summary>Whether snow that slides off it can end up behind it, because another cat lies right next to it.</summary>
    public bool IsHeaped => _cat.IsResting && IsInHeap;

    /// <summary>The first of the <see cref="Neighbours"/> that fits. For what is asked at every step, because it needs no memory.</summary>
    private CatMind? FindNeighbour(Func<CatMind, CatMind, bool> fits)
    {
        for (var i = 0; i < _scene.Cats.Count; i++)
        {
            var other = _scene.Cats[i].Mind;
            if (other != this && !other._cat.IsAway && other._cat.LaneIndex == _cat.LaneIndex && fits(other, this))
                return other;
        }
        return null;
    }

    private bool IsHeapedWith(CatMind other) => _against == other || other._against == this || IsPiledWith(other);
    /// <summary>Whether the two are on top of each other, also with another one in between.</summary>
    private bool IsPiledWith(CatMind other) => (Bed != null || other.Bed != null) && Lowest == other.Lowest;
    /// <summary>The cat that it lies on, or is going to lie on.</summary>
    private CatMind? Bed => _cat.Below?.Mind ?? (_isOnTop ? _against : null);
    private CatMind Lowest
    {
        get
        {
            var one = this;
            for (var i = 1; i < LargestHeap && one.Bed is { } bed; i++)
                one = bed;
            return one;
        }
    }
    private float GetGap(CatMind other) => MathF.Abs(other._cat.Position.X - _cat.Position.X) / _cat.Pixel;
    /// <summary>Which way another cat is: 1 to the right, -1 to the left.</summary>
    private int GetSide(CatMind other) => other._cat.Position.X == _cat.Position.X ? _cat.Facing : MathF.Sign(other._cat.Position.X - _cat.Position.X);

    #region Finding each other

    /// <summary>Something to do with another cat on this hill, if there is one that is in for it. The playful ones start most of it.</summary>
    private Func<IEnumerator<object?>>? ChooseTogether()
    {
        var (playful, lazy, _, grumpy, _) = _character;
        bool WantsToPlay() => Chance(0.7f * playful * playful / (lazy * grumpy));
        if (_now < _togetherAgain || _energy < 0.3f)
            return null;
        if (_scene.Group.IsTimeToJump && WantsToPlay() && FindUnaware() != null)
            return JumpOnCat;
        if (!WantsToPlay())
            return null;
        if (Chance(0.85f) && FindFriend(CanSurprise) != null)
            return Ambush;
        return FindFriend(CanChase) != null ? ChaseFriend : null;
    }

    private CatMind? FindFriend(Func<CatMind, bool> isGood) =>
        // A lazy one is the easiest to get.
        Neighbours.Where(p => _now > p._togetherAgain && CanJoin(p) && isGood(p)).MaxBy(p => p._character.Lazy * Between(0.3f, 1));

    /// <summary>Whether another cat is awake and has nothing better to do. The mouse goes first, and so does work on a pile.</summary>
    private bool CanJoin(CatMind other)
    {
        var (cat, (left, right)) = (other._cat, other._cat.GetWalkingRoom());
        return other._urgency == Urgency.None && !Plan.HasWorker(other) && other is { _game: null, _visit: null, _workplace: null, _isGoingOut: false, _isLeaving: false, IsAsleep: false, IsInHeap: false }
            && !cat.IsInAir && cat.Move != CatMove.Burrow && cat.MoveSeconds > 0.17f && cat.Position.X >= left && cat.Position.X <= right && CanBeSeen(cat.LaneIndex, cat.Position.X);
    }

    private bool CanChase(CatMind other) => GetGap(other) is > 35 and < 280;

    /// <summary>Whether another cat has its back to this one, or its nose in something else.</summary>
    private bool CanSurprise(CatMind other) => GetGap(other) is > 30 and < 230 && other.IsStaying
        && (other.GetSide(this) != other._cat.Facing || other._cat.Move is CatMove.Dig or CatMove.Wash or CatMove.WashBelly or CatMove.Itch);

    /// <summary>Whether it looks over its shoulder.</summary>
    private bool IsLookingBack => _cat is { Move: CatMove.Sit, Frame: 2 };

    /// <summary>Gets another cat to join in. That takes the place of playing alone.</summary>
    private void StartGame(CatMind friend, Func<IEnumerator<object?>> answer, Stage stage)
    {
        friend.Begin(answer, Urgency.None);
        _game = friend._game = new Game(this, stage);
        CountAsPlay(this);
        CountAsPlay(friend);
    }

    /// <summary>It has played enough for now.</summary>
    private void CountAsPlay(CatMind one)
    {
        one._togetherAgain = _now + Between(70, 160);
        one._playsLeft = 0;
        one._playFrom = MathF.Max(one._playFrom, _now + Between(50, 140) / one._character.Playful);
    }

    /// <summary>How likely it is that it doesn't want to play.</summary>
    private bool HasEnough() => Chance(0.55f * (_character.Grumpy - 0.95f));

    /// <summary>A hill where other cats are, but not too many of them.</summary>
    private int? FindCompany()
    {
        var hills = Others.GroupBy(p => p._cat.LaneIndex).Where(p => p.Count() < 3).Select(p => p.Key).ToList();
        return hills.Count == 0 ? null : hills[_random.Next(hills.Count)];
    }

    #endregion

    #region Playing with each other

    /// <summary>Dashes at another cat, to make it run.</summary>
    private IEnumerator<object?> ChaseFriend()
    {
        if (FindFriend(CanChase) is not { } friend)
            yield break;
        yield return StandUp();
        yield return TurnTo(friend._cat.Position.X);
        yield return Keep(CatMove.Crouch, 10, Between(0.5f, 1.1f));
        for (var until = _now + 4; _now < until && CanJoin(friend) && GetGap(friend) > 52 && GetSide(friend) == _cat.Facing && HasRoomAhead();)
        {
            _cat.Go(Dash);
            yield return null;
        }
        if (CanJoin(friend) && GetGap(friend) < 60)
        {
            StartGame(friend, friend.BeChased, Stage.Race);
            // The lazy and the grumpy ones don't keep it up for long.
            _game!.Runs = Math.Max(1, (int)MathF.Round(Between(3, 6.5f) / MathF.Max(1, MathF.Max(friend._character.Lazy, friend._character.Grumpy))));
            yield return PlayOn();
        }
        else if (_cat.Speed > 0)
        {
            yield return Brake();
        }
    }

    private IEnumerator<object?> BeChased()
    {
        if (HasEnough())
            (_game!.Cross, _game.Stage) = (this, Stage.Over);
        yield return StandUp(true);
        yield return PlayOn();
    }

    /// <summary>Creeps up to a cat that isn't looking, and pounces on it.</summary>
    private IEnumerator<object?> Ambush()
    {
        if (FindFriend(CanSurprise) is not { } prey)
            yield break;
        bool GoOn() => CanJoin(prey) && CanSurprise(prey);
        yield return StandUp();
        yield return CreepUp(prey, 46, GoOn);
        if (GoOn() && GetGap(prey) < 56)
        {
            yield return TurnTo(prey._cat.Position.X);
            yield return Keep(CatMove.Crouch, 10, Between(0.7f, 1.3f));
        }
        if (!GoOn() || GetGap(prey) > 58)
        {
            // It was only passing by.
            _togetherAgain = _now + Between(15, 40);
            yield return SitDown();
            yield return Keep(CatMove.Wash, 6, Between(2, 4));
            yield break;
        }
        StartGame(prey, prey.BeSurprised, Stage.Bout);
        yield return Leap(prey._cat.Position.X - GetSide(prey) * HugDistance * _cat.Pixel, Between(12, 17));
        yield return PlayOn();
    }

    /// <summary>Goes to a cat that isn't looking, and does the last part on its toes.</summary>
    /// <param name="near">How close to it, in cat pixels.</param>
    private IEnumerator<object?> CreepUp(CatMind prey, float near, Func<bool> goOn)
    {
        for (var until = _now + 20; _now < until && goOn() && GetGap(prey) > near;)
        {
            yield return TurnTo(prey._cat.Position.X);
            // The last part in short bits, and flat on the snow in between or when the other one looks back.
            var isClose = GetGap(prey) < 85;
            // Once it goes, it goes for more than a moment, or it would only twitch.
            for (var (least, next) = (_now + 0.3f, _now + Between(0.8f, 1.5f)); _now < next && (_cat.Speed > 0 && _now < least || GetGap(prey) > near - 1 && !(isClose && prey.IsLookingBack));)
            {
                _cat.Go(isClose ? 1.3f * Creep : Trot);
                yield return null;
            }
            _cat.Stop();
            if (!isClose)
                continue;
            _cat.Pose(CatMove.Crouch, 0);
            yield return Wait(Between(0.25f, 0.5f));
            while (prey.IsLookingBack && goOn())
                yield return null;
        }
        _cat.Stop();
    }

    private IEnumerator<object?> BeSurprised()
    {
        // It only notices when the other one is right on top of it.
        for (var until = _now + 1; _now < until && Friend is { } other && (other._cat.IsInAir ? GetGap(other) > 17 : other._cat.Move != CatMove.Run);)
            yield return null;
        yield return StandUp(true);
        if (_game is { } game && Friend is { } friend)
        {
            // Straight up and away, and then round to see what that was.
            _cat.Kick(0, new Vector2(0, -70), 5);
            yield return Leap(friend._cat.Position.X - GetSide(friend) * HitDistance * _cat.Pixel, Between(13, 18));
            _cat.Pose(CatMove.Alert, 2);
            yield return Wait(0.15f);
            if (HasEnough())
                (game.Cross, game.Stage) = (this, Stage.Over);
            else if (Chance(0.4f * _character.Playful / _character.Lazy))
                (game.Chaser, game.Runs, game.Stage) = (this, _random.Next(2, 4), Stage.Race);
            else
                (game.From, game.Until) = (_now + 0.2f, _now + 0.2f + HitSeconds * _random.Next(4, 8));
        }
        yield return PlayOn();
    }

    /// <summary>Both of them do this until the game is over.</summary>
    private IEnumerator<object?> PlayOn()
    {
        while (_game is { Stage: not Stage.Over } game && Friend is { } friend)
        {
            if (game.Stage == Stage.RunOut)
            {
                yield return GoRound(game.Hill, game.Side, Dash, Between(5, 25), () => true);
                _game = null;
                yield return ComeIn();
                yield break;
            }
            yield return game.Stage switch
            {
                Stage.Race => game.Chaser == this ? RunAfter(friend, game) : RunAway(friend, game),
                Stage.Bout => HitOut(friend, game),
                _ => Tumble(friend, game)
            };
        }
        yield return Part();
    }

    private IEnumerator<object?> RunAfter(CatMind friend, Game game)
    {
        while (Friend == friend && game.Stage == Stage.Race && game.Chaser == this)
        {
            var gap = GetGap(friend);
            if (gap > 4 && GetSide(friend) != _cat.Facing)
            {
                yield return TurnFast(friend._cat.Position.X);
            }
            else if (HasRoomAhead() && (gap > 26 || friend._cat.Speed > 60 && friend._cat.Facing == _cat.Facing))
            {
                // It doesn't quite catch up.
                _cat.Go(gap > 26 ? Dash : 0.72f * Dash);
                yield return null;
            }
            else
            {
                if (_cat.Speed > 0)
                    yield return Brake();
                yield return Keep(CatMove.Idle, 12, 0.17f);
            }
        }
    }

    /// <summary>Runs to one place, and then sees what comes next.</summary>
    private IEnumerator<object?> RunAway(CatMind friend, Game game)
    {
        // At first only away from the other one, and later also right past it.
        if (GetGap(friend) < 70 && GetSide(friend) == _cat.Facing && Chance(0.7f))
            yield return TurnFast(_cat.Position.X - 20 * _cat.Facing * _cat.Pixel);
        if (--game.Runs <= 0 && MayRunOut(friend))
        {
            game.Hill = Chance(0.5f) ? _cat.LaneIndex : _random.Next(SnowScene.LaneCount);
            game.Side = Chance(0.5f) ? 1 : -1;
            game.Stage = Stage.RunOut;
            yield break;
        }
        bool IsOver() => Friend != friend || game.Stage != Stage.Race || game.Chaser == this;
        // It goes straight on, or turns round and dashes past the other one.
        var place = PickPlace(80, 260, 0.75f);
        yield return TurnFast(place);
        // In a corner there may be nowhere to go.
        yield return MathF.Abs(place - _cat.Position.X) > 15 * _cat.Pixel ? KeepGoing(place, Dash, IsOver) : Keep(CatMove.Idle, 12, 0.2f);
        if (IsOver())
            yield break;
        if (game.Runs > 0)
        {
            // Now the other way round.
            if (Chance(0.3f))
                game.Chaser = this;
            yield break;
        }
        if (_cat.Speed > 0)
            yield return Brake();
        var grumpiest = friend._character.Grumpy > _character.Grumpy ? friend : this;
        if (grumpiest.HasEnough())
            (game.Cross, game.Stage) = (grumpiest, Stage.Over);
        else
            game.Stage = Chance(0.45f) ? Stage.Tumble : Stage.Over;
    }

    /// <summary>Whether both are close enough to the same edge of the picture, and somebody else stays.</summary>
    private bool MayRunOut(CatMind friend)
    {
        float GetWay(CatMind cat) => MathF.Min(cat._cat.Position.X, _scene.Width - cat._cat.Position.X) / _cat.Pixel;
        return GetWay(this) < 170 && GetWay(friend) < 200 && (_cat.Position.X < _scene.Width / 2f) == (friend._cat.Position.X < _scene.Width / 2f)
            && Others.Any(p => p != friend && !p._isGoingOut) && Chance(0.4f);
    }

    /// <summary>It can't turn at full speed.</summary>
    private IEnumerator<object?> TurnFast(float x)
    {
        if (_cat.Speed > 0 && (x - _cat.Position.X) * _cat.Facing < -3 * _cat.Pixel)
            yield return Brake();
        yield return TurnTo(x);
    }

    /// <summary>One hits out and the other one ducks, and then the other way round.</summary>
    private IEnumerator<object?> HitOut(CatMind friend, Game game)
    {
        yield return TurnFast(friend._cat.Position.X);
        if (_now < game.From && _cat.Move != CatMove.Alert)
            _cat.Pose(CatMove.Alert, 1);
        for (var last = -1; _now < game.Until && Friend == friend && game.Stage == Stage.Bout;)
        {
            var round = _now < game.From ? -1 : (int)((_now - game.From) / HitSeconds);
            if (round != last && round % 2 == 0 == (game.Chaser != this))
            {
                // Upright, or sitting with one paw out.
                _cat.Do(round % 4 < 2 ? CatMove.Bat : CatMove.Tap, 9);
                friend._cat.ShakeOff(0.4f, 40);
                _cat.Kick(8 * _cat.Facing, new Vector2(_cat.Facing * 20, -45), 2);
            }
            else if (round != last)
            {
                _cat.Pose(CatMove.Crouch, 0);
            }
            last = round;
            yield return null;
        }
        if (game.Chaser == this && game.Stage == Stage.Bout && _now >= game.Until)
        {
            (game.Stage, game.Runs) = _random.Next(10) switch { < 5 => (Stage.Tumble, 0), < 8 => (Stage.Race, 2), _ => (Stage.Over, 0) };
            if (_character.Grumpy > 1.3f || friend._character.Grumpy > 1.3f)
                game.Stage = Stage.Over;
        }
        _cat.Do(CatMove.Idle, 10);
        yield return null;
    }

    /// <summary>The two of them roll over each other through the snow.</summary>
    private IEnumerator<object?> Tumble(CatMind friend, Game game)
    {
        if (game.Chaser == this)
        {
            yield return TurnFast(friend._cat.Position.X);
            for (var until = _now + 2; _now < until && GetGap(friend) > FarthestLeap && GetSide(friend) == _cat.Facing && Friend == friend;)
            {
                _cat.Go(Dash);
                yield return null;
            }
            if (GetGap(friend) > HugDistance + 5)
                yield return Leap(_cat.Position.X + GetSide(friend) * MathF.Min(GetGap(friend) - HugDistance, FarthestLeap) * _cat.Pixel, Between(8, 12), true);
        }
        else
        {
            if (_cat.Speed > 0)
                yield return Brake();
            _cat.Do(CatMove.Idle, 12);
            for (var until = _now + 2.5f; _now < until && Friend == friend && (friend._cat.IsInAir || GetGap(friend) > HugDistance + 6);)
                yield return null;
        }
        if (Friend != friend)
            yield break;
        _cat.Kick(5, new Vector2(40, -60), 4);
        _cat.Kick(-5, new Vector2(-40, -60), 4);
        foreach (var frame in new[] { 3, 6 })
        {
            _cat.Pose(CatMove.LieDown, frame);
            yield return Wait(0.05f);
        }
        yield return Roll(12 * GetSide(friend) * _cat.Facing);
        game.Stage = Stage.Over;
    }

    /// <summary>The game is over. The one that is cross walks off, and otherwise both sit down to get their breath back.</summary>
    private IEnumerator<object?> Part()
    {
        if (_cat.Speed > 0)
            yield return Brake();
        yield return StandUp(true);
        if (_game?.Cross == this && Friend is { } friend)
        {
            yield return TurnTo(friend._cat.Position.X);
            _cat.Pose(CatMove.Alert, 2);
            yield return Wait(Between(0.8f, 1.4f));
            if (GetGap(friend) < 30 && Chance(0.5f))
                yield return Keep(CatMove.Bat, 9, 0.45f);
            var place = FindRoom(_cat.Position.X - GetSide(friend) * Between(60, 120) * _cat.Pixel);
            _game = null;
            yield return GoTo(place, Stroll);
            yield return SitDown();
            yield break;
        }
        _cat.Do(CatMove.Idle, 12);
        while (_game is { } game && game.Cross != null && game.Cross == Friend)
            yield return null;
        _game = null;
        yield return MakeRoom();
        if (_cat.SnowOnBack > 1)
            yield return ShakeSnow();
        yield return Keep(CatMove.Idle, 12, Between(0.5f, 1.5f));
        yield return SitDown();
        if (Chance(0.6f))
            yield return Keep(CatMove.Wash, 6, Between(2, 5));
        for (var i = _random.Next(1, 4); i > 0; i--)
            yield return GlanceAround();
    }

    #endregion

    #region Jumping on each other

    /// <summary>The nearest cat to jump on. Nobody asks whether that one feels like playing.</summary>
    private CatMind? FindUnaware() => Neighbours.Where(p => CanJoin(p) && CanJumpOn(p)).MinBy(GetGap);

    /// <summary>Whether another cat on this hill has its back to this one, with nothing between them, and one can land on it.</summary>
    private bool CanJumpOn(CatMind other)
    {
        var place = other._cat.Position.X;
        return GetGap(other) is > 24 and < 230 && other.IsStaying && other.GetSide(this) != other._cat.Facing
            // Of the snow, because a cat that sits doesn't show how steep it is.
            && MathF.Abs(other._cat.GetGround(place).Slope) < SteepestBack
            && !Neighbours.Any(p => p != other && IsBefore(p.Spot, place)) && !_cat.Lane.Balls.All.Any(p => IsBefore(p.Position.X, place));
    }

    /// <summary>Whether it stands or lies so that another cat can stand on its back. On one that sits it would stand on its head.</summary>
    private bool HasLevelBack => _cat.Move is CatMove.Idle or CatMove.Loaf;

    /// <summary>Creeps up to a cat from behind and jumps on its back. That one runs out of the picture, and is gone for some minutes.</summary>
    private IEnumerator<object?> JumpOnCat()
    {
        if (FindUnaware() is not { } prey)
            yield break;
        // One that only begins to wash is still there.
        bool GoOn() => _scene.Group.IsTimeToJump && !Plan.HasWorker(this) && CanJumpOn(prey) && (CanJoin(prey) || prey._cat.MoveSeconds <= 0.17f);
        bool IsReady() => GoOn() && CanJoin(prey) && prey.HasLevelBack && GetGap(prey) < JumpFrom + 10;
        yield return StandUp();
        yield return CreepUp(prey, JumpFrom, GoOn);
        if (GoOn() && GetGap(prey) < JumpFrom + 10)
        {
            // The same as for the mouse.
            yield return TurnTo(prey._cat.Position.X);
            _cat.Do(CatMove.Crouch, 10);
            for (var (least, until) = (_now + Between(0.5f, 1.4f), _now + 5); _now < until && GoOn() && (_now < least || !IsReady());)
            {
                // One that sits gets up just then.
                if (prey.IsSitting && CanJoin(prey))
                    prey.Begin(prey.GetUpAndStand, Urgency.None);
                yield return null;
            }
        }
        if (!IsReady())
        {
            // It was only passing by.
            _togetherAgain = _now + Between(15, 40);
            yield return SitDown();
            yield return Keep(CatMove.Wash, 6, Between(2, 4));
            yield break;
        }

        _scene.Group.StartJump();
        CountAsPlay(this);
        prey.Begin(prey.BeJumpedOn, Urgency.Alarmed);
        var across = -JumpBehind * prey._cat.Facing;
        _cat.Kick(0, new Vector2(-_cat.Facing * 20, -40), 2);
        _cat.Jump(_cat.Lane.Flying.AimAt(_cat.Position, prey._cat.GetSeat(across), Between(6, 9) * _cat.Pixel), prey._cat, across);
        yield return Land();
        // Until the other one throws it off.
        for (var until = _now + 2; _now < until && _cat.Below != null;)
            yield return null;
        if (_cat.Below != null)
            yield return GetDown();
        else if (_cat.IsInAir)
            yield return Land();
        yield return TurnTo(prey._cat.Position.X);
        yield return Keep(CatMove.Idle, 10, Between(0.8f, 1.6f));
        // As if nothing happened.
        yield return SitDown();
        yield return Wait(Between(0.6f, 1.5f));
        yield return Keep(CatMove.Wash, 6, Between(2, 5));
    }

    private IEnumerator<object?> GetUpAndStand()
    {
        yield return StandUp();
        yield return Keep(CatMove.Idle, 8, Between(2, 4));
    }

    private IEnumerator<object?> BeJumpedOn()
    {
        // It has no idea, and keeps just as still as it was, or the other one would land in the air above it or in its back.
        _cat.Pose(_cat.Move, _cat.Frame);
        for (var until = _now + 1; _now < until && _cat.Above == null;)
            yield return null;
        // Long enough to see the one on top of the other. Also cats need a moment for something like this.
        if (_cat.Above != null)
            yield return Wait(Between(0.4f, 0.6f));

        IsFrightened = _isLeaving = true;
        _cat.Above?.Mind.HopOff();
        yield return StandUp(true);
        _cat.Pose(CatMove.Alert, 2);
        yield return Wait(0.1f);
        _cat.Kick(-5 * _cat.Facing, new Vector2(-_cat.Facing * 45, -60), 4);
        // Straight on, away from the other one, also when that is the long way.
        _cat.Go(Dash);
        yield return WalkOut(Dash, () => true, _cat.Facing);
        if (!_cat.IsAway)
            yield break;
        _scene.Group.KeepAway(_cat);
        yield return StayAway();
    }

    /// <summary>The cat under it jumps up, and throws it off. By the time it comes down in the snow, that one is gone from there.</summary>
    private void HopOff() => _cat.Jump(new Vector2(0, -70) * _cat.Pixel);

    #endregion

    #region Sleeping together

    private bool IsTired => _energy < 0.6f + 0.15f * _character.Lazy;

    /// <summary>A place right next to a sleeping cat on this hill. Never against more than two others.</summary>
    private (CatMind Other, float X)? FindBed()
    {
        foreach (var other in Neighbours.Where(p => p.IsAsleep && GetGap(p) < 350).OrderBy(GetGap))
        {
            // Not against a pile: whoever gets down needs the room beside it.
            if (CountHeap(other) >= LargestHeap || other.Bed != null || FindOnTop(other) != null)
                continue;
            var nearest = GetSide(other) * -1;
            foreach (var side in (ReadOnlySpan<int>)[nearest, -nearest])
            {
                // They look the same way, so the head of one of them is next to the tail of the other one.
                var isBehind = side != other._cat.Facing;
                var x = other._cat.Position.X + side * (isBehind == IsInFrontOf(other) ? HeadOnTop : HeadBehind) * _cat.Pixel;
                var (left, right) = _cat.GetWalkingRoom();
                // Not on the other side of a sharp top, where they would point away from each other.
                if (x > left && x < right && MathF.Abs(_cat.GetGround(x).Slope - other._cat.Slope) < 0.5f && CanBeSeen(_cat.LaneIndex, x) && !Neighbours.Any(p => p != other && MathF.Abs(p.Spot - x) < TooClose * _cat.Pixel))
                    return (other, x);
            }
        }
        return null;
    }

    private int CountHeap(CatMind one)
    {
        var heap = new HashSet<CatMind> { one };
        while (Neighbours.FirstOrDefault(p => !heap.Contains(p) && heap.Any(p.IsHeapedWith)) is { } next)
            heap.Add(next);
        return heap.Count;
    }

    /// <summary>Whether it is drawn over another cat.</summary>
    private bool IsInFrontOf(CatMind other) => _scene.Cats.TakeWhile(p => p != _cat).Contains(other._cat);

    /// <summary>Lies down against a cat that is asleep already.</summary>
    private IEnumerator<object?> SleepAgainst()
    {
        if (FindBed() is not { } bed)
            yield break;
        yield return StandUp();
        _against = bed.Other;
        yield return GoTo(bed.X, Stroll, () => !bed.Other.IsAsleep);
        if (!bed.Other.IsAsleep)
            yield break;
        yield return StepTo(bed.X, bed.Other._cat.Facing);
        if (!bed.Other.IsAsleep)
            yield break;
        yield return LieDown();
        yield return Keep(CatMove.Loaf, 0.9f, Between(2, 6));
        // Nice and warm like this.
        bed.Other._sleepUntil = MathF.Max(bed.Other._sleepUntil, _now + Between(30, 90));
        yield return Sleep(Between(50, 140) * Math.Clamp(_character.Lazy, 0.6f, 1.4f));
        yield return GetUp();
    }

    private IEnumerator<object?> Sleep(float seconds)
    {
        _cat.Do(CatMove.Sleep, 0.7f);
        for (_sleepUntil = _now + seconds; _now < _sleepUntil;)
        {
            // The other one may be gone by now, and is then a cat like all others.
            if (_against is { } other && (other._cat.LaneIndex != _cat.LaneIndex || GetGap(other) > TooClose))
                _against = null;
            yield return null;
        }
    }

    /// <summary>Gets up after a nap. Out of a heap it steps aside first, and the others sleep on.</summary>
    private IEnumerator<object?> GetUp()
    {
        yield return Keep(CatMove.Loaf, 0.9f, Between(1, 3));
        // The one on top of it is awake now as well, and gets down first.
        for (var until = _now + 4; _now < until && _cat.Above != null;)
            yield return null;
        yield return _cat.Below != null ? GetDown() : StandUp();
        _against = null;
        yield return MakeRoom();
        yield return StretchOut();
    }

    #endregion

    #region Sleeping on top of each other

    /// <summary>The cat on top of another one, or on its way there.</summary>
    private CatMind? FindOnTop(CatMind bed)
    {
        foreach (var other in Neighbours)
        {
            if (other.Bed == bed)
                return other;
        }
        return null;
    }

    /// <summary>A sleeping cat on this hill with room on its back. It doesn't lie on a steep place, and nobody lies against it.</summary>
    private CatMind? FindBack()
    {
        foreach (var other in Neighbours.Where(p => p.IsAsleep && GetGap(p) < 350).OrderBy(GetGap))
        {
            if (CanLieOn(other) && MathF.Abs(other._cat.Slope) < (other.Bed == null ? SteepestBed : SteepestPile) && FindPlaceBeside(other.Lowest, HopFrom, -GetSide(other)) != null)
                return other;
        }
        return null;
    }

    private bool CanLieOn(CatMind other) => other.IsAsleep && other._cat.LaneIndex == _cat.LaneIndex && other._cat.Above == null
        // There may be one more below that one.
        && other.Bed?.Bed == null && (other.Bed != null || other._against == null) && !Neighbours.Any(p => p._against == other);

    /// <summary>A place on the snow right next to a pile, about as high as the snow under it, without another cat or a snowball.</summary>
    /// <param name="side">Where to look first: 1 for the right, -1 for the left.</param>
    private float? FindPlaceBeside(CatMind lowest, float distance, int side)
    {
        var (left, right) = _cat.GetWalkingRoom();
        foreach (var way in (ReadOnlySpan<int>)[side, -side])
        {
            var x = lowest._cat.Position.X + way * distance * _cat.Pixel;
            if (x > left && x < right && CanBeSeen(_cat.LaneIndex, x) && MathF.Abs(_cat.GetGround(x).Y - lowest._cat.Position.Y) < 10 * _cat.Pixel
                && !Neighbours.Any(p => p != lowest && (p._cat.Below == null || p._goal != null) && MathF.Abs(p.Spot - x) < TooClose * _cat.Pixel)
                && !_cat.Lane.Balls.All.Any(p => MathF.Abs(p.Position.X - x) < p.Radius + 8 * _cat.Pixel))
                return x;
        }
        return null;
    }

    /// <summary>With no good place on either side, it gets down where the snow is the lowest.</summary>
    private float FindWayDown(CatMind lowest)
    {
        var (left, right) = _cat.GetWalkingRoom();
        var (before, after) = (lowest._cat.Position.X - HopTo * _cat.Pixel, lowest._cat.Position.X + HopTo * _cat.Pixel);
        return after < right && (before < left || _cat.GetGround(after).Y > _cat.GetGround(before).Y) ? after : before;
    }

    /// <summary>Hops on the back of a sleeping cat and lies down there. That one just sleeps on.</summary>
    private IEnumerator<object?> SleepOnTop()
    {
        if (FindBack() is not { } bed || FindPlaceBeside(bed.Lowest, HopFrom, -GetSide(bed)) is not { } place)
            yield break;
        yield return StandUp();
        (_against, _isOnTop) = (bed, true);
        bool IsGood() => bed.IsAsleep && bed._cat.Above == null;
        yield return GoTo(place, Stroll, () => !IsGood());
        if (!IsGood())
            yield break;
        yield return StepTo(place, GetSide(bed));
        yield return Sniff();
        yield return Keep(CatMove.Crouch, 10, Between(0.3f, 0.7f));
        if (!IsGood())
            yield break;

        // Mostly the other way round, with its head above the tail of the other one, so that both heads can be seen.
        var isOpposite = Chance(0.7f);
        var facing = isOpposite ? -bed._cat.Facing : bed._cat.Facing;
        var across = bed._cat.Facing * (isOpposite ? _random.Next(2, 5) : -4);
        _cat.Kick(0, new Vector2(-_cat.Facing * 20, -40), 1);
        _cat.Jump(_cat.Lane.Flying.AimAt(_cat.Position, bed._cat.GetSeat(across), Between(4, 6) * _cat.Pixel), bed._cat, across);
        yield return Land();
        // That one is gone, and it is in the snow now.
        if (_cat.Below == null)
            yield break;
        yield return Keep(CatMove.Idle, 8, Between(0.3f, 1));
        yield return TurnTo(_cat.Position.X + 10 * facing * _cat.Pixel);
        yield return LieDown();
        yield return Keep(CatMove.Loaf, 0.9f, Between(2, 6));

        // Shorter than alone, because the one below sleeps longer for it: mostly the upper one is the first to wake up.
        // Together they sleep about as much as two cats that nap by themselves.
        var seconds = Between(35, 90) * Math.Clamp(_character.Lazy, 0.6f, 1.4f);
        var longer = Chance(0.85f) ? seconds + Between(3, 12) : Between(20, 60);
        for (var one = bed; one != null; one = one.Bed)
            one._sleepUntil = MathF.Max(one._sleepUntil, _now + longer);
        yield return Sleep(seconds);
        yield return GetUp();
    }

    /// <summary>The cat under it is awake. Then so is this one, and it gets down. Not if it knew that when it jumped on it.</summary>
    private void FeelBed()
    {
        if (_isOnTop && !_isGettingDown && _cat.Below is { Mind.IsAsleep: false })
            Begin(LoseBed, Urgency.Curious);
    }

    /// <summary>The cat under it woke up and was gone at once, before this one could feel it.</summary>
    public void FeelFall()
    {
        if (!_isGettingDown)
            Begin(LoseBed, Urgency.Curious);
    }

    /// <summary>By now it got down from the other one, or it still falls.</summary>
    private IEnumerator<object?> LoseBed()
    {
        if (_cat.IsInAir)
            yield return Land();
        yield return MakeRoom();
        if (_cat.SnowOnBack > 1)
            yield return ShakeSnow();
        yield return Keep(CatMove.Idle, 8, Between(0.5f, 1.5f));
    }

    /// <summary>From the back of another cat to the snow beside it. At its ease, unless that one is getting up already.</summary>
    private IEnumerator<object?> GetDown()
    {
        _isGettingDown = true;
        bool IsRushed() => _urgency > Urgency.Curious || _cat.Below is not { Mind.IsLying: true };
        // The one on top of it goes first.
        for (var until = _now + 3; _now < until && _cat.Above != null && !IsRushed();)
            yield return null;
        if (!IsRushed())
        {
            yield return StandUp();
        }
        else if (IsLying || _cat.Move == CatMove.LieDown)
        {
            _cat.Pose(CatMove.LieDown, 3);
            yield return Wait(0.05f);
        }
        if (_cat.Below?.Mind is not { } bed)
        {
            // Too late, that one walked off from under it.
            yield return Land();
        }
        else
        {
            var side = _cat.Position.X < bed.Lowest._cat.Position.X ? -1 : 1;
            var place = FindPlaceBeside(bed.Lowest, HopTo, side) ?? FindPlaceBeside(bed.Lowest, HopTo + 12, side) ?? FindWayDown(bed.Lowest);
            _goal = place;
            if (!IsRushed())
                yield return TurnTo(place);
            yield return _cat.Below != null ? Leap(place, Between(2, 4)) : Land();
            _goal = null;
        }
        _against = null;
        _isOnTop = _isGettingDown = false;
    }

    #endregion
}
