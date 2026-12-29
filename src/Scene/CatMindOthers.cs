using System.Numerics;

namespace CatsLandscape.Scene;

// How a cat gets along with the other cats: who sits where, who goes to the mouse, and who is in the picture.
public sealed partial class CatMind
{
    // Distances between the middles of two cats, in cat pixels. A cat that lies down is at most 26 long.
    private const float TooClose = 27;
    private const float UsualRoom = 34;
    private const float DigRoom = 56;
    private const float HeapRoom = 78;
    // From the mouse to a cat that waits for its turn.
    private const float SeatDistance = 28;

    // Within this distance no other cat sits down.
    private float _room = UsualRoom;
    // Where it is going to stop.
    private float? _goal;
    // The pile that it is working on, and at which side of it.
    private float? _workplace;
    private int _workSide;
    // The top of a pile next to the mouse from where it leaps at it. Null if it goes right under the mouse.
    private float? _beside;
    private float _crowdedFor;
    private bool _isGoingOut;
    private bool _isLeaving;

    // The mouse that hangs still, where it is going or already is.
    private Vector2? _visit;
    private float _visitSince;
    private int? _visitHill;
    private bool _hasTurn;
    private bool _isWaiting;

    /// <summary>Out of the picture for some minutes, and not only for a short walk.</summary>
    public bool IsGone { get; private set; }
    /// <summary>In the picture, or back in a moment.</summary>
    public bool IsHere => !IsGone && !_isLeaving;
    /// <summary>On its way out or gone, because another cat jumped on its back.</summary>
    public bool IsFrightened { get; private set; }

    /// <summary>Whether it is busy with a pile or at the mouse.</summary>
    public bool IsBuilding => _workplace != null || _hasTurn;

    private IEnumerable<CatMind> Others => _scene.Cats.Where(p => p != _cat && !p.IsAway).Select(p => p.Mind);
    /// <summary>The other cats on the same hill.</summary>
    private IEnumerable<CatMind> Neighbours => Others.Where(p => p._cat.LaneIndex == _cat.LaneIndex);
    private float Spot => _goal ?? _cat.Position.X;
    private bool IsStaying => _cat.Speed == 0 && !_cat.IsInAir;
    /// <summary>A grumpy cat keeps the others at a distance.</summary>
    private float OwnRoom => UsualRoom + 14 * MathF.Max(0, _character.Grumpy - 1);

    /// <summary>Forgets what it had agreed with the others, because it is going to do something else.</summary>
    private void ForgetPlans()
    {
        _room = OwnRoom;
        _goal = _workplace = _beside = null;
        _workSide = 0;
        _isGoingOut = _isLeaving = _hasTurn = _isWaiting = IsFrightened = false;
        _visit = null;
        _visitHill = null;
        _game = null;
        _against = null;
        _isOnTop = _isGettingDown = false;
        _ball = null;
        _job = Job.None;
        _isInPlace = false;
        // Without a cat that holds it, it falls.
        _hat = null;
    }

    #region Coming and going

    /// <summary>Walks out of the picture and stays away for some minutes.</summary>
    private IEnumerator<object?> Leave()
    {
        _isLeaving = true;
        yield return WalkOut(Stroll, () => true);
        if (_cat.IsAway)
            yield return StayAway();
    }

    private IEnumerator<object?> StayAway()
    {
        IsGone = true;
        while (!_scene.Group.MayComeIn(_cat))
            yield return null;
        IsGone = _isLeaving = IsFrightened = false;
        // Nobody knows what it did there.
        _energy = Between(0.5f, 0.95f);
        _playFrom = MathF.Max(_playFrom, _now + Between(20, 90));
        if (Plan.HasWorker(this) && Plan.IsBringing(this))
        {
            yield return BringBall();
            yield break;
        }
        _cat.ComeBack(PickHill(), Chance(0.5f) ? 1 : -1);
        yield return ComeIn();
    }

    /// <summary>A hill to come back on, most likely one with few cats, but sometimes one to meet another cat.</summary>
    private int PickHill()
    {
        if (Plan.HasWorker(this) && Plan.Hill is { } needed)
            return needed;
        if (Chance(0.35f) && FindCompany() is { } hill)
            return hill;
        Span<float> weights = stackalloc float[SnowScene.LaneCount];
        weights.Fill(1);
        foreach (var other in Others)
            weights[other._cat.LaneIndex] *= 0.3f;
        var toGo = _random.NextSingle() * (weights[0] + weights[1] + weights[2] + weights[3]);
        for (var i = 0; i < weights.Length - 1; i++)
        {
            toGo -= weights[i];
            if (toGo < 0)
                return i;
        }
        return weights.Length - 1;
    }

