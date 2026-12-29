using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

// Converts the realistic car models (glTF binaries with plain PBR materials, no textures) into the
// game's car mesh files (Assets/Resources/Cars/*.bytes, the KCM1 layout that RealCarModel reads).
// Each material becomes a vertex colour plus smoothness / metallic / glow bytes; materials whose
// name contains "paint" are flagged (alpha) so the garage paint colour replaces theirs. Heavy
// models are reduced by quadric edge collapse (Simplifier.cs) to a mobile budget. Wheels become
// separate parts pivoted at their hub centres; the stock wheels of three cars double as the
// garage's rim options.
//
//   dotnet run -c Release -- source ../../Assets/Resources/Cars preview.png
//
// Sources (see source/*/LICENSE*):
//   zuujis/*.glb   "Zuujis cars and vehicles", CC0 (github.com/zuujis-cc0/free-game-assets)
//   collect/*.glb  "Collect Cars" by drcollect, CC BY 4.0 (github.com/drcollect/collect-cars), full uncompressed GLBs

internal enum PartKind : byte { Body = 0, WheelFL = 1, WheelFR = 2, WheelBL = 3, WheelBR = 4, Spoiler = 5, Stripes = 6, Single = 7, Aero = 8 }

internal sealed class Material
{
    public string Name;
    public Vector3 Color;  // sRGB
    public float Gloss, Metal, Glow;
    public bool Paint, Glass;
}

internal sealed class Part
{
    public PartKind Kind;
    public Vector3 Pivot;
    public List<Vector3> P = new List<Vector3>();
    public List<Vector3> N = new List<Vector3>();
    public List<int> I = new List<int>();
    public List<int> VM = new List<int>(); // material per vertex
    public byte[] Colors;
    public byte[] Surface;

    public bool IsWheel => Kind >= PartKind.WheelFL && Kind <= PartKind.WheelBR;
    public int Triangles => I.Count / 3;
}

internal sealed class Model
{
    public string Name;
    public readonly List<Part> Parts = new List<Part>();
    public readonly List<Material> Materials = new List<Material>();
    public Vector3 Min, Max;
    public float WheelRadius;
    public Vector3 WingMount;
    public Vector3 Eye;

    public Part Get(PartKind kind) => Parts.FirstOrDefault(p => p.Kind == kind);
    public float Length => Max.Z - Min.Z;
}

internal static class Program
{
    internal enum Mode { Car, OwnWing, Rim, Wing }

    /// <summary>
    /// Output name, source file, triangle budget (0 = keep as is) and what to make: a car, a car that
    /// keeps its own rear wing, a rim (the car's front-left wheel) or the GT wing (the car's rear aero).
    /// </summary>
    private static readonly (string Name, string File, int Budget, Mode Mode)[] Sources =
    {
        ("skipjack", "zuujis/skipjack.glb", 0, Mode.Car),
        ("quickstep", "zuujis/quickstep.glb", 0, Mode.Car),
        ("broadside", "zuujis/broadside.glb", 0, Mode.Car),
        ("bluehour", "zuujis/bluehour.glb", 0, Mode.Car),
        ("wedge", "collect/wedge.glb", 20000, Mode.Car),
        ("hypercar", "collect/hypercar.glb", 20000, Mode.OwnWing),
        ("rallyraid", "collect/rally.glb", 20000, Mode.Car),
        ("endurance", "collect/endurance.glb", 20000, Mode.OwnWing),
        ("rim-sport", "zuujis/bluehour.glb", 0, Mode.Rim),
        ("rim-mesh", "zuujis/windshift.glb", 0, Mode.Rim),
        ("rim-deep", "zuujis/broadside.glb", 0, Mode.Rim),
        ("wing", "zuujis/windshift.glb", 0, Mode.Wing),
    };

    private const float CreaseDegrees = 42f;

