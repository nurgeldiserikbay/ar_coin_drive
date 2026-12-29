using UnityEngine;

/// <summary>
/// The full-size circuits: layouts in game metres (one game metre is about 26 real metres, so the
/// numbers below times 26 give the real circuit), about a minute a lap for a stock car.
/// </summary>
public sealed partial class RaceTrack
{
    /// <summary>
    /// Corner polygons of the circuits (x, z, corner radius), in game metres. Each keeps a big clear
    /// infield around the origin, where the battle arena and the paddock go, and a long straight
    /// for the grid, the pits and the grandstand.
    /// </summary>
    private static Vector3[] CircuitCorners(TrackLayout layout)
    {
        switch (layout)
        {
            case TrackLayout.Desert:
                // Red Mesa: long straights joined by hairpins and one fast sweeper; a speed circuit.
                return Scaled(0.72f, new[]
                {
                    C(-18, -10, 2.2f), C(16, -10, 1.3f), C(18, -4, 1.1f), C(-2, -3, 1.4f), C(-4, 3, 1.1f),
                    C(14, 4, 2.6f), C(16, 11, 2.0f), C(-14, 11, 4.2f), C(-18, 3, 2.8f)
                });
            case TrackLayout.Coast:
                // Bayside: a chicane on the waterfront straight, then a twisty climb round the harbour.
                return new[]
                {
                    C(-15, -9, 2.0f), C(6, -9, 0.9f), C(8, -7.5f, 0.9f), C(10, -9, 1.5f), C(17, -9, 2.5f),
                    C(17, 3, 1.5f), C(10, 6, 1.2f), C(12, 11, 1.4f), C(-2, 11, 2.0f), C(-6, 4, 1.0f),
                    C(-12, 8, 1.6f), C(-17, 1, 2.5f)
                };
            default:
                // Pine Valley: flowing and fast through the forest, a long start straight and a
                // tightening hairpin at the top.
                return new[]
                {
                    C(-16, -11, 3.0f), C(12, -11, 2.2f), C(17, -6, 1.5f), C(13, -1, 1.0f), C(18, 5, 2.5f),
                    C(10, 11, 1.2f), C(2, 6, 4.0f), C(-6, 11, 1.0f), C(-12, 5, 2.0f), C(-9, -2, 1.8f),
                    C(-17, -4, 1.4f)
                };
        }
    }

    // ------------------------------------------------------------------ look of each circuit

    /// <summary>Surface colours and materials of a circuit (each venue has its own).</summary>
    public sealed class CircuitStyle
    {
        public Color Grass = new Color(0.30f, 0.44f, 0.17f);
        public Color Verge = new Color(0.27f, 0.39f, 0.16f);
        public Color Gravel = new Color(0.98f, 0.94f, 0.86f);
        public string SandPhoto = "Sand";
        public Color Sand = new Color(1f, 0.95f, 0.86f);
        public bool PavedRunOff;   // asphalt run-off instead of grass (desert circuits)
        public bool SandVerge;     // sand beyond the barriers instead of grass
    }

    public static CircuitStyle StyleOf(TrackLayout layout)
    {
        switch (layout)
        {
            case TrackLayout.Desert:
                return new CircuitStyle
                {
                    Grass = new Color(0.40f, 0.42f, 0.22f), Verge = new Color(0.45f, 0.40f, 0.26f),
                    Gravel = new Color(1f, 0.86f, 0.70f), SandPhoto = "RedSand", Sand = new Color(1.25f, 1.12f, 1.02f),
                    PavedRunOff = true, SandVerge = true
                };
            case TrackLayout.Coast:
                return new CircuitStyle { Grass = new Color(0.32f, 0.47f, 0.19f), Verge = new Color(0.30f, 0.42f, 0.18f) };
            default:
                return new CircuitStyle();
        }
    }

