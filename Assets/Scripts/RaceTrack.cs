using System.Collections.Generic;
using UnityEngine;

// Room tracks (AR, in the real room) come first; the full-size circuits of the virtual venues follow.
public enum TrackLayout { Classic, Kidney, Hairpin, Stadium, Twister, Serpent, Delta, Chicane, GrandPrix, Esses, Maze, Canyon, Marathon, Forest, Desert, Coast }
public enum TrackSize { S, M, L, XL }

/// <summary>
/// A closed racetrack in arena-local metres (x, z on the floor plane). Room tracks are table-top
/// circuits for AR: an asphalt mat with curbs, run-off and foam barriers, sized to the floor.
/// Circuits are the full-size tracks of the virtual venues, at the same scale as the cars (about
/// 1:26, so a 100 m lap is a 2.6 km circuit): kerbs in the corners, grass and gravel run-off and
/// steel barriers. Either kind answers "where is the car on the track?" in constant time through
/// a precomputed nearest-segment grid.
/// </summary>
public sealed partial class RaceTrack
{
    public const float TubeRadius = 0.011f;
    public static readonly string[] LayoutNames = { "Classic", "Kidney", "Hairpins", "Stadium", "Twister", "Serpent", "Delta", "Chicane", "Grand Prix", "Esses", "Maze", "Canyon", "Marathon" };
    public static readonly string[] CircuitNames = { "Pine Valley", "Red Mesa", "Bayside" };
    public const TrackLayout FirstCircuit = TrackLayout.Forest;
    public static bool IsCircuitLayout(TrackLayout layout) => layout >= FirstCircuit;

    /// <summary>Real metres per game metre on a circuit (the cars are built at this scale).</summary>
    public const float WorldScale = 25.7f;

    // Circuit cross-section (game metres): a 14 m road, 9 m of run-off, then the barrier.
    private const float CircuitRoadHalfWidth = 0.27f;
    private const float CircuitRunOff = 0.36f;
    private const float CircuitBarrierRadius = 0.012f;
    // Scenery (trees, stands) keeps at least this much between the barriers of two parts of a circuit.
    private const float CircuitBarrierGap = 0.5f;
    private const float CircuitSampleSpacing = 0.08f;
    private const float CircuitGridCell = 0.3f;
    public const int CircuitLaps = 3;
    // Floor square per size (half side, metres). L fits the clear middle of the virtual living room;
    // XL needs a big room, a yard or the open middle of the backyard and workshop locations.
    public static readonly float[] SizeHalfExtent = { 1.0f, 1.35f, 1.7f, 2.3f };
    // Wanted road half widths (S, M, L, XL). Tight layouts get the widest road their barriers allow,
    // but never less than MinRoadHalfWidth.
    private static readonly float[] SizeRoadHalfWidth = { 0.22f, 0.23f, 0.24f, 0.25f };
    // 40 cm: four in-game cars still fit side by side.
    private const float MinRoadHalfWidth = 0.20f;
    // Curb plus astroturf run-off between the road edge and the foam tube.
    private const float RunOffWidth = 0.038f;
    // Bare floor kept between the tubes of two neighbouring parts of the track.
    public const float MinBarrierGap = 0.02f;
    // Corners tighter than this (centre line) are too twitchy for the bigger cars.
    private const float MinCornerRadius = 0.165f;
    // Rough length of a whole race in metres (about a minute for a stock car).
    private const float RaceDistance = 60f;

    private const float SampleSpacing = 0.025f;
    private const float GridCell = 0.08f;
    private const float CurbWidth = 0.016f;

    private const int Road = 0;
    private const int CurbRed = 1;
    private const int CurbWhite = 2;
    private const int Line = 3;
    private const int CheckerDark = 4;
    private const int TubeDark = 5;
    private const int TubeLight = 6;
    private const int Turf = 7;
    private const int Gantry = 8;
    private const int Banner = 9;
    private const int SubmeshCount = 10;

    private static readonly Dictionary<int, RaceTrack> Cache = new Dictionary<int, RaceTrack>();
    private static RaceTrack _current;

    private Vector2[] _center;
    private Vector2[] _tangent;
    private Vector2[] _outward;
    private float[] _radius;
    private int _count;
    private readonly int[] _grid;
    private readonly int _gridWidth;
    private readonly int _gridHeight;
    private readonly Vector2 _gridOrigin;
    private readonly float _gridCell;
    private Mesh _mesh;

    public TrackLayout Layout { get; }
    public TrackSize Size { get; }
    /// <summary>A full-size circuit of a virtual venue (not a room track).</summary>
    public bool IsCircuit { get; }
    public float RoadHalfWidth { get; private set; }
    public float RailOffset { get; private set; }
    /// <summary>Half thickness of the barrier the cars hit (foam tube or steel rail).</summary>
    public float BarrierRadius { get; }
    /// <summary>Everything the track covers, rails included, plus a margin (circuits: their scenery too).</summary>
    public Rect Bounds { get; }
    public float Length { get; private set; }
    private int SampleCount => _count;

    /// <summary>The track in use (set by the game when the player picks one).</summary>
    public static RaceTrack Shared => _current ?? (_current = Get(TrackLayout.Classic, TrackSize.S));

    public static RaceTrack Select(TrackLayout layout, TrackSize size, TrackSize maxSize = TrackSize.XL) => _current = Get(layout, size, maxSize);

    /// <summary>
    /// The track to drive when the floor only takes up to maxSize: the same layout one size smaller,
    /// or Grand Prix when the layout needs a bigger floor than that. Circuits have one size.
    /// </summary>
    public static RaceTrack Get(TrackLayout layout, TrackSize size, TrackSize maxSize)
    {
        if (IsCircuitLayout(layout)) return Build(layout, TrackSize.XL);
        if (MinSize(layout) > maxSize) layout = TrackLayout.GrandPrix;
        return Get(layout, size > maxSize ? maxSize : size);
    }

    /// <summary>
    /// Laps per race. Room tracks: about RaceDistance metres in all, so short tracks get more laps and
    /// long ones fewer. Circuits: three laps of about a minute each.
    /// </summary>
    public int Laps => IsCircuit ? CircuitLaps : Mathf.Clamp(Mathf.RoundToInt(RaceDistance / Length), 2, 5);