    #endregion

    #region Room for everybody

    /// <summary>Whether there is no other cat close to a place on this hill, or on its way there, nobody is building something, and no snowball lies there.</summary>
    private bool IsFree(float x, float room = 0)
    {
        if (IsInTheirWay(x))
            return false;
        var friend = Friend;
        foreach (var other in Neighbours)
        {
            if (other == friend || other == _against)
                continue;
            // Two that build something together don't need that much room.
            if (MathF.Abs(x - other.Spot) < (IsPartner(other) ? TooClose : MathF.Max(MathF.Max(room, _room), other._room)) * _cat.Pixel)
                return false;
            if (other._workplace is { } pile && pile != _workplace && MathF.Abs(x - pile) < (HeapRoom + 2 * GetPileHeight(pile)) * _cat.Pixel)
                return false;
        }
        return !_cat.Lane.Balls.All.Any(p => !IsMine(p) && MathF.Abs(x - p.Position.X) < p.Radius + MathF.Max(BallRoom, room / 2) * _cat.Pixel);
    }

    /// <summary>Whether no other cat stays and no snowball lies between two places, or right next to one of them.</summary>
    private bool IsWayFree(float from, float to)
    {
        var (left, right) = (MathF.Min(from, to) - 10 * _cat.Pixel, MathF.Max(from, to) + 10 * _cat.Pixel);
        return !Neighbours.Any(p => p.IsStaying && p._cat.Position.X > left && p._cat.Position.X < right || p.Spot > left && p.Spot < right)
            && !_cat.Lane.Balls.All.Any(p => !IsMine(p) && p.Position.X > left && p.Position.X < right);
    }

    /// <summary>The free place that is closest to another place, but not closer than this. Where it is now if there is none.</summary>
    private float FindRoom(float x, float room = 0, float least = 0)
    {
        var (left, right) = _cat.GetWalkingRoom();
        var side = _cat.Position.X < x ? -1 : 1;
        float? narrow = null;
        for (var distance = least * _cat.Pixel; distance < _scene.Width; distance += 3 * _cat.Pixel)
        {
            foreach (var place in (ReadOnlySpan<float>)[x + side * distance, x - side * distance])
            {
                if (place < left || place > right || !CanBeSeen(_cat.LaneIndex, place))
                    continue;
                if (IsFree(place, room))
                    return place;
                // With a lot of cats on a hill they have to put up with less.
                if (narrow == null && !Neighbours.Any(p => MathF.Abs(place - p.Spot) < TooClose * _cat.Pixel))
                    narrow = place;
            }
        }
        return narrow ?? _cat.Position.X;
    }

    /// <summary>Goes to the nearest free place if another cat is too close here.</summary>
    private IEnumerator<object?> MakeRoom(float room = 0)
    {
        if (IsFree(_cat.Position.X, room))
            yield break;
        yield return StandUp();
        yield return GoTo(FindRoom(_cat.Position.X, room), Stroll);
    }

    /// <summary>Another cat was here first.</summary>
    private IEnumerator<object?> GiveWay()
    {
        yield return StandUp(true);
        yield return MakeRoom();
        yield return Keep(CatMove.Idle, 8, Between(0.5f, 1.5f));
    }

    /// <summary>Waits until a cat that goes the same way is far enough ahead.</summary>
    private IEnumerator<object?> LetPass()
    {
        yield return Keep(CatMove.Idle, 8, 0.4f);
        for (var until = _now + 2; _now < until && Neighbours.Any(p => !p.IsStaying && MathF.Abs(p._cat.Position.X - _cat.Position.X) < UsualRoom * _cat.Pixel);)
            yield return null;
        yield return MakeRoom();
    }

    /// <summary>Another cat wants to get at the mouse, and this one is lying there.</summary>
    private IEnumerator<object?> MoveOver()
    {
        yield return StandUp();
        yield return GoTo(FindRoom(GetMouse().X, 0, HeapRoom), Stroll);
    }