    // Submeshes of the circuit meshes.
    private const int CAsphalt = 0;
    private const int CLine = 1;
    private const int CKerbRed = 2;
    private const int CKerbWhite = 3;
    private const int CGrass = 4;
    private const int CGravel = 5;
    private const int CRail = 6;
    private const int CPost = 7;
    private const int CTyres = 8;
    private const int CConcrete = 9;
    private const int CChecker = 10;
    private const int CFence = 11;
    private const int CSteel = 12;
    private const int CPanel = 13;
    private const int CSand = 14;
    private const int CVerge = 15;
    private const int CRunOff = 16;
    private const int CCount = 17;

    private static Material[] CircuitMaterials(CircuitStyle style)
    {
        var concrete = CircuitArt.Photo("Concrete");
        var m = new Material[CCount];
        // Photo means (sRGB): asphalt 0.12, grass 0.52, gravel 0.65, concrete 0.43; gains bring them to real albedos.
        m[CAsphalt] = CircuitArt.World(new Color(2.3f, 2.3f, 2.35f), CircuitArt.Photo("Asphalt"), 5.5f, 0.28f, 0.6f, 1f, 0.3f);
        m[CLine] = CircuitArt.World(new Color(0.92f, 0.92f, 0.90f), concrete, 4f, 0.3f, 1f, 2.1f, 0.08f);
        m[CKerbRed] = CircuitArt.World(new Color(0.74f, 0.10f, 0.08f), concrete, 4f, 0.35f, 1f, 2.1f, 0.08f);
        m[CKerbWhite] = CircuitArt.World(new Color(0.92f, 0.92f, 0.90f), concrete, 4f, 0.35f, 1f, 2.1f, 0.08f);
        m[CGrass] = CircuitArt.World(style.Grass, CircuitArt.Photo("Grass"), 2.6f, 0.08f, 1f, 1.9f, 0.55f);
        m[CVerge] = style.SandVerge
            ? CircuitArt.World(style.Sand, CircuitArt.Photo(style.SandPhoto), 1.6f, 0.05f, 0f, 1f, 0.5f)
            : CircuitArt.World(style.Verge, CircuitArt.Photo("Grass"), 2.6f, 0.06f, 1f, 1.9f, 0.6f);
        m[CRunOff] = style.PavedRunOff
            ? CircuitArt.World(new Color(2.6f, 2.55f, 2.5f), CircuitArt.Photo("Asphalt"), 5.5f, 0.2f, 0.6f, 1f, 0.35f)
            : m[CGrass];
        m[CGravel] = CircuitArt.World(style.Gravel, CircuitArt.Photo("Gravel"), 3.2f, 0.05f, 0f, 1f, 0.3f);
        m[CRail] = CircuitArt.World(new Color(0.72f, 0.74f, 0.76f), null, 1f, 0.6f, 0f, 1f, 0f, 0.7f, false, true);
        m[CPost] = CircuitArt.World(new Color(0.36f, 0.37f, 0.39f), null, 1f, 0.35f, 0f, 1f, 0f, 0.5f);
        m[CTyres] = CircuitArt.World(Color.white, CircuitArt.TyreWall, 1f, 0.15f, 0f, 1f, 0f);
        m[CConcrete] = CircuitArt.World(new Color(0.86f, 0.86f, 0.84f), concrete, 2.2f, 0.1f, 0.7f, 2f, 0.2f);
        m[CChecker] = CircuitArt.World(new Color(0.05f, 0.05f, 0.055f), null, 1f, 0.3f, 0f, 1f, 0f);
        m[CFence] = CircuitArt.World(Color.white, CircuitArt.Fence, 1f, 0.4f, 0f, 1f, 0f, 0.5f, true, true);
        m[CSteel] = CircuitArt.World(new Color(0.30f, 0.31f, 0.33f), null, 1f, 0.45f, 0f, 1f, 0f, 0.6f);
        m[CPanel] = CircuitArt.World(new Color(0.04f, 0.04f, 0.045f), null, 1f, 0.5f, 0f, 1f, 0f);
        m[CSand] = CircuitArt.World(style.Sand, CircuitArt.Photo(style.SandPhoto), 1.6f, 0.05f, 0f, 1f, 0.5f);
        return m;
    }

    // ------------------------------------------------------------------ circuit meshes