    /// <summary>
    /// Smallest size at which the layout keeps a road at least MinRoadHalfWidth wide with its barriers
    /// apart and no corner tighter than MinCornerRadius (layouts with many parallel runs need more floor).
    /// </summary>
    public static TrackSize MinSize(TrackLayout layout)
    {
        if (IsCircuitLayout(layout)) return TrackSize.XL;
        for (var size = TrackSize.S; size < TrackSize.XL; size++)
        {
            var track = Build(layout, size);
            if (track.BarriersClear && track.MinTurnRadius() >= MinCornerRadius) return size;
        }

        return TrackSize.XL;
    }

    public static RaceTrack Get(TrackLayout layout, TrackSize size)
    {
        if (IsCircuitLayout(layout)) return Build(layout, TrackSize.XL);
        var smallest = MinSize(layout);
        return Build(layout, size < smallest ? smallest : size);
    }

    private static RaceTrack Build(TrackLayout layout, TrackSize size)
    {
        var key = (int)layout * 10 + (int)size;
        if (!Cache.TryGetValue(key, out var track))
        {
            track = new RaceTrack(layout, size);
            Cache[key] = track;
        }

        return track;
    }

    /// <summary>True when the barriers of neighbouring parts of the track keep MinBarrierGap apart.</summary>
    public bool BarriersClear { get; }

    /// <summary>Centre line points (for the menu's mini map).</summary>
    public IReadOnlyList<Vector2> CenterLine => _center;

    /// <summary>
    /// Starting grid behind the line: two staggered columns, like a real grid, so even the widest
    /// cars have room. Slots follow the centre line back, so a grid that starts near a bend stays on the road.
    /// </summary>
    public Vector2 GridPosition(int slot)
    {
        // Walk back along the slot's own column (not the centre line), so the inside of a bend
        // does not squeeze a column's cars together.
        var offset = (slot % 2 == 0 ? -1f : 1f) * RoadHalfWidth * 0.5f;
        var wanted = IsCircuit ? 0.3f + slot * CircuitGridStagger : 0.15f + slot * GridStagger;
        var index = 0;
        var point = _center[0] + _outward[0] * offset;
        for (var walked = 0f; walked < wanted && index > -SampleCount + 1;)
        {
            index--;
            var i = index + SampleCount;
            var next = _center[i] + _outward[i] * offset;
            walked += (next - point).magnitude;
            point = next;
        }

        return point;
    }

    // Distance between one grid slot and the next (the other column); a column's cars are twice that apart.
    private const float GridStagger = 0.19f;
    // Circuits: 6.7 m between a car and the one beside-behind it, like a real staggered grid.
    private const float CircuitGridStagger = 0.26f;

    /// <summary>How far around the lap a position is, from 0 at the start line to 1.</summary>
    public float Progress(Vector2 position) => NearestIndex(position) / (float)SampleCount;

    public float StartHeading => Mathf.Atan2(_tangent[0].x, _tangent[0].y) * Mathf.Rad2Deg;

    private RaceTrack(TrackLayout layout, TrackSize size)
    {
        Layout = layout;
        Size = size;
        IsCircuit = IsCircuitLayout(layout);
        if (IsCircuit)
        {
            // Circuits are drawn in game metres already: no normalising, one size.
            RoadHalfWidth = CircuitRoadHalfWidth;
            RailOffset = CircuitRoadHalfWidth + CircuitRunOff;
            BarrierRadius = CircuitBarrierRadius;
            Resample(Smooth(Fillet(CircuitCorners(layout)), SmoothRadius, SmoothPasses), 1f, CircuitSampleSpacing);
            CenterOnInfield();
            BarriersClear = ClosestApproach() >= 2f * (RailOffset + BarrierRadius) + CircuitBarrierGap;
            StartOnStraight(2.6f, 2.0f);

            var min = new Vector2(float.MaxValue, float.MaxValue);
            var max = new Vector2(float.MinValue, float.MinValue);
            foreach (var point in _center)
            {
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }

            var margin = RailOffset + CircuitSceneryMargin;
            Bounds = Rect.MinMaxRect(min.x - margin, min.y - margin, max.x + margin, max.y + margin);
            _gridCell = CircuitGridCell;
        }
        else
        {
            BarrierRadius = TubeRadius;
            // Smooth closed curve through the layout's control points, normalised to the size.
            var raw = Smooth(Fillet(Corners(layout)), SmoothRadius, SmoothPasses);
            var max = 0f;
            foreach (var p in raw) max = Mathf.Max(max, Mathf.Max(Mathf.Abs(p.x), Mathf.Abs(p.y)));

            var roadHalf = SizeRoadHalfWidth[(int)size];
            for (var attempt = 0; ; attempt++)
            {
                RoadHalfWidth = roadHalf;
                RailOffset = roadHalf + RunOffWidth;
                Resample(raw, (SizeHalfExtent[(int)size] - RailOffset - 0.03f) / max, SampleSpacing);

                // Narrow the road until the barriers of neighbouring parts of the track keep apart.
                var fits = (ClosestApproach() - MinBarrierGap) * 0.5f - TubeRadius - RunOffWidth;
                if (roadHalf <= fits + 0.0005f || roadHalf <= MinRoadHalfWidth || attempt >= 5) break;
                roadHalf = Mathf.Max(MinRoadHalfWidth, fits - 0.002f);
            }

            BarriersClear = ClosestApproach() >= 2f * (RailOffset + TubeRadius) + MinBarrierGap;
            StartOnStraight(0.55f, 0.45f);

            var extent = SizeHalfExtent[(int)size];
            Bounds = Rect.MinMaxRect(-extent, -extent, extent, extent);
            _gridCell = GridCell;
        }

        _radius = CornerRadii();

        // Nearest-sample lookup grid, so queries are O(1). Room tracks: one brute-force pass over
        // the floor. Circuits: each sample marks the cells around it (a brute-force pass over their
        // much bigger area would take seconds); cells far from the road fill in on first use.
        _gridOrigin = Bounds.min - Vector2.one * _gridCell;
        _gridWidth = Mathf.CeilToInt((Bounds.width + _gridCell * 2f) / _gridCell);
        _gridHeight = Mathf.CeilToInt((Bounds.height + _gridCell * 2f) / _gridCell);
        _grid = new int[_gridWidth * _gridHeight];
        if (IsCircuit)
        {
            for (var i = 0; i < _grid.Length; i++) _grid[i] = -1;
            var reach = RailOffset + 1f;
            var cells = Mathf.CeilToInt(reach / _gridCell);
            for (var i = 0; i < _count; i++)
            {
                var cx = Mathf.FloorToInt((_center[i].x - _gridOrigin.x) / _gridCell);
                var cz = Mathf.FloorToInt((_center[i].y - _gridOrigin.y) / _gridCell);
                for (var z = Mathf.Max(0, cz - cells); z <= Mathf.Min(_gridHeight - 1, cz + cells); z++)
                {
                    for (var x = Mathf.Max(0, cx - cells); x <= Mathf.Min(_gridWidth - 1, cx + cells); x++)
                    {
                        var cell = CellCenter(x, z);
                        var distance = (cell - _center[i]).sqrMagnitude;
                        if (distance > reach * reach) continue;
                        var slot = z * _gridWidth + x;
                        if (_grid[slot] < 0 || distance < (cell - _center[_grid[slot]]).sqrMagnitude) _grid[slot] = i;
                    }
                }
            }
        }
        else
        {
            for (var z = 0; z < _gridHeight; z++)
                for (var x = 0; x < _gridWidth; x++)
                    _grid[z * _gridWidth + x] = BruteNearest(CellCenter(x, z));
        }
    }

