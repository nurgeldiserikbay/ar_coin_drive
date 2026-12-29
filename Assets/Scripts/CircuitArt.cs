using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Materials and textures of the circuits: photo textures (Poly Haven, CC0) for asphalt, grass,
/// gravel, sand and concrete, generated textures for things photos cannot tile (tree cards,
/// crowds, clouds, the distant tree line), and the global look shared by every shader: sky
/// colours seen in reflections, fog and the skybox.
/// </summary>
public static class CircuitArt
{
    private static readonly Dictionary<string, Texture2D> Photos = new Dictionary<string, Texture2D>();
    private static readonly Dictionary<(Color, Texture, float, float, float, float, float, float, bool, bool, float, Color), Material> Cache =
        new Dictionary<(Color, Texture, float, float, float, float, float, float, bool, bool, float, Color), Material>();
    private static Shader _world;

    /// <summary>A photo texture from Resources/Circuit (Asphalt, Grass, Gravel, Sand, RedSand, Concrete).</summary>
    public static Texture2D Photo(string name)
    {
        if (Photos.TryGetValue(name, out var texture) && texture != null) return texture;
        texture = Resources.Load<Texture2D>("Circuit/" + name);
        if (texture != null)
        {
            texture.wrapMode = TextureWrapMode.Repeat;
            // The road is seen at a grazing angle all the time: anisotropic filtering keeps it sharp.
            texture.anisoLevel = name == "Asphalt" ? 8 : 4;
        }

        Photos[name] = texture;
        return texture;
    }

    /// <summary>
    /// A material on the World shader. UVs are in game metres, so tile is "texture repeats per game metre".
    /// desaturate turns the photo into grey detail under the colour (grass tinted per venue).
    /// </summary>
    public static Material World(Color color, Texture texture = null, float tile = 1f, float gloss = 0.15f,
        float desaturate = 0f, float gain = 1f, float macro = 0.35f, float metallic = 0f,
        bool cutout = false, bool twoSided = false, float wrap = 0f, Color emission = default)
    {
        var key = (color, texture, tile, gloss, desaturate, gain, macro, metallic, cutout, twoSided, wrap, emission);
        if (Cache.TryGetValue(key, out var cached) && cached != null) return cached;
        if (_world == null) _world = Shader.Find("AR Coin Drive/World");
        var material = new Material(_world) { name = "World " + ColorUtility.ToHtmlStringRGB(color) };
        material.SetColor("_Color", color);
        if (texture != null)
        {
            material.mainTexture = texture;
            material.mainTextureScale = new Vector2(tile, tile);
        }

        material.SetFloat("_Glossiness", gloss);
        material.SetFloat("_Metallic", metallic);
        material.SetFloat("_Desaturate", desaturate);
        material.SetFloat("_DetailGain", gain);
        material.SetFloat("_Macro", macro);
        material.SetFloat("_Wrap", wrap);
        material.SetColor("_Emission", emission);
        material.SetFloat("_Cull", twoSided ? 0f : 2f);
        if (cutout)
        {
            material.EnableKeyword("_CUTOUT");
            material.renderQueue = 2450; // alpha-tested geometry after the opaque ground
        }

        Cache[key] = material;
        return material;
    }

    // ------------------------------------------------------------------ global look

    /// <summary>AR and the garage: a neutral room in reflections, no fog, no sky.</summary>
    public static void ApplyIndoor()
    {
        SetEnvironment(new Color(1.05f, 1.03f, 0.98f), new Color(0.55f, 0.54f, 0.52f), new Color(0.22f, 0.20f, 0.19f));
        // A room: a faint ceiling light panel in the reflections, no venue reflections.
        Shader.SetGlobalFloat("_EnvStudio", 0.3f);
        Shader.SetGlobalFloat("_EnvProbe", 0f);
        RenderSettings.fog = false;
        RenderSettings.skybox = null;
        Shader.SetGlobalTexture("_MacroTex", MacroNoise);
    }

