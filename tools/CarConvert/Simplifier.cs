using System;
using System.Collections.Generic;
using System.Numerics;

/// <summary>
/// Mesh reduction by quadric edge collapse (Garland and Heckbert). Every face carries a material;
/// open edges and edges between two materials get extra constraint planes, so outlines, window
/// edges and paint lines keep their shape while flat and gently curved panels lose triangles.
/// A collapse is refused when it would flip or crush a neighbouring face or pinch the surface
/// into a non-manifold shape.
/// </summary>
internal static class Simplifier
{
    private const double SeamWeight = 400.0;

    private struct Quadric
    {
        public double A2, AB, AC, AD, B2, BC, BD, C2, CD, D2;

        public static Quadric Plane(double a, double b, double c, double d, double w) => new Quadric
        {
            A2 = a * a * w, AB = a * b * w, AC = a * c * w, AD = a * d * w,
            B2 = b * b * w, BC = b * c * w, BD = b * d * w,
            C2 = c * c * w, CD = c * d * w, D2 = d * d * w
        };

        public void Add(in Quadric q)
        {
            A2 += q.A2; AB += q.AB; AC += q.AC; AD += q.AD; B2 += q.B2; BC += q.BC; BD += q.BD; C2 += q.C2; CD += q.CD; D2 += q.D2;
        }

        public double Error(Vector3 v)
        {
            double x = v.X, y = v.Y, z = v.Z;
            return A2 * x * x + 2 * AB * x * y + 2 * AC * x * z + 2 * AD * x + B2 * y * y + 2 * BC * y * z + 2 * BD * y
                   + C2 * z * z + 2 * CD * z + D2;
        }

        /// <summary>The point of least error, if the quadric pins one down.</summary>
        public bool Optimum(out Vector3 v)
        {
            var det = A2 * (B2 * C2 - BC * BC) - AB * (AB * C2 - BC * AC) + AC * (AB * BC - B2 * AC);
            v = default;
            if (Math.Abs(det) < 1e-14) return false;
            var inv = 1.0 / det;
            // Solve [A2 AB AC; AB B2 BC; AC BC C2] x = -[AD BD CD] by Cramer's rule.
            double rx = -AD, ry = -BD, rz = -CD;
            var x = (rx * (B2 * C2 - BC * BC) - AB * (ry * C2 - BC * rz) + AC * (ry * BC - B2 * rz)) * inv;
            var y = (A2 * (ry * C2 - BC * rz) - rx * (AB * C2 - BC * AC) + AC * (AB * rz - ry * AC)) * inv;
            var z = (A2 * (B2 * rz - ry * BC) - AB * (AB * rz - ry * AC) + rx * (AB * BC - B2 * AC)) * inv;
            v = new Vector3((float)x, (float)y, (float)z);
            return !(float.IsNaN(v.X) || float.IsNaN(v.Y) || float.IsNaN(v.Z));
        }
    }

    private struct Face
    {
        public int A, B, C, Material;
        public bool Dead;

        public bool Has(int v) => A == v || B == v || C == v;

        public void Replace(int from, int to)
        {
            if (A == from) A = to;
            if (B == from) B = to;
            if (C == from) C = to;
        }
    }

