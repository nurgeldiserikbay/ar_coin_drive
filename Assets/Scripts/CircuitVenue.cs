using System.Collections.Generic;
using UnityEngine;

/// <summary>The places you can drive without AR: three full-size circuits.</summary>
public enum GameLocation { Forest, Desert, Coast }

/// <summary>What the game needs to know about the venue it is in.</summary>
public sealed class VenueInfo
{
    public readonly List<WorldObstacle> Obstacles = new List<WorldObstacle>();
    /// <summary>Trackside TV camera platforms (world positions).</summary>
    public readonly List<Vector3> TvSpots = new List<Vector3>();
    public Rect Bounds;
    public VenueLook Look;
    public float FarClip = 160f;
    public float ShadowDistance = 7f;
}

/// <summary>
/// Builds a circuit venue around its track: rolling terrain, the tree line or mesas on the horizon,
/// trees, the pit building and pit lane, a covered grandstand full of spectators, the paddock with
/// team trucks (where the battle arena sits), and the sea at Bayside. Everything is a handful of
/// merged meshes, built once when the venue loads.
/// </summary>
public static class CircuitVenue
{
    public static readonly string[] Names = { "PINE VALLEY", "RED MESA", "BAYSIDE" };
    public static readonly string[] Blurbs =
    {
        "Through a pine forest: fast sweepers, a long straight and a tight hairpin.",
        "In the desert: long straights and heavy braking into the hairpins.",
        "By the sea: a chicane on the waterfront, then a twisty back section."
    };

    public static TrackLayout CircuitOf(GameLocation location) => RaceTrack.FirstCircuit + (int)location;

    private static readonly List<Object> Created = new List<Object>();

    /// <summary>Frees the meshes of the last venue (they outlive their game objects).</summary>
    public static void Release()
    {
        foreach (var item in Created)
            if (item != null) Object.Destroy(item);
        Created.Clear();
    }

    public static VenueLook LookOf(GameLocation location)
    {
        switch (location)
        {
            case GameLocation.Desert:
                return new VenueLook
                {
                    Zenith = new Color(0.30f, 0.50f, 0.84f), Horizon = new Color(0.86f, 0.82f, 0.74f), Haze = new Color(0.84f, 0.78f, 0.68f),
                    Ground = new Color(0.42f, 0.30f, 0.22f), SunColor = new Color(1f, 0.93f, 0.80f), SunIntensity = 1.22f,
                    SunDirection = new Vector3(0.52f, -0.58f, 0.63f).normalized,
                    AmbientSky = new Color(0.50f, 0.56f, 0.68f), AmbientEquator = new Color(0.56f, 0.50f, 0.42f), AmbientGround = new Color(0.36f, 0.26f, 0.19f),
                    CloudCover = 0.66f, CloudShade = new Color(0.80f, 0.78f, 0.78f), FogStart = 22f, FogEnd = 140f
                };
            case GameLocation.Coast:
                return new VenueLook
                {
                    Zenith = new Color(0.20f, 0.44f, 0.84f), Horizon = new Color(0.74f, 0.84f, 0.93f), Haze = new Color(0.70f, 0.79f, 0.88f),
                    Ground = new Color(0.22f, 0.27f, 0.20f), SunColor = new Color(1f, 0.97f, 0.91f), SunIntensity = 1.18f,
                    SunDirection = new Vector3(-0.30f, -0.60f, 0.74f).normalized,
                    AmbientSky = new Color(0.44f, 0.55f, 0.72f), AmbientEquator = new Color(0.44f, 0.48f, 0.50f), AmbientGround = new Color(0.20f, 0.22f, 0.17f),
                    CloudCover = 0.55f, FogStart = 20f, FogEnd = 150f
                };
            default:
                return new VenueLook();
        }
    }

    public static VenueInfo Build(Transform parent, GameLocation location)
    {
        var track = RaceTrack.Get(CircuitOf(location), TrackSize.XL);
        var info = new VenueInfo { Bounds = track.Bounds, Look = LookOf(location) };
        var center = track.Bounds.center;
        var horizon = Mathf.Max(track.Bounds.width, track.Bounds.height) * 0.5f + 22f;
        var context = new Site(track, location, center, horizon);

        BuildStructures(parent, context);
        BuildTerrain(parent, context);
        BuildHorizon(parent, context);
        BuildTrees(parent, context);
        if (location == GameLocation.Coast) BuildSea(parent, context);
        AddTvSpots(info, track);
        info.Obstacles.AddRange(context.Obstacles);
        return info;
    }

    /// <summary>Everything the builders share: the track, the venue and the areas kept clear.</summary>
    private sealed class Site
    {
        public readonly RaceTrack Track;
        public readonly GameLocation Location;
        public readonly Vector2 Center;
        public readonly float Horizon;
        public readonly List<(Vector2 a, Vector2 b, float halfWidth)> Clear = new List<(Vector2, Vector2, float)>();
        public readonly List<WorldObstacle> Obstacles = new List<WorldObstacle>();