    /// <summary>Cats walk past each other, but they don't stay in the same place.</summary>
    private void FeelCrowded(float dt)
    {
        _crowdedFor = !_cat.IsInAir && !_cat.IsAway && _cat.Move != CatMove.Burrow && HasToYield() ? _crowdedFor + dt : 0;
        if (_crowdedFor <= (_urgency < Urgency.Playful ? 0.6f : 0.9f) || _cat.MoveSeconds <= 0.17f)
            return;
        // Not again at every step, or a cat that lies there would never get up.
        _crowdedFor = 0;
        Begin(IsStaying ? GiveWay : LetPass, Urgency.Curious);
    }

    private bool HasToYield()
    {
        // Somebody rolled a ball to where it sits or lies. While it lifts one, another one can lie right behind that, and
        // it would never get anywhere if it went away for it every time.
        if (IsStaying && _urgency == Urgency.None && _job != Job.Lift && _cat.Lane.Balls.All.Any(p => !IsMine(p) && MathF.Abs(p.Position.X - _cat.Position.X) < p.Radius + 5 * _cat.Pixel))
            return true;
        var friend = Friend;
        // Between equals it is always the same one.
        var isLater = true;
        for (var i = 0; i < _scene.Cats.Count; i++)
        {
            var other = _scene.Cats[i];
            if (other == _cat)
                isLater = false;
            else if (other.LaneIndex == _cat.LaneIndex && MathF.Abs(other.Position.X - _cat.Position.X) < TooClose * _cat.Pixel && !other.IsAway
                && other.Mind != friend && !IsHeapedWith(other.Mind)
                && (IsStaying ? other.Mind.IsStaying && (other.Mind.GetRight() > GetRight() || isLater && other.Mind.GetRight() == GetRight()) : IsBehind(other)))
                return true;
        }
        return false;
    }

    /// <summary>Whether it walks along in another cat's steps, about as fast. Then it lets the other one go ahead.</summary>
    private bool IsBehind(Cat other) => _urgency < Urgency.Playful && other.Facing == _cat.Facing && MathF.Abs(other.Speed - _cat.Speed) < 8
        && (other.Position.X - _cat.Position.X) * _cat.Facing > 0;

    /// <summary>Who has the most right to a place: a cat at the mouse, then one that sits or lies there.</summary>
    private int GetRight() => _hasTurn ? 2 : _cat.IsResting ? 1 : 0;

    #endregion

    #region Together at the mouse

    private bool IsVisiting(Vector2 place) => _visit is { } visit && Vector2.Distance(visit, place) < 30 * _scene.Scale;

    /// <summary>One cat goes to a mouse that hangs still, and one or two others follow a bit later. Never all of them.</summary>
    private bool MayVisit(Vector2 mouse)
    {
        // It was there already when the snow shifted.
        if (IsVisiting(mouse))
            return true;
        var (visitors, last) = (0, 0f);
        foreach (var other in _scene.Cats.Where(p => p != _cat).Select(p => p.Mind).Where(p => p.IsVisiting(mouse)))
            (visitors, last) = (visitors + 1, MathF.Max(last, other._visitSince));
        if (visitors > 0)
            return visitors <= _scene.Group.Followers && visitors < Others.Count() && _now > last + 3 * _patience;
        // Rather one that is already on the right hill.
        return _scene.MouseRest > _patience + 4 || !Others.Any() || ChooseHill(mouse) is var hill
            && (hill == _cat.LaneIndex || !Others.Any(p => p._cat.LaneIndex == hill && p._urgency == Urgency.None && !p.IsAsleep && !p.IsBoredWith(mouse)));
    }

    private bool IsBoredWith(Vector2 mouse) => _now < _boredUntil && Vector2.Distance(mouse, _boredWith) < 30 * _scene.Scale;

    /// <summary>The nearest cat runs after the mouse, and sometimes a second one.</summary>
    private bool MayChase(Vector2 mouse)
    {
        var chasing = 0;
        foreach (var other in Others)
        {
            if (other._urgency == Urgency.Playful)
                chasing++;
            else if (other.WouldChase(mouse) && other.GetDistance(mouse) < GetDistance(mouse))
                return false;
        }
        return chasing == 0 || chasing == 1 && _interest > 0.75f;
    }

    /// <summary>Only the nearest cat stalks it, and the others look on.</summary>
    private bool MayStalk(Vector2 mouse) =>
        !Others.Any(p => p._urgency == Urgency.Playful || p.WouldStalk(mouse) && p.GetDistance(mouse) < GetDistance(mouse));