    // Cross-section (game metres; one is about 26 real metres).
    private const float KerbWidth = 0.045f;
    private const float LineWidth = 0.011f;
    private const float KerbHeight = 0.0028f;
    private const float RunOffY = -0.0012f;
    public const float TerrainY = -0.02f;
    private const float VergeWidth = 0.3f;
    private const float SkirtWidth = 0.18f;
    private const float ArmcoTop = 0.028f;
    private const float WallHeight = 0.042f;
    private const float FenceTop = 0.13f;
    private const float TyreHeight = 0.03f;
    private const int ChunkSamples = 220;

    // Per-sample features, worked out once per circuit.
    private bool[] _kerb;
    private sbyte[] _gravelSide;
    private float[] _racingLine;
    private bool[] _wall;
    private MeshRenderer _lights;
    private Material _lampOff;
    private Material _lampOn;

    /// <summary>Distance between two samples of the centre line.</summary>
    public float SampleStep => Length / _count;
    public int Samples => _count;
    public Vector2 CenterAt(int index) => _center[(index % _count + _count) % _count];
    public Vector2 TangentAt(int index) => _tangent[(index % _count + _count) % _count];
    public Vector2 OutwardAt(int index) => _outward[(index % _count + _count) % _count];
    public bool IsInsideLoop(Vector2 point) => InsideLoop(point);
    public int NearestSample(Vector2 position) => NearestIndex(position);

    /// <summary>Circuits: is the point on the asphalt or a kerb (not on grass, gravel or run-off)?</summary>
    public bool OnRoadSurface(Vector2 position, float margin)
    {
        PrepareFeatures();
        var index = NearestIndex(position);
        var lateral = Mathf.Abs(Vector2.Dot(position - _center[index], _outward[index]));
        var edge = _kerb[index] ? RoadHalfWidth + KerbWidth : RoadHalfWidth;
        return lateral <= edge + margin;
    }

    /// <summary>Samples of the start straight (negative = before the line), where the pits and stands go.</summary>
    public void MainStraight(out int from, out int to)
    {
        from = 0;
        while (from > -_count / 2 && RadiusAt(from - 1) > 12f) from--;
        to = 0;
        while (to < _count / 2 && RadiusAt(to + 1) > 12f) to++;
    }

    private void PrepareFeatures()
    {
        if (_kerb != null) return;
        var n = _count;
        var step = SampleStep;
        var signed = new float[n];
        var span = Mathf.Max(1, Mathf.RoundToInt(0.3f / step));
        for (var i = 0; i < n; i++)
            signed[i] = Vector2.SignedAngle(_tangent[(i - span + n) % n], _tangent[(i + span) % n]) * Mathf.Deg2Rad / (2f * span * step);

        // Kerbs through every corner tighter than 80 m, a little beyond both ends.
        _kerb = Dilate(i => _radius[i] < 3.2f, Mathf.RoundToInt(0.4f / step), Mathf.RoundToInt(0.4f / step));
        // Gravel traps on the outside of the slow corners, reaching past the exit.
        var slow = Dilate(i => _radius[i] < 2.0f, Mathf.RoundToInt(0.5f / step), Mathf.RoundToInt(2f / step));
        _gravelSide = new sbyte[n];
        var side = 0;
        // Two laps round, so a trap that runs over the start of the lap still knows its side.
        for (var k = 0; k < n * 2; k++)
        {
            var i = k % n;
            if (!slow[i]) { side = 0; continue; }
            // Outside of a left turn (positive curvature) is the positive lateral side.
            if (Mathf.Abs(signed[i]) > 0.25f) side = signed[i] > 0f ? 1 : -1;
            if (k >= n) _gravelSide[i] = (sbyte)side;
        }

        // Darker rubber where the cars drive: towards the inside at the apexes, smoothed along the lap.
        var raw = new float[n];
        for (var i = 0; i < n; i++)
            raw[i] = -Mathf.Sign(signed[i]) * Mathf.Clamp01(Mathf.Abs(signed[i]) * 1.1f) * RoadHalfWidth * 0.55f;
        _racingLine = BoxSmooth(raw, Mathf.RoundToInt(1.2f / step));

        // Concrete walls and catch fences along the start straight (pit wall on the inside).
        MainStraight(out var from, out var to);
        _wall = new bool[n];
        for (var i = from - 4; i <= to + 4; i++) _wall[(i % n + n) % n] = true;
    }