    // Circuits: grass, trees and stands around the outermost barriers.
    private const float CircuitSceneryMargin = 4f;

    private Vector2 CellCenter(int x, int z) => _gridOrigin + new Vector2((x + 0.5f) * _gridCell, (z + 0.5f) * _gridCell);

    /// <summary>Resamples the closed curve (times scale) at an even spacing, so speed and progress are uniform around the lap.</summary>
    private void Resample(List<Vector2> raw, float scale, float spacing)
    {
        var length = 0f;
        for (var i = 0; i < raw.Count; i++) length += (raw[(i + 1) % raw.Count] - raw[i]).magnitude * scale;
        Length = length;
        _count = Mathf.Max(60, Mathf.RoundToInt(length / spacing));
        _center = new Vector2[_count];
        _tangent = new Vector2[_count];
        _outward = new Vector2[_count];
        var step = length / _count;
        var travelled = 0f;
        var target = 0f;
        var k = 0;
        for (var i = 0; i < raw.Count && k < _count; i++)
        {
            var a = raw[i] * scale;
            var b = raw[(i + 1) % raw.Count] * scale;
            var segment = (b - a).magnitude;
            while (target <= travelled + segment && k < _count)
            {
                _center[k++] = Vector2.Lerp(a, b, segment > 0f ? (target - travelled) / segment : 0f);
                target += step;
            }

            travelled += segment;
        }

        for (; k < _count; k++) _center[k] = _center[k - 1];
        for (var i = 0; i < _count; i++)
        {
            var delta = _center[(i + 1) % _count] - _center[(i + _count - 1) % _count];
            _tangent[i] = delta.normalized;
            _outward[i] = new Vector2(_tangent[i].y, -_tangent[i].x);
        }
    }

    /// <summary>
    /// Radius of the centre line at each sample, measured over a chord a little longer than a car
    /// (straights get a large value). Bots and the braking assist turn it into a corner speed.
    /// </summary>
    private float[] CornerRadii()
    {
        var radii = new float[_count];
        var span = Mathf.Max(1, Mathf.RoundToInt((IsCircuit ? 0.35f : 0.1f) / (Length / _count)));
        for (var i = 0; i < _count; i++)
        {
            var a = _center[(i - span + _count) % _count];
            var b = _center[i];
            var c = _center[(i + span) % _count];
            var cross = Mathf.Abs((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x));
            radii[i] = cross < 1e-7f ? 1000f : Mathf.Min(1000f, (b - a).magnitude * (c - b).magnitude * (c - a).magnitude / (2f * cross));
        }

        return radii;
    }

    /// <summary>Centre-line radius at a sample (kerbs, gravel traps and layout checks).</summary>
    public float RadiusAt(int index) => _radius[(index % _count + _count) % _count];

    /// <summary>
    /// The fastest speed a car can carry here and still make every corner within the look-ahead,
    /// given how hard it can corner (lateral m/s²) and brake (m/s²). Used by the computer drivers
    /// and the braking assist. Corners are taken a little wider than the centre line.
    /// </summary>
    public float SpeedLimitAhead(Vector2 position, float lateralGrip, float braking, float lookAhead)
    {
        var index = NearestIndex(position);
        var step = Length / _count;
        var stride = Mathf.Max(1, Mathf.RoundToInt(0.12f / step));
        var widen = RoadHalfWidth * 0.6f;
        var best = float.MaxValue;
        for (var walked = 0f; walked <= lookAhead; walked += step * stride)
        {
            var radius = _radius[(index + Mathf.RoundToInt(walked / step)) % _count] + widen;
            var corner = lateralGrip * radius;
            best = Mathf.Min(best, Mathf.Sqrt(corner + 2f * braking * walked));
        }

        return best;
    }