    /// <summary>
    /// Reduces a triangle list (positions, indices, a material per face) to about
    /// <paramref name="target"/> faces. Vertices are welded by position first.
    /// </summary>
    public static void Run(List<Vector3> positions, List<int> indices, List<int> faceMaterials, int target,
        out List<Vector3> outPositions, out List<int> outIndices, out List<int> outMaterials)
    {
        // Weld coincident vertices (glTF splits them at hard edges and material borders).
        var weld = new Dictionary<(int, int, int), int>();
        var points = new List<Vector3>();
        var remap = new int[positions.Count];
        for (var i = 0; i < positions.Count; i++)
        {
            var p = positions[i];
            var key = ((int)MathF.Round(p.X * 20000f), (int)MathF.Round(p.Y * 20000f), (int)MathF.Round(p.Z * 20000f));
            if (!weld.TryGetValue(key, out var index))
            {
                index = points.Count;
                weld[key] = index;
                points.Add(p);
            }

            remap[i] = index;
        }

        var faces = new List<Face>();
        for (var i = 0; i < indices.Count; i += 3)
        {
            var f = new Face { A = remap[indices[i]], B = remap[indices[i + 1]], C = remap[indices[i + 2]], Material = faceMaterials[i / 3] };
            if (f.A == f.B || f.B == f.C || f.A == f.C) continue;
            faces.Add(f);
        }

        var vertexFaces = new List<int>[points.Count];
        for (var i = 0; i < points.Count; i++) vertexFaces[i] = new List<int>(8);
        for (var i = 0; i < faces.Count; i++)
        {
            vertexFaces[faces[i].A].Add(i);
            vertexFaces[faces[i].B].Add(i);
            vertexFaces[faces[i].C].Add(i);
        }

        // Quadrics: the planes of the faces around each vertex, weighted by area.
        var quadrics = new Quadric[points.Count];
        var edgeFaces = new Dictionary<(int, int), List<int>>();
        for (var i = 0; i < faces.Count; i++)
        {
            var f = faces[i];
            var normal = Vector3.Cross(points[f.B] - points[f.A], points[f.C] - points[f.A]);
            var area = normal.Length() * 0.5f;
            if (area < 1e-12f) continue;
            normal /= area * 2f;
            var q = Quadric.Plane(normal.X, normal.Y, normal.Z, -Vector3.Dot(normal, points[f.A]), area);
            quadrics[f.A].Add(q);
            quadrics[f.B].Add(q);
            quadrics[f.C].Add(q);
            foreach (var (u, w) in new[] { (f.A, f.B), (f.B, f.C), (f.C, f.A) })
            {
                var key = u < w ? (u, w) : (w, u);
                if (!edgeFaces.TryGetValue(key, out var list)) edgeFaces[key] = list = new List<int>(2);
                list.Add(i);
            }
        }

        // Open edges and material borders: a plane through the edge, at right angles to the face.
        foreach (var ((u, w), list) in edgeFaces)
        {
            var seam = list.Count == 1;
            for (var k = 1; k < list.Count && !seam; k++) seam = faces[list[k]].Material != faces[list[0]].Material;
            if (!seam) continue;
            foreach (var fi in list)
            {
                var f = faces[fi];
                var faceNormal = Vector3.Cross(points[f.B] - points[f.A], points[f.C] - points[f.A]);
                if (faceNormal.LengthSquared() < 1e-20f) continue;
                var edge = points[w] - points[u];
                var n = Vector3.Cross(edge, Vector3.Normalize(faceNormal));
                if (n.LengthSquared() < 1e-20f) continue;
                n = Vector3.Normalize(n);
                var q = Quadric.Plane(n.X, n.Y, n.Z, -Vector3.Dot(n, points[u]), SeamWeight * edge.LengthSquared());
                quadrics[u].Add(q);
                quadrics[w].Add(q);
            }
        }

        var version = new int[points.Count];
        var dead = new bool[points.Count];
        var heap = new PriorityQueue<(int A, int B, int VA, int VB), double>();

        void Push(int a, int b)
        {
            var q = quadrics[a];
            q.Add(quadrics[b]);
            Best(q, points[a], points[b], out var cost);
            heap.Enqueue((a, b, version[a], version[b]), cost);
        }

        foreach (var (u, w) in edgeFaces.Keys) Push(u, w);

        var live = faces.Count;
        var neighbours = new HashSet<int>();
        var otherNeighbours = new HashSet<int>();
        while (live > target && heap.TryDequeue(out var edge, out _))
        {
            var (a, b, va, vb) = edge;
            if (dead[a] || dead[b] || version[a] != va || version[b] != vb) continue;

            var merged = quadrics[a];
            merged.Add(quadrics[b]);
            var position = Best(merged, points[a], points[b], out _);

            // Link condition: a and b may share only the vertices of the faces on their edge.
            neighbours.Clear();
            otherNeighbours.Clear();
            var shared = 0;
            foreach (var fi in vertexFaces[a])
            {
                var f = faces[fi];
                if (f.Has(b)) shared++;
                neighbours.Add(f.A); neighbours.Add(f.B); neighbours.Add(f.C);
            }

            if (shared == 0) continue;
            foreach (var fi in vertexFaces[b])
            {
                var f = faces[fi];
                otherNeighbours.Add(f.A); otherNeighbours.Add(f.B); otherNeighbours.Add(f.C);
            }

            neighbours.Remove(a); neighbours.Remove(b);
            otherNeighbours.Remove(a); otherNeighbours.Remove(b);
            var common = 0;
            foreach (var n in neighbours)
                if (otherNeighbours.Contains(n)) common++;
            if (common > shared) continue;

            if (Flips(faces, vertexFaces[a], points, a, b, position) || Flips(faces, vertexFaces[b], points, b, a, position)) continue;

            // Collapse b into a.
            foreach (var fi in vertexFaces[b].ToArray())
            {
                var f = faces[fi];
                if (f.Has(a))
                {
                    f.Dead = true;
                    faces[fi] = f;
                    live--;
                    vertexFaces[f.A].Remove(fi);
                    vertexFaces[f.B].Remove(fi);
                    vertexFaces[f.C].Remove(fi);
                    continue;
                }

                f.Replace(b, a);
                faces[fi] = f;
                vertexFaces[a].Add(fi);
            }

            vertexFaces[b].Clear();
            dead[b] = true;
            points[a] = position;
            quadrics[a] = merged;
            version[a]++;
            neighbours.Clear();
            foreach (var fi in vertexFaces[a])
            {
                var f = faces[fi];
                neighbours.Add(f.A); neighbours.Add(f.B); neighbours.Add(f.C);
            }

            neighbours.Remove(a);
            foreach (var n in neighbours) Push(a, n);
        }

        // Compact.
        var newIndex = new int[points.Count];
        Array.Fill(newIndex, -1);
        outPositions = new List<Vector3>();
        outIndices = new List<int>();
        outMaterials = new List<int>();
        foreach (var f in faces)
        {
            if (f.Dead) continue;
            foreach (var v in new[] { f.A, f.B, f.C })
            {
                if (newIndex[v] < 0)
                {
                    newIndex[v] = outPositions.Count;
                    outPositions.Add(points[v]);
                }

                outIndices.Add(newIndex[v]);
            }

            outMaterials.Add(f.Material);
        }
    }