    private bool[] Dilate(System.Func<int, bool> test, int before, int after)
    {
        var n = _count;
        var result = new bool[n];
        for (var i = 0; i < n; i++)
        {
            if (!test(i)) continue;
            for (var k = -before; k <= after; k++) result[((i + k) % n + n) % n] = true;
        }

        return result;
    }

    private static float[] BoxSmooth(float[] values, int radius)
    {
        var n = values.Length;
        var result = new float[n];
        var sum = 0f;
        for (var k = -radius; k <= radius; k++) sum += values[(k % n + n) % n];
        for (var i = 0; i < n; i++)
        {
            result[i] = sum / (radius * 2 + 1);
            sum += values[(i + radius + 1) % n] - values[((i - radius) % n + n) % n];
        }

        return result;
    }

    private GameObject CreateCircuitVisual(Transform parent)
    {
        PrepareFeatures();
        var root = new GameObject("Circuit " + Layout);
        root.transform.SetParent(parent, false);
        var style = StyleOf(Layout);
        var materials = CircuitMaterials(style);

        // Chunks along the lap, so the camera culls the parts of the circuit behind it. Surfaces
        // only receive shadows; barriers and structures cast them.
        var chunks = Mathf.Max(1, Mathf.CeilToInt(_count / (float)ChunkSamples));
        for (var c = 0; c < chunks; c++)
        {
            var from = c * _count / chunks;
            var to = (c + 1) * _count / chunks;
            var flat = new WorldMesh(CCount);
            var raised = new WorldMesh(CCount);
            BuildSurfaces(flat, from, to, style);
            BuildBarriers(raised, from, to);
            flat.CreateObject("Surface " + c, root.transform, materials, false);
            raised.CreateObject("Barriers " + c, root.transform, materials, true);
        }

        var start = new WorldMesh(CCount);
        var startRaised = new WorldMesh(CCount);
        BuildStartLine(start);
        BuildGantry(startRaised);
        start.CreateObject("Grid", root.transform, materials, false);
        startRaised.CreateObject("Gantry", root.transform, materials, true);
        BuildLights(root.transform);
        return root;
    }

    private Vector3 At(int index, float lateral, float height)
    {
        var i = (index % _count + _count) % _count;
        var p = _center[i] + _outward[i] * lateral;
        return new Vector3(p.x, height, p.y);
    }

    private Vector3 Normal3(int index, float side)
    {
        var o = _outward[(index % _count + _count) % _count] * side;
        return new Vector3(o.x, 0f, o.y);
    }

    private static Color Shade(float value, float occlusion = 1f) => new Color(value, value, value, occlusion);