    /// <summary>A circuit: its sky in reflections and on the skybox, and distance haze in its colour.</summary>
    public static void ApplyOutdoor(VenueLook look)
    {
        SetEnvironment(look.Zenith * 1.1f, look.Horizon, look.Ground);
        // The sky gradient stands in until the venue's reflection cubemap has rendered (ARDemoController).
        Shader.SetGlobalFloat("_EnvStudio", 0f);
        Shader.SetGlobalFloat("_EnvProbe", 0f);
        Shader.SetGlobalTexture("_MacroTex", MacroNoise);
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogColor = look.Haze;
        RenderSettings.fogStartDistance = look.FogStart;
        RenderSettings.fogEndDistance = look.FogEnd;

        if (_sky == null) _sky = new Material(Shader.Find("AR Coin Drive/Sky")) { name = "Circuit Sky" };
        _sky.SetColor("_Zenith", look.Zenith);
        _sky.SetColor("_Horizon", look.Horizon);
        _sky.SetColor("_Below", look.Haze);
        _sky.SetColor("_SunColor", look.SunColor);
        _sky.SetVector("_SunDir", -look.SunDirection);
        _sky.SetTexture("_CloudTex", Clouds);
        _sky.SetColor("_CloudColor", look.CloudColor);
        _sky.SetColor("_CloudShade", look.CloudShade);
        _sky.SetFloat("_Cover", look.CloudCover);
        RenderSettings.skybox = _sky;
    }

    private static Material _sky;

    private static void SetEnvironment(Color sky, Color horizon, Color ground)
    {
        Shader.SetGlobalColor("_EnvSky", sky);
        Shader.SetGlobalColor("_EnvHorizon", horizon);
        Shader.SetGlobalColor("_EnvGround", ground);
    }

    // ------------------------------------------------------------------ generated textures

    private static Texture2D _macro;
    private static Texture2D _clouds;
    private static Texture2D _pine;
    private static Texture2D _broadleaf;
    private static Texture2D _palm;
    private static Texture2D _bush;
    private static Texture2D _crowd;
    private static Texture2D _treeLine;
    private static Texture2D _mesas;
    private static Texture2D _tyres;
    private static Texture2D _fence;

    /// <summary>Smooth tileable noise, mean about 0.5 (breaks up tiling on big surfaces).</summary>
    public static Texture2D MacroNoise => _macro ? _macro : (_macro = Build("Macro Noise", 128, 128, (u, v) =>
    {
        var n = Fbm(u, v, 4, 4, 11);
        return new Color(n, n, n, 1f);
    }));

    public static Texture2D Clouds => _clouds ? _clouds : (_clouds = Build("Clouds", 256, 256, (u, v) =>
    {
        var n = Fbm(u, v, 4, 5, 23);
        return new Color(n, n, n, 1f);
    }));

    /// <summary>A conifer card: tiers of drooping branches, sunlit upper left, a short trunk.</summary>
    public static Texture2D Pine => _pine ? _pine : (_pine = BuildCutout("Pine", 128, 256, (u, v) =>
    {
        var x = u - 0.5f;
        var crown = v > 0.07f;
        // Tiers: each one flares out at its bottom edge.
        var tier = Mathf.Repeat(v * 11f + Noise(u, v, 8, 31) * 0.6f, 1f);
        var width = (0.44f * Mathf.Pow(1f - v, 0.95f) + 0.015f) * (0.72f + 0.38f * (1f - tier));
        var ragged = width * (0.78f + 0.4f * Noise(u * 3f, v * 2f, 32, 37));
        var inside = crown && Mathf.Abs(x) < ragged;
        var trunk = v < 0.12f && Mathf.Abs(x) < 0.028f;
        var light = 0.75f + 0.5f * (0.5f - x) * 0.8f + (1f - tier) * 0.12f + (Noise(u, v, 64, 41) - 0.5f) * 0.35f;
        var edge = Mathf.Clamp01(1f - Mathf.Abs(x) / Mathf.Max(0.01f, ragged));
        light *= 0.72f + 0.28f * (1f - edge * edge);
        var color = trunk && !inside ? new Color(0.24f, 0.17f, 0.12f) : new Color(0.09f, 0.17f, 0.10f) * light;
        return new Color(color.r, color.g, color.b, inside || trunk ? 1f : 0f);
    }));

    /// <summary>A round deciduous tree card: clumps of leaves on a trunk.</summary>
    public static Texture2D Broadleaf => _broadleaf ? _broadleaf : (_broadleaf = BuildCutout("Broadleaf", 256, 256, (u, v) =>
    {
        var x = u - 0.5f;
        var y = v - 0.58f;
        var r = Mathf.Sqrt(x * x / 0.17f + y * y / 0.13f);
        var clumps = Fbm(u, v, 6, 3, 53);
        var inside = r < 0.82f + (clumps - 0.5f) * 0.55f && v > 0.2f;
        var trunk = v < 0.4f && Mathf.Abs(x + (v - 0.2f) * 0.05f) < 0.03f * (1.3f - v);
        var light = 0.7f + (0.5f - x) * 0.5f + (v - 0.5f) * 0.6f + (clumps - 0.5f) * 0.9f;
        var color = !inside && trunk ? new Color(0.26f, 0.20f, 0.15f) : new Color(0.13f, 0.24f, 0.09f) * light;
        return new Color(color.r, color.g, color.b, inside || trunk ? 1f : 0f);
    }));