    /// <summary>Cheapest of the quadric's optimum (when it stays near the edge), the two ends and the middle.</summary>
    private static Vector3 Best(in Quadric q, Vector3 a, Vector3 b, out double cost)
    {
        var best = a;
        cost = q.Error(a);
        var eb = q.Error(b);
        if (eb < cost) { cost = eb; best = b; }
        var mid = (a + b) * 0.5f;
        var em = q.Error(mid);
        if (em < cost) { cost = em; best = mid; }
        if (q.Optimum(out var o) && Vector3.Distance(o, mid) < Vector3.Distance(a, b) * 1.5f)
        {
            var eo = q.Error(o);
            if (eo < cost) { cost = eo; best = o; }
        }

        cost = Math.Max(0.0, cost);
        return best;
    }

    /// <summary>True if moving <paramref name="v"/> to <paramref name="to"/> turns or crushes a face that survives.</summary>
    private static bool Flips(List<Face> faces, List<int> around, List<Vector3> points, int v, int other, Vector3 to)
    {
        foreach (var fi in around)
        {
            var f = faces[fi];
            if (f.Has(other)) continue;
            var pa = points[f.A];
            var pb = points[f.B];
            var pc = points[f.C];
            var before = Vector3.Cross(pb - pa, pc - pa);
            if (f.A == v) pa = to;
            if (f.B == v) pb = to;
            if (f.C == v) pc = to;
            var after = Vector3.Cross(pb - pa, pc - pa);
            var lb = before.Length();
            var la = after.Length();
            if (la < 1e-10f) return true;
            if (lb < 1e-10f) continue;
            if (Vector3.Dot(before, after) / (lb * la) < 0.25f) return true;
            // Slivers: refuse faces whose smallest angle would get tiny.
            var e0 = (pb - pa).LengthSquared();
            var e1 = (pc - pb).LengthSquared();
            var e2 = (pa - pc).LengthSquared();
            var longest = MathF.Max(e0, MathF.Max(e1, e2));
            if (la * la / (longest * longest) < 1e-4f) return true;
        }

        return false;
    }

    /// <summary>
    /// Splits welded triangles into render vertices: each corner takes the area-weighted normal of the
    /// faces around its vertex that share its material and lie within <paramref name="creaseDegrees"/>
    /// of its own face, so curved panels shade smoothly and real edges stay sharp.
    /// </summary>
    public static void Normals(List<Vector3> positions, List<int> indices, List<int> faceMaterials, float creaseDegrees,
        out List<Vector3> outPositions, out List<Vector3> outNormals, out List<int> outIndices, out List<int> outVertexMaterials)
    {
        var faceCount = indices.Count / 3;
        var faceNormals = new Vector3[faceCount];
        var vertexFaces = new List<int>[positions.Count];
        for (var i = 0; i < positions.Count; i++) vertexFaces[i] = new List<int>(6);
        for (var f = 0; f < faceCount; f++)
        {
            var a = positions[indices[f * 3]];
            var n = Vector3.Cross(positions[indices[f * 3 + 1]] - a, positions[indices[f * 3 + 2]] - a); // length = 2 x area
            faceNormals[f] = n;
            for (var k = 0; k < 3; k++) vertexFaces[indices[f * 3 + k]].Add(f);
        }

        var cos = MathF.Cos(creaseDegrees * MathF.PI / 180f);
        var keys = new Dictionary<(int, int, int, int, int), int>();
        outPositions = new List<Vector3>();
        outNormals = new List<Vector3>();
        outIndices = new List<int>();
        outVertexMaterials = new List<int>();
        for (var f = 0; f < faceCount; f++)
        {
            var own = faceNormals[f].LengthSquared() > 0f ? Vector3.Normalize(faceNormals[f]) : Vector3.UnitY;
            for (var k = 0; k < 3; k++)
            {
                var v = indices[f * 3 + k];
                var sum = Vector3.Zero;
                foreach (var g in vertexFaces[v])
                {
                    if (faceMaterials[g] != faceMaterials[f]) continue;
                    var ng = faceNormals[g];
                    if (ng.LengthSquared() <= 0f) continue;
                    if (Vector3.Dot(Vector3.Normalize(ng), own) < cos) continue;
                    sum += ng;
                }

                var normal = sum.LengthSquared() > 0f ? Vector3.Normalize(sum) : own;
                var key = (v, faceMaterials[f], (int)MathF.Round(normal.X * 64f), (int)MathF.Round(normal.Y * 64f), (int)MathF.Round(normal.Z * 64f));
                if (!keys.TryGetValue(key, out var index))
                {
                    index = outPositions.Count;
                    keys[key] = index;
                    outPositions.Add(positions[v]);
                    outNormals.Add(normal);
                    outVertexMaterials.Add(faceMaterials[f]);
                }

                outIndices.Add(index);
            }
        }
    }
}