        /// <summary>A solid block between two points on the ground (a building along the straight).</summary>
        public void AddBlock(Vector2 a, Vector2 b, float halfWidth)
        {
            var along = b - a;
            var angle = Mathf.Atan2(along.x, along.y) * Mathf.Rad2Deg;
            Obstacles.Add(WorldObstacle.Box((a + b) * 0.5f, new Vector2(halfWidth, along.magnitude * 0.5f), angle));
        }
        public readonly float SeaLine;

        public Site(RaceTrack track, GameLocation location, Vector2 center, float horizon)
        {
            Track = track;
            Location = location;
            Center = center;
            Horizon = horizon;
            SeaLine = location == GameLocation.Coast ? track.Bounds.yMin + 2.2f : float.MinValue;
        }

        /// <summary>Ground height: flat by the track, the paddock and the buildings, rolling hills beyond.</summary>
        public float Height(Vector2 p)
        {
            var fromTrack = Track.DistanceToCenterLine(p);
            var flat = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(Track.RailOffset + 1.4f, Track.RailOffset + 7f, fromTrack));
            flat *= Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(4f, 8f, p.magnitude));
            foreach (var zone in Clear) flat *= Mathf.InverseLerp(zone.halfWidth, zone.halfWidth + 2f, DistanceToSegment(p, zone.a, zone.b));
            var scale = Location == GameLocation.Desert ? 0.9f : 2.2f;
            var hills = Mathf.Max(0f, CircuitArt.Fbm(p.x * 0.012f + 0.5f, p.y * 0.012f + 0.5f, 4, 3, 191) - 0.38f) * scale * 2.5f;
            var rise = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(Horizon * 0.55f, Horizon, (p - Center).magnitude)) * (Location == GameLocation.Desert ? 0.6f : 1.6f);
            var height = RaceTrack.TerrainY + flat * (hills + rise);
            if (p.y < SeaLine + 1.2f) height = Mathf.Lerp(height, -0.16f, Mathf.InverseLerp(SeaLine + 1.2f, SeaLine - 0.4f, p.y));
            return height;
        }

        public bool IsClear(Vector2 p, float margin)
        {
            foreach (var zone in Clear)
                if (DistanceToSegment(p, zone.a, zone.b) < zone.halfWidth + margin) return false;
            return true;
        }
    }

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        var t = ab.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude) : 0f;
        return (p - (a + ab * t)).magnitude;
    }

    private static Color Shade(float value, float occlusion = 1f) => new Color(value, value, value, occlusion);

    private static GameObject Create(WorldMesh mesh, string name, Transform parent, Material[] materials, bool shadows)
    {
        var go = mesh.CreateObject(name, parent, materials, shadows);
        Created.Add(go.GetComponent<MeshFilter>().sharedMesh);
        return go;
    }

    // ------------------------------------------------------------------ terrain

    private static void BuildTerrain(Transform parent, Site site)
    {
        const int cells = 84;
        var half = site.Horizon + 6f;
        var mesh = new WorldMesh(2);
        var size = cells + 1;
        var index = new int[size * size];
        var sand = new bool[size * size];
        var heights = new float[size * size];
        var cell = half * 2f / cells;
        for (var z = 0; z <= cells; z++)
            for (var x = 0; x <= cells; x++)
                heights[z * size + x] = site.Height(site.Center + new Vector2(-half + x * cell, -half + z * cell));

        for (var z = 0; z <= cells; z++)
        {
            for (var x = 0; x <= cells; x++)
            {
                var p = site.Center + new Vector2(-half + x * cell, -half + z * cell);
                var y = heights[z * size + x];
                // Normal from the slopes to the neighbouring grid points.
                var dx = heights[z * size + Mathf.Min(x + 1, cells)] - heights[z * size + Mathf.Max(x - 1, 0)];
                var dz = heights[Mathf.Min(z + 1, cells) * size + x] - heights[Mathf.Max(z - 1, 0) * size + x];
                var normal = new Vector3(-dx, cell * 2f, -dz).normalized;
                var patch = 0.86f + 0.26f * CircuitArt.Fbm(p.x * 0.03f + 0.3f, p.y * 0.03f + 0.7f, 4, 3, 201);
                index[z * size + x] = mesh.Add(new Vector3(p.x, y, p.y), normal, new Vector2(p.x, p.y), Shade(patch));
                sand[z * size + x] = p.y < site.SeaLine + 1.0f;
            }
        }

        for (var z = 0; z < cells; z++)
        {
            for (var x = 0; x < cells; x++)
            {
                var a = z * (cells + 1) + x;
                var b = a + 1;
                var c = a + cells + 2;
                var d = a + cells + 1;
                var sub = sand[a] || sand[b] || sand[c] || sand[d] ? 1 : 0;
                mesh.Quad(sub, index[a], index[d], index[c], index[b]);
            }
        }

        Create(mesh, "Terrain", parent, TerrainMaterials(site.Location), false);
    }

    private static Material[] TerrainMaterials(GameLocation location)
    {
        var style = RaceTrack.StyleOf(CircuitOf(location));
        var ground = location == GameLocation.Desert
            ? CircuitArt.World(new Color(1.25f, 1.12f, 1.02f), CircuitArt.Photo("RedSand"), 0.9f, 0.04f, 0f, 1f, 0.6f)
            : CircuitArt.World(style.Verge * 0.95f, CircuitArt.Photo("Grass"), 1.4f, 0.05f, 1f, 1.9f, 0.7f);
        var beach = CircuitArt.World(new Color(1.15f, 1.1f, 1.0f), CircuitArt.Photo("Sand"), 1.2f, 0.06f, 0f, 1f, 0.5f);
        return new[] { ground, beach };
    }

    // ------------------------------------------------------------------ horizon

    /// <summary>A ring of distant tree line (or table mountains) that hides the edge of the world.</summary>
    private static void BuildHorizon(Transform parent, Site site)
    {
        const int segments = 120;
        var desert = site.Location == GameLocation.Desert;
        var height = desert ? 7f : 2.6f;
        var mesh = new WorldMesh(1);
        var tiles = desert ? 5f : 9f;
        for (var s = 0; s < segments; s++)
        {
            var a0 = s * Mathf.PI * 2f / segments;
            var a1 = (s + 1) * Mathf.PI * 2f / segments;
            var p0 = site.Center + new Vector2(Mathf.Cos(a0), Mathf.Sin(a0)) * site.Horizon;
            var p1 = site.Center + new Vector2(Mathf.Cos(a1), Mathf.Sin(a1)) * site.Horizon;
            if (p0.y < site.SeaLine + 3f || p1.y < site.SeaLine + 3f) continue; // open sea
            var y0 = site.Height(p0) - 0.3f;
            var y1 = site.Height(p1) - 0.3f;
            var inward = -new Vector3(Mathf.Cos((a0 + a1) * 0.5f), 0f, Mathf.Sin((a0 + a1) * 0.5f));
            var u0 = s * tiles / segments;
            var u1 = (s + 1) * tiles / segments;
            mesh.Quad(0, new Vector3(p0.x, y0, p0.y), new Vector3(p1.x, y1, p1.y), new Vector3(p1.x, y1 + height, p1.y), new Vector3(p0.x, y0 + height, p0.y),
                inward, Shade(1f), new Vector2(u0, 0f), new Vector2(u1, 0f), new Vector2(u1, 1f), new Vector2(u0, 1f));
        }

        var material = desert
            ? CircuitArt.World(Color.Lerp(Color.white, LookOf(GameLocation.Desert).Haze, 0.25f), CircuitArt.Mesas, 1f, 0f, 0f, 1f, 0f, 0f, true, false, 1f)
            : CircuitArt.World(new Color(0.85f, 0.92f, 0.9f), CircuitArt.TreeLine, 1f, 0f, 0f, 1f, 0f, 0f, true, false, 1f);
        Create(mesh, "Horizon", parent, new[] { material }, false);
    }

    // ------------------------------------------------------------------ trees

    private static void BuildTrees(Transform parent, Site site)
    {
        var track = site.Track;
        // Submeshes: 0 pines / palms, 1 round trees, 2 bushes.
        var mesh = new WorldMesh(3);
        var random = new System.Random(1234 + (int)site.Location);
        var keepOut = track.RailOffset + 0.85f;
        var spacing = site.Location == GameLocation.Forest ? 0.75f : 0.95f;
        var reach = site.Horizon - 3f;
        var count = 0;
        for (var z = -reach; z <= reach; z += spacing)
        {
            for (var x = -reach; x <= reach; x += spacing)
            {
                var p = site.Center + new Vector2(x, z) + new Vector2((float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f) * spacing;
                if ((p - site.Center).magnitude > reach) continue;
                if (p.y < site.SeaLine + 1.6f) continue;
                if (p.magnitude < 6f) continue; // the paddock
                var fromTrack = track.DistanceToCenterLine(p);
                if (fromTrack < keepOut || !site.IsClear(p, 0.6f)) continue;

                // Woods in clusters along the circuit; far away only a few (the tree line on the
                // horizon does the rest), so the count stays low enough for phones.
                var density = CircuitArt.Fbm(p.x * 0.05f + 0.2f, p.y * 0.05f + 0.6f, 4, 3, 211);
                var near = Mathf.InverseLerp(keepOut, keepOut + 3f, fromTrack);
                var far = Mathf.InverseLerp(10f, 16f, fromTrack);
                if ((float)random.NextDouble() < far * 0.85f) continue;
                float threshold;
                switch (site.Location)
                {
                    case GameLocation.Desert: threshold = 0.66f; break;
                    case GameLocation.Coast: threshold = 0.55f; break;
                    default: threshold = 0.40f; break;
                }

                if (density < threshold + (1f - near) * 0.15f) continue;
                var ground = site.Height(p);
                var pick = (float)random.NextDouble();
                int sub;
                float height;
                float width;
                switch (site.Location)
                {
                    case GameLocation.Desert:
                        if (pick < 0.85f) { sub = 2; height = 0.05f + 0.05f * (float)random.NextDouble(); width = height * 2.2f; }
                        else { sub = 0; height = 0.42f + 0.2f * (float)random.NextDouble(); width = height * 0.6f; }
                        break;
                    case GameLocation.Coast:
                        if (pick < 0.35f) { sub = 0; height = 0.45f + 0.25f * (float)random.NextDouble(); width = height * 0.6f; }
                        else { sub = 1; height = 0.35f + 0.3f * (float)random.NextDouble(); width = height * 1.0f; }
                        break;
                    default:
                        if (pick < 0.8f) { sub = 0; height = 0.55f + 0.45f * (float)random.NextDouble(); width = height * 0.42f; }
                        else { sub = 1; height = 0.4f + 0.3f * (float)random.NextDouble(); width = height * 0.95f; }
                        break;
                }

                if (count >= 2600) continue;
                AddCard(mesh, sub, new Vector3(p.x, ground - 0.01f, p.y), width, height, (float)random.NextDouble() * 180f,
                    0.85f + 0.3f * (float)random.NextDouble());
                count++;
            }
        }

        var palm = site.Location != GameLocation.Forest;
        var materials = new[]
        {
            CircuitArt.World(Color.white, palm ? CircuitArt.Palm : CircuitArt.Pine, 1f, 0.05f, 0f, 1f, 0f, 0f, true, true, 0.55f),
            CircuitArt.World(Color.white, CircuitArt.Broadleaf, 1f, 0.05f, 0f, 1f, 0f, 0f, true, true, 0.55f),
            CircuitArt.World(Color.white, CircuitArt.Bush, 1f, 0.03f, 0f, 1f, 0f, 0f, true, true, 0.6f)
        };
        Create(mesh, "Trees", parent, materials, true);
    }

    /// <summary>Two crossed cards; normals bulge out from the crown so the tree lights like a volume.</summary>
    private static void AddCard(WorldMesh mesh, int sub, Vector3 foot, float width, float height, float yaw, float tint)
    {
        var crown = foot + Vector3.up * (height * 0.6f);
        for (var k = 0; k < 2; k++)
        {
            var angle = (yaw + k * 90f) * Mathf.Deg2Rad;
            var across = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * (width * 0.5f);
            var up = Vector3.up * height;
            var corners = new[] { foot - across, foot + across, foot + across + up, foot - across + up };
            var uvs = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f) };
            var ids = new int[4];
            for (var c = 0; c < 4; c++)
            {
                var normal = (corners[c] - crown).normalized + Vector3.up * 0.6f;
                // Lower leaves sit in the crown's shade.
                var occlusion = c < 2 ? 0.75f : 1f;
                ids[c] = mesh.Add(corners[c], normal.normalized, uvs[c], new Color(tint, tint, tint, occlusion));
            }

            mesh.Triangle(sub, ids[0], ids[1], ids[2]);
            mesh.Triangle(sub, ids[0], ids[2], ids[3]);
        }
    }

    // ------------------------------------------------------------------ buildings

    // Submeshes of the buildings.
    private const int BConcrete = 0;
    private const int BGlass = 1;
    private const int BDark = 2;
    private const int BRoof = 3;
    private const int BCrowd = 4;
    private const int BSteel = 5;
    private const int BPaint = 6;
    private const int BAsphalt = 7;
    private const int BWhite = 8;
    private const int BTruckA = 9;
    private const int BTruckB = 10;
    private const int BTruckC = 11;
    private const int BCount = 12;

    private static void BuildStructures(Transform parent, Site site)
    {
        var track = site.Track;
        var mesh = new WorldMesh(BCount);
        var ground = new WorldMesh(BCount);
        track.MainStraight(out var from, out var to);
        var step = track.SampleStep;
        // Pits on the inside of the loop, the grandstand opposite.
        var probe = track.CenterAt(0) + track.OutwardAt(0) * 2f;
        var pitSide = track.IsInsideLoop(probe) ? 1f : -1f;

        var pitFrom = Mathf.Max(from + 4, -Mathf.RoundToInt(3.2f / step));
        var pitTo = Mathf.Min(to - 4, Mathf.RoundToInt(2.4f / step));
        BuildPits(mesh, ground, site, pitSide, pitFrom, pitTo);
        var standFrom = Mathf.Max(from + 4, -Mathf.RoundToInt(2.6f / step));
        var standTo = Mathf.Min(to - 4, Mathf.RoundToInt(2.2f / step));
        BuildGrandstand(mesh, site, -pitSide, standFrom, standTo);
        BuildPaddock(mesh, ground, site);

        var concrete = CircuitArt.Photo("Concrete");
        var materials = new Material[BCount];
        materials[BConcrete] = CircuitArt.World(new Color(0.86f, 0.86f, 0.85f), concrete, 1.6f, 0.12f, 0.8f, 2.1f, 0.15f);
        materials[BGlass] = CircuitArt.World(new Color(0.10f, 0.14f, 0.18f), null, 1f, 0.92f, 0f, 1f, 0f, 0.1f);
        materials[BDark] = CircuitArt.World(new Color(0.07f, 0.075f, 0.08f), null, 1f, 0.2f, 0f, 1f, 0f);
        materials[BRoof] = CircuitArt.World(new Color(0.55f, 0.57f, 0.60f), null, 1f, 0.45f, 0f, 1f, 0f, 0.5f);
        materials[BCrowd] = CircuitArt.World(Color.white, CircuitArt.Crowd, 1f, 0.05f, 0f, 1f, 0f);
        materials[BSteel] = CircuitArt.World(new Color(0.40f, 0.41f, 0.43f), null, 1f, 0.4f, 0f, 1f, 0f, 0.6f);
        materials[BPaint] = CircuitArt.World(new Color(0.72f, 0.10f, 0.08f), null, 1f, 0.35f, 0f, 1f, 0f);
        materials[BAsphalt] = CircuitArt.World(new Color(2.3f, 2.3f, 2.35f), CircuitArt.Photo("Asphalt"), 5.5f, 0.25f, 0.6f, 1f, 0.3f);
        materials[BWhite] = CircuitArt.World(new Color(0.92f, 0.92f, 0.91f), concrete, 1.6f, 0.3f, 1f, 2.1f, 0.05f);
        materials[BTruckA] = CircuitArt.World(new Color(0.09f, 0.12f, 0.22f), null, 1f, 0.7f, 0f, 1f, 0f, 0.3f);
        materials[BTruckB] = CircuitArt.World(new Color(0.85f, 0.85f, 0.86f), null, 1f, 0.7f, 0f, 1f, 0f, 0.2f);
        materials[BTruckC] = CircuitArt.World(new Color(0.62f, 0.08f, 0.07f), null, 1f, 0.7f, 0f, 1f, 0f, 0.3f);
        Create(mesh, "Buildings", parent, materials, true);
        Create(ground, "Paved Areas", parent, materials, false);
    }

    private static Vector3 Point(RaceTrack track, int index, float lateral, float height)
    {
        var p = track.CenterAt(index) + track.OutwardAt(index) * lateral;
        return new Vector3(p.x, height, p.y);
    }

    /// <summary>Pit lane behind the pit wall and the pit building with its garages and glass upper floor.</summary>
    private static void BuildPits(WorldMesh mesh, WorldMesh ground, Site site, float side, int from, int to)
    {
        var track = site.Track;
        var rail = track.RailOffset;
        const float laneHeight = 0.0004f;
        var front = rail + 0.5f;
        var back = rail + 1.05f;
        const float height = 0.3f;
        for (var i = from; i < to; i++)
        {
            // Pit lane asphalt and the white line along it.
            ground.Quad(BAsphalt, Point(track, i, side * (rail + 0.02f), laneHeight), Point(track, i + 1, side * (rail + 0.02f), laneHeight),
                Point(track, i + 1, side * front, laneHeight), Point(track, i, side * front, laneHeight), Vector3.up, Shade(1f));
            ground.Quad(BWhite, Point(track, i, side * (rail + 0.2f), laneHeight * 2f), Point(track, i + 1, side * (rail + 0.2f), laneHeight * 2f),
                Point(track, i + 1, side * (rail + 0.21f), laneHeight * 2f), Point(track, i, side * (rail + 0.21f), laneHeight * 2f), Vector3.up, Shade(1f));

            var facing = new Vector3(track.OutwardAt(i).x, 0f, track.OutwardAt(i).y) * -side;
            var garage = (i - from) % 3 != 2;
            // Ground floor: garage doors (dark openings) between concrete piers.
            mesh.Quad(garage ? BDark : BConcrete, Point(track, i, side * front, 0f), Point(track, i + 1, side * front, 0f),
                Point(track, i + 1, side * front, 0.12f), Point(track, i, side * front, 0.12f), facing, Shade(1f, garage ? 0.6f : 1f));
            mesh.Quad(BConcrete, Point(track, i, side * front, 0.12f), Point(track, i + 1, side * front, 0.12f),
                Point(track, i + 1, side * front, 0.15f), Point(track, i, side * front, 0.15f), facing, Shade(1f));
            // Upper floor: a band of tinted glass under a white fascia.
            mesh.Quad(BGlass, Point(track, i, side * (front + 0.03f), 0.15f), Point(track, i + 1, side * (front + 0.03f), 0.15f),
                Point(track, i + 1, side * (front + 0.03f), 0.25f), Point(track, i, side * (front + 0.03f), 0.25f), facing, Shade(1f));
            mesh.Quad(BWhite, Point(track, i, side * (front - 0.04f), 0.25f), Point(track, i + 1, side * (front - 0.04f), 0.25f),
                Point(track, i + 1, side * (front - 0.04f), height), Point(track, i, side * (front - 0.04f), height), facing, Shade(1f));
            // Roof overhang and the back wall.
            mesh.Quad(BRoof, Point(track, i, side * (front - 0.04f), height), Point(track, i + 1, side * (front - 0.04f), height),
                Point(track, i + 1, side * back, height), Point(track, i, side * back, height), Vector3.up, Shade(1f));
            mesh.Quad(BConcrete, Point(track, i, side * back, 0f), Point(track, i + 1, side * back, 0f),
                Point(track, i + 1, side * back, height), Point(track, i, side * back, height), -facing, Shade(0.9f));
            mesh.Quad(BConcrete, Point(track, i, side * (front - 0.04f), 0.25f), Point(track, i + 1, side * (front - 0.04f), 0.25f),
                Point(track, i + 1, side * (front + 0.03f), 0.25f), Point(track, i, side * (front + 0.03f), 0.25f), Vector3.down, Shade(0.8f, 0.7f));
        }

        // End walls.
        foreach (var (index, sign) in new[] { (from, -1f), (to, 1f) })
        {
            var t = track.TangentAt(index);
            var normal = new Vector3(t.x, 0f, t.y) * sign;
            mesh.Quad(BConcrete, Point(track, index, side * front, 0f), Point(track, index, side * back, 0f),
                Point(track, index, side * back, height), Point(track, index, side * front, height), normal, Shade(0.95f));
        }

        site.Clear.Add((track.CenterAt(from) + track.OutwardAt(from) * side * (rail + 0.8f), track.CenterAt(to) + track.OutwardAt(to) * side * (rail + 0.8f), 0.6f));
        site.AddBlock(track.CenterAt(from) + track.OutwardAt(from) * side * ((front + back) * 0.5f),
            track.CenterAt(to) + track.OutwardAt(to) * side * ((front + back) * 0.5f), (back - front) * 0.5f);
    }

    /// <summary>A covered grandstand: seating rows full of spectators rising away from the track.</summary>
    private static void BuildGrandstand(WorldMesh mesh, Site site, float side, int from, int to)
    {
        var track = site.Track;
        var rail = track.RailOffset;
        var front = rail + 0.32f;
        var depth = 0.75f;
        const float frontHeight = 0.04f;
        const float topHeight = 0.36f;
        const float roofHeight = 0.48f;
        var step = track.SampleStep;
        for (var i = from; i < to; i++)
        {
            var facing = new Vector3(track.OutwardAt(i).x, 0f, track.OutwardAt(i).y) * -side;
            var slope = (Vector3.up * depth + facing * (topHeight - frontHeight)).normalized;
            var u0 = (i - from) * step / 1.37f;
            var u1 = (i + 1 - from) * step / 1.37f;
            var rows = Mathf.Sqrt(depth * depth + (topHeight - frontHeight) * (topHeight - frontHeight)) / 0.25f;
            mesh.Quad(BCrowd, Point(track, i, side * front, frontHeight), Point(track, i + 1, side * front, frontHeight),
                Point(track, i + 1, side * (front + depth), topHeight), Point(track, i, side * (front + depth), topHeight), slope, Shade(1f, 0.9f),
                new Vector2(u0, 0f), new Vector2(u1, 0f), new Vector2(u1, rows), new Vector2(u0, rows));
            // Front wall (advertising red), back wall, roof.
            mesh.Quad(BPaint, Point(track, i, side * front, 0f), Point(track, i + 1, side * front, 0f),
                Point(track, i + 1, side * front, frontHeight), Point(track, i, side * front, frontHeight), facing, Shade(1f));
            mesh.Quad(BConcrete, Point(track, i, side * (front + depth), 0f), Point(track, i + 1, side * (front + depth), 0f),
                Point(track, i + 1, side * (front + depth), roofHeight), Point(track, i, side * (front + depth), roofHeight), -facing, Shade(0.85f));
            mesh.Quad(BRoof, Point(track, i, side * (front - 0.06f), roofHeight - 0.02f), Point(track, i + 1, side * (front - 0.06f), roofHeight - 0.02f),
                Point(track, i + 1, side * (front + depth), roofHeight), Point(track, i, side * (front + depth), roofHeight), Vector3.up, Shade(1f));
            mesh.Quad(BRoof, Point(track, i, side * (front - 0.06f), roofHeight - 0.02f), Point(track, i + 1, side * (front - 0.06f), roofHeight - 0.02f),
                Point(track, i + 1, side * (front + depth), roofHeight), Point(track, i, side * (front + depth), roofHeight), Vector3.down, Shade(0.7f, 0.6f));
            if ((i - from) % 8 == 0)
                mesh.Cylinder(BSteel, Point(track, i, side * (front - 0.02f), 0f), roofHeight - 0.02f, 0.006f, Shade(1f), 6);
        }

        foreach (var (index, sign) in new[] { (from, -1f), (to, 1f) })
        {
            var t = track.TangentAt(index);
            var normal = new Vector3(t.x, 0f, t.y) * sign;
            mesh.Quad(BConcrete, Point(track, index, side * front, 0f), Point(track, index, side * (front + depth), 0f),
                Point(track, index, side * (front + depth), topHeight), Point(track, index, side * front, frontHeight), normal, Shade(0.95f));
        }

        site.Clear.Add((track.CenterAt(from) + track.OutwardAt(from) * side * (front + depth * 0.5f), track.CenterAt(to) + track.OutwardAt(to) * side * (front + depth * 0.5f), 0.6f));
        site.AddBlock(track.CenterAt(from) + track.OutwardAt(from) * side * (front + depth * 0.5f),
            track.CenterAt(to) + track.OutwardAt(to) * side * (front + depth * 0.5f), depth * 0.5f);
    }

    /// <summary>The paddock in the infield: a concrete apron (the battle arena sits on it) and team trucks.</summary>
    private static void BuildPaddock(WorldMesh mesh, WorldMesh ground, Site site)
    {
        const float half = 2.4f;
        const float y = -0.004f;
        ground.Quad(BConcrete, new Vector3(-half, y, -half), new Vector3(half, y, -half), new Vector3(half, y, half), new Vector3(-half, y, half), Vector3.up, Shade(0.95f));
        // Team transporters parked in a row along one side of the apron, cabs towards the arena.
        var colors = new[] { BTruckA, BTruckB, BTruckC, BTruckB, BTruckA, BTruckC };
        for (var k = 0; k < colors.Length; k++)
        {
            var x = -half + 0.4f + k * 0.78f;
            var z = half + 0.35f;
            if (site.Track.DistanceToCenterLine(new Vector2(x, z)) < site.Track.RailOffset + 0.8f) continue;
            BuildTruck(mesh, new Vector2(x, z), colors[k], colors[k] == BTruckB ? BTruckC : BTruckB);
            site.Obstacles.Add(WorldObstacle.Box(new Vector2(x, z - 0.044f), new Vector2(0.052f, 0.36f)));
            // Tyre stacks under the awning.
            site.Obstacles.Add(WorldObstacle.Box(new Vector2(x + 0.078f, z + 0.06f), new Vector2(0.016f, 0.05f)));
        }

        site.Clear.Add((new Vector2(-half, 0f), new Vector2(half, 0f), half + 0.8f));
    }

    /// <summary>
    /// A race team's transporter (sizes in real metres, cab towards -z): tractor unit with windscreen,
    /// grille and lights, a box trailer with a livery band and three axles, and a side awning on +x
    /// with tyre stacks under it.
    /// </summary>
    private static void BuildTruck(WorldMesh mesh, Vector2 at, int paint, int stripe)
    {
        const float m = 1f / RaceTrack.WorldScale;
        Vector3 P(float x, float y, float z) => new Vector3(at.x + x * m, y * m, at.y + z * m);
        Vector3 X(float h) => new Vector3(h * m, 0f, 0f);
        Vector3 Y(float h) => new Vector3(0f, h * m, 0f);
        Vector3 Z(float h) => new Vector3(0f, 0f, h * m);
        var lit = Shade(1f);

        // Trailer: 15.6 m long, 2.55 m wide, floor at 1.15 m, roof at 4 m.
        mesh.Box(paint, P(0f, 2.575f, 0.3f), X(1.275f), Y(1.425f), Z(7.8f), lit);
        mesh.Box(stripe, P(0f, 1.62f, 0.3f), X(1.29f), Y(0.16f), Z(7.815f), lit);
        mesh.Box(stripe, P(0f, 1.98f, 0.3f), X(1.29f), Y(0.04f), Z(7.815f), lit);
        mesh.Box(BDark, P(0f, 0.85f, -1.6f), X(1.15f), Y(0.3f), Z(4.6f), Shade(0.6f));
        mesh.Box(BDark, P(0f, 0.95f, 5.9f), X(1.2f), Y(0.2f), Z(2.1f), Shade(0.6f));
        mesh.Box(BDark, P(0f, 0.62f, 8.05f), X(1.25f), Y(0.12f), Z(0.06f), lit);
        mesh.Box(BDark, P(0f, 2.6f, 8.11f), X(0.025f), Y(1.3f), Z(0.02f), lit); // rear door seam
        foreach (var axle in new[] { 4.6f, 5.9f, 7.2f }) Axle(axle);

        // Tractor unit: cab, roof fairing up to the trailer, glass, grille, bumper, lights.
        mesh.Box(BDark, P(0f, 0.85f, -5.0f), X(1.0f), Y(0.2f), Z(5.2f), Shade(0.6f));
        mesh.Box(paint, P(0f, 2.35f, -9.0f), X(1.25f), Y(1.35f), Z(1.2f), lit);
        mesh.Box(paint, P(0f, 3.85f, -8.7f), X(1.2f), Y(0.15f), Z(0.9f), lit);
        mesh.Box(stripe, P(0f, 1.62f, -9.0f), X(1.265f), Y(0.16f), Z(1.21f), lit);
        mesh.Box(BGlass, P(0f, 2.95f, -10.22f), X(1.1f), Y(0.5f), Z(0.03f), lit);
        mesh.Box(BGlass, P(0f, 2.95f, -9.45f), X(1.265f), Y(0.42f), Z(0.55f), lit);
        mesh.Box(BDark, P(0f, 1.45f, -10.22f), X(0.8f), Y(0.4f), Z(0.03f), lit);
        mesh.Box(BDark, P(0f, 0.75f, -10.3f), X(1.25f), Y(0.2f), Z(0.12f), lit);
        foreach (var side in new[] { -1f, 1f })
            mesh.Box(BWhite, P(side * 0.98f, 1.1f, -10.33f), X(0.17f), Y(0.08f), Z(0.02f), lit);
        foreach (var axle in new[] { -9.1f, -6.1f, -4.8f }) Axle(axle);

        // Awning on +x: a canopy sloping out from the trailer roof on two posts.
        const float inner = 1.3f, outer = 5.3f;
        var canopy = P((inner + outer) * 0.5f, 3.25f, 0.5f);
        var across = new Vector3((outer - inner) * 0.5f * m, -0.3f * m, 0f);
        var up = Vector3.Cross(Z(1f), across).normalized * (0.04f * m);
        mesh.Box(stripe, canopy, across, up, Z(6.0f), lit, true);
        foreach (var z in new[] { -5.4f, 6.4f })
            mesh.Cylinder(BSteel, P(outer - 0.1f, 0f, z), 2.95f * m, 0.05f * m, lit, 6);

        // Tyre stacks (four high) against the trailer.
        foreach (var z in new[] { 0.6f, 1.4f, 2.2f })
        {
            var bottom = P(inner + 0.42f, 0f, z);
            mesh.Cylinder(BDark, bottom, 1.0f * m, 0.33f * m, lit, 10);
            Disc(mesh, BDark, bottom + Y(1.0f), Vector3.up, 0.33f * m, lit);
            Disc(mesh, BSteel, bottom + Y(1.003f), Vector3.up, 0.2f * m, lit);
        }

        void Axle(float z)
        {
            foreach (var side in new[] { -1f, 1f })
                Wheel(mesh, P(side * 1.0f, 0.5f, z), new Vector3(side, 0f, 0f), 0.5f * m, 0.3f * m);
        }
    }

    /// <summary>A tyre lying on its side: tread band, sidewalls and a steel hub on the outer face.</summary>
    private static void Wheel(WorldMesh mesh, Vector3 center, Vector3 outward, float radius, float width)
    {
        const int segments = 12;
        var half = outward * (width * 0.5f);
        var lit = Shade(1f);
        for (var s = 0; s < segments; s++)
        {
            var a0 = s * Mathf.PI * 2f / segments;
            var a1 = (s + 1) * Mathf.PI * 2f / segments;
            var d0 = new Vector3(0f, Mathf.Cos(a0), Mathf.Sin(a0));
            var d1 = new Vector3(0f, Mathf.Cos(a1), Mathf.Sin(a1));
            mesh.Quad(BDark, mesh.Add(center - half + d0 * radius, d0, lit), mesh.Add(center + half + d0 * radius, d0, lit),
                mesh.Add(center + half + d1 * radius, d1, lit), mesh.Add(center - half + d1 * radius, d1, lit));
        }

        Disc(mesh, BDark, center + half, outward, radius, lit);
        Disc(mesh, BDark, center - half, -outward, radius, lit);
        Disc(mesh, BSteel, center + half * 1.02f, outward, radius * 0.55f, lit);
    }

    /// <summary>A flat disc facing along the normal.</summary>
    private static void Disc(WorldMesh mesh, int submesh, Vector3 center, Vector3 normal, float radius, Color color)
    {
        const int segments = 12;
        var u = Vector3.Cross(normal, Mathf.Abs(normal.y) > 0.9f ? Vector3.right : Vector3.up).normalized;
        var v = Vector3.Cross(normal, u);
        var c = mesh.Add(center, normal, color);
        for (var s = 0; s < segments; s++)
        {
            var a0 = s * Mathf.PI * 2f / segments;
            var a1 = (s + 1) * Mathf.PI * 2f / segments;
            var p0 = mesh.Add(center + (u * Mathf.Cos(a0) + v * Mathf.Sin(a0)) * radius, normal, color);
            var p1 = mesh.Add(center + (u * Mathf.Cos(a1) + v * Mathf.Sin(a1)) * radius, normal, color);
            mesh.Quad(submesh, c, p0, p1, p1);
        }
    }

    // ------------------------------------------------------------------ sea

    private static void BuildSea(Transform parent, Site site)
    {
        var mesh = new WorldMesh(1);
        var extent = site.Horizon * 2.5f;
        var top = site.SeaLine + 0.2f;
        const float level = -0.07f;
        var c = site.Center;
        mesh.Quad(0, new Vector3(c.x - extent, level, top), new Vector3(c.x + extent, level, top),
            new Vector3(c.x + extent, level, c.y - extent), new Vector3(c.x - extent, level, c.y - extent), Vector3.up, Shade(1f),
            new Vector2(c.x - extent, top), new Vector2(c.x + extent, top), new Vector2(c.x + extent, c.y - extent), new Vector2(c.x - extent, c.y - extent));
        var water = CircuitArt.World(new Color(0.05f, 0.17f, 0.24f), CircuitArt.MacroNoise, 0.35f, 0.93f, 1f, 1.6f, 0.4f, 0.05f);
        Create(mesh, "Sea", parent, new[] { water }, false);
    }

    // ------------------------------------------------------------------ cameras

    /// <summary>TV camera platforms about every 150 m, on the outside of the circuit.</summary>
    private static void AddTvSpots(VenueInfo info, RaceTrack track)
    {
        var every = Mathf.Max(1, Mathf.RoundToInt(5.5f / track.SampleStep));
        for (var i = every / 2; i < track.Samples; i += every)
        {
            var outward = track.OutwardAt(i);
            var side = track.IsInsideLoop(track.CenterAt(i) + outward * 1.5f) ? -1f : 1f;
            var p = track.CenterAt(i) + outward * side * (track.RailOffset + 0.7f);
            info.TvSpots.Add(new Vector3(p.x, 0.3f, p.y));
        }
    }
}