    /// <summary>A palm card: a curved trunk and a crown of drooping fronds.</summary>
    public static Texture2D Palm => _palm ? _palm : (_palm = BuildCutout("Palm", 128, 256, (u, v) =>
    {
        var bend = 0.06f * v * v;
        var x = u - 0.5f - bend;
        var trunk = v < 0.86f && Mathf.Abs(x) < 0.022f + 0.012f * (1f - v);
        var cx = u - 0.5f - 0.06f;
        var cy = v - 0.86f;
        var angle = Mathf.Atan2(cy, cx);
        var radius = Mathf.Sqrt(cx * cx + cy * cy);
        var fronds = Mathf.Abs(Mathf.Sin(angle * 4.5f + 0.4f));
        var droop = cy < 0f ? 1f + cy * 3f : 1f;
        var leaf = radius < 0.42f * droop * (0.55f + 0.45f * fronds) && radius > 0.02f && cy > -0.2f;
        var light = 0.8f + (0.5f - u) * 0.5f + (Noise(u, v, 32, 61) - 0.5f) * 0.4f;
        var ring = Mathf.Repeat(v * 40f, 1f) < 0.25f ? 0.82f : 1f;
        var color = leaf ? new Color(0.17f, 0.30f, 0.10f) * light : new Color(0.42f, 0.34f, 0.25f) * ring * light;
        return new Color(color.r, color.g, color.b, leaf || trunk ? 1f : 0f);
    }));

    /// <summary>A low dry bush card (desert scrub).</summary>
    public static Texture2D Bush => _bush ? _bush : (_bush = BuildCutout("Bush", 128, 64, (u, v) =>
    {
        var x = (u - 0.5f) * 2f;
        var clumps = Fbm(u, v, 8, 3, 71);
        var inside = v < (1f - x * x) * (0.75f + (clumps - 0.5f) * 0.6f);
        var light = 0.75f + v * 0.4f + (clumps - 0.5f) * 0.8f;
        var color = new Color(0.36f, 0.34f, 0.20f) * light;
        return new Color(color.r, color.g, color.b, inside ? 1f : 0f);
    }));

    /// <summary>Spectators in rows (tiles across): heads and shirts in every colour on dark seats.</summary>
    public static Texture2D Crowd => _crowd ? _crowd : (_crowd = Build("Crowd", 256, 64, (u, v) =>
    {
        var column = Mathf.FloorToInt(u * 64f);
        var row = Mathf.FloorToInt(v * 8f);
        var cu = Mathf.Repeat(u * 64f, 1f);
        var cv = Mathf.Repeat(v * 8f, 1f);
        var seed = Hash(column, row, 64, 83);
        if (seed < 0.12f) return new Color(0.16f, 0.17f, 0.20f); // empty seat
        var shirt = Color.HSVToRGB(Hash(column, row, 64, 89), 0.35f + 0.5f * Hash(column, row, 64, 97), 0.45f + 0.5f * seed);
        var skin = Color.Lerp(new Color(0.36f, 0.24f, 0.17f), new Color(0.85f, 0.66f, 0.52f), Hash(column, row, 64, 101));
        var head = (cu - 0.5f) * (cu - 0.5f) + (cv - 0.72f) * (cv - 0.72f) < 0.045f;
        var body = cv < 0.55f && Mathf.Abs(cu - 0.5f) < 0.36f;
        return head ? skin : body ? shirt : new Color(0.16f, 0.17f, 0.20f);
    }));

    /// <summary>The far tree line (tiles around the horizon ring): crowns of different heights.</summary>
    public static Texture2D TreeLine => _treeLine ? _treeLine : (_treeLine = BuildCutout("Tree Line", 1024, 128, (u, v) =>
    {
        var crowns = 0.35f + 0.25f * Noise(u, 0f, 64, 113) + 0.2f * Noise(u, 0f, 192, 127) + 0.15f * Noise(u, 0f, 16, 131);
        var spikes = Mathf.Abs(Mathf.Sin(u * Mathf.PI * 140f)) * 0.08f;
        var inside = v < crowns + spikes;
        var light = 0.75f + (Noise(u, v, 256, 137) - 0.5f) * 0.5f + v * 0.3f;
        var color = new Color(0.10f, 0.17f, 0.11f) * light;
        return new Color(color.r, color.g, color.b, inside ? 1f : 0f);
    }));