    /// <summary>Road, lines, kerbs, run-off, gravel, verges and the skirt down to the terrain.</summary>
    private void BuildSurfaces(WorldMesh m, int from, int to, CircuitStyle style)
    {
        const int across = 5;
        var road = new int[across];
        var previousRoad = new int[across];
        var lanes = new float[across];
        for (var k = 0; k < across; k++) lanes[k] = -RoadHalfWidth + LineWidth + k * (RoadHalfWidth - LineWidth) * 2f / (across - 1);

        // Asphalt with the rubbered line, as one ribbon of five vertices across.
        for (var i = from; i <= to; i++)
        {
            var line = _racingLine[i % _count];
            for (var k = 0; k < across; k++)
            {
                var offset = (lanes[k] - line) / (RoadHalfWidth * 0.38f);
                var edge = Mathf.InverseLerp(RoadHalfWidth * 0.6f, RoadHalfWidth, Mathf.Abs(lanes[k]));
                var value = (1f - 0.2f * Mathf.Exp(-offset * offset)) * (1f + 0.06f * edge);
                road[k] = m.Add(At(i, lanes[k], 0f), Vector3.up, Shade(value));
            }

            if (i > from)
                for (var k = 0; k < across - 1; k++) m.Quad(CAsphalt, previousRoad[k], previousRoad[k + 1], road[k + 1], road[k]);
            System.Array.Copy(road, previousRoad, across);
        }

        foreach (var side in new[] { -1f, 1f })
        {
            // White edge line.
            Ribbon(m, from, to, CLine, i => RoadHalfWidth - LineWidth, i => RoadHalfWidth, side, i => 0f, i => 0f, i => Shade(1f));

            // Kerbs: raised red/white blocks of 3 m.
            var block = Mathf.Max(1, Mathf.RoundToInt(0.115f / SampleStep));
            int lastIn = 0, lastOut = 0, lastFoot = 0, lastFace = 0;
            var hasPrevious = false;
            for (var i = from; i <= to; i++)
            {
                var j = i % _count;
                if (!_kerb[j])
                {
                    hasPrevious = false;
                    continue;
                }

                var sub = (i / block) % 2 == 0 ? CKerbRed : CKerbWhite;
                var a = m.Add(At(i, side * RoadHalfWidth, 0f), Vector3.up, Shade(1f));
                var b = m.Add(At(i, side * (RoadHalfWidth + KerbWidth), KerbHeight), Vector3.up, Shade(1f));
                var foot = m.Add(At(i, side * (RoadHalfWidth + KerbWidth), RunOffY), Normal3(i, side), Shade(0.8f, 0.8f));
                var top = m.Add(At(i, side * (RoadHalfWidth + KerbWidth), KerbHeight), Normal3(i, side), Shade(1f));
                if (hasPrevious)
                {
                    m.Quad(sub, lastIn, lastOut, b, a);
                    m.Quad(sub, lastFoot, lastFace, top, foot);
                }

                lastIn = a;
                lastOut = b;
                lastFoot = foot;
                lastFace = top;
                hasPrevious = true;
            }

            // Run-off in two mowing stripes (or gravel / asphalt run-off), the verge behind the
            // barrier, and a skirt down to the terrain. Boundaries move per sample, so the bands
            // stay joined where kerbs and gravel traps start and stop.
            float Edge(int i) => _kerb[i % _count] ? RoadHalfWidth + KerbWidth : RoadHalfWidth;
            float Split(int i) => _gravelSide[i % _count] == (int)side ? Edge(i) + 0.05f : (Edge(i) + RailOffset) * 0.5f;
            var barrier = RailOffset + 0.02f;
            var verge = RailOffset + VergeWidth;
            var paved = style.PavedRunOff ? CRunOff : CGrass;
            // Without a kerb the grass meets the road edge at road height.
            Ribbon(m, from, to, i => paved, Edge, Split, side, i => _kerb[i % _count] ? RunOffY : 0f, i => RunOffY, i => Shade(1.06f));
            Ribbon(m, from, to, i => _gravelSide[i % _count] == (int)side ? CGravel : paved, Split, i => barrier, side,
                i => RunOffY, i => RunOffY, i => Shade(0.93f));
            Ribbon(m, from, to, i => CVerge, i => barrier, i => verge, side, i => RunOffY, i => RunOffY, i => Shade(0.95f));
            Ribbon(m, from, to, i => CVerge, i => verge, i => verge + SkirtWidth, side, i => RunOffY, i => TerrainY - 0.004f, i => Shade(0.95f));
        }
    }

    /// <summary>A band between two lateral offsets (per sample), with one submesh per segment.</summary>
    private void Ribbon(WorldMesh m, int from, int to, int submesh, System.Func<int, float> inner, System.Func<int, float> outer,
        float side, System.Func<int, float> innerY, System.Func<int, float> outerY, System.Func<int, Color> color) =>
        Ribbon(m, from, to, i => submesh, inner, outer, side, innerY, outerY, color);

    private void Ribbon(WorldMesh m, int from, int to, System.Func<int, int> submesh, System.Func<int, float> inner, System.Func<int, float> outer,
        float side, System.Func<int, float> innerY, System.Func<int, float> outerY, System.Func<int, Color> color)
    {
        int previousA = -1, previousB = -1;
        for (var i = from; i <= to; i++)
        {
            var a = m.Add(At(i, side * inner(i), innerY(i)), Vector3.up, color(i));
            var b = m.Add(At(i, side * outer(i), outerY(i)), Vector3.up, color(i));
            if (previousA >= 0) m.Quad(submesh(i - 1), previousA, previousB, b, a);
            previousA = a;
            previousB = b;
        }
    }

