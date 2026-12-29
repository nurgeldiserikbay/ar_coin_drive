using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

/// <summary>
/// Per-vertex ambient occlusion, baked once: how much open sky each vertex sees past the car's own
/// panels, its wheels and the road under it. Wheel arches, sills, grilles, panel recesses and the
/// underside darken the way they do on a real car, which flat-lit meshes lack. Stored in the spare
/// fourth surface byte as occlusion (0 = fully open), so files without it read as unoccluded.
/// </summary>
internal static class Occlusion
{
    private const int Rays = 96;
    private static readonly Vector3[] Hemisphere = BuildHemisphere();

    public static void Bake(Model model)
    {
        var ground = model.Parts.SelectMany(p => p.P).Min(p => p.Y);
        var body = model.Get(PartKind.Body);
        var wheels = model.Parts.Where(p => p.IsWheel).ToList();
        var carOccluders = new List<Part>(wheels);
        if (body != null) carOccluders.Add(body);
        var carTracer = new Tracer(carOccluders);

        foreach (var part in model.Parts)
        {
            if (part.Kind == PartKind.Body || part.Kind == PartKind.Stripes)
                // The road under the car, the wheels in the arches. Optional pieces (spoiler, stripes)
                // are left out as occluders, or the paint under them would stay dark without them.
                Bake(part, carTracer, 0.55f, ground);
            else if (part.Kind == PartKind.Spoiler && body != null)
                Bake(part, new Tracer(new List<Part> { part, body }), 0.35f, ground);
            else if (part.IsWheel)
                Bake(part, new Tracer(new List<Part> { part }), 0.18f, float.NegativeInfinity);
            else
                Bake(part, new Tracer(new List<Part> { part }), 0.3f, float.NegativeInfinity);
        }
    }