    /// <summary>Distant table mountains (desert horizon): flat tops, steep sides, banded rock.</summary>
    public static Texture2D Mesas => _mesas ? _mesas : (_mesas = BuildCutout("Mesas", 1024, 128, (u, v) =>
    {
        var plateau = Mathf.Clamp01((Noise(u, 0f, 12, 151) - 0.38f) * 3.2f);
        var height = 0.18f + 0.62f * Mathf.SmoothStep(0f, 1f, plateau) + 0.08f * Noise(u, 0f, 96, 157);
        var inside = v < height;
        var band = 0.85f + 0.15f * Mathf.Sin(v * 60f + Noise(u, v, 32, 163) * 4f);
        var light = (0.8f + (Noise(u, v, 128, 167) - 0.5f) * 0.3f) * band;
        var color = new Color(0.62f, 0.38f, 0.26f) * light;
        return new Color(color.r, color.g, color.b, inside ? 1f : 0f);
    }));

    /// <summary>A tyre wall seen from the track: stacked tyres, every other stack banded white.</summary>
    public static Texture2D TyreWall => _tyres ? _tyres : (_tyres = Build("Tyre Wall", 128, 64, (u, v) =>
    {
        var stack = Mathf.FloorToInt(u * 4f);
        var cu = Mathf.Repeat(u * 4f, 1f) - 0.5f;
        var cv = Mathf.Repeat(v * 2f, 1f) - 0.5f;
        var r = Mathf.Sqrt(cu * cu + cv * cv * 0.6f);
        var rubber = 0.07f + 0.05f * (1f - r * 2f) + (Noise(u, v, 32, 173) - 0.5f) * 0.03f;
        if (stack % 2 == 1 && Mathf.Abs(cv) < 0.12f) return new Color(0.82f, 0.82f, 0.80f);
        return r > 0.48f ? new Color(0.03f, 0.03f, 0.03f) : new Color(rubber, rubber, rubber * 1.05f);
    }));

    /// <summary>Catch fence mesh: thin diamond wires, transparent between.</summary>
    public static Texture2D Fence => _fence ? _fence : (_fence = BuildCutout("Fence", 64, 64, (u, v) =>
    {
        var a = Mathf.Repeat(u + v, 0.25f) / 0.25f;
        var b = Mathf.Repeat(u - v, 0.25f) / 0.25f;
        var wire = a < 0.12f || b < 0.12f;
        return new Color(0.55f, 0.57f, 0.58f, wire ? 1f : 0f);
    }, 0.5f));

    // ------------------------------------------------------------------ helpers

    private delegate Color PixelFunction(float u, float v);

    private static Texture2D Build(string name, int width, int height, PixelFunction pixel)
    {
        var texture = new Texture2D(width, height, TextureFormat.RGBA32, true)
        {
            name = name,
            wrapMode = TextureWrapMode.Repeat,
            filterMode = FilterMode.Trilinear,
            anisoLevel = 2
        };
        var pixels = new Color32[width * height];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                pixels[y * width + x] = pixel((x + 0.5f) / width, (y + 0.5f) / height);
        texture.SetPixels32(pixels);
        texture.Apply(true, true);
        return texture;
    }