    /// <summary>
    /// Each layout is a polygon of corners in a -1..1 square; z is the corner's radius. Edges stay
    /// dead straight and every corner is a true circular arc, like a real circuit: no wobbles, and
    /// corner speeds a driver can learn. The polygon is scaled to the size afterwards.
    /// </summary>
    private static Vector3[] Corners(TrackLayout layout)
    {
        switch (layout)
        {
            case TrackLayout.Kidney:
                // Wide U with a V-shaped bite out of the top.
                return new[] { C(-1, -0.75f, .5f), C(1, -0.75f, .5f), C(1, 0.85f, .42f), C(0.45f, 0.85f, .28f), C(0, 0.3f, .32f), C(-0.45f, 0.85f, .28f), C(-1, 0.85f, .42f) };
            case TrackLayout.Hairpin:
                // Outer loop with a tongue from the right: two long straights joined by a hairpin.
                return new[] { C(-1, -0.88f, .4f), C(1, -0.88f, .28f), C(1, -0.3f, .25f), C(-0.45f, -0.3f, .29f), C(-0.45f, 0.3f, .29f), C(1, 0.3f, .25f), C(1, 0.88f, .28f), C(-1, 0.88f, .4f) };
            case TrackLayout.Stadium:
                return new[] { C(-1, -0.62f, .58f), C(1, -0.62f, .58f), C(1, 0.62f, .58f), C(-1, 0.62f, .58f) };
            case TrackLayout.Twister:
                return new[] { C(-1, -0.9f, .4f), C(0.3f, -0.9f, .3f), C(1, -0.4f, .3f), C(1, 0.9f, .35f), C(0.2f, 0.9f, .3f), C(-0.2f, 0.2f, .3f), C(-1, 0.2f, .35f) };
            case TrackLayout.Serpent:
                // A big loop with an S-bend bite out of each side.
                return new[] { C(-1, -0.9f, .36f), C(1, -0.9f, .36f), C(1, -0.36f, .3f), C(0.6f, 0, .36f), C(1, 0.36f, .3f), C(1, 0.9f, .36f), C(-1, 0.9f, .36f), C(-1, 0.36f, .3f), C(-0.6f, 0, .36f), C(-1, -0.36f, .3f) };
            case TrackLayout.Delta:
                // Rounded triangle: three long straights and three corners.
                return new[] { C(-1, -0.85f, .42f), C(1, -0.85f, .42f), C(0, 0.95f, .36f) };
            case TrackLayout.Chicane:
                // Oval with a chicane in the middle of both straights.
                return new[] { C(-1, -0.7f, .5f), C(-0.5f, -0.7f, .26f), C(0, -0.42f, .3f), C(0.5f, -0.7f, .26f), C(1, -0.7f, .5f), C(1, 0.7f, .5f), C(0.5f, 0.7f, .26f), C(0, 0.42f, .3f), C(-0.5f, 0.7f, .26f), C(-1, 0.7f, .5f) };
            case TrackLayout.GrandPrix:
                // Long start straight, a hairpin pocket on the right, the fast top straight, then a
                // tight infield loop back to the line: twelve corners.
                return new[]
                {
                    C(-1, -0.92f, .3f), C(1, -0.92f, .3f), C(1, -0.2f, .22f), C(0.25f, -0.2f, .2f), C(0.25f, 0.25f, .2f), C(1, 0.25f, .22f),
                    C(1, 0.95f, .3f), C(-1, 0.95f, .3f), C(-1, 0.4f, .22f), C(-0.3f, 0.4f, .2f), C(-0.3f, -0.4f, .2f), C(-1, -0.4f, .22f)
                };
            case TrackLayout.Esses:
                // A big loop that never runs straight for long: chicanes top and bottom, S-bends on the left.
                return new[]
                {
                    C(-1, -0.9f, .32f), C(-0.35f, -0.9f, .24f), C(0, -0.45f, .26f), C(0.35f, -0.9f, .24f), C(1, -0.9f, .34f),
                    C(1, 0.9f, .34f), C(0.35f, 0.9f, .24f), C(0, 0.45f, .26f), C(-0.35f, 0.9f, .24f), C(-1, 0.9f, .32f),
                    C(-1, 0.3f, .24f), C(-0.55f, 0, .26f), C(-1, -0.3f, .24f)
                };
            case TrackLayout.Maze:
                // Back and forth across the floor three times, a pocket off the top and a long run home.
                return new[]
                {
                    C(-1, -0.95f, .3f), C(1, -0.95f, .22f), C(1, -0.45f, .2f), C(-0.55f, -0.45f, .2f), C(-0.55f, 0.02f, .2f), C(1, 0.02f, .25f),
                    C(1, 0.95f, .3f), C(0.2f, 0.95f, .2f), C(0.2f, 0.5f, .2f), C(-0.3f, 0.5f, .2f), C(-0.3f, 0.95f, .2f), C(-1, 0.95f, .3f)
                };
            case TrackLayout.Canyon:
                // Flowing and lopsided: diagonals, two bites and corners of every radius.
                return new[]
                {
                    C(-1, -0.9f, .4f), C(0.6f, -0.9f, .3f), C(1, -0.4f, .3f), C(0.45f, 0.1f, .26f), C(1, 0.6f, .3f),
                    C(0.6f, 0.95f, .3f), C(-0.2f, 0.95f, .3f), C(-0.45f, 0.4f, .26f), C(-1, 0.3f, .35f)
                };
            case TrackLayout.Marathon:
                // The long one (XL only): five runs across the floor joined by hairpins, then the
                // full-width top straight and the run home down the side.
                return new[]
                {
                    C(-1, -0.95f, .3f), C(1, -0.95f, .17f), C(1, -0.6f, .17f), C(-0.3f, -0.6f, .17f), C(-0.3f, -0.25f, .17f), C(1, -0.25f, .17f),
                    C(1, 0.1f, .17f), C(-0.62f, 0.1f, .17f), C(-0.62f, 0.45f, .17f), C(1, 0.45f, .22f), C(1, 0.95f, .3f), C(-1, 0.95f, .3f)
                };
            default:
                // Classic: long start straight, two fast corners, a diagonal and a sweeping return.
                return new[] { C(-1, -0.75f, .55f), C(1, -0.75f, .55f), C(1, 0.25f, .4f), C(0.35f, 0.85f, .35f), C(-1, 0.85f, .55f) };
        }
    }

    private static Vector3 C(float x, float y, float radius) => new Vector3(x, y, radius);

    /// <summary>Corner polygon to a closed polyline: straight edges joined by circular arcs.</summary>
    private static List<Vector2> Fillet(Vector3[] corners)
    {
        var n = corners.Length;
        var points = new List<Vector2>();
        for (var i = 0; i < n; i++)
        {
            var p = (Vector2)corners[i];
            var a = (Vector2)corners[(i + n - 1) % n];
            var b = (Vector2)corners[(i + 1) % n];
            var u = (a - p).normalized;
            var v = (b - p).normalized;
            var phi = Mathf.Acos(Mathf.Clamp(Vector2.Dot(u, v), -1f, 1f));
            var radius = corners[i].z;
            var tangent = radius / Mathf.Tan(phi * 0.5f);
            // Two corners never eat more than half of the edge between them.
            var limit = 0.5f * Mathf.Min((a - p).magnitude, (b - p).magnitude);
            if (tangent > limit)
            {
                tangent = limit;
                radius = tangent * Mathf.Tan(phi * 0.5f);
            }

            var t1 = p + u * tangent;
            var t2 = p + v * tangent;
            var centre = p + (u + v).normalized * (radius / Mathf.Sin(phi * 0.5f));
            var start = Mathf.Atan2(t1.y - centre.y, t1.x - centre.x);
            var sweep = Mathf.DeltaAngle(start * Mathf.Rad2Deg, Mathf.Atan2(t2.y - centre.y, t2.x - centre.x) * Mathf.Rad2Deg) * Mathf.Deg2Rad;
            var steps = Mathf.Max(4, (int)(Mathf.Abs(sweep) * radius * 400f));
            for (var k = 0; k <= steps; k++)
            {
                var angle = start + sweep * k / steps;
                points.Add(centre + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius);
            }
        }

        return points;
    }

