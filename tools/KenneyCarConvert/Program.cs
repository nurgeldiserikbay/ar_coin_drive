using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;

// Converts Kenney's Car Kit (CC0, www.kenney.nl) GLB models into the game's car mesh files
// (Assets/Resources/Cars/*.bytes). The kit textures every model from one palette atlas; here each
// vertex takes its swatch colour instead, so a car still draws with the one vertex-coloured
// "AR Coin Drive/Car" material. Vertices on the car's main body swatch are flagged as paint (alpha)
// and keep only the swatch's light-to-dark shading, so the garage paint colour replaces the hue.
//
//   dotnet run -c Release -- source ../../Assets/Resources/Cars preview.png
//
// File layout (little-endian): "KCM1", bounds min/max (vec3), wheel radius, wing mount (vec3),
// roof-camera point (vec3), part count, then per part: kind (byte), pivot (vec3), vertex count,
// vertices (position vec3, normal vec3, colour rgba bytes, surface bytes: smoothness, metallic,
// glow, unused), index count, indices (ushort). Positions are Unity axes (x right, y up, z forward)
// in the kit's units; wheel vertices are relative to their pivot (the hub centre).

internal enum PartKind : byte { Body = 0, WheelFL = 1, WheelFR = 2, WheelBL = 3, WheelBR = 4, Spoiler = 5, Stripes = 6, Single = 7 }

internal sealed class Part
{
    public PartKind Kind;
    public Vector3 Pivot;
    public readonly List<Vector3> P = new List<Vector3>();
    public readonly List<Vector3> N = new List<Vector3>();
    public readonly List<Vector2> UV = new List<Vector2>();
    public readonly List<int> I = new List<int>();
    public byte[] Colors;
    public byte[] Surface;

    public int DriverStart = -1, DriverEnd = -1; // the kart driver's vertices

    public bool IsWheel => Kind >= PartKind.WheelFL && Kind <= PartKind.WheelBR;
}

internal sealed class Model
{
    public string Name;
    public readonly List<Part> Parts = new List<Part>();
    public Vector3 Min, Max;
    public float WheelRadius;
    public Vector3 WingMount;
    public Vector3 Eye;
    public (int X, int Y) PaintCell = (-1, -1);
    public Dictionary<(int, int), float> Areas = new Dictionary<(int, int), float>();

    public Part Get(PartKind kind) => Parts.FirstOrDefault(p => p.Kind == kind);
}

internal static class Program
{
    private static readonly (string Name, string File, bool Car)[] Sources =
    {
        ("kart", "kart-oobi", true), ("hatchback", "hatchback-sports", true), ("pickup", "truck", true),
        ("coupe", "sedan-sports", true), ("crossover", "suv-luxury", true), ("offroader", "suv", true),
        ("future", "race-future", true), ("formula", "race", true),
        ("sedan", "sedan", false), ("van", "van", false), ("taxi", "taxi", false),
        ("rim-racing", "wheel-racing", false), ("rim-default", "wheel-default", false), ("rim-dark", "wheel-dark", false),
        ("wing", "debris-spoiler-a", false),
    };

    // Swatch cells forced as the paint cell where the automatic pick is wrong (the kart frame is pale lilac grey).
    private static readonly Dictionary<string, (int, int)> PaintOverrides = new Dictionary<string, (int, int)> { ["kart"] = (5, 2) };

    private static readonly (int, int) GlassCell = (0, 3);
    private static readonly (int, int) HeadlampCell = (1, 3);
    private static readonly (int, int) TailLampCell = (2, 3);
    private static readonly (int, int) HelmetCell = (6, 2);