    private static int Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("usage: CarConvert <sourceDir> <outDir> [preview.png]");
            return 1;
        }

        Directory.CreateDirectory(args[1]);
        var models = new Dictionary<string, Model>();
        foreach (var (name, file, budget, mode) in Sources)
        {
            var model = Load(Path.Combine(args[0], file), name, mode);
            var rim = mode == Mode.Rim;
            if (rim) KeepFrontLeftWheel(model);
            if (mode == Mode.Wing) KeepWing(model);
            if (budget > 0) Reduce(model, budget);
            Colour(model);
            if (mode == Mode.Car || mode == Mode.OwnWing) AddStripes(model);
            Occlusion.Bake(model);
            Measure(model);
            Write(model, Path.Combine(args[1], name + ".bytes"));
            models[name] = model;
            Report(model);
        }

        if (args.Length > 2)
            Preview.Render(models, args[2], new HashSet<string>(Sources.Where(s => s.Mode == Mode.OwnWing).Select(s => s.Name)));
        return 0;
    }

    // ------------------------------------------------------------------ GLB

    private static Model Load(string path, string name, Mode mode)
    {
        var data = File.ReadAllBytes(path);
        if (BitConverter.ToUInt32(data, 0) != 0x46546C67) throw new InvalidDataException(path + " is not a GLB file");
        var jsonLength = BitConverter.ToInt32(data, 12);
        using var json = JsonDocument.Parse(new ReadOnlyMemory<byte>(data, 20, jsonLength));
        var binOffset = 20 + jsonLength + 8;
        var root = json.RootElement;
        var model = new Model { Name = name };
        ReadMaterials(root, model);

        var parts = new Dictionary<PartKind, Part>();
        var sceneIndex = root.TryGetProperty("scene", out var s) ? s.GetInt32() : 0;
        foreach (var node in root.GetProperty("scenes")[sceneIndex].GetProperty("nodes").EnumerateArray())
            Visit(root, data, binOffset, node.GetInt32(), Matrix4x4.Identity, PartKind.Body, parts, model);

        foreach (var part in parts.Values.OrderBy(p => p.Kind))
        {
            if (part.IsWheel)
            {
                Bounds(part.P, out var min, out var max);
                part.Pivot = (min + max) * 0.5f;
                for (var i = 0; i < part.P.Count; i++) part.P[i] -= part.Pivot;
            }

            if (part.Kind != PartKind.Aero) model.Parts.Add(part);
        }

        // Some models name their wheels from the other side; go by where each hub actually is
        // (front = +Z, left = -X once mirrored into Unity's axes).
        foreach (var part in model.Parts.Where(p => p.IsWheel))
        {
            var front = part.Pivot.Z > 0f;
            var left = part.Pivot.X < 0f;
            part.Kind = front ? left ? PartKind.WheelFL : PartKind.WheelFR : left ? PartKind.WheelBL : PartKind.WheelBR;
        }

        model.Parts.Sort((a, b) => a.Kind.CompareTo(b.Kind));

        // Zuujis keeps mirrors, spoilers and splitters in one node; sort them once the body is in.
        if (parts.TryGetValue(PartKind.Aero, out var aero))
        {
            if (model.Get(PartKind.Body) == null) model.Parts.Insert(0, new Part { Kind = PartKind.Body });
            SortAero(model, aero, mode == Mode.OwnWing);
        }

        return model;
    }

    private static void ReadMaterials(JsonElement root, Model model)
    {
        if (!root.TryGetProperty("materials", out var materials)) materials = default;
        if (materials.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in materials.EnumerateArray())
            {
                var name = m.TryGetProperty("name", out var n) ? n.GetString() : "";
                var lower = name.ToLowerInvariant();
                var color = Vector3.One;
                float metal = 1f, rough = 1f;
                if (m.TryGetProperty("pbrMetallicRoughness", out var pbr))
                {
                    if (pbr.TryGetProperty("baseColorFactor", out var c))
                        color = new Vector3(c[0].GetSingle(), c[1].GetSingle(), c[2].GetSingle());
                    if (pbr.TryGetProperty("metallicFactor", out var mf)) metal = mf.GetSingle();
                    if (pbr.TryGetProperty("roughnessFactor", out var rf)) rough = rf.GetSingle();
                }

                var emissive = 0f;
                if (m.TryGetProperty("emissiveFactor", out var e))
                    emissive = Math.Max(e[0].GetSingle(), Math.Max(e[1].GetSingle(), e[2].GetSingle()));
                var blend = m.TryGetProperty("alphaMode", out var am) && am.GetString() == "BLEND";
                var srgb = new Vector3(ToSrgb(color.X), ToSrgb(color.Y), ToSrgb(color.Z));
                var material = new Material
                {
                    Name = name,
                    Color = srgb,
                    Gloss = Math.Clamp(1f - rough, 0.15f, 0.95f),
                    Metal = Math.Clamp(metal, 0f, 1f),
                    Paint = lower.Contains("paint"),
                    Glass = lower.Contains("glass") || blend
                };
                if (material.Glass)
                {
                    // Real car glass looks nearly black (a dark cabin behind it); its reflections do the rest.
                    material.Color = Vector3.Min(srgb, new Vector3(0.05f, 0.06f, 0.07f));
                    material.Gloss = 0.95f;
                    material.Metal = 0.1f;
                }

                if (lower.Contains("light") || lower.Contains("lamp") || lower.Contains("signal") || emissive > 0.2f)
                    material.Glow = 0.6f;
                model.Materials.Add(material);
            }
        }

        // The default material, for primitives without one.
        model.Materials.Add(new Material { Name = "(default)", Color = new Vector3(0.5f), Gloss = 0.4f });
    }

    private static float ToSrgb(float linear) => MathF.Pow(Math.Clamp(linear, 0f, 1f), 1f / 2.2f);

    private static readonly Regex WheelName = new Regex(@"wheel[_\- ]?([fbr])([lr])", RegexOptions.IgnoreCase);

    private static PartKind Classify(string nodeName, PartKind inherited)
    {
        var lower = nodeName.ToLowerInvariant();
        if (inherited == PartKind.Body && lower.Contains("mirror") && lower.Contains("aero")) return PartKind.Aero;
        // Brakes and springs stay on the body: they neither spin nor steer.
        if (lower.Contains("brake") || lower.Contains("spring") || lower.Contains("damper")) return PartKind.Body;
        var match = WheelName.Match(lower);
        if (!match.Success) return inherited;
        var front = match.Groups[1].Value == "f";
        var left = match.Groups[2].Value == "l";
        return front ? left ? PartKind.WheelFL : PartKind.WheelFR : left ? PartKind.WheelBL : PartKind.WheelBR;
    }

    private static void Visit(JsonElement root, byte[] data, int binOffset, int index, Matrix4x4 parent, PartKind inherited,
        Dictionary<PartKind, Part> parts, Model model)
    {
        var node = root.GetProperty("nodes")[index];
        var name = node.TryGetProperty("name", out var n) ? n.GetString() : "";
        var kind = Classify(name, inherited);
        var world = LocalMatrix(node) * parent;
        if (node.TryGetProperty("mesh", out var meshIndex))
        {
            if (!parts.TryGetValue(kind, out var part)) parts[kind] = part = new Part { Kind = kind };
            AppendMesh(root, data, binOffset, root.GetProperty("meshes")[meshIndex.GetInt32()], world, part, model);
        }

        if (node.TryGetProperty("children", out var children))
            foreach (var child in children.EnumerateArray())
                Visit(root, data, binOffset, child.GetInt32(), world, kind, parts, model);
    }

    private static void AppendMesh(JsonElement root, byte[] data, int binOffset, JsonElement mesh, Matrix4x4 world, Part part, Model model)
    {
        foreach (var primitive in mesh.GetProperty("primitives").EnumerateArray())
        {
            if (primitive.TryGetProperty("mode", out var mode) && mode.GetInt32() != 4)
                throw new InvalidDataException("only triangle lists are supported");
            var attributes = primitive.GetProperty("attributes");
            var positions = ReadFloats(root, data, binOffset, attributes.GetProperty("POSITION").GetInt32(), 3);
            var normals = attributes.TryGetProperty("NORMAL", out var na) ? ReadFloats(root, data, binOffset, na.GetInt32(), 3) : null;
            var material = primitive.TryGetProperty("material", out var mi) ? mi.GetInt32() : model.Materials.Count - 1;
            var count = positions.Length / 3;
            var start = part.P.Count;
            for (var i = 0; i < count; i++)
            {
                var p = Vector3.Transform(new Vector3(positions[i * 3], positions[i * 3 + 1], positions[i * 3 + 2]), world);
                var normal = normals != null
                    ? Vector3.Normalize(Vector3.TransformNormal(new Vector3(normals[i * 3], normals[i * 3 + 1], normals[i * 3 + 2]), world))
                    : Vector3.UnitY;
                // glTF is right-handed with +X on the car's left; Unity is left-handed with +X right.
                part.P.Add(new Vector3(-p.X, p.Y, p.Z));
                part.N.Add(new Vector3(-normal.X, normal.Y, normal.Z));
                part.VM.Add(material);
            }

            var indices = primitive.TryGetProperty("indices", out var ix)
                ? ReadIndices(root, data, binOffset, ix.GetInt32())
                : Enumerable.Range(0, count).ToArray();
            for (var i = 0; i + 2 < indices.Length; i += 3)
            {
                // Mirroring X flips the winding.
                part.I.Add(start + indices[i]);
                part.I.Add(start + indices[i + 2]);
                part.I.Add(start + indices[i + 1]);
            }
        }
    }

    private static int Int(JsonElement element, string name) => element.TryGetProperty(name, out var value) ? value.GetInt32() : 0;

    private static float[] ReadFloats(JsonElement root, byte[] data, int binOffset, int accessorIndex, int components)
    {
        var accessor = root.GetProperty("accessors")[accessorIndex];
        if (accessor.GetProperty("componentType").GetInt32() != 5126) throw new InvalidDataException("expected a float accessor");
        var count = accessor.GetProperty("count").GetInt32();
        var view = root.GetProperty("bufferViews")[accessor.GetProperty("bufferView").GetInt32()];
        var offset = binOffset + Int(view, "byteOffset") + Int(accessor, "byteOffset");
        var stride = view.TryGetProperty("byteStride", out var st) ? st.GetInt32() : components * 4;
        var result = new float[count * components];
        for (var i = 0; i < count; i++)
            for (var c = 0; c < components; c++)
                result[i * components + c] = BitConverter.ToSingle(data, offset + i * stride + c * 4);
        return result;
    }

    private static int[] ReadIndices(JsonElement root, byte[] data, int binOffset, int accessorIndex)
    {
        var accessor = root.GetProperty("accessors")[accessorIndex];
        var type = accessor.GetProperty("componentType").GetInt32();
        var size = type == 5125 ? 4 : type == 5123 ? 2 : type == 5121 ? 1 : throw new InvalidDataException("bad index type " + type);
        var count = accessor.GetProperty("count").GetInt32();
        var view = root.GetProperty("bufferViews")[accessor.GetProperty("bufferView").GetInt32()];
        var offset = binOffset + Int(view, "byteOffset") + Int(accessor, "byteOffset");
        var stride = view.TryGetProperty("byteStride", out var st) ? st.GetInt32() : size;
        var result = new int[count];
        for (var i = 0; i < count; i++)
        {
            var at = offset + i * stride;
            result[i] = size == 4 ? (int)BitConverter.ToUInt32(data, at) : size == 2 ? BitConverter.ToUInt16(data, at) : data[at];
        }

        return result;
    }

    private static Matrix4x4 LocalMatrix(JsonElement node)
    {
        if (node.TryGetProperty("matrix", out var m))
        {
            var a = m.EnumerateArray().Select(x => x.GetSingle()).ToArray();
            return new Matrix4x4(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7], a[8], a[9], a[10], a[11], a[12], a[13], a[14], a[15]);
        }

        var t = node.TryGetProperty("translation", out var tr) ? Vec3(tr) : Vector3.Zero;
        var r = node.TryGetProperty("rotation", out var ro)
            ? new Quaternion(ro[0].GetSingle(), ro[1].GetSingle(), ro[2].GetSingle(), ro[3].GetSingle())
            : Quaternion.Identity;
        var s = node.TryGetProperty("scale", out var sc) ? Vec3(sc) : Vector3.One;
        return Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(t);
    }

    private static Vector3 Vec3(JsonElement e) => new Vector3(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle());

    // ------------------------------------------------------------------ mirrors and aero

    /// <summary>One connected piece of a part (welded by position), as a vertex list.</summary>
    private static List<List<int>> Pieces(Part part)
    {
        var parent = Enumerable.Range(0, part.P.Count).ToArray();
        int Find(int v)
        {
            while (parent[v] != v) v = parent[v] = parent[parent[v]];
            return v;
        }

        void Union(int a, int b)
        {
            a = Find(a);
            b = Find(b);
            if (a != b) parent[a] = b;
        }

        var byPosition = new Dictionary<(int, int, int), int>();
        for (var i = 0; i < part.P.Count; i++)
        {
            var p = part.P[i];
            var key = ((int)MathF.Round(p.X * 10000f), (int)MathF.Round(p.Y * 10000f), (int)MathF.Round(p.Z * 10000f));
            if (byPosition.TryGetValue(key, out var other)) Union(i, other);
            else byPosition[key] = i;
        }

        for (var i = 0; i < part.I.Count; i += 3)
        {
            Union(part.I[i], part.I[i + 1]);
            Union(part.I[i], part.I[i + 2]);
        }

        var groups = new Dictionary<int, List<int>>();
        for (var i = 0; i < part.P.Count; i++)
        {
            var root = Find(i);
            if (!groups.TryGetValue(root, out var list)) groups[root] = list = new List<int>();
            list.Add(i);
        }

        return groups.Values.ToList();
    }

    /// <summary>Copies the triangles of the given vertices from one part into another.</summary>
    private static void Append(Part from, IReadOnlyCollection<int> vertices, Part to, Func<Vector3, Vector3> move = null)
    {
        var map = new Dictionary<int, int>();
        foreach (var v in vertices)
        {
            map[v] = to.P.Count;
            to.P.Add(move != null ? move(from.P[v]) : from.P[v]);
            to.N.Add(from.N[v]);
            to.VM.Add(from.VM[v]);
        }

        for (var i = 0; i < from.I.Count; i += 3)
        {
            if (!map.TryGetValue(from.I[i], out var a) || !map.TryGetValue(from.I[i + 1], out var b) || !map.TryGetValue(from.I[i + 2], out var c)) continue;
            to.I.Add(a);
            to.I.Add(b);
            to.I.Add(c);
        }
    }

    /// <summary>
    /// Sorts the "mirrors_and_aero" pieces of a Zuujis car: the door mirrors (drawn oversized, like
    /// toy cars) shrink about the point where they meet the door, rear spoilers become the Spoiler part
    /// (the garage's NONE / STOCK / GT WING option) unless the car keeps its own wing, and the rest
    /// joins the body. Returns the rear aero pieces as a part of their own.
    /// </summary>
    private static Part SortAero(Model model, Part aero, bool keepWing)
    {
        var body = model.Get(PartKind.Body);
        Bounds(body.P, out var min, out var max);
        var width = max.X - min.X;
        var length = max.Z - min.Z;
        var height = max.Y - min.Y;
        var spoiler = new Part { Kind = PartKind.Spoiler };
        var mirrors = new List<(List<int> Piece, Vector3 Min, Vector3 Max)>();
        foreach (var piece in Pieces(aero))
        {
            Bounds(piece.Select(v => aero.P[v]), out var pMin, out var pMax);
            var centre = (pMin + pMax) * 0.5f;
            var size = pMax - pMin;
            var mirror = Math.Max(size.X, Math.Max(size.Y, size.Z)) < 0.30f && Math.Abs(centre.X) > 0.30f * width
                         && centre.Z > min.Z + 0.40f * length && centre.Y > min.Y + 0.45f * height;
            // Spoilers with their uprights and end plates.
            var rear = !mirror && centre.Z < min.Z + 0.25f * length && centre.Y > min.Y + 0.45f * height;
            if (Verbose)
                Console.WriteLine($"           aero piece c {centre.X:F2} {centre.Y:F2} {centre.Z:F2} s {size.X:F2} {size.Y:F2} {size.Z:F2} v {piece.Count}{(mirror ? " MIRROR" : rear ? " REAR" : "")}");
            if (mirror) mirrors.Add((piece, pMin, pMax));
            else if (rear) Append(aero, piece, spoiler);
            else Append(aero, piece, body);
        }

        // Each mirror (housing, glass, stalk) shrinks as one towards its inner edge, where it meets the door.
        foreach (var side in mirrors.GroupBy(m => m.Min.X + m.Max.X > 0f))
        {
            var sMin = side.Select(m => m.Min).Aggregate(Vector3.Min);
            var sMax = side.Select(m => m.Max).Aggregate(Vector3.Max);
            var anchor = new Vector3(side.Key ? sMin.X : sMax.X, (sMin.Y + sMax.Y) * 0.5f, (sMin.Z + sMax.Z) * 0.5f);
            foreach (var m in side) Append(aero, m.Piece, body, p => anchor + (p - anchor) * MirrorScale);
        }

        if (keepWing)
        {
            Append(spoiler, Enumerable.Range(0, spoiler.P.Count).ToList(), body);
            return spoiler;
        }

        if (spoiler.P.Count > 0) model.Parts.Add(spoiler);
        return spoiler;
    }

    private const float MirrorScale = 0.65f;
    private static readonly bool Verbose = Environment.GetEnvironmentVariable("CARCONVERT_VERBOSE") == "1";

    // ------------------------------------------------------------------ rims, reduction

    /// <summary>A rim file: just the car's front-left wheel (hub face outwards = towards -X), as a loose wheel.</summary>
    private static void KeepFrontLeftWheel(Model model)
    {
        var wheel = model.Get(PartKind.WheelFL) ?? throw new InvalidDataException(model.Name + ": no front-left wheel");
        model.Parts.Clear();
        wheel.Kind = PartKind.Single;
        wheel.Pivot = Vector3.Zero;
        model.Parts.Add(wheel);
    }

    /// <summary>The GT wing file: just the car's rear aero, with its origin at the middle of its base.</summary>
    private static void KeepWing(Model model)
    {
        var wing = model.Get(PartKind.Spoiler) ?? throw new InvalidDataException(model.Name + ": no rear wing found");
        model.Parts.Clear();
        Bounds(wing.P, out var min, out var max);
        var origin = new Vector3((min.X + max.X) * 0.5f, min.Y, (min.Z + max.Z) * 0.5f);
        for (var i = 0; i < wing.P.Count; i++) wing.P[i] -= origin;
        model.Parts.Add(wing);
    }

    /// <summary>Shares the triangle budget between the parts by their size and reduces each.</summary>
    private static void Reduce(Model model, int budget)
    {
        var total = model.Parts.Sum(p => p.Triangles);
        if (total <= budget) return;
        foreach (var part in model.Parts)
        {
            var target = Math.Max(60, (int)((long)part.Triangles * budget / total));
            var faceMaterials = new List<int>();
            for (var i = 0; i < part.I.Count; i += 3) faceMaterials.Add(part.VM[part.I[i]]);
            Simplifier.Run(part.P, part.I, faceMaterials, target, out var points, out var indices, out var materials);
            Simplifier.Normals(points, indices, materials, CreaseDegrees, out var p, out var n, out var ix, out var vm);
            part.P = p;
            part.N = n;
            part.I = ix;
            part.VM = vm;
        }
    }

    // ------------------------------------------------------------------ colour

    private static void Colour(Model model)
    {
        foreach (var part in model.Parts)
        {
            part.Colors = new byte[part.P.Count * 4];
            part.Surface = new byte[part.P.Count * 4];
            for (var i = 0; i < part.P.Count; i++)
            {
                var material = model.Materials[part.VM[i]];
                // The hypercar draws a glowing ring round its wheels: a polished rim lip instead.
                if (part.IsWheel && material.Glow > 0f) material = RimLip;
                var paint = material.Paint && !part.IsWheel && part.Kind != PartKind.Single;
                var rgb = paint ? Vector3.One : material.Color;
                part.Colors[i * 4] = ToByte(rgb.X);
                part.Colors[i * 4 + 1] = ToByte(rgb.Y);
                part.Colors[i * 4 + 2] = ToByte(rgb.Z);
                part.Colors[i * 4 + 3] = (byte)(paint ? 255 : 0);
                part.Surface[i * 4] = ToByte(paint ? 0.86f : material.Gloss);
                part.Surface[i * 4 + 1] = ToByte(paint ? 0.35f : material.Metal);
                part.Surface[i * 4 + 2] = ToByte(material.Glow);
            }
        }
    }

    private static readonly Material RimLip = new Material { Name = "(rim lip)", Color = new Vector3(0.78f, 0.79f, 0.80f), Gloss = 0.75f, Metal = 1f };

    private static byte ToByte(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);

    // ------------------------------------------------------------------ stripes

    /// <summary>
    /// Twin racing stripes: ribbons that follow the painted top surfaces (bonnet, roof, boot) a
    /// hair above them, skipping glass and steep faces.
    /// </summary>
    private static void AddStripes(Model model)
    {
        var body = model.Get(PartKind.Body);
        if (body == null) return;
        Bounds(body.P, out var min, out var max);
        var width = max.X - min.X;
        var length = max.Z - min.Z;
        var stripes = new Part { Kind = PartKind.Stripes };
        var colors = new List<byte>();
        var surface = new List<byte>();
        var lift = 0.003f * length;
        var jump = 0.023f * length;
        foreach (var centre in new[] { -0.085f * width, 0.085f * width })
        {
            var half = 0.045f * width;
            var steps = Math.Max(8, (int)(length / (0.008f * length)));
            float? lastLeft = null, lastRight = null;
            var lastZ = 0f;
            for (var s = 0; s <= steps; s++)
            {
                var z = min.Z + length * s / steps;
                var left = TopHit(model, body, centre - half, z);
                var right = TopHit(model, body, centre + half, z);
                if (left.HasValue && right.HasValue && lastLeft.HasValue && lastRight.HasValue
                    && Math.Abs(left.Value - lastLeft.Value) < jump && Math.Abs(right.Value - lastRight.Value) < jump)
                {
                    var l0 = new Vector3(centre - half, lastLeft.Value + lift, lastZ);
                    var r0 = new Vector3(centre + half, lastRight.Value + lift, lastZ);
                    var l1 = new Vector3(centre - half, left.Value + lift, z);
                    var r1 = new Vector3(centre + half, right.Value + lift, z);
                    var normal = Vector3.Normalize(Vector3.Cross(l1 - l0, r0 - l0));
                    var start = stripes.P.Count;
                    foreach (var p in new[] { l0, r0, l1, r1 })
                    {
                        stripes.P.Add(p);
                        stripes.N.Add(normal);
                        stripes.VM.Add(0);
                        colors.AddRange(new byte[] { 240, 240, 236, 0 });
                        surface.AddRange(new byte[] { ToByte(0.86f), ToByte(0.2f), 0, 0 });
                    }

                    stripes.I.AddRange(new[] { start, start + 2, start + 1, start + 1, start + 2, start + 3 });
                }

                lastLeft = left;
                lastRight = right;
                lastZ = z;
            }
        }

        stripes.Colors = colors.ToArray();
        stripes.Surface = surface.ToArray();
        if (stripes.P.Count > 0) model.Parts.Add(stripes);
    }

    /// <summary>Height of the body's top surface at (x, z) if it is a fairly flat painted panel.</summary>
    private static float? TopHit(Model model, Part body, float x, float z)
    {
        var bestY = float.MinValue;
        var ok = false;
        for (var i = 0; i < body.I.Count; i += 3)
        {
            var a = body.P[body.I[i]];
            var b = body.P[body.I[i + 1]];
            var c = body.P[body.I[i + 2]];
            if (x < Math.Min(a.X, Math.Min(b.X, c.X)) || x > Math.Max(a.X, Math.Max(b.X, c.X))
                || z < Math.Min(a.Z, Math.Min(b.Z, c.Z)) || z > Math.Max(a.Z, Math.Max(b.Z, c.Z))) continue;
            var d = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
            if (Math.Abs(d) < 1e-12f) continue;
            var w0 = ((b.Z - c.Z) * (x - c.X) + (c.X - b.X) * (z - c.Z)) / d;
            var w1 = ((c.Z - a.Z) * (x - c.X) + (a.X - c.X) * (z - c.Z)) / d;
            var w2 = 1f - w0 - w1;
            if (w0 < 0f || w1 < 0f || w2 < 0f) continue;
            var y = w0 * a.Y + w1 * b.Y + w2 * c.Y;
            if (y <= bestY) continue;
            bestY = y;
            var normal = Vector3.Normalize(Vector3.Cross(b - a, c - a));
            ok = normal.Y > 0.35f && model.Materials[body.VM[body.I[i]]].Paint;
        }

        return ok ? bestY : (float?)null;
    }

    // ------------------------------------------------------------------ measure / write

    private static void Bounds(IEnumerable<Vector3> points, out Vector3 min, out Vector3 max)
    {
        min = new Vector3(float.MaxValue);
        max = new Vector3(float.MinValue);
        foreach (var p in points)
        {
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }
    }

    private static void Measure(Model model)
    {
        Bounds(model.Parts.Where(p => p.Kind != PartKind.Stripes).SelectMany(p => p.P.Select(v => v + p.Pivot)), out model.Min, out model.Max);
        foreach (var part in model.Parts)
        {
            if (!part.IsWheel && part.Kind != PartKind.Single) continue;
            Bounds(part.P, out var min, out var max);
            model.WheelRadius = Math.Max(model.WheelRadius, (max.Y - min.Y) * 0.5f);
        }

        var body = model.Get(PartKind.Body);
        if (body == null) return;
        Bounds(body.P, out var bodyMin, out var bodyMax);
        var length = bodyMax.Z - bodyMin.Z;
        var rearTop = body.P.Where(p => p.Z < bodyMin.Z + 0.22f * length).Max(p => p.Y);
        model.WingMount = new Vector3(0f, rearTop, bodyMin.Z + 0.11f * length);
        // Driver view: a bonnet camera at driver-eye height just ahead of the windscreen (the windscreen's
        // front-most glass), so the bonnet shows at the bottom of the screen. Roof if no glass.
        var halfWidth = (bodyMax.X - bodyMin.X) * 0.5f;
        var glass = Enumerable.Range(0, body.P.Count)
            .Where(i => model.Materials[body.VM[i]].Glass && Math.Abs(body.P[i].X) < 0.3f * halfWidth && body.P[i].Z > bodyMin.Z + 0.3f * length)
            .Select(i => body.P[i]).ToList();
        if (glass.Count > 0)
        {
            var front = glass.Max(p => p.Z);
            var foot = glass.Where(p => p.Z > front - 0.06f).Min(p => p.Y);
            model.Eye = new Vector3(0f, foot + 0.32f, front + 0.05f);
        }
        else
        {
            var eyeZ = bodyMin.Z + 0.55f * length;
            var roof = body.P.Where(p => Math.Abs(p.Z - eyeZ) < 0.08f * length && Math.Abs(p.X) < 0.3f * halfWidth).Select(p => p.Y).DefaultIfEmpty(bodyMax.Y).Max();
            model.Eye = new Vector3(0f, roof + 0.06f, eyeZ);
        }

        if (EyeOverrides.TryGetValue(model.Name, out var eye)) model.Eye = eye;
    }

    /// <summary>
    /// Driver views placed by hand where the glass does not show the windscreen foot: the hypercar's
    /// tinted canopy runs down to the nose, and the wedge's flat windscreen has vertices only at its
    /// corners. Both a little back from the windscreen foot so the steeply falling nose stays in view.
    /// </summary>
    private static readonly Dictionary<string, Vector3> EyeOverrides = new Dictionary<string, Vector3>
    {
        { "hypercar", new Vector3(0f, 1.22f, 0.85f) },
        { "wedge", new Vector3(0f, 1.15f, 0.80f) },
    };

    private static void WriteVector(BinaryWriter w, Vector3 v)
    {
        w.Write(v.X);
        w.Write(v.Y);
        w.Write(v.Z);
    }

    private static void Write(Model model, string path)
    {
        using var w = new BinaryWriter(File.Create(path));
        w.Write(Encoding.ASCII.GetBytes("KCM1"));
        WriteVector(w, model.Min);
        WriteVector(w, model.Max);
        w.Write(model.WheelRadius);
        WriteVector(w, model.WingMount);
        WriteVector(w, model.Eye);
        w.Write(model.Parts.Count);
        foreach (var part in model.Parts)
        {
            if (part.P.Count > 65535) throw new InvalidDataException(model.Name + " " + part.Kind + " has too many vertices for 16-bit indices");
            w.Write((byte)part.Kind);
            WriteVector(w, part.Pivot);
            w.Write(part.P.Count);
            for (var i = 0; i < part.P.Count; i++)
            {
                WriteVector(w, part.P[i]);
                WriteVector(w, part.N[i]);
                w.Write(part.Colors, i * 4, 4);
                w.Write(part.Surface, i * 4, 4);
            }

            w.Write(part.I.Count);
            foreach (var index in part.I) w.Write((ushort)index);
        }
    }

    private static void Report(Model model)
    {
        var size = model.Max - model.Min;
        if (model.Get(PartKind.Body) != null) Console.WriteLine($"{model.Name,-10} eye {model.Eye.Y:F2} {model.Eye.Z:F2} (top {model.Max.Y:F2})  wing mount {model.WingMount.Y:F2} {model.WingMount.Z:F2}");
        var triangles = model.Parts.Where(p => p.Kind != PartKind.Stripes).Sum(p => p.Triangles);
        Console.WriteLine($"{model.Name,-10} size {size.X:F2} x {size.Y:F2} x {size.Z:F2} m  wheel r {model.WheelRadius:F3}  tris {triangles}  "
                          + $"parts {string.Join(",", model.Parts.Select(p => p.Kind + ":" + p.Triangles))}");
        var used = model.Parts.SelectMany(p => p.VM).Distinct().OrderBy(i => i);
        Console.WriteLine("           materials " + string.Join(", ", used.Select(i =>
        {
            var m = model.Materials[i];
            return $"{m.Name}{(m.Paint ? "[paint]" : "")}{(m.Glass ? "[glass]" : "")}{(m.Glow > 0 ? "[glow]" : "")} #{ToByte(m.Color.X):X2}{ToByte(m.Color.Y):X2}{ToByte(m.Color.Z):X2}";
        })));
        foreach (var part in model.Parts.Where(p => p.IsWheel))
            Console.WriteLine($"           {part.Kind} pivot {part.Pivot.X:F2} {part.Pivot.Y:F2} {part.Pivot.Z:F2}");
    }
}