    // A light box filter (+-12 of 2000 samples, twice) eases each straight into its arc, so the
    // steering builds up instead of snapping on at the start of a corner.
    private const int SmoothRadius = 12;
    private const int SmoothPasses = 2;

    private static List<Vector2> Smooth(List<Vector2> curve, int radius, int passes)
    {
        const int n = 2000;
        var current = EvenSpacing(curve, n);
        var next = new Vector2[n];
        var window = radius * 2 + 1;
        for (var pass = 0; pass < passes; pass++)
        {
            // Running sum around the closed loop.
            var sum = Vector2.zero;
            for (var k = -radius; k <= radius; k++) sum += current[(k + n) % n];
            for (var i = 0; i < n; i++)
            {
                next[i] = sum / window;
                sum += current[(i + radius + 1) % n] - current[(i - radius + n) % n];
            }

            var swap = current;
            current = next;
            next = swap;
        }

        return new List<Vector2>(current);
    }

    /// <summary>The closed curve resampled at equal distances (the filter then works in metres, not samples).</summary>
    private static Vector2[] EvenSpacing(List<Vector2> curve, int count)
    {
        var n = curve.Count;
        var total = 0f;
        for (var i = 0; i < n; i++) total += (curve[(i + 1) % n] - curve[i]).magnitude;
        var result = new Vector2[count];
        var step = total / count;
        var travelled = 0f;
        var target = 0f;
        var k = 0;
        for (var i = 0; i < n && k < count; i++)
        {
            var a = curve[i];
            var b = curve[(i + 1) % n];
            var segment = (b - a).magnitude;
            while (target <= travelled + segment && k < count)
            {
                result[k++] = Vector2.Lerp(a, b, segment > 0f ? (target - travelled) / segment : 0f);
                target += step;
            }

            travelled += segment;
        }

        for (; k < count; k++) result[k] = result[k - 1];
        return result;
    }

    /// <summary>Point at a lap fraction (0..1), offset sideways from the centre line.</summary>
    public Vector2 PointAt(float lapFraction, float lateral)
    {
        var index = Mathf.RoundToInt(Mathf.Repeat(lapFraction, 1f) * SampleCount) % SampleCount;
        return _center[index] + _outward[index] * lateral;
    }

    /// <summary>Distance to the nearest point of the centre line (works anywhere, also far off the track).</summary>
    public float DistanceToCenterLine(Vector2 position) => (position - _center[NearestIndex(position)]).magnitude;

    /// <summary>Signed distance from the centre line (positive is the outer side).</summary>
    public float LateralOffset(Vector2 position)
    {
        var index = NearestIndex(position);
        return Vector2.Dot(position - _center[index], _outward[index]);
    }

    /// <summary>
    /// Keeps a position between the barriers. Returns true when a barrier was hit.
    /// </summary>
    public bool ConstrainToRails(ref Vector2 position, float carHalfWidth)
    {
        var index = NearestIndex(position);
        var lateral = Vector2.Dot(position - _center[index], _outward[index]);
        var limit = RailOffset - BarrierRadius - carHalfWidth;
        if (lateral >= -limit && lateral <= limit) return false;

        position = _center[index] + _tangent[index] * Vector2.Dot(position - _center[index], _tangent[index])
            + _outward[index] * Mathf.Clamp(lateral, -limit, limit);
        return true;
    }

    /// <summary>Grid lookup, then a short local search around the cell's answer.</summary>
    private int NearestIndex(Vector2 position)
    {
        var x = Mathf.Clamp(Mathf.FloorToInt((position.x - _gridOrigin.x) / _gridCell), 0, _gridWidth - 1);
        var z = Mathf.Clamp(Mathf.FloorToInt((position.y - _gridOrigin.y) / _gridCell), 0, _gridHeight - 1);
        var slot = z * _gridWidth + x;
        // Circuits fill cells far from the road on first use.
        if (_grid[slot] < 0) _grid[slot] = BruteNearest(CellCenter(x, z));
        var guess = _grid[slot];
        var best = guess;
        var bestDistance = (position - _center[guess]).sqrMagnitude;
        const int window = 8;
        for (var offset = -window; offset <= window; offset++)
        {
            var i = (guess + offset + _count) % _count;
            var distance = (position - _center[i]).sqrMagnitude;
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            best = i;
        }

        return best;
    }

    private int BruteNearest(Vector2 position)
    {
        var best = 0;
        var bestDistance = float.MaxValue;
        for (var i = 0; i < _count; i++)
        {
            var distance = (position - _center[i]).sqrMagnitude;
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            best = i;
        }

        return best;
    }

    /// <summary>
    /// Moves the start line (sample 0) to the straightest stretch of the lap: the grid behind it
    /// and the run to the first corner ahead of it are straight, like on a real circuit.
    /// </summary>
    private void StartOnStraight(float backDistance, float aheadDistance)
    {
        var step = Length / _count;
        var back = Mathf.RoundToInt(backDistance / step);   // grid rows behind the line
        var ahead = Mathf.RoundToInt(aheadDistance / step); // gantry and the run to turn one
        var turn = new float[_count];
        for (var i = 0; i < _count; i++)
            turn[i] = Mathf.Abs(Vector2.SignedAngle(_tangent[i], _tangent[(i + 1) % _count]));

        var best = 0;
        var bestCost = float.MaxValue;
        var costs = new float[_count];
        for (var i = 0; i < _count; i++)
        {
            var cost = 0f;
            for (var k = -back; k < ahead; k++) cost += turn[(i + k + _count) % _count];
            costs[i] = cost;
            if (cost >= bestCost) continue;
            bestCost = cost;
            best = i;
        }

        // On a long straight many spots are equally straight: take the middle one, so the grid
        // sits well back from the last corner and the run to turn one is long.
        var from = best;
        var to = best;
        while (to - from < _count - 1 && costs[(from - 1 + _count) % _count] <= bestCost + 0.5f) from--;
        while (to - from < _count - 1 && costs[(to + 1) % _count] <= bestCost + 0.5f) to++;
        best = (((from + to) / 2) % _count + _count) % _count;

        if (best == 0) return;
        Rotate(_center, best);
        Rotate(_tangent, best);
        Rotate(_outward, best);
    }