    private static void Bake(Part part, Tracer tracer, float reach, float ground)
    {
        var open = new float[part.P.Count];
        Parallel.For(0, part.P.Count, i =>
        {
            var n = Vector3.Normalize(part.N[i]);
            if (float.IsNaN(n.X)) { open[i] = 1f; return; }
            var origin = part.P[i] + n * 0.003f;
            // A tangent frame, turned by a per-vertex angle so neighbouring vertices sample
            // different directions (noise instead of banding, smoothed below).
            var helper = MathF.Abs(n.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
            var t = Vector3.Normalize(Vector3.Cross(helper, n));
            var b = Vector3.Cross(n, t);
            var angle = (i * 0.618034f % 1f) * MathF.PI * 2f;
            var (sin, cos) = MathF.SinCos(angle);
            var t2 = t * cos + b * sin;
            var b2 = Vector3.Cross(n, t2);

            var sum = 0f;
            foreach (var h in Hemisphere)
            {
                var d = t2 * h.X + b2 * h.Y + n * h.Z;
                var hit = tracer.Hit(origin, d, reach);
                if (d.Y < -1e-4f && origin.Y > ground)
                    hit = MathF.Min(hit, (ground - origin.Y) / d.Y);
                // Near hits block fully, far ones only a little: soft contact shadows.
                sum += hit >= reach ? 1f : MathF.Sqrt(hit / reach);
            }

            open[i] = sum / Hemisphere.Length;
        });

        // Vertices split at hard edges share a position; average them so seams do not show.
        var groups = new Dictionary<(int, int, int), List<int>>();
        for (var i = 0; i < part.P.Count; i++)
        {
            var p = part.P[i];
            var key = ((int)MathF.Round(p.X * 2000f), (int)MathF.Round(p.Y * 2000f), (int)MathF.Round(p.Z * 2000f));
            if (!groups.TryGetValue(key, out var list)) groups[key] = list = new List<int>();
            list.Add(i);
        }

        foreach (var list in groups.Values)
        {
            var mean = list.Average(i => open[i]);
            foreach (var i in list)
            {
                // Keep some light in the deepest corners, so dark paint there does not turn black.
                var ao = 0.18f + 0.82f * MathF.Pow(Math.Clamp(mean, 0f, 1f), 1.25f);
                part.Surface[i * 4 + 3] = (byte)Math.Clamp((int)MathF.Round((1f - ao) * 255f), 0, 255);
            }
        }
    }

    /// <summary>Cosine-weighted directions over the +Z hemisphere (Hammersley points).</summary>
    private static Vector3[] BuildHemisphere()
    {
        var directions = new Vector3[Rays];
        for (var i = 0; i < Rays; i++)
        {
            var u = (i + 0.5f) / Rays;
            uint bits = (uint)i;
            bits = (bits << 16) | (bits >> 16);
            bits = ((bits & 0x55555555u) << 1) | ((bits & 0xAAAAAAAAu) >> 1);
            bits = ((bits & 0x33333333u) << 2) | ((bits & 0xCCCCCCCCu) >> 2);
            bits = ((bits & 0x0F0F0F0Fu) << 4) | ((bits & 0xF0F0F0F0u) >> 4);
            bits = ((bits & 0x00FF00FFu) << 8) | ((bits & 0xFF00FF00u) >> 8);
            var v = bits * 2.3283064e-10f;
            var r = MathF.Sqrt(u);
            var phi = v * MathF.PI * 2f;
            directions[i] = new Vector3(r * MathF.Cos(phi), r * MathF.Sin(phi), MathF.Sqrt(MathF.Max(0f, 1f - u)));
        }

        return directions;
    }

    /// <summary>Nearest-hit ray queries against a set of parts, through a bounding volume hierarchy.</summary>
    private sealed class Tracer
    {
        private readonly Vector3[] _a, _e1, _e2;
        private readonly int[] _order;
        private readonly List<Node> _nodes = new List<Node>();

        private struct Node
        {
            public Vector3 Min, Max;
            public int Left, Right; // children, or -1 for a leaf
            public int Start, Count;
        }

        public Tracer(List<Part> parts)
        {
            var a = new List<Vector3>();
            var e1 = new List<Vector3>();
            var e2 = new List<Vector3>();
            foreach (var part in parts)
                for (var t = 0; t + 2 < part.I.Count; t += 3)
                {
                    var p0 = part.P[part.I[t]];
                    a.Add(p0);
                    e1.Add(part.P[part.I[t + 1]] - p0);
                    e2.Add(part.P[part.I[t + 2]] - p0);
                }

            _a = a.ToArray();
            _e1 = e1.ToArray();
            _e2 = e2.ToArray();
            _order = Enumerable.Range(0, _a.Length).ToArray();
            if (_a.Length > 0) Build(0, _a.Length);
        }

        private Vector3 Centre(int t) => _a[t] + (_e1[t] + _e2[t]) / 3f;

        private int Build(int start, int count)
        {
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            for (var i = start; i < start + count; i++)
            {
                var t = _order[i];
                var p0 = _a[t];
                var p1 = p0 + _e1[t];
                var p2 = p0 + _e2[t];
                min = Vector3.Min(min, Vector3.Min(p0, Vector3.Min(p1, p2)));
                max = Vector3.Max(max, Vector3.Max(p0, Vector3.Max(p1, p2)));
            }

            var index = _nodes.Count;
            _nodes.Add(new Node { Min = min, Max = max, Left = -1, Right = -1, Start = start, Count = count });
            if (count <= 4) return index;

            var size = max - min;
            var axis = size.X > size.Y && size.X > size.Z ? 0 : size.Y > size.Z ? 1 : 2;
            Array.Sort(_order, start, count, Comparer<int>.Create((x, y) => Axis(Centre(x), axis).CompareTo(Axis(Centre(y), axis))));
            var half = count / 2;
            var left = Build(start, half);
            var right = Build(start + half, count - half);
            var node = _nodes[index];
            node.Left = left;
            node.Right = right;
            _nodes[index] = node;
            return index;
        }

        private static float Axis(Vector3 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;

        /// <summary>Distance to the nearest surface along the ray, or reach if nothing is closer.</summary>
        public float Hit(Vector3 origin, Vector3 direction, float reach)
        {
            if (_a.Length == 0) return reach;
            var inv = new Vector3(1f / direction.X, 1f / direction.Y, 1f / direction.Z);
            var best = reach;
            Span<int> stack = stackalloc int[64];
            var top = 0;
            stack[top++] = 0;
            while (top > 0)
            {
                var node = _nodes[stack[--top]];
                if (!Box(origin, inv, node.Min, node.Max, best)) continue;
                if (node.Left < 0)
                {
                    for (var i = node.Start; i < node.Start + node.Count; i++)
                    {
                        var t = _order[i];
                        var d = Triangle(origin, direction, _a[t], _e1[t], _e2[t]);
                        if (d > 0f && d < best) best = d;
                    }
                }
                else if (top < 62)
                {
                    stack[top++] = node.Left;
                    stack[top++] = node.Right;
                }
            }

            return best;
        }

        private static bool Box(Vector3 o, Vector3 inv, Vector3 min, Vector3 max, float reach)
        {
            var t1 = (min - o) * inv;
            var t2 = (max - o) * inv;
            var near = Vector3.Min(t1, t2);
            var far = Vector3.Max(t1, t2);
            var enter = MathF.Max(MathF.Max(near.X, near.Y), near.Z);
            var exit = MathF.Min(MathF.Min(far.X, far.Y), far.Z);
            return exit >= MathF.Max(enter, 0f) && enter < reach;
        }

        /// <summary>Möller–Trumbore, both faces: distance along the ray, or -1.</summary>
        private static float Triangle(Vector3 o, Vector3 d, Vector3 a, Vector3 e1, Vector3 e2)
        {
            var p = Vector3.Cross(d, e2);
            var det = Vector3.Dot(e1, p);
            if (MathF.Abs(det) < 1e-12f) return -1f;
            var inv = 1f / det;
            var s = o - a;
            var u = Vector3.Dot(s, p) * inv;
            if (u < 0f || u > 1f) return -1f;
            var q = Vector3.Cross(s, e1);
            var v = Vector3.Dot(d, q) * inv;
            if (v < 0f || u + v > 1f) return -1f;
            return Vector3.Dot(e2, q) * inv;
        }
    }
}