    /// <summary>Steel barriers, tyre walls on the outside of the slow corners, walls and fences by the pits.</summary>
    private void BuildBarriers(WorldMesh m, int from, int to)
    {
        var postEvery = Mathf.Max(1, Mathf.RoundToInt(0.16f / SampleStep));
        foreach (var side in new[] { -1f, 1f })
        {
            for (var i = from; i < to; i++)
            {
                var j = i % _count;
                var facing = Normal3(i, -side);
                var distance = i * SampleStep;
                if (_wall[j])
                {
                    // Concrete wall with a catch fence on top.
                    var f0 = At(i, side * (RailOffset - BarrierRadius), 0f);
                    var f1 = At(i + 1, side * (RailOffset - BarrierRadius), 0f);
                    var b0 = At(i, side * (RailOffset + 0.008f), 0f);
                    var b1 = At(i + 1, side * (RailOffset + 0.008f), 0f);
                    var up = Vector3.up * WallHeight;
                    m.Quad(CConcrete, f0, f1, f1 + up, f0 + up, facing, Shade(1f));
                    m.Quad(CConcrete, f0 + up, f1 + up, b1 + up, b0 + up, Vector3.up, Shade(1.05f));
                    m.Quad(CConcrete, b0, b1, b1 + up, b0 + up, -facing, Shade(0.9f));
                    var w0 = At(i, side * RailOffset, WallHeight);
                    var w1 = At(i + 1, side * RailOffset, WallHeight);
                    var top = Vector3.up * (FenceTop - WallHeight);
                    m.Quad(CFence, w0, w1, w1 + top, w0 + top, facing, Shade(1f),
                        new Vector2(distance * 12f, 0f), new Vector2((distance + SampleStep) * 12f, 0f),
                        new Vector2((distance + SampleStep) * 12f, (FenceTop - WallHeight) * 12f), new Vector2(distance * 12f, (FenceTop - WallHeight) * 12f));
                    if (i % (postEvery * 2) == 0) m.Cylinder(CSteel, At(i, side * (RailOffset + 0.003f), WallHeight), FenceTop - WallHeight, 0.0025f, Shade(1f), 6);
                }
                else if (_gravelSide[j] == (int)side)
                {
                    // Tyre wall: two tyres high, banded stacks, in front of the barrier line.
                    var f0 = At(i, side * (RailOffset - BarrierRadius), 0f);
                    var f1 = At(i + 1, side * (RailOffset - BarrierRadius), 0f);
                    var b0 = At(i, side * (RailOffset + 0.012f), 0f);
                    var b1 = At(i + 1, side * (RailOffset + 0.012f), 0f);
                    var up = Vector3.up * TyreHeight;
                    var u0 = distance / 0.12f;
                    var u1 = (distance + SampleStep) / 0.12f;
                    m.Quad(CTyres, f0, f1, f1 + up, f0 + up, facing, Shade(1f), new Vector2(u0, 0f), new Vector2(u1, 0f), new Vector2(u1, 1f), new Vector2(u0, 1f));
                    m.Quad(CTyres, b0, b1, b1 + up, b0 + up, -facing, Shade(0.9f), new Vector2(u0, 0f), new Vector2(u1, 0f), new Vector2(u1, 1f), new Vector2(u0, 1f));
                    m.Quad(CPanel, f0 + up, f1 + up, b1 + up, b0 + up, Vector3.up, Shade(1.4f));
                }
                else
                {
                    // Double steel rail on posts.
                    foreach (var (low, high) in new[] { (0.009f, 0.017f), (0.019f, 0.027f) })
                    {
                        var r0 = At(i, side * (RailOffset - 0.003f), low);
                        var r1 = At(i + 1, side * (RailOffset - 0.003f), low);
                        var h = Vector3.up * (high - low);
                        m.Quad(CRail, r0, r1, r1 + h, r0 + h, facing, Shade(1f));
                    }

                    if (i % postEvery == 0)
                    {
                        var t = _tangent[j];
                        m.Box(CPost, At(i, side * (RailOffset + 0.003f), ArmcoTop * 0.5f), Normal3(i, 1f) * 0.0022f,
                            Vector3.up * (ArmcoTop * 0.5f), new Vector3(t.x, 0f, t.y) * 0.0022f, Shade(1f));
                    }
                }
            }
        }
    }