    private static void Rotate(Vector2[] values, int start)
    {
        var copy = (Vector2[])values.Clone();
        for (var i = 0; i < values.Length; i++) values[i] = copy[(i + start) % values.Length];
    }

    /// <summary>Tightest corner of the centre line: radius in metres over a 20 cm chord (layout check).</summary>
    public float MinTurnRadius()
    {
        var span = Mathf.Max(1, Mathf.RoundToInt(0.10f / (Length / _count)));
        var best = float.MaxValue;
        for (var i = 0; i < _count; i++)
        {
            var a = _center[(i - span + _count) % _count];
            var b = _center[i];
            var c = _center[(i + span) % _count];
            // Circumradius of the triangle a-b-c.
            var cross = Mathf.Abs((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x));
            if (cross < 1e-7f) continue;
            best = Mathf.Min(best, (b - a).magnitude * (c - b).magnitude * (c - a).magnitude / (2f * cross));
        }

        return best;
    }

    /// <summary>Smallest gap between two parts of the track that are not neighbours (layout check).</summary>
    public float ClosestApproach()
    {
        var window = Mathf.CeilToInt((RailOffset * 4f) / (Length / _count));
        var min = float.MaxValue;
        for (var i = 0; i < _count; i += 2)
        {
            for (var j = 0; j < _count; j += 2)
            {
                var gap = Mathf.Abs(i - j);
                gap = Mathf.Min(gap, _count - gap);
                if (gap < window) continue;
                min = Mathf.Min(min, (_center[i] - _center[j]).magnitude);
            }
        }

        return min;
    }

    public GameObject CreateVisual(Transform parent)
    {
        if (IsCircuit) return CreateCircuitVisual(parent);
        var track = new GameObject("Race Track");
        track.transform.SetParent(parent, false);
        track.AddComponent<MeshFilter>().sharedMesh = GetMesh();
        var trackRenderer = track.AddComponent<MeshRenderer>();
        trackRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
        trackRenderer.sharedMaterials = new[]
        {
            ProceduralCarFactory.GetMaterial(new Color(0.34f, 0.34f, 0.35f), 0.22f, 0f, ProceduralTextures.Asphalt, 1f),
            ProceduralCarFactory.GetMaterial(new Color(0.70f, 0.10f, 0.08f), 0.3f),
            ProceduralCarFactory.GetMaterial(new Color(0.86f, 0.86f, 0.84f), 0.3f),
            ProceduralCarFactory.GetMaterial(new Color(0.85f, 0.85f, 0.82f), 0.2f),
            ProceduralCarFactory.GetMaterial(new Color(0.05f, 0.05f, 0.06f), 0.2f),
            ProceduralCarFactory.GetMaterial(new Color(0.06f, 0.06f, 0.065f), 0.25f),
            ProceduralCarFactory.GetMaterial(new Color(0.88f, 0.88f, 0.86f), 0.3f),
            ProceduralCarFactory.GetMaterial(new Color(0.20f, 0.36f, 0.16f), 0.05f, 0f, ProceduralTextures.Fabric, 1f),
            ProceduralCarFactory.GetMaterial(new Color(0.62f, 0.64f, 0.67f), 0.6f, 0.85f),
            ProceduralCarFactory.GetMaterial(new Color(0.08f, 0.09f, 0.11f), 0.4f)
        };
        return track;
    }

    private Mesh GetMesh()
    {
        if (_mesh != null) return _mesh;

        var builder = new FlatMeshBuilder(SubmeshCount, 4f);
        // Curb blocks and tube sleeves keep the same real length on every track size.
        var curbBlock = Mathf.Max(1, Mathf.RoundToInt(0.075f / (Length / _count)));
        for (var i = 0; i < SampleCount; i++)
        {
            AddBand(builder, Road, i, -RoadHalfWidth, RoadHalfWidth, 0.003f);

            var curb = i / curbBlock % 2 == 0 ? CurbRed : CurbWhite;
            AddBand(builder, curb, i, RoadHalfWidth, RoadHalfWidth + CurbWidth, 0.0042f);
            AddBand(builder, curb, i, -RoadHalfWidth - CurbWidth, -RoadHalfWidth, 0.0042f);
            AddBand(builder, Turf, i, RoadHalfWidth + CurbWidth, RailOffset + 0.02f, 0.002f);
            AddBand(builder, Turf, i, -RailOffset - 0.02f, -RoadHalfWidth - CurbWidth, 0.002f);

            if (i / curbBlock % 2 == 0 && i > curbBlock * 2 && i < SampleCount - 2)
                AddBand(builder, Line, i, -0.003f, 0.003f, 0.0036f);

            var sleeve = i / (curbBlock * 2) % 4 == 0 ? TubeLight : TubeDark;
            AddTube(builder, sleeve, i, RailOffset);
            AddTube(builder, sleeve, i, -RailOffset);
        }

        AddStartLine(builder);
        AddGantry(builder);
        _mesh = builder.Build("Race Track " + Layout + " " + Size);
        return _mesh;
    }

    private Vector3 Ground(int index, float lateral, float height)
    {
        index = (index % SampleCount + SampleCount) % SampleCount;
        var point = _center[index] + _outward[index] * lateral;
        return new Vector3(point.x, height, point.y);
    }

    private void AddBand(FlatMeshBuilder builder, int submesh, int index, float from, float to, float height)
    {
        var next = (index + 1) % SampleCount;
        builder.AddQuad(submesh, Ground(index, from, height), Ground(index, to, height),
            Ground(next, to, height), Ground(next, from, height), Vector3.up);
    }

    /// <summary>One segment of a foam barrier tube lying along the track edge.</summary>
    private void AddTube(FlatMeshBuilder builder, int submesh, int index, float lateral)
    {
        const int sides = 8;
        var next = (index + 1) % SampleCount;
        for (var s = 0; s < sides; s++)
        {
            var a0 = s / (float)sides * Mathf.PI * 2f;
            var a1 = (s + 1) / (float)sides * Mathf.PI * 2f;
            builder.AddQuadSmooth(submesh,
                TubePoint(index, lateral, a0, out var n0), TubePoint(next, lateral, a0, out var n1),
                TubePoint(next, lateral, a1, out var n2), TubePoint(index, lateral, a1, out var n3),
                n0, n1, n2, n3);
        }
    }

