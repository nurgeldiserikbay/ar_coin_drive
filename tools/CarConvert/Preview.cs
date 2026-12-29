using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

/// <summary>
/// Contact sheet of the converted cars (software rasteriser): each car from the front-left in red
/// with its own wheels, and from the rear-right in blue with stripes and one of the rim options.
/// </summary>
internal static class Preview
{
    private const int TileW = 420, TileH = 250, Columns = 4;
    private static readonly string[] Rims = { "rim-sport", "rim-mesh", "rim-deep" };

    public static void Render(Dictionary<string, Model> models, string path, ISet<string> ownWing)
    {
        var cars = models.Values.Where(m => m.Get(PartKind.Body) != null).ToList();
        var tiles = new List<(Model Model, Vector3 Paint, bool Rear, string Rim)>();
        for (var i = 0; i < cars.Count; i++)
        {
            tiles.Add((cars[i], new Vector3(0.78f, 0.07f, 0.06f), false, null));
            tiles.Add((cars[i], new Vector3(0.10f, 0.35f, 0.75f), true, Rims[i % Rims.Length]));
        }

        var rows = (tiles.Count + Columns - 1) / Columns;
        var canvas = new Canvas(TileW * Columns, TileH * rows);
        for (var i = 0; i < tiles.Count; i++)
        {
            var t = tiles[i];
            var wing = t.Rear && !ownWing.Contains(t.Model.Name) && models.TryGetValue("wing", out var w) ? w : null;
            Draw(canvas, (i % Columns) * TileW, (i / Columns) * TileH, t.Model, t.Paint, t.Rear, t.Rim != null && models.TryGetValue(t.Rim, out var r) ? r : null, wing);
        }

        Png.Save(path, canvas.Width, canvas.Height, canvas.Pixels);
    }

    private static void Draw(Canvas canvas, int ox, int oy, Model model, Vector3 paint, bool rear, Model rim, Model wing)
    {
        var items = new List<(Part Part, Matrix4x4 Transform, Model Owner)>();
        foreach (var part in model.Parts)
        {
            if (part.Kind == PartKind.Body) items.Add((part, Matrix4x4.Identity, model));
            // Front: the stock spoiler; rear: the GT wing, placed as RealCarModel.AddWing does.
            else if (part.Kind == PartKind.Spoiler && !rear) items.Add((part, Matrix4x4.Identity, model));
            else if (part.Kind == PartKind.Stripes && rear) items.Add((part, Matrix4x4.Identity, model));
            else if (part.IsWheel)
            {
                if (rim == null)
                {
                    items.Add((part, Matrix4x4.CreateTranslation(part.Pivot), model));
                    continue;
                }

                var single = rim.Parts[0];
                var k = model.WheelRadius / rim.WheelRadius;
                var turn = part.Pivot.X > 0f ? Matrix4x4.CreateRotationY(MathF.PI) : Matrix4x4.Identity;
                items.Add((single, Matrix4x4.CreateScale(k) * turn * Matrix4x4.CreateTranslation(part.Pivot), rim));
            }
        }

        if (wing != null)
        {
            var width = model.Max.X - model.Min.X;
            var k = width * 0.72f / (wing.Max.X - wing.Min.X);
            items.Add((wing.Parts[0], Matrix4x4.CreateScale(k) * Matrix4x4.CreateTranslation(model.WingMount - new Vector3(0f, 0.03f, 0f)), wing));
        }

        var forward = rear ? Vector3.Normalize(new Vector3(-0.8f, -0.42f, 0.9f)) : Vector3.Normalize(new Vector3(0.8f, -0.42f, -0.9f));
        var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, forward));
        var up = Vector3.Cross(forward, right);
        var light = Vector3.Normalize(new Vector3(-0.35f, 0.85f, 0.45f));

        float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
        foreach (var (part, transform, _) in items)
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

        foreach (var (part, transform, owner) in items)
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
                if (part.Colors[i * 4 + 3] > 127) rgb *= paint;
                var gloss = part.Surface[i * 4] / 255f;
                var glow = part.Surface[i * 4 + 2] / 255f;
                var ao = 1f - part.Surface[i * 4 + 3] / 255f;
                var diffuse = 0.36f * ao + 0.64f * Math.Max(0f, Vector3.Dot(normal, light)) * (0.4f + 0.6f * ao);
                var half = Vector3.Normalize(light - forward);
                var spec = MathF.Pow(Math.Max(0f, Vector3.Dot(normal, half)), 8f + 60f * gloss) * gloss * 0.6f;
                shade[i] = Vector3.Lerp(rgb * diffuse + new Vector3(spec), rgb * 1.4f, glow);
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