    /// <summary>Chequered start line and the white boxes of the grid slots.</summary>
    private void BuildStartLine(WorldMesh m)
    {
        const int columns = 12;
        const float height = 0.0012f;
        var cell = RoadHalfWidth * 2f / columns;
        var c = _center[0];
        var t = _tangent[0];
        var o = _outward[0];
        for (var row = 0; row < 2; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var sub = (row + column) % 2 == 0 ? CChecker : CLine;
                var a = -RoadHalfWidth + column * cell;
                m.Quad(sub, Flat3(c, t, o, row * cell, a, height), Flat3(c, t, o, row * cell, a + cell, height),
                    Flat3(c, t, o, (row + 1) * cell, a + cell, height), Flat3(c, t, o, (row + 1) * cell, a, height), Vector3.up, Shade(1f));
            }
        }

        for (var slot = 0; slot < 8; slot++)
        {
            var p = GridPosition(slot);
            var index = NearestIndex(p);
            var tangent = _tangent[index];
            var outward = _outward[index];
            var front = p + tangent * 0.12f;
            // A bar across the slot and two short lines back along its sides.
            m.Quad(CLine, Flat3(front, tangent, outward, 0f, -0.065f, height), Flat3(front, tangent, outward, 0f, 0.065f, height),
                Flat3(front, tangent, outward, 0.009f, 0.065f, height), Flat3(front, tangent, outward, 0.009f, -0.065f, height), Vector3.up, Shade(1f));
            foreach (var edge in new[] { -0.065f, 0.056f })
                m.Quad(CLine, Flat3(front, tangent, outward, -0.06f, edge, height), Flat3(front, tangent, outward, -0.06f, edge + 0.009f, height),
                    Flat3(front, tangent, outward, 0f, edge + 0.009f, height), Flat3(front, tangent, outward, 0f, edge, height), Vector3.up, Shade(1f));
        }
    }

    private static Vector3 Flat3(Vector2 center, Vector2 tangent, Vector2 outward, float along, float lateral, float height)
    {
        var p = center + tangent * along + outward * lateral;
        return new Vector3(p.x, height, p.y);
    }

    /// <summary>The start gantry over the line: two towers, a truss beam and the light panel.</summary>
    private void BuildGantry(WorldMesh m)
    {
        var c = _center[0];
        var t = _tangent[0];
        var o = _outward[0];
        var span = RailOffset + 0.06f;
        var along = new Vector3(t.x, 0f, t.y);
        var across = new Vector3(o.x, 0f, o.y);
        const float beamBottom = 0.24f;
        const float beamTop = 0.275f;
        foreach (var side in new[] { -1f, 1f })
            m.Box(CSteel, Flat3(c, t, o, 0.03f, side * span, beamTop * 0.5f), across * 0.014f, Vector3.up * (beamTop * 0.5f), along * 0.014f, Shade(1f));
        m.Box(CSteel, Flat3(c, t, o, 0.03f, 0f, (beamBottom + beamTop) * 0.5f), across * (span + 0.014f),
            Vector3.up * ((beamTop - beamBottom) * 0.5f), along * 0.012f, Shade(1f), true);
        // Light panel hanging under the beam, facing the grid.
        m.Box(CPanel, Flat3(c, t, o, 0.03f, 0f, beamBottom - 0.026f), across * 0.11f, Vector3.up * 0.026f, along * 0.006f, Shade(1f), true);
        // Banner boards on the beam on both faces.
        m.Box(CKerbRed, Flat3(c, t, o, 0.03f, 0f, beamTop + 0.012f), across * 0.16f, Vector3.up * 0.012f, along * 0.004f, Shade(1f));
    }

    /// <summary>Five start lights on the panel (lit one by one in the countdown, see SetStartLights).</summary>
    private void BuildLights(Transform parent)
    {
        var m = new WorldMesh(5);
        var c = _center[0];
        var t = _tangent[0];
        var o = _outward[0];
        var facing = new Vector3(-t.x, 0f, -t.y);
        for (var k = 0; k < 5; k++)
        {
            var lateral = (k - 2) * 0.04f;
            var size = 0.012f;
            var y = 0.24f - 0.026f;
            m.Quad(k, Flat3(c, t, o, 0.0235f, lateral - size, y - size), Flat3(c, t, o, 0.0235f, lateral + size, y - size),
                Flat3(c, t, o, 0.0235f, lateral + size, y + size), Flat3(c, t, o, 0.0235f, lateral - size, y + size), facing, Shade(1f));
        }

        _lampOff = CircuitArt.World(new Color(0.16f, 0.03f, 0.03f), null, 1f, 0.7f, 0f, 1f, 0f);
        _lampOn = CircuitArt.World(new Color(0.5f, 0.05f, 0.04f), null, 1f, 0.7f, 0f, 1f, 0f, 0f, false, false, 0f, new Color(1.6f, 0.1f, 0.06f));
        var lights = m.CreateObject("Start Lights", parent, new[] { _lampOff, _lampOff, _lampOff, _lampOff, _lampOff }, false);
        _lights = lights.GetComponent<MeshRenderer>();
    }

    /// <summary>Lights the first `count` of the five start lights (0 = all off, the start).</summary>
    public void SetStartLights(int count)
    {
        if (_lights == null) return;
        var materials = _lights.sharedMaterials;
        var changed = false;
        for (var k = 0; k < materials.Length; k++)
        {
            var wanted = k < count ? _lampOn : _lampOff;
            if (materials[k] == wanted) continue;
            materials[k] = wanted;
            changed = true;
        }

        if (changed) _lights.sharedMaterials = materials;
    }

    /// <summary>
    /// Moves the circuit so the origin of the play area is the middle of its biggest open infield
    /// (the spot inside the loop farthest from the road): the battle arena and the paddock go there.
    /// </summary>
    private void CenterOnInfield()
    {
        var min = new Vector2(float.MaxValue, float.MaxValue);
        var max = new Vector2(float.MinValue, float.MinValue);
        foreach (var point in _center)
        {
            min = Vector2.Min(min, point);
            max = Vector2.Max(max, point);
        }

        var best = Vector2.zero;
        var bestClearance = -1f;
        const float step = 0.25f;
        for (var y = min.y; y <= max.y; y += step)
        {
            for (var x = min.x; x <= max.x; x += step)
            {
                var p = new Vector2(x, y);
                if (!InsideLoop(p)) continue;
                var clearance = float.MaxValue;
                for (var i = 0; i < _count; i += 3) clearance = Mathf.Min(clearance, (p - _center[i]).sqrMagnitude);
                if (clearance <= bestClearance) continue;
                bestClearance = clearance;
                best = p;
            }
        }

        for (var i = 0; i < _count; i++) _center[i] -= best;
        InfieldClearance = Mathf.Sqrt(Mathf.Max(0f, bestClearance)) - RailOffset - BarrierRadius;
    }

    /// <summary>Circuits: open ground between the origin and the nearest barrier (battle arena check).</summary>
    public float InfieldClearance { get; private set; }

    /// <summary>Winding-number test: is the point inside the closed centre line?</summary>
    private bool InsideLoop(Vector2 p)
    {
        var winding = 0;
        for (var i = 0; i < _count; i++)
        {
            var a = _center[i];
            var b = _center[(i + 1) % _count];
            var side = (b.x - a.x) * (p.y - a.y) - (p.x - a.x) * (b.y - a.y);
            if (a.y <= p.y)
            {
                if (b.y > p.y && side > 0f) winding++;
            }
            else if (b.y <= p.y && side < 0f)
            {
                winding--;
            }
        }

        return winding != 0;
    }

    private static Vector3[] Scaled(float scale, Vector3[] corners)
    {
        for (var i = 0; i < corners.Length; i++) corners[i] *= scale;
        return corners;
    }
}