    private static int Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("usage: KenneyCarConvert <sourceDir> <outDir> [preview.png]");
            return 1;
        }

        var atlas = Png.Load(Path.Combine(args[0], "colormap.png"));
        Directory.CreateDirectory(args[1]);
        var models = new Dictionary<string, Model>();
        foreach (var (name, file, car) in Sources)
        {
            var model = Load(Path.Combine(args[0], file + ".glb"), name);
            Colour(model, atlas);
            if (car) AddStripes(model);
            Measure(model);
            Write(model, Path.Combine(args[1], name + ".bytes"));
            models[name] = model;
            Report(model, atlas);
        }

        if (args.Length > 2) Preview.Render(models, args[2]);
        return 0;
    }

    // ------------------------------------------------------------------ GLB

    private static Model Load(string path, string name)
    {
        var data = File.ReadAllBytes(path);
        if (BitConverter.ToUInt32(data, 0) != 0x46546C67) throw new InvalidDataException(path + " is not a GLB file");
        var jsonLength = BitConverter.ToInt32(data, 12);
        using var json = JsonDocument.Parse(new ReadOnlyMemory<byte>(data, 20, jsonLength));
        var binOffset = 20 + jsonLength + 8;
        var root = json.RootElement;
        var parts = new Dictionary<PartKind, Part>();
        var sceneIndex = root.TryGetProperty("scene", out var s) ? s.GetInt32() : 0;
        var inherited = name.StartsWith("rim-") ? PartKind.Single : name == "wing" ? PartKind.Spoiler : PartKind.Body;
        foreach (var node in root.GetProperty("scenes")[sceneIndex].GetProperty("nodes").EnumerateArray())
            Visit(root, data, binOffset, node.GetInt32(), Matrix4x4.Identity, inherited, parts);

        var model = new Model { Name = name };
        foreach (var part in parts.Values.OrderBy(p => p.Kind))
        {
            if (part.IsWheel)
            {
                Bounds(part.P, out var min, out var max);
                part.Pivot = (min + max) * 0.5f;
                for (var i = 0; i < part.P.Count; i++) part.P[i] -= part.Pivot;
            }

            model.Parts.Add(part);
        }

        return model;
    }

    private static PartKind Classify(string nodeName, PartKind inherited)
    {
        switch (nodeName)
        {
            case "wheel-front-left": return PartKind.WheelFL;
            case "wheel-front-right": return PartKind.WheelFR;
            case "wheel-back-left": return PartKind.WheelBL;
            case "wheel-back-right": return PartKind.WheelBR;
            case "spoiler": return PartKind.Spoiler;
            default: return inherited;
        }
    }

    private static void Visit(JsonElement root, byte[] data, int binOffset, int index, Matrix4x4 parent, PartKind inherited, Dictionary<PartKind, Part> parts)
    {
        var node = root.GetProperty("nodes")[index];
        var name = node.TryGetProperty("name", out var n) ? n.GetString() : "";
        var kind = Classify(name, inherited);
        var world = LocalMatrix(node) * parent;
        var start = parts.TryGetValue(kind, out var existing) ? existing.P.Count : 0;
        if (node.TryGetProperty("mesh", out var meshIndex))
        {
            if (!parts.TryGetValue(kind, out var part)) parts[kind] = part = new Part { Kind = kind };
            AppendMesh(root, data, binOffset, root.GetProperty("meshes")[meshIndex.GetInt32()], world, part);
        }

        if (node.TryGetProperty("children", out var children))
            foreach (var child in children.EnumerateArray())
                Visit(root, data, binOffset, child.GetInt32(), world, kind, parts);

        if (name == "character" && parts.TryGetValue(kind, out var driver)) ShrinkDriver(driver, start, driver.P.Count);
    }

    // The kart's cartoon driver has a head as wide as the kart: shrink the figure about its seat.
    private const float DriverScale = 0.6f;

    private static void ShrinkDriver(Part part, int start, int end)
    {
        if (end <= start) return;
        Bounds(part.P.Skip(start).Take(end - start), out var min, out var max);
        var seat = new Vector3((min.X + max.X) * 0.5f, min.Y, (min.Z + max.Z) * 0.5f);
        for (var i = start; i < end; i++) part.P[i] = seat + (part.P[i] - seat) * DriverScale;
        part.DriverStart = start;
        part.DriverEnd = end;
    }

    private static void AppendMesh(JsonElement root, byte[] data, int binOffset, JsonElement mesh, Matrix4x4 world, Part part)
    {
        foreach (var primitive in mesh.GetProperty("primitives").EnumerateArray())
        {
            if (primitive.TryGetProperty("mode", out var mode) && mode.GetInt32() != 4)
                throw new InvalidDataException("only triangle lists are supported");
            var attributes = primitive.GetProperty("attributes");
            var positions = ReadFloats(root, data, binOffset, attributes.GetProperty("POSITION").GetInt32(), 3);
            var normals = ReadFloats(root, data, binOffset, attributes.GetProperty("NORMAL").GetInt32(), 3);
            var uvs = ReadFloats(root, data, binOffset, attributes.GetProperty("TEXCOORD_0").GetInt32(), 2);
            var count = positions.Length / 3;
            var start = part.P.Count;
            for (var i = 0; i < count; i++)
            {
                var p = Vector3.Transform(new Vector3(positions[i * 3], positions[i * 3 + 1], positions[i * 3 + 2]), world);
                var normal = Vector3.Normalize(Vector3.TransformNormal(new Vector3(normals[i * 3], normals[i * 3 + 1], normals[i * 3 + 2]), world));
                // glTF is right-handed with +X on the model's left; Unity is left-handed with +X right.
                part.P.Add(new Vector3(-p.X, p.Y, p.Z));
                part.N.Add(new Vector3(-normal.X, normal.Y, normal.Z));
                part.UV.Add(new Vector2(uvs[i * 2], uvs[i * 2 + 1]));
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

    // ------------------------------------------------------------------ colour

    private static (int, int) Cell(Vector2 uv) => (Math.Clamp((int)(uv.X * 8f), 0, 7), Math.Clamp((int)(uv.Y * 4f), 0, 3));

    private static Vector3 Sample(Png.Image atlas, Vector2 uv)
    {
        var x = Math.Clamp((int)(uv.X * atlas.Width), 0, atlas.Width - 1);
        var y = Math.Clamp((int)(uv.Y * atlas.Height), 0, atlas.Height - 1);
        return atlas.Rgb(x, y);
    }

    /// <summary>A swatch's flat colour (each cell is a flat left half and a gradient right half).</summary>
    private static Vector3 CellBase(Png.Image atlas, (int X, int Y) cell) =>
        atlas.Rgb(cell.X * atlas.Width / 8 + atlas.Width / 32, cell.Y * atlas.Height / 4 + atlas.Height / 8);

    private static float Luma(Vector3 c) => c.X * 0.3f + c.Y * 0.59f + c.Z * 0.11f;
    private static float MaxOf(Vector3 c) => Math.Max(c.X, Math.Max(c.Y, c.Z));
    private static float MinOf(Vector3 c) => Math.Min(c.X, Math.Min(c.Y, c.Z));
    private static float Saturation(Vector3 c) => MaxOf(c) <= 0f ? 0f : (MaxOf(c) - MinOf(c)) / MaxOf(c);

    private static void Colour(Model model, Png.Image atlas)
    {
        // The paint swatch: the saturated colour covering most of the body (or of a lone part).
        var source = model.Get(PartKind.Body) ?? model.Parts[0];
        for (var i = 0; i < source.I.Count; i += 3)
        {
            var a = source.P[source.I[i]];
            var b = source.P[source.I[i + 1]];
            var c = source.P[source.I[i + 2]];
            var cell = Cell(source.UV[source.I[i]]);
            model.Areas[cell] = model.Areas.GetValueOrDefault(cell) + Vector3.Cross(b - a, c - a).Length() * 0.5f;
        }

        var best = (-1, -1);
        var bestArea = 0f;
        foreach (var (cell, area) in model.Areas)
        {
            var color = CellBase(atlas, cell);
            if (cell == GlassCell || Saturation(color) < 0.3f || MaxOf(color) < 0.25f) continue;
            if (area > bestArea)
            {
                bestArea = area;
                best = cell;
            }
        }

        if (PaintOverrides.TryGetValue(model.Name, out var forced)) best = forced;
        model.PaintCell = best;
        var paintBase = best.Item1 >= 0 ? CellBase(atlas, best) : Vector3.One;

        foreach (var part in model.Parts)
        {
            part.Colors = new byte[part.P.Count * 4];
            part.Surface = new byte[part.P.Count * 4];
            for (var i = 0; i < part.P.Count; i++)
            {
                var cell = Cell(part.UV[i]);
                var color = Sample(atlas, part.UV[i]);
                // The kart driver's white helmet takes the paint too (a red kart, a red helmet).
                var helmet = i >= part.DriverStart && i < part.DriverEnd && cell == HelmetCell;
                var paint = !part.IsWheel && part.Kind != PartKind.Single && (cell == best || helmet);
                Vector3 rgb;
                float gloss, metal, glow = 0f;
                if (paint)
                {
                    // Keep the swatch's shading only; the paint colour supplies the hue.
                    rgb = new Vector3(Math.Clamp(Luma(color) / Math.Max(0.02f, Luma(paintBase)), 0.5f, 1f));
                    gloss = 0.86f;
                    metal = 0.35f;
                }
                else
                {
                    rgb = color;
                    (gloss, metal) = SurfaceFor(cell, color);
                    if (cell == HeadlampCell || cell == TailLampCell) glow = 0.55f;
                }

                part.Colors[i * 4] = ToByte(rgb.X);
                part.Colors[i * 4 + 1] = ToByte(rgb.Y);
                part.Colors[i * 4 + 2] = ToByte(rgb.Z);
                part.Colors[i * 4 + 3] = (byte)(paint ? 255 : 0);
                part.Surface[i * 4] = ToByte(gloss);
                part.Surface[i * 4 + 1] = ToByte(metal);
                part.Surface[i * 4 + 2] = ToByte(glow);
            }
        }
    }

    private static (float Gloss, float Metal) SurfaceFor((int, int) cell, Vector3 color)
    {
        if (cell == GlassCell) return (0.95f, 0.1f);                                  // windows
        if (MaxOf(color) < 0.36f && Saturation(color) < 0.3f) return (0.32f, 0.02f);  // tyres, trim, underbody
        if (MinOf(color) > 0.8f) return (0.7f, 0.2f);                                 // white and chrome bits
        return (0.55f, 0.05f);
    }

    private static byte ToByte(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);

    // ------------------------------------------------------------------ stripes

    /// <summary>
    /// Twin racing stripes: ribbons that follow the painted top surfaces (bonnet, roof, boot) a
    /// hair above them, skipping glass and steep faces.
    /// </summary>
    private static void AddStripes(Model model)
    {
        var body = model.Get(PartKind.Body);
        Bounds(body.P, out var min, out var max);
        var width = max.X - min.X;
        var length = max.Z - min.Z;
        var stripes = new Part { Kind = PartKind.Stripes };
        var colors = new List<byte>();
        var surface = new List<byte>();
        const float lift = 0.008f;
        foreach (var centre in new[] { -0.085f * width, 0.085f * width })
        {
            var half = 0.045f * width;
            var steps = Math.Max(8, (int)(length / 0.02f));
            float? lastLeft = null, lastRight = null;
            var lastZ = 0f;
            for (var s = 0; s <= steps; s++)
            {
                var z = min.Z + length * s / steps;
                var left = TopHit(model, body, centre - half, z);
                var right = TopHit(model, body, centre + half, z);
                if (left.HasValue && right.HasValue && lastLeft.HasValue && lastRight.HasValue
                    && Math.Abs(left.Value - lastLeft.Value) < 0.06f && Math.Abs(right.Value - lastRight.Value) < 0.06f)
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
                        stripes.UV.Add(Vector2.Zero);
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
            var d = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
            if (Math.Abs(d) < 1e-9f) continue;
            var w0 = ((b.Z - c.Z) * (x - c.X) + (c.X - b.X) * (z - c.Z)) / d;
            var w1 = ((c.Z - a.Z) * (x - c.X) + (a.X - c.X) * (z - c.Z)) / d;
            var w2 = 1f - w0 - w1;
            if (w0 < 0f || w1 < 0f || w2 < 0f) continue;
            var y = w0 * a.Y + w1 * b.Y + w2 * c.Y;
            if (y <= bestY) continue;
            bestY = y;
            var normal = Vector3.Normalize(Vector3.Cross(b - a, c - a));
            ok = normal.Y > 0.35f && Cell(body.UV[body.I[i]]) == model.PaintCell;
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
        model.Eye = new Vector3(0f, bodyMax.Y + 0.06f, bodyMin.Z + 0.55f * length);
    }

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
            if (part.P.Count > 65535) throw new InvalidDataException(model.Name + " part too big for 16-bit indices");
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

    private static void Report(Model model, Png.Image atlas)
    {
        var size = model.Max - model.Min;
        Console.WriteLine($"{model.Name,-12} size {size.X:F3} x {size.Y:F3} x {size.Z:F3}  wheel r {model.WheelRadius:F3}  paint cell {model.PaintCell}  parts {string.Join(",", model.Parts.Select(p => p.Kind + ":" + p.P.Count))}");
        var flipped = 0;
        var total = 0;
        foreach (var part in model.Parts)
            for (var i = 0; i < part.I.Count; i += 3)
            {
                var a = part.P[part.I[i]];
                var face = Vector3.Cross(part.P[part.I[i + 1]] - a, part.P[part.I[i + 2]] - a);
                if (face.LengthSquared() < 1e-12f) continue;
                total++;
                if (Vector3.Dot(face, part.N[part.I[i]] + part.N[part.I[i + 1]] + part.N[part.I[i + 2]]) < 0f) flipped++;
            }

        Console.WriteLine($"             faces against their normals: {flipped}/{total}");
        // Which side each wheel's hub (the light-coloured face) is on: it should be the outside.
        foreach (var part in model.Parts.Where(p => p.IsWheel || p.Kind == PartKind.Single))
        {
            var sum = 0f;
            var count = 0;
            for (var i = 0; i < part.P.Count; i++)
            {
                if (part.Colors[i * 4] + part.Colors[i * 4 + 1] + part.Colors[i * 4 + 2] < 3 * 110) continue;
                sum += part.P[i].X;
                count++;
            }

            Console.WriteLine($"             {part.Kind} pivot x {part.Pivot.X:F2} hub at x {(count > 0 ? sum / count : 0f):F3}");
        }
        foreach (var (cell, area) in model.Areas.OrderByDescending(x => x.Value).Take(6))
        {
            var c = CellBase(atlas, cell);
            Console.WriteLine($"             cell {cell} area {area:F3} colour #{ToByte(c.X):X2}{ToByte(c.Y):X2}{ToByte(c.Z):X2}");
        }
    }
}

// ---------------------------------------------------------------------- preview

internal static class Preview
{
    private struct Look
    {
        public Vector3 Paint;
        public int Rim;      // 0 own wheels, 1 racing, 2 default, 3 dark
        public int Spoiler;  // 0 none, 1 own, 2 GT wing
        public bool Stripes;
    }

    private static readonly string[] Rims = { null, "rim-racing", "rim-default", "rim-dark" };
    private const int TileW = 260, TileH = 180, Columns = 4;

    public static void Render(Dictionary<string, Model> models, string path)
    {
        var tiles = new List<(Model, Look)>();
        foreach (var name in new[] { "kart", "hatchback", "pickup", "coupe", "crossover", "offroader", "future", "formula" })
        {
            tiles.Add((models[name], new Look { Paint = new Vector3(0.80f, 0.08f, 0.06f), Spoiler = 1 }));
            tiles.Add((models[name], new Look { Paint = new Vector3(0.10f, 0.62f, 0.78f), Rim = 1 + tiles.Count / 2 % 3, Spoiler = 2, Stripes = true }));
        }

        foreach (var name in new[] { "sedan", "van", "taxi" })
            tiles.Add((models[name], new Look { Paint = new Vector3(0.95f, 0.75f, 0.10f), Spoiler = 1 }));

        var rows = (tiles.Count + Columns - 1) / Columns;
        var canvas = new Canvas(TileW * Columns, TileH * rows);
        for (var i = 0; i < tiles.Count; i++)
            Draw(canvas, (i % Columns) * TileW, (i / Columns) * TileH, tiles[i].Item1, tiles[i].Item2, models);
        Png.Save(path, canvas.Width, canvas.Height, canvas.Pixels);
    }

    private static void Draw(Canvas canvas, int ox, int oy, Model model, Look look, Dictionary<string, Model> models)
    {
        var items = new List<(Part Part, Matrix4x4 Transform)>();
        foreach (var part in model.Parts)
        {
            switch (part.Kind)
            {
                case PartKind.Body:
                    items.Add((part, Matrix4x4.Identity));
                    break;
                case PartKind.Spoiler:
                    if (look.Spoiler == 1) items.Add((part, Matrix4x4.Identity));
                    break;
                case PartKind.Stripes:
                    if (look.Stripes) items.Add((part, Matrix4x4.Identity));
                    break;
                default:
                    if (!part.IsWheel) break;
                    if (look.Rim == 0)
                    {
                        items.Add((part, Matrix4x4.CreateTranslation(part.Pivot)));
                        break;
                    }

                    var rim = models[Rims[look.Rim]];
                    var k = model.WheelRadius / rim.WheelRadius;
                    var turn = part.Pivot.X > 0f ? Matrix4x4.CreateRotationY(MathF.PI) : Matrix4x4.Identity;
                    items.Add((rim.Parts[0], Matrix4x4.CreateScale(k) * turn * Matrix4x4.CreateTranslation(part.Pivot)));
                    break;
            }
        }

        if (look.Spoiler == 2)
        {
            var wing = models["wing"];
            var wingWidth = wing.Max.X - wing.Min.X;
            var k = (model.Max.X - model.Min.X) * 0.72f / wingWidth;
            items.Add((wing.Parts[0], Matrix4x4.CreateScale(k) * Matrix4x4.CreateTranslation(model.WingMount - new Vector3(0f, 0.03f, 0f))));
        }

        // Camera from the front-left, above.
        var forward = Vector3.Normalize(new Vector3(0.75f, -0.55f, -0.85f));
        var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, forward));
        var up = Vector3.Cross(forward, right);
        var light = Vector3.Normalize(new Vector3(-0.35f, 0.85f, 0.45f));

        var minX = float.MaxValue; var maxX = float.MinValue; var minY = float.MaxValue; var maxY = float.MinValue;
        foreach (var (part, transform) in items)
            foreach (var p in part.P)
            {
                var w = Vector3.Transform(p, transform);
                var sx = Vector3.Dot(w, right);
                var sy = Vector3.Dot(w, up);
                minX = Math.Min(minX, sx); maxX = Math.Max(maxX, sx); minY = Math.Min(minY, sy); maxY = Math.Max(maxY, sy);
            }

        var scale = Math.Min((TileW - 20) / (maxX - minX), (TileH - 20) / (maxY - minY));
        var cx = ox + TileW * 0.5f - (minX + maxX) * 0.5f * scale;
        var cy = oy + TileH * 0.5f + (minY + maxY) * 0.5f * scale;

        foreach (var (part, transform) in items)
        {
            var screen = new Vector3[part.P.Count];
            var world = new Vector3[part.P.Count];
            var shade = new Vector3[part.P.Count];
            for (var i = 0; i < part.P.Count; i++)
            {
                world[i] = Vector3.Transform(part.P[i], transform);
                screen[i] = new Vector3(cx + Vector3.Dot(world[i], right) * scale, cy - Vector3.Dot(world[i], up) * scale, Vector3.Dot(world[i], forward));
                var normal = Vector3.Normalize(Vector3.TransformNormal(part.N[i], transform));
                var rgb = new Vector3(part.Colors[i * 4], part.Colors[i * 4 + 1], part.Colors[i * 4 + 2]) / 255f;
                if (part.Colors[i * 4 + 3] > 127) rgb *= look.Paint;
                shade[i] = rgb * (0.38f + 0.62f * Math.Max(0f, Vector3.Dot(normal, light)));
            }

            for (var i = 0; i < part.I.Count; i += 3)
            {
                int a = part.I[i], b = part.I[i + 1], c = part.I[i + 2];
                // Back faces are culled, so a wrong winding shows up as an inside-out car.
                if (Vector3.Dot(Vector3.Cross(world[b] - world[a], world[c] - world[a]), forward) >= 0f) continue;
                canvas.Triangle(screen[a], screen[b], screen[c], shade[a], shade[b], shade[c], ox, oy, TileW, TileH);
            }
        }
    }
}

internal sealed class Canvas
{
    public readonly int Width, Height;
    public readonly byte[] Pixels;
    private readonly float[] _depth;

    public Canvas(int width, int height)
    {
        Width = width;
        Height = height;
        Pixels = new byte[width * height * 4];
        _depth = new float[width * height];
        for (var i = 0; i < _depth.Length; i++)
        {
            _depth[i] = float.MaxValue;
            Pixels[i * 4] = 46; Pixels[i * 4 + 1] = 50; Pixels[i * 4 + 2] = 58; Pixels[i * 4 + 3] = 255;
        }
    }

    public void Triangle(Vector3 a, Vector3 b, Vector3 c, Vector3 ca, Vector3 cb, Vector3 cc, int clipX, int clipY, int clipW, int clipH)
    {
        var x0 = Math.Max(clipX, (int)Math.Floor(Math.Min(a.X, Math.Min(b.X, c.X))));
        var x1 = Math.Min(clipX + clipW - 1, (int)Math.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X))));
        var y0 = Math.Max(clipY, (int)Math.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y))));
        var y1 = Math.Min(clipY + clipH - 1, (int)Math.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y))));
        var area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        if (Math.Abs(area) < 1e-6f) return;
        for (var y = y0; y <= y1; y++)
            for (var x = x0; x <= x1; x++)
            {
                var px = x + 0.5f;
                var py = y + 0.5f;
                var w0 = ((b.X - px) * (c.Y - py) - (b.Y - py) * (c.X - px)) / area;
                var w1 = ((c.X - px) * (a.Y - py) - (c.Y - py) * (a.X - px)) / area;
                var w2 = 1f - w0 - w1;
                if (w0 < 0f || w1 < 0f || w2 < 0f) continue;
                var depth = w0 * a.Z + w1 * b.Z + w2 * c.Z;
                var index = y * Width + x;
                if (depth >= _depth[index]) continue;
                _depth[index] = depth;
                var color = ca * w0 + cb * w1 + cc * w2;
                Pixels[index * 4] = (byte)Math.Clamp((int)(color.X * 255f), 0, 255);
                Pixels[index * 4 + 1] = (byte)Math.Clamp((int)(color.Y * 255f), 0, 255);
                Pixels[index * 4 + 2] = (byte)Math.Clamp((int)(color.Z * 255f), 0, 255);
            }
    }
}

