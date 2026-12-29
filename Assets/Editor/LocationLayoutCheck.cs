using System;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Checks every circuit venue: nothing solid (pits, grandstand, trucks) on the road, the run-off
/// or inside the battle ring in the infield, and the grid and the ring on open ground.
/// Run in batch mode with -executeMethod LocationLayoutCheck.Run.
/// </summary>
public static class LocationLayoutCheck
{
    [MenuItem("AR Coin Drive/Check Location Layouts")]
    public static void Run()
    {
        var ok = true;
        foreach (GameLocation location in Enum.GetValues(typeof(GameLocation)))
        {
            var root = new GameObject("Check " + location).transform;
            var venue = CircuitVenue.Build(root, location);
            var track = RaceTrack.Get(CircuitVenue.CircuitOf(location), TrackSize.XL);

            // The road and the barriers: no building may reach them.
            var margin = track.RailOffset + track.BarrierRadius + 0.05f;
            var hits = 0;
            var example = "";
            foreach (var point in track.CenterLine)
            {
                foreach (var obstacle in venue.Obstacles)
                {
                    if (!obstacle.Contains(point, margin)) continue;
                    hits++;
                    if (example.Length == 0) example = " first at (" + point.x.ToString("0.00") + ", " + point.y.ToString("0.00") + ")";
                }
            }

            ok &= hits == 0;
            Debug.Log($"LAYOUT_CHECK {location} circuit {track.Layout} {track.Length * RaceTrack.WorldScale / 1000f:0.00} km, " +
                      $"{venue.Obstacles.Count} buildings, {venue.TvSpots.Count} TV cameras: {(hits == 0 ? "OK" : hits + " blocked samples" + example)}");

            // Battle rings sit at the middle of the infield.
            foreach (ArenaShape shape in Enum.GetValues(typeof(ArenaShape)))
            {
                for (var size = 0; size < BattleArena.SizeRadius.Length; size++)
                {
                    var radius = BattleArena.SizeRadius[size] * 1.3f + 0.1f;
                    var ringHits = 0;
                    var ringExample = "";
                    for (var x = -radius; x <= radius; x += 0.05f)
                    {
                        for (var z = -radius; z <= radius; z += 0.05f)
                        {
                            var point = new Vector2(x, z);
                            if (BattleArena.Norm(point, shape) > radius) continue;
                            var blocked = track.DistanceToCenterLine(point) < track.RailOffset + 0.2f;
                            foreach (var obstacle in venue.Obstacles) blocked |= obstacle.Contains(point, 0.02f);
                            if (!blocked) continue;
                            ringHits++;
                            if (ringExample.Length == 0) ringExample = " first at (" + x.ToString("0.00") + ", " + z.ToString("0.00") + ")";
                        }
                    }

                    ok &= ringHits == 0;
                    Debug.Log($"LAYOUT_CHECK {location} arena {shape} {BattleArena.SizeNames[size]}: {(ringHits == 0 ? "OK" : ringHits + " blocked cells" + ringExample)}");
                }
            }

            UnityEngine.Object.DestroyImmediate(root.gameObject);
            CircuitVenue.Release();
        }

        Debug.Log("LAYOUT_CHECK_RESULT " + (ok ? "OK" : "BLOCKED"));
        if (Application.isBatchMode) EditorApplication.Exit(ok ? 0 : 1);
    }
}
