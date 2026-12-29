using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Mesh builder for the circuit scenery: positions, normals, colours (alpha = ambient occlusion)
/// and UVs in game metres, several submeshes, shared vertices along ribbons (one pair per
/// track sample instead of four corners per quad).
/// </summary>
public sealed class WorldMesh
{
    private readonly List<Vector3> _vertices = new List<Vector3>();
    private readonly List<Vector3> _normals = new List<Vector3>();
    private readonly List<Color> _colors = new List<Color>();
    private readonly List<Vector2> _uvs = new List<Vector2>();
    private readonly List<int>[] _triangles;

    public WorldMesh(int submeshCount)
    {
        _triangles = new List<int>[submeshCount];
        for (var i = 0; i < submeshCount; i++) _triangles[i] = new List<int>();
    }

    public int VertexCount => _vertices.Count;
    public bool IsEmpty => _vertices.Count == 0;

    public int Add(Vector3 position, Vector3 normal, Vector2 uv, Color color)
    {
        _vertices.Add(position);
        _normals.Add(normal);
        _uvs.Add(uv);
        _colors.Add(color);
        return _vertices.Count - 1;
    }

    /// <summary>Planar UV from the dominant axis of the normal (game metres).</summary>
    public int Add(Vector3 position, Vector3 normal, Color color)
    {
        var a = new Vector3(Mathf.Abs(normal.x), Mathf.Abs(normal.y), Mathf.Abs(normal.z));
        var uv = a.y >= a.x && a.y >= a.z ? new Vector2(position.x, position.z)
            : a.x >= a.z ? new Vector2(position.z, position.y) : new Vector2(position.x, position.y);
        return Add(position, normal, uv, color);
    }

    public void Triangle(int submesh, int a, int b, int c)
    {
        var t = _triangles[submesh];
        t.Add(a);
        t.Add(b);
        t.Add(c);
    }

    /// <summary>Quad a-b-c-d; flips the winding so the front faces along the normal of a.</summary>
    public void Quad(int submesh, int a, int b, int c, int d)
    {
        var normal = _normals[a];
        if (Vector3.Dot(Vector3.Cross(_vertices[b] - _vertices[a], _vertices[c] - _vertices[a]), normal) < 0f)
        {
            Triangle(submesh, a, c, b);
            Triangle(submesh, a, d, c);
        }
        else
        {
            Triangle(submesh, a, b, c);
            Triangle(submesh, a, c, d);
        }
    }

    public void Quad(int submesh, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal, Color color)
    {
        Quad(submesh, Add(a, normal, color), Add(b, normal, color), Add(c, normal, color), Add(d, normal, color));
    }

    public void Quad(int submesh, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal, Color color,
        Vector2 uvA, Vector2 uvB, Vector2 uvC, Vector2 uvD)
    {
        Quad(submesh, Add(a, normal, uvA, color), Add(b, normal, uvB, color), Add(c, normal, uvC, color), Add(d, normal, uvD, color));
    }

    /// <summary>Box from a centre and three half axes (any orientation).</summary>
    public void Box(int submesh, Vector3 center, Vector3 x, Vector3 y, Vector3 z, Color color, bool bottom = false)
    {
        Face(center + x, y, z);
        Face(center - x, y, z);
        Face(center + y, x, z);
        if (bottom) Face(center - y, x, z);
        Face(center + z, x, y);
        Face(center - z, x, y);

        void Face(Vector3 faceCenter, Vector3 u, Vector3 v)
        {
            var normal = (faceCenter - center).normalized;
            // Faces pointing down get less sky light.
            var shade = normal.y < -0.5f ? new Color(color.r, color.g, color.b, color.a * 0.6f) : color;
            Quad(submesh, faceCenter - u - v, faceCenter - u + v, faceCenter + u + v, faceCenter + u - v, normal, shade);
        }
    }

    /// <summary>Upright cylinder (posts, poles).</summary>
    public void Cylinder(int submesh, Vector3 bottom, float height, float radius, Color color, int segments = 8)
    {
        for (var s = 0; s < segments; s++)
        {
            var a0 = s * Mathf.PI * 2f / segments;
            var a1 = (s + 1) * Mathf.PI * 2f / segments;
            var d0 = new Vector3(Mathf.Cos(a0), 0f, Mathf.Sin(a0));
            var d1 = new Vector3(Mathf.Cos(a1), 0f, Mathf.Sin(a1));
            var i0 = Add(bottom + d0 * radius, d0, color);
            var i1 = Add(bottom + d1 * radius, d1, color);
            var i2 = Add(bottom + d1 * radius + Vector3.up * height, d1, color);
            var i3 = Add(bottom + d0 * radius + Vector3.up * height, d0, color);
            Quad(submesh, i0, i1, i2, i3);
        }
    }

    public Mesh Build(string name)
    {
        var mesh = new Mesh { name = name };
        mesh.indexFormat = _vertices.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
        mesh.SetVertices(_vertices);
        mesh.SetNormals(_normals);
        mesh.SetColors(_colors);
        mesh.SetUVs(0, _uvs);
        mesh.subMeshCount = _triangles.Length;
        for (var i = 0; i < _triangles.Length; i++) mesh.SetTriangles(_triangles[i], i, false);
        mesh.RecalculateBounds();
        mesh.UploadMeshData(true);
        return mesh;
    }

    /// <summary>A renderer with the given materials (one per submesh); empty submeshes are dropped.</summary>
    public GameObject CreateObject(string name, Transform parent, Material[] materials, bool castShadows)
    {
        var used = new List<int>();
        for (var i = 0; i < _triangles.Length; i++)
            if (_triangles[i].Count > 0) used.Add(i);

        var mesh = new Mesh { name = name };
        mesh.indexFormat = _vertices.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
        mesh.SetVertices(_vertices);
        mesh.SetNormals(_normals);
        mesh.SetColors(_colors);
        mesh.SetUVs(0, _uvs);
        mesh.subMeshCount = used.Count;
        var picked = new Material[used.Count];
        for (var i = 0; i < used.Count; i++)
        {
            mesh.SetTriangles(_triangles[used[i]], i, false);
            picked[i] = materials[used[i]];
        }

        mesh.RecalculateBounds();
        mesh.UploadMeshData(true);

        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var meshRenderer = go.AddComponent<MeshRenderer>();
        meshRenderer.sharedMaterials = picked;
        meshRenderer.shadowCastingMode = castShadows ? UnityEngine.Rendering.ShadowCastingMode.On : UnityEngine.Rendering.ShadowCastingMode.Off;
        meshRenderer.receiveShadows = true;
        return go;
    }
}