// ---------------------------------------------------------------------- PNG

internal static class Png
{
    public sealed class Image
    {
        public int Width, Height;
        public byte[] Rgba;
        public Vector3 Rgb(int x, int y) => new Vector3(Rgba[(y * Width + x) * 4], Rgba[(y * Width + x) * 4 + 1], Rgba[(y * Width + x) * 4 + 2]) / 255f;
    }

    private static int Be32(byte[] d, int at) => (d[at] << 24) | (d[at + 1] << 16) | (d[at + 2] << 8) | d[at + 3];

    public static Image Load(string path)
    {
        var d = File.ReadAllBytes(path);
        int width = 0, height = 0, colorType = 0, bitDepth = 0;
        var idat = new MemoryStream();
        for (var at = 8; at < d.Length;)
        {
            var length = Be32(d, at);
            var type = Encoding.ASCII.GetString(d, at + 4, 4);
            if (type == "IHDR")
            {
                width = Be32(d, at + 8);
                height = Be32(d, at + 12);
                bitDepth = d[at + 16];
                colorType = d[at + 17];
                if (d[at + 20] != 0) throw new InvalidDataException("interlaced PNG");
            }
            else if (type == "IDAT") idat.Write(d, at + 8, length);
            else if (type == "IEND") break;
            at += 12 + length;
        }

        if (bitDepth != 8 || (colorType != 6 && colorType != 2)) throw new InvalidDataException("only 8-bit RGB/RGBA PNGs");
        var bpp = colorType == 6 ? 4 : 3;
        idat.Position = 0;
        var raw = new MemoryStream();
        using (var z = new ZLibStream(idat, CompressionMode.Decompress)) z.CopyTo(raw);
        var r = raw.ToArray();
        var stride = width * bpp;
        var pixels = new byte[height * stride];
        for (var y = 0; y < height; y++)
        {
            var filter = r[y * (stride + 1)];
            for (var x = 0; x < stride; x++)
            {
                var value = r[y * (stride + 1) + 1 + x];
                int left = x >= bpp ? pixels[y * stride + x - bpp] : 0;
                int up = y > 0 ? pixels[(y - 1) * stride + x] : 0;
                int corner = x >= bpp && y > 0 ? pixels[(y - 1) * stride + x - bpp] : 0;
                int predictor;
                switch (filter)
                {
                    case 0: predictor = 0; break;
                    case 1: predictor = left; break;
                    case 2: predictor = up; break;
                    case 3: predictor = (left + up) / 2; break;
                    case 4:
                        var p = left + up - corner;
                        var pa = Math.Abs(p - left);
                        var pb = Math.Abs(p - up);
                        var pc = Math.Abs(p - corner);
                        predictor = pa <= pb && pa <= pc ? left : pb <= pc ? up : corner;
                        break;
                    default: throw new InvalidDataException("bad PNG filter");
                }

                pixels[y * stride + x] = (byte)(value + predictor);
            }
        }

        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            rgba[i * 4] = pixels[i * bpp];
            rgba[i * 4 + 1] = pixels[i * bpp + 1];
            rgba[i * 4 + 2] = pixels[i * bpp + 2];
            rgba[i * 4 + 3] = bpp == 4 ? pixels[i * bpp + 3] : (byte)255;
        }