    private Vector3 TubePoint(int index, float lateral, float angle, out Vector3 normal)
    {
        var outward = new Vector3(_outward[index].x, 0f, _outward[index].y);
        normal = outward * Mathf.Cos(angle) + Vector3.up * Mathf.Sin(angle);
        return Ground(index, lateral, TubeRadius) + normal * TubeRadius;
    }

    private void AddStartLine(FlatMeshBuilder builder)
    {
        const int across = 10;
        const int along = 2;
        const float height = 0.0045f;
        var cell = RoadHalfWidth * 2f / across;
        var center = _center[0];
        var tangent = _tangent[0];
        var outward = _outward[0];

        for (var row = 0; row < along; row++)
        {
            for (var column = 0; column < across; column++)
            {
                var submesh = (row + column) % 2 == 0 ? CheckerDark : CurbWhite;
                var lateralFrom = -RoadHalfWidth + column * cell;
                var alongFrom = row * cell;
                builder.AddQuad(submesh,
                    Flat(center, tangent, outward, alongFrom, lateralFrom, height),
                    Flat(center, tangent, outward, alongFrom, lateralFrom + cell, height),
                    Flat(center, tangent, outward, alongFrom + cell, lateralFrom + cell, height),
                    Flat(center, tangent, outward, alongFrom + cell, lateralFrom, height),
                    Vector3.up);
            }
        }
    }

    /// <summary>
    /// Start/finish gantry: steel posts outside the barriers, a two-beam steel frame over the line
    /// with the start lights (two rows of five) in the middle and chequered panels either side.
    /// </summary>
    private void AddGantry(FlatMeshBuilder builder)
    {
        var center = _center[0];
        var tangent = _tangent[0];
        var outward = _outward[0];
        var span = RailOffset + 0.035f;
        const float height = 0.20f;
        const float post = 0.006f;
        const float along = 0.012f;
        foreach (var side in new[] { -1f, 1f })
            builder.AddBox(Gantry, Flat(center, tangent, outward, along, side * span, height * 0.5f),
                new Vector3(post, height, post), tangent, outward);

        // Frame: top and bottom beams.
        builder.AddBox(Gantry, Flat(center, tangent, outward, along, 0f, height + 0.002f),
            new Vector3(span * 2f + 0.014f, 0.005f, 0.008f), tangent, outward);
        builder.AddBox(Gantry, Flat(center, tangent, outward, along, 0f, height - 0.036f),
            new Vector3(span * 2f + 0.010f, 0.004f, 0.006f), tangent, outward);

        // Light panel with two rows of five red lights, seen from both directions.
        const float cell = 0.011f;
        var panel = cell * 5f + 0.008f;
        builder.AddBox(Banner, Flat(center, tangent, outward, along, 0f, height - 0.017f),
            new Vector3(panel, 0.030f, 0.004f), tangent, outward);
        for (var column = 0; column < 5; column++)
        for (var row = 0; row < 2; row++)
            builder.AddBox(CurbRed, Flat(center, tangent, outward, along, (column - 2f) * cell, height - 0.011f - row * 0.012f),
                new Vector3(0.0075f, 0.0075f, 0.0056f), tangent, outward);

        // Chequered panels from the light panel out to the posts.
        const float check = 0.0075f;
        var count = Mathf.FloorToInt((span - panel * 0.5f - post) / check);
        foreach (var side in new[] { -1f, 1f })
        for (var k = 0; k < count; k++)
        for (var row = 0; row < 4; row++)
        {
            var lateral = side * (panel * 0.5f + (k + 0.5f) * check);
            builder.AddBox((k + row) % 2 == 0 ? CheckerDark : CurbWhite,
                Flat(center, tangent, outward, along, lateral, height - 0.0055f - row * check),
                new Vector3(check, check, 0.003f), tangent, outward);
        }
    }

    private static Vector3 Flat(Vector2 center, Vector2 tangent, Vector2 outward, float along, float lateral, float height)
    {
        var point = center + tangent * along + outward * lateral;
        return new Vector3(point.x, height, point.y);
    }

    /// <summary>
    /// Mesh builder with explicit normals and planar UVs (x, z in metres times uvScale), so
    /// tiled textures keep a constant real-world size across the track.
    /// </summary>
    internal sealed class FlatMeshBuilder
    {
        private readonly List<Vector3> _vertices = new List<Vector3>();
        private readonly List<Vector3> _normals = new List<Vector3>();
        private readonly List<Vector2> _uvs = new List<Vector2>();
        private readonly List<int>[] _triangles;
        private readonly float _uvScale;

        public FlatMeshBuilder(int submeshCount, float uvScale = 1f)
        {
            _uvScale = uvScale;
            _triangles = new List<int>[submeshCount];
            for (var i = 0; i < submeshCount; i++)
                _triangles[i] = new List<int>();
        }

        public void AddTriangle(int submesh, Vector3 a, Vector3 b, Vector3 c, Vector3 normal) =>
            AddTriangleSmooth(submesh, a, b, c, normal, normal, normal);

        private void AddTriangleSmooth(int submesh, Vector3 a, Vector3 b, Vector3 c, Vector3 na, Vector3 nb, Vector3 nc)
        {
            if (Vector3.Dot(Vector3.Cross(b - a, c - a), na + nb + nc) < 0f)
            {
                var swap = b;
                b = c;
                c = swap;
                var swapNormal = nb;
                nb = nc;
                nc = swapNormal;
            }

            var start = _vertices.Count;
            Add(a, na);
            Add(b, nb);
            Add(c, nc);
            _triangles[submesh].Add(start);
            _triangles[submesh].Add(start + 1);
            _triangles[submesh].Add(start + 2);
        }

        private void Add(Vector3 position, Vector3 normal)
        {
            _vertices.Add(position);
            _normals.Add(normal);
            // Planar mapping chosen by the dominant normal axis.
            var absolute = new Vector3(Mathf.Abs(normal.x), Mathf.Abs(normal.y), Mathf.Abs(normal.z));
            var uv = absolute.y >= absolute.x && absolute.y >= absolute.z ? new Vector2(position.x, position.z)
                : absolute.x >= absolute.z ? new Vector2(position.z, position.y) : new Vector2(position.x, position.y);
            _uvs.Add(uv * _uvScale);
        }