    /// <summary>
    /// Alpha-tested card texture whose smaller mip levels keep the same coverage as the full one
    /// (otherwise distant trees thin out and vanish), with colour everywhere so edges never darken.
    /// </summary>
    private static Texture2D BuildCutout(string name, int width, int height, PixelFunction pixel, float cutoff = 0.5f)
    {
        var texture = new Texture2D(width, height, TextureFormat.RGBA32, true)
        {
            name = name,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Trilinear,
            anisoLevel = 2
        };
        // Horizon bands repeat around the ring but not vertically (else the bottom row bleeds into a line along the top).
        if (name == "Tree Line" || name == "Mesas") texture.wrapModeU = TextureWrapMode.Repeat;
        if (name == "Fence") texture.wrapMode = TextureWrapMode.Repeat;

        var level = new Color[width * height];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                level[y * width + x] = pixel((x + 0.5f) / width, (y + 0.5f) / height);
        var coverage = Coverage(level, 1f, cutoff);
        texture.SetPixels(level, 0);

        var w = width;
        var h = height;
        for (var mip = 1; mip < texture.mipmapCount; mip++)
        {
            var nw = Mathf.Max(1, w / 2);
            var nh = Mathf.Max(1, h / 2);
            var next = new Color[nw * nh];
            for (var y = 0; y < nh; y++)
            {
                for (var x = 0; x < nw; x++)
                {
                    var x0 = Mathf.Min(x * 2, w - 1);
                    var y0 = Mathf.Min(y * 2, h - 1);
                    var x1 = Mathf.Min(x0 + 1, w - 1);
                    var y1 = Mathf.Min(y0 + 1, h - 1);
                    next[y * nw + x] = (level[y0 * w + x0] + level[y0 * w + x1] + level[y1 * w + x0] + level[y1 * w + x1]) * 0.25f;
                }
            }

            // Scale alpha so the share of pixels above the cutoff matches the full-size texture.
            float low = 0.5f, high = 4f;
            for (var step = 0; step < 12; step++)
            {
                var mid = (low + high) * 0.5f;
                if (Coverage(next, mid, cutoff) < coverage) low = mid;
                else high = mid;
            }

            var scale = (low + high) * 0.5f;
            var output = new Color[next.Length];
            for (var i = 0; i < next.Length; i++)
            {
                output[i] = next[i];
                output[i].a = Mathf.Clamp01(next[i].a * scale);
            }

            texture.SetPixels(output, mip);
            level = next;
            w = nw;
            h = nh;
        }

        texture.Apply(false, true);
        return texture;
    }

    private static float Coverage(Color[] pixels, float scale, float cutoff)
    {
        var count = 0;
        foreach (var p in pixels)
            if (p.a * scale >= cutoff) count++;
        return count / (float)pixels.Length;
    }

    // Tileable value noise: the lattice wraps every `period` cells.
    public static float Noise(float u, float v, int period, int seed)
    {
        var x = u * period;
        var y = v * period;
        var x0 = Mathf.FloorToInt(x);
        var y0 = Mathf.FloorToInt(y);
        var fx = x - x0;
        var fy = y - y0;
        fx = fx * fx * (3f - 2f * fx);
        fy = fy * fy * (3f - 2f * fy);
        return Mathf.Lerp(Mathf.Lerp(Hash(x0, y0, period, seed), Hash(x0 + 1, y0, period, seed), fx),
            Mathf.Lerp(Hash(x0, y0 + 1, period, seed), Hash(x0 + 1, y0 + 1, period, seed), fx), fy);
    }

    public static float Hash(int x, int y, int period, int seed)
    {
        x = ((x % period) + period) % period;
        y = ((y % period) + period) % period;
        var h = (uint)(x * 374761393 + y * 668265263 + seed * 2147483647);
        h = (h ^ (h >> 13)) * 1274126177u;
        h ^= h >> 16;
        return (h & 0xFFFFFF) / (float)0xFFFFFF;
    }

    public static float Fbm(float u, float v, int basePeriod, int octaves, int seed)
    {
        var sum = 0f;
        var amplitude = 0.5f;
        var period = basePeriod;
        for (var i = 0; i < octaves; i++)
        {
            sum += Noise(u, v, period, seed + i * 17) * amplitude;
            amplitude *= 0.5f;
            period *= 2;
        }

        return sum / (1f - amplitude * 2f);
    }
}

/// <summary>How a venue is lit and what its sky looks like.</summary>
public sealed class VenueLook
{
    public Color Zenith = new Color(0.27f, 0.47f, 0.80f);
    public Color Horizon = new Color(0.70f, 0.79f, 0.88f);
    public Color Haze = new Color(0.66f, 0.73f, 0.80f);
    public Color Ground = new Color(0.20f, 0.24f, 0.15f);
    public Color SunColor = new Color(1f, 0.96f, 0.88f);
    public Vector3 SunDirection = new Vector3(-0.45f, -0.62f, 0.64f).normalized;
    public float SunIntensity = 1.15f;
    public Color AmbientSky = new Color(0.46f, 0.55f, 0.68f);
    public Color AmbientEquator = new Color(0.42f, 0.45f, 0.44f);
    public Color AmbientGround = new Color(0.20f, 0.22f, 0.15f);
    public Color CloudColor = new Color(1f, 1f, 1f);
    public Color CloudShade = new Color(0.72f, 0.76f, 0.82f);
    public float CloudCover = 0.52f;
    public float FogStart = 18f;
    public float FogEnd = 120f;
}