    private float GetDistance(Vector2 place) => Vector2.Distance(_cat.Position, place);

    /// <summary>Whether another cat is closer to the mouse, and about to catch it.</summary>
    private bool IsTooLate(Vector2 mouse) =>
        Neighbours.Any(p => p._urgency == Urgency.Playful && MathF.Abs(p.Spot - mouse.X) < MathF.Min(45 * _cat.Pixel, MathF.Abs(_cat.Position.X - mouse.X)));

    /// <summary>Whether it is another cat's turn, or another cat is in the way.</summary>
    private bool IsTaken(Vector2 place) =>
        Others.Any(p => p._hasTurn && p.IsVisiting(place)) || Neighbours.Any(p => p.IsUnder(place) || p.IsVisiting(place) && IsBefore(p.Spot, place.X));

    /// <summary>Whether something is between this cat and a place.</summary>
    private bool IsBefore(float x, float place) => (x - _cat.Position.X) * (place - x) > 0;

    private bool IsUnder(Vector2 place) => MathF.Abs(Spot - place.X) < (SeatDistance - 4) * _cat.Pixel;

    /// <summary>Another cat is busy with the mouse. This one watches from close by, or helps with the pile.</summary>
    private IEnumerator<object?> WaitForTurn(Vector2 place, Func<bool> goOn)
    {
        _isWaiting = true;
        // All of them on the same pile.
        _beside = Neighbours.FirstOrDefault(p => p._hasTurn && p.IsVisiting(place))?._beside;
        var site = GetSite(place);
        bool IsBuilt() => Neighbours.Any(p => p._hasTurn && p._workplace == site);
        if (IsBuilt() && (IsSideFree(site, -1) || IsSideFree(site, 1)) && Chance(0.75f * _character.Playful / _character.Lazy))
        {
            _workplace = site;
            _unfinishedPile = (place, _cat.LaneIndex, _beside, _now + Between(60, 180));
            yield return Pile(site, Between(15, 40), () => goOn() && GetMissing(place) > -5 && IsBuilt());
            _workplace = null;
            _workSide = 0;
        }
        else
        {
            AskForRoom(site, SeatDistance - 4);
        }
        yield return TakeSeat(place, goOn);
        yield return Rest(Between(5, 15), () => goOn() && IsTaken(place));
    }

    /// <summary>A free place to look on: at the other side of the mouse, or behind the cat that is busy with it.</summary>
    private IEnumerator<object?> TakeSeat(Vector2 place, Func<bool> goOn)
    {
        var site = GetSite(place);
        var seat = FindRoom(site, 0, SeatDistance);
        var (here, there) = (MathF.Abs(_cat.Position.X - site) / _cat.Pixel, MathF.Abs(seat - site) / _cat.Pixel);
        // Not for a few steps.
        if (here < SeatDistance || here > there + 16 || !IsFree(_cat.Position.X))
        {
            yield return StandUp();
            yield return GoTo(seat, Stroll, () => !goOn());
        }
        if ((place.X - _cat.Position.X) * _cat.Facing > 0)
            yield break;
        yield return StandUp();
        yield return TurnTo(place.X);
    }

    /// <summary>Steps aside when another cat is waiting for its turn.</summary>
    private IEnumerator<object?> LetOthers(Vector2 place, Func<bool> goOn)
    {
        if (!goOn() || !Neighbours.Any(p => p._isWaiting && p.IsVisiting(place)))
            yield break;
        _hasTurn = false;
        yield return TakeSeat(place, goOn);
    }

    /// <summary>Gets cats that have nothing to do with the mouse, but lie this close to it, to go and lie somewhere else.</summary>
    private void AskForRoom(float place, float room)
    {
        foreach (var other in Neighbours)
        {
            if (other._visit == null && other._urgency < Urgency.Playful && other.IsStaying && other._cat.MoveSeconds > 0.17f && MathF.Abs(other.Spot - place) < room * _cat.Pixel)
                other.Begin(other.MoveOver, Urgency.Curious);
        }
    }

    /// <summary>Whether nobody else is digging at this side of a pile.</summary>
    private bool IsSideFree(float pile, int side) => !Neighbours.Any(p => p._workplace == pile && p._workSide == side);

    #endregion
}
