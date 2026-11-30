using System;
using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Checks every track layout and size: two parts of the track that are not neighbours must be far
/// enough apart that their barriers (road + curb + turf + foam tube on each side) do not overlap.
/// Also writes a top-view picture of each track to build/tracks (road grey, tight corners red,
/// start line white, stunts yellow) for reviewing the layouts.
/// Run from the menu or in batch mode with -executeMethod TrackLayoutCheck.Run.
/// </summary>
public static class TrackLayoutCheck
{
    [MenuItem("AR Coin Drive/Check Track Layouts")]
    public static void Run()
    {
        var ok = true;
        Directory.CreateDirectory("build/tracks");
        foreach (TrackLayout layout in Enum.GetValues(typeof(TrackLayout)))
        {
            foreach (TrackSize size in Enum.GetValues(typeof(TrackSize)))
            {
                if (size < RaceTrack.MinSize(layout)) continue;
                var track = RaceTrack.Get(layout, size);
                // Each side needs RailOffset plus the tube; keep 2 cm of floor between the two tubes.
                var needed = 2f * (track.RailOffset + RaceTrack.TubeRadius) + RaceTrack.MinBarrierGap;
                var gap = track.ClosestApproach();
                var fits = gap >= needed;
                ok &= fits;
                var stunts = "";
                foreach (var stunt in track.Stunts) stunts += " " + stunt.Kind + "@" + (stunt.Index / (float)track.CenterLine.Count).ToString("0.00");
                Debug.Log($"TRACK_CHECK {layout} {size} (min {RaceTrack.MinSize(layout)}): road {track.RoadHalfWidth * 200f:0} cm, lap {track.Length:0.00} m, tightest r {track.MinTurnRadius() * 100f:0} cm, "
                          + $"closest {gap * 100f:0} cm, needs {needed * 100f:0} cm {(fits ? "OK" : "OVERLAP")}, stunts:{stunts}");
                Picture(track, $"build/tracks/{layout}-{size}.png");
            }
        }

        Debug.Log("TRACK_CHECK_RESULT " + (ok ? "OK" : "OVERLAP"));
        if (Application.isBatchMode) EditorApplication.Exit(ok ? 0 : 1);
    }

    private static void Picture(RaceTrack track, string path)
    {
        const int size = 400;
        var extent = track.Bounds.width * 0.5f;
        var texture = new Texture2D(size, size, TextureFormat.RGB24, false);
        var pixels = new Color32[size * size];
        var line = track.CenterLine;
        var n = line.Count;
        // Curvature per sample (1 / radius) from the turn over +-4 samples.
        var curvature = new float[n];
        for (var i = 0; i < n; i++)
        {
            var a = line[(i - 4 + n) % n];
            var b = line[i];
            var c = line[(i + 4) % n];
            var turn = Vector2.SignedAngle(b - a, c - b) * Mathf.Deg2Rad;
            curvature[i] = Mathf.Abs(turn) / Mathf.Max(0.001f, (c - a).magnitude * 0.5f);
        }

        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var p = new Vector2((x + 0.5f) / size * 2f - 1f, (y + 0.5f) / size * 2f - 1f) * extent;
            var best = 0;
            var bestDistance = float.MaxValue;
            for (var i = 0; i < n; i += 1)
            {
                var d = (line[i] - p).sqrMagnitude;
                if (d < bestDistance) { bestDistance = d; best = i; }
            }

            var distance = Mathf.Sqrt(bestDistance);
            Color color = new Color(0.20f, 0.36f, 0.22f);
            if (distance <= track.RoadHalfWidth)
            {
                var radius = 1f / Mathf.Max(0.0001f, curvature[best]);
                color = radius < 0.35f ? new Color(0.75f, 0.25f, 0.2f) : radius < 0.55f ? new Color(0.65f, 0.5f, 0.3f) : new Color(0.45f, 0.45f, 0.47f);
                if (best < 3 || best > n - 3) color = Color.white;
                foreach (var stunt in track.Stunts)
                    if (Mathf.Abs(best - stunt.Index) < 6) color = stunt.Kind == StuntKind.Loop ? new Color(0.2f, 0.5f, 1f) : Color.yellow;
            }
            else if (distance <= track.RailOffset + RaceTrack.TubeRadius)
            {
                color = new Color(0.1f, 0.1f, 0.1f);
            }

            pixels[y * size + x] = color;
        }

        texture.SetPixels32(pixels);
        texture.Apply();
        File.WriteAllBytes(path, texture.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(texture);
    }
}