        public void AddQuad(int submesh, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal)
        {
            AddTriangle(submesh, a, b, c, normal);
            AddTriangle(submesh, a, c, d, normal);
        }

        public void AddQuadSmooth(int submesh, Vector3 a, Vector3 b, Vector3 c, Vector3 d,
            Vector3 na, Vector3 nb, Vector3 nc, Vector3 nd)
        {
            AddTriangleSmooth(submesh, a, b, c, na, nb, nc);
            AddTriangleSmooth(submesh, a, c, d, na, nc, nd);
        }

        /// <summary>Box whose local x runs along `lateralAxis`, z along `alongAxis` (floor directions).</summary>
        public void AddBox(int submesh, Vector3 center, Vector3 size, Vector2 alongAxis, Vector2 lateralAxis)
        {
            var x = new Vector3(lateralAxis.x, 0f, lateralAxis.y) * (size.x * 0.5f);
            var y = Vector3.up * (size.y * 0.5f);
            var z = new Vector3(alongAxis.x, 0f, alongAxis.y) * (size.z * 0.5f);
            AddBoxAxes(submesh, center, x, y, z);
        }

        public void AddBoxAxes(int submesh, Vector3 center, Vector3 x, Vector3 y, Vector3 z)
        {
            AddBoxFace(submesh, center + x, y, z);
            AddBoxFace(submesh, center - x, y, z);
            AddBoxFace(submesh, center + y, x, z);
            AddBoxFace(submesh, center - y, x, z);
            AddBoxFace(submesh, center + z, x, y);
            AddBoxFace(submesh, center - z, x, y);

            void AddBoxFace(int sm, Vector3 faceCenter, Vector3 u, Vector3 v)
            {
                var normal = (faceCenter - center).normalized;
                AddQuad(sm, faceCenter - u - v, faceCenter - u + v, faceCenter + u + v, faceCenter + u - v, normal);
            }
        }

        public Mesh Build(string meshName)
        {
            var mesh = new Mesh { name = meshName };
            mesh.indexFormat = _vertices.Count > 65000
                ? UnityEngine.Rendering.IndexFormat.UInt32
                : UnityEngine.Rendering.IndexFormat.UInt16;
            mesh.SetVertices(_vertices);
            mesh.SetNormals(_normals);
            mesh.SetUVs(0, _uvs);
            mesh.subMeshCount = _triangles.Length;
            for (var i = 0; i < _triangles.Length; i++)
                mesh.SetTriangles(_triangles[i], i);
            mesh.RecalculateBounds();
            mesh.UploadMeshData(true);
            return mesh;
        }

        /// <summary>Builds only the submeshes that received geometry; `used` lists their original indices.</summary>
        public Mesh BuildCompact(string meshName, List<int> used)
        {
            used.Clear();
            for (var i = 0; i < _triangles.Length; i++)
                if (_triangles[i].Count > 0) used.Add(i);
            var mesh = new Mesh { name = meshName };
            mesh.indexFormat = _vertices.Count > 65000
                ? UnityEngine.Rendering.IndexFormat.UInt32
                : UnityEngine.Rendering.IndexFormat.UInt16;
            mesh.SetVertices(_vertices);
            mesh.SetNormals(_normals);
            mesh.SetUVs(0, _uvs);
            mesh.subMeshCount = used.Count;
            for (var i = 0; i < used.Count; i++)
                mesh.SetTriangles(_triangles[used[i]], i);
            mesh.RecalculateBounds();
            mesh.UploadMeshData(true);
            return mesh;
        }

        /// <summary>Upright (tapered) cylinder with smooth sides and flat caps.</summary>
        public void AddUprightCylinder(int submesh, Vector2 at, float y0, float y1, float r0, float r1, int segments = 16)
        {
            for (var s = 0; s < segments; s++)
            {
                var a0 = s / (float)segments * Mathf.PI * 2f;
                var a1 = (s + 1) / (float)segments * Mathf.PI * 2f;
                var d0 = new Vector3(Mathf.Cos(a0), 0f, Mathf.Sin(a0));
                var d1 = new Vector3(Mathf.Cos(a1), 0f, Mathf.Sin(a1));
                var c = new Vector3(at.x, 0f, at.y);
                AddQuadSmooth(submesh, c + d0 * r0 + Vector3.up * y0, c + d1 * r0 + Vector3.up * y0,
                    c + d1 * r1 + Vector3.up * y1, c + d0 * r1 + Vector3.up * y1, d0, d1, d1, d0);
                AddTriangle(submesh, c + Vector3.up * y1, c + d0 * r1 + Vector3.up * y1, c + d1 * r1 + Vector3.up * y1, Vector3.up);
                if (y0 > 0.001f)
                    AddTriangle(submesh, c + Vector3.up * y0, c + d1 * r0 + Vector3.up * y0, c + d0 * r0 + Vector3.up * y0, Vector3.down);
            }
        }

        /// <summary>Smooth ellipsoid (foliage, balls, cushions).</summary>
        public void AddSphere(int submesh, Vector3 center, Vector3 radii, int segments = 12)
        {
            var rings = segments / 2;
            for (var r = 0; r < rings; r++)
            {
                var p0 = Mathf.PI * r / rings;
                var p1 = Mathf.PI * (r + 1) / rings;
                for (var s = 0; s < segments; s++)
                {
                    var a0 = s / (float)segments * Mathf.PI * 2f;
                    var a1 = (s + 1) / (float)segments * Mathf.PI * 2f;
                    var n00 = Unit(p0, a0);
                    var n01 = Unit(p0, a1);
                    var n11 = Unit(p1, a1);
                    var n10 = Unit(p1, a0);
                    AddQuadSmooth(submesh, center + Vector3.Scale(n00, radii), center + Vector3.Scale(n01, radii),
                        center + Vector3.Scale(n11, radii), center + Vector3.Scale(n10, radii), n00, n01, n11, n10);
                }
            }

            Vector3 Unit(float polar, float azimuth) =>
                new Vector3(Mathf.Sin(polar) * Mathf.Cos(azimuth), Mathf.Cos(polar), Mathf.Sin(polar) * Mathf.Sin(azimuth));
        }
    }
}