        return new Image { Width = width, Height = height, Rgba = rgba };
    }

    public static void Save(string path, int width, int height, byte[] rgba)
    {
        var raw = new MemoryStream();
        for (var y = 0; y < height; y++)
        {
            raw.WriteByte(0);
            raw.Write(rgba, y * width * 4, width * 4);
        }

        var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, true)) raw.WriteTo(z);
        using var file = File.Create(path);
        file.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var header = new byte[13];
        WriteBe(header, 0, width);
        WriteBe(header, 4, height);
        header[8] = 8;
        header[9] = 6;
        Chunk(file, "IHDR", header);
        Chunk(file, "IDAT", compressed.ToArray());
        Chunk(file, "IEND", Array.Empty<byte>());
    }

    private static void WriteBe(byte[] d, int at, int v)
    {
        d[at] = (byte)(v >> 24);
        d[at + 1] = (byte)(v >> 16);
        d[at + 2] = (byte)(v >> 8);
        d[at + 3] = (byte)v;
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var head = new byte[8];
        WriteBe(head, 0, data.Length);
        Encoding.ASCII.GetBytes(type, 0, 4, head, 4);
        s.Write(head, 0, 8);
        s.Write(data, 0, data.Length);
        var crc = Crc(head, 4, 4, 0xFFFFFFFFu);
        crc = Crc(data, 0, data.Length, crc) ^ 0xFFFFFFFFu;
        var tail = new byte[4];
        WriteBe(tail, 0, (int)crc);
        s.Write(tail, 0, 4);
    }

    private static uint[] _table;

    private static uint Crc(byte[] data, int offset, int count, uint crc)
    {
        if (_table == null)
        {
            _table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                var c = n;
                for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                _table[n] = c;
            }
        }

        for (var i = offset; i < offset + count; i++) crc = _table[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
        return crc;
    }
}
