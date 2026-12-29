#if UI_CAPTURE
using System.Collections;
using System.IO;
using UnityEngine;

/// <summary>
/// UI review build only (scripting define UI_CAPTURE, Windows player): walks through every screen
/// at several phone and tablet sizes, in portrait and landscape, and saves a screenshot of each.
/// The UI scale is forced to what a real phone of that size in dp would use, so layouts match.
/// Never part of a phone build.
/// </summary>
public sealed partial class ARDemoController
{
    private static readonly (string Name, int Width, int Height)[] CaptureDevices =
    {
        ("phone", 411, 914),     // modern 20:9 phone, in dp
        ("small", 360, 640),     // small 16:9 phone
        ("tablet", 800, 1280)    // 10" tablet
    };

    public static bool CaptureForceAdOffer;

    // Store-art hooks: the player's car drives itself, the UI can be hidden, the camera held still.
    public static bool CaptureAutopilot;
    public static bool CaptureHideUi;
    public static bool CaptureCameraLocked;
    private bool _captureKeepHint;

    private IEnumerator CaptureAllScreens()
    {
        // Keep running when the capture window loses focus: otherwise the game pauses itself
        // (OnApplicationPause opens the pause menu at time scale 0) and the races freeze.
        Application.runInBackground = true;
        // "-car N": drive catalogue car N (e.g. a -laptest of one particular car).
        var args = System.Environment.GetCommandLineArgs();
        var carArg = System.Array.IndexOf(args, "-car");
        if (carArg >= 0 && carArg + 1 < args.Length && int.TryParse(args[carArg + 1], out var carIndex))
        {
            PlayerProfile.Earn(50000);
            PlayerProfile.GrantCar(carIndex);
            PlayerProfile.TryRepair(carIndex);
            GameSettings.CarType = carIndex;
        }

        if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-layouts") >= 0)
        {
            yield return LayoutShots();
            Application.Quit();
            yield break;
        }

        if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-laptest") >= 0)
        {
            yield return LapTest();
            Application.Quit();
            yield break;
        }

        if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-branding") >= 0)
        {
            yield return BrandingShots();
            Application.Quit();
            yield break;
        }

        if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-artrack") >= 0)
        {
            yield return ArTrackShots();
            Application.Quit();
            yield break;
        }

        if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-cars") >= 0)
        {
            yield return CarSheet();
            Application.Quit();
            yield break;
        }

        if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-cockpits") >= 0)
        {
            yield return CockpitShots();
            Application.Quit();
            yield break;
        }

        if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-storeart") >= 0)
        {
            yield return StoreArtShots();
            Application.Quit();
            yield break;
        }

        var folder = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "shots"));
        Directory.CreateDirectory(folder);
        yield return new WaitForSecondsRealtime(2f);

        GameSettings.Track = TrackLayout.Stadium;
        GameSettings.TrackSize = TrackSize.L;
        var enteredGame = false;
        foreach (var device in CaptureDevices)
        {
            foreach (var landscape in new[] { false, true })
            {
                var dpW = landscape ? device.Height : device.Width;
                var dpH = landscape ? device.Width : device.Height;
                // As large as the desktop allows, keeping the phone's shape.
                var k = Mathf.Min(1.6f, 1500f / dpW, 980f / dpH);
                var pxW = Mathf.RoundToInt(dpW * k);
                var pxH = Mathf.RoundToInt(dpH * k);
                Screen.SetResolution(pxW, pxH, FullScreenMode.Windowed);
                for (var i = 0; i < 60 && (Screen.width != pxW || Screen.height != pxH); i++) yield return null;
                UiKit.ForcedScale = Screen.width / (float)dpW;
                var tag = device.Name + (landscape ? "-land" : "-port");
                Debug.Log("CAPTURE size " + tag + " " + Screen.width + "x" + Screen.height + " scale " + UiKit.ForcedScale);

                ClosePauseIfOpen();
                _vipOpen = false;
                _screen = UiScreen.Menu;
                yield return Shot(folder, tag, "01-menu");
                _vipOpen = true;
                yield return Shot(folder, tag, "02-vip");
                _vipOpen = false;
                _screen = UiScreen.Lobby;
                yield return Shot(folder, tag, "03-lobby");
                OpenSettings(UiScreen.Menu);
                yield return Shot(folder, tag, "04-settings");
                OpenGarage(UiScreen.Menu);
                yield return Shot(folder, tag, "05-garage");
                _screen = UiScreen.Tracks;
                yield return Shot(folder, tag, "06-tracks");
                _pickForAR = false;
                _screen = UiScreen.Modes;
                yield return Shot(folder, tag, "06b-modes");
                _screen = UiScreen.Locations;
                yield return Shot(folder, tag, "07-locations");

                if (!enteredGame)
                {
                    EnterVirtualMode();
                    enteredGame = true;
                    yield return new WaitForSecondsRealtime(3f);
                }

                _screen = UiScreen.Game;
                ChangeMode(GameMode.Free);
                yield return Shot(folder, tag, "08-hud-free");
                ChangeMode(GameMode.Race);
                yield return new WaitForSecondsRealtime(0.5f);
                yield return Shot(folder, tag, "09-hud-race");
                ChangeMode(GameMode.Battle);
                yield return new WaitForSecondsRealtime(0.5f);
                yield return Shot(folder, tag, "10-hud-battle");
                OpenPause();
                yield return Shot(folder, tag, "11-pause");
                ClosePause();

                ChangeMode(GameMode.Race);
                yield return new WaitForSecondsRealtime(0.5f);
                _state = GameState.Finished;
                if (_player != null) _player.Place = 1;
                _roundEarned = 360;
                _newBest = true;
                CaptureForceAdOffer = true;
                yield return Shot(folder, tag, "12-results");
                CaptureForceAdOffer = false;
                _adBonus = 360;
                yield return Shot(folder, tag, "13-results-bonus");
                _adBonus = 0;
                StartRound();
            }
        }

        Debug.Log("CAPTURE_DONE " + folder);
        Application.Quit();
    }

    /// <summary>
    /// Google Play listing shots (run the capture build with -storeart): full-screen 1920x1080
    /// landscape, UI sized like a 1080p phone, real races driven by the computer.
    /// Saved to storeart/ next to the exe; tools/StoreArtCompose.ps1 adds the captions.
    /// </summary>
    private IEnumerator StoreArtShots()
    {
        var folder = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "storeart"));
        Directory.CreateDirectory(folder);
        Screen.SetResolution(1920, 1080, FullScreenMode.FullScreenWindow);
        for (var i = 0; i < 120 && (Screen.width != 1920 || Screen.height != 1080); i++) yield return null;
        UiKit.ForcedScale = Screen.width / 732f;
        Debug.Log("STOREART size " + Screen.width + "x" + Screen.height);
        yield return new WaitForSecondsRealtime(2f);

        GameSettings.Track = TrackLayout.Stadium;
        GameSettings.TrackSize = TrackSize.L;
        GameSettings.Bots = 3;
        GameSettings.Location = GameLocation.Forest;

        // The capture save's starter car is worn out from earlier runs: show a repaired red
        // Vortex S with stripes instead, the car on the app icon.
        PlayerProfile.Earn(20000);
        PlayerProfile.GrantCar(3);
        PlayerProfile.TryRepair(3);
        PlayerProfile.SetPaint(3, 0);
        PlayerProfile.TrySetOption(3, PlayerProfile.Option.Stripes, 1);
        GameSettings.CarType = 3;

        // A desktop has no AR; the menu should look as it does on an ARCore phone.
        _arChecked = true;
        _arSupported = true;
        _screen = UiScreen.Menu;
        yield return Shot(folder, "art", "menu");
        OpenGarage(UiScreen.Menu);
        yield return Shot(folder, "art", "garage");

        // Pine Valley: the pack behind the car, the cockpit and a TV camera.
        EnterVirtualMode();
        yield return new WaitForSecondsRealtime(3f);
        _screen = UiScreen.Game;
        if (_mode != GameMode.Race) ChangeMode(GameMode.Race);
        else StartRound();
        _view = ViewMode.Chase;
        _snapChaseCamera = true;
        yield return DriveFor(7f);
        yield return Shot(folder, "art", "forest-chase");
        _view = ViewMode.Driver;
        _snapChaseCamera = true;
        yield return Shot(folder, "art", "forest-cockpit");
        _view = ViewMode.Tv;
        _snapChaseCamera = true;
        yield return Shot(folder, "art", "forest-tv");

        // Red Mesa: behind the car, then without the HUD, then the circuit picker.
        GameSettings.Location = GameLocation.Desert;
        EnterVirtualMode();
        yield return new WaitForSecondsRealtime(2f);
        _view = ViewMode.Chase;
        _snapChaseCamera = true;
        yield return DriveFor(9f);
        yield return Shot(folder, "art", "desert-chase");
        CaptureHideUi = true;
        yield return Shot(folder, "art", "desert-clean");
        CaptureHideUi = false;
        _screen = UiScreen.Locations;
        yield return Shot(folder, "art", "circuits");
        _screen = UiScreen.Game;

        // Bayside: a TV camera on the waterfront and a battle in the infield.
        GameSettings.Location = GameLocation.Coast;
        EnterVirtualMode();
        yield return new WaitForSecondsRealtime(2f);
        _view = ViewMode.Tv;
        _snapChaseCamera = true;
        yield return DriveFor(6f);
        yield return Shot(folder, "art", "coast-tv");
        ChangeMode(GameMode.Battle);
        _view = ViewMode.Chase;
        _snapChaseCamera = true;
        yield return DriveFor(1.5f);
        yield return Shot(folder, "art", "coast-battle");
        ChangeMode(GameMode.Race);

        CaptureAutopilot = false;
        Debug.Log("STOREART_DONE " + folder);
    }

    /// <summary>
    /// Physics check (-laptest): a full race on every circuit with every car driven by the computer,
    /// logging lap times, top speed and barrier contacts per car.
    /// </summary>
    private IEnumerator LapTest()
    {
        Screen.SetResolution(960, 540, FullScreenMode.Windowed);
        yield return new WaitForSecondsRealtime(1f);
        CaptureHideUi = true;
        GameSettings.Bots = 3;
        GameSettings.Difficulty = 2;
        foreach (var location in new[] { GameLocation.Forest, GameLocation.Desert, GameLocation.Coast })
        {
            GameSettings.Location = location;
            EnterVirtualMode();
            yield return new WaitForSecondsRealtime(1f);
            _screen = UiScreen.Game;
            if (_mode != GameMode.Race) ChangeMode(GameMode.Race);
            else StartRound();
            _view = ViewMode.Tv;
            CaptureAutopilot = true;
            _state = GameState.Countdown;
            _countdown = 0.01f;
            Time.timeScale = 2f;

            var count = _cars.Count;
            var lapsDone = new int[count];
            var lapStart = new float[count];
            var lapTimes = new System.Text.StringBuilder[count];
            var maxSpeed = new float[count];
            for (var i = 0; i < count; i++) lapTimes[i] = new System.Text.StringBuilder();
            while (_state != GameState.Finished && _raceTime < 600f)
            {
                for (var i = 0; i < count && i < _cars.Count; i++)
                {
                    var car = _cars[i];
                    maxSpeed[i] = Mathf.Max(maxSpeed[i], car.Speed);
                    var whole = Mathf.FloorToInt(car.Laps);
                    if (whole > lapsDone[i] && whole <= LapCount)
                    {
                        lapTimes[i].Append(' ').Append((_raceTime - lapStart[i]).ToString("0.0"));
                        lapStart[i] = _raceTime;
                        lapsDone[i] = whole;
                    }
                }

                yield return null;
            }

            Time.timeScale = 1f;
            var track = RaceTrack.Shared;
            Debug.Log($"LAPTEST {location} {track.Length * RaceTrack.WorldScale / 1000f:0.00} km, race {_raceTime:0.0} s, state {_state}");
            for (var i = 0; i < count && i < _cars.Count; i++)
            {
                var car = _cars[i];
                Debug.Log($"LAPTEST {location} {car.Name} ({CarCatalog.All[car.SpecIndex].Name}) laps:{lapTimes[i]} | top {maxSpeed[i] * KmhPerSpeed:0} km/h"
                          + $" (car max {car.Spec.TopSpeed * CircuitSpeedMultiplier * KmhPerSpeed:0}) | barrier hits {car.RailHits} | place {car.Place}");
            }

            CaptureAutopilot = false;
        }

        CaptureHideUi = false;
    }

    /// <summary>Every circuit from above, at an angle and from the cars, plus the battle (layout and look review).</summary>
    private IEnumerator LayoutShots()
    {
        var folder = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "layouts"));
        Directory.CreateDirectory(folder);
        Screen.SetResolution(1600, 900, FullScreenMode.Windowed);
        yield return new WaitForSecondsRealtime(2f);
        CaptureHideUi = true;
        GameSettings.Bots = 3;
        foreach (var location in new[] { GameLocation.Forest, GameLocation.Desert, GameLocation.Coast })
        {
            GameSettings.Location = location;
            EnterVirtualMode();
            yield return new WaitForSecondsRealtime(2f);
            _screen = UiScreen.Game;
            if (_mode != GameMode.Race) ChangeMode(GameMode.Race);
            else StartRound();
            var name = location.ToString();
            var bounds = RaceTrack.Shared.Bounds;
            var center = new Vector3(bounds.center.x, 0f, bounds.center.y);
            var span = Mathf.Max(bounds.width, bounds.height);
            yield return new WaitForSecondsRealtime(1f);
            LockCamera(center + new Vector3(0f, span * 0.92f, -0.01f), center);
            _arCamera.fieldOfView = 60f;
            yield return Shot(folder, "top", name);
            LockCamera(center + new Vector3(0f, span * 0.38f, -span * 0.78f), center + new Vector3(0f, 0f, span * 0.05f));
            _arCamera.fieldOfView = 55f;
            yield return Shot(folder, "angle", name);
            // Standing on the grid, looking down the start straight.
            var grid = RaceTrack.Shared.GridPosition(7);
            var ahead = RaceTrack.Shared.PointAt(0.03f, 0f);
            LockCamera(new Vector3(grid.x, 0.07f, grid.y), new Vector3(ahead.x, 0.05f, ahead.y));
            _arCamera.fieldOfView = 60f;
            yield return Shot(folder, "grid", name);
            // Close-up of the first coin over the road.
            if (_coins.Count > 0 && _coins[0] != null)
            {
                var coin = _coins[0].localPosition;
                LockCamera(coin + new Vector3(0.06f, 0.008f, -0.10f), coin);
                _arCamera.fieldOfView = 38f;
                yield return Shot(folder, "coin", name);
            }

            CaptureCameraLocked = false;

            _view = ViewMode.Chase;
            _snapChaseCamera = true;
            yield return DriveFor(8f);
            yield return Shot(folder, "chase", name);
            _view = ViewMode.Driver;
            _snapChaseCamera = true;
            yield return Shot(folder, "cockpit", name);
            _view = ViewMode.Tv;
            _snapChaseCamera = true;
            yield return Shot(folder, "tv", name);
            CaptureAutopilot = false;

            GameSettings.ArenaSize = 1;
            ChangeMode(GameMode.Battle);
            _view = ViewMode.Chase;
            _snapChaseCamera = true;
            yield return Shot(folder, "battle", name);
            ChangeMode(GameMode.Race);
        }

        CaptureHideUi = false;
        CaptureCameraLocked = false;
        _view = ViewMode.Chase;
    }

    /// <summary>Starts the round at once (no countdown) and lets every car race for a while.</summary>
    private IEnumerator DriveFor(float seconds)
    {
        CaptureAutopilot = true;
        if (_screen == UiScreen.Pause) ClosePause();
        Time.timeScale = 1f; // a focus-loss pause hidden behind _screen = Game would freeze the race
        if (_state == GameState.Ready || _state == GameState.Countdown)
        {
            _state = GameState.Countdown;
            _countdown = 0.01f;
        }

        yield return new WaitForSecondsRealtime(seconds);
        SetMessage(null);
        _hint = null;
    }

    /// <summary>Holds the camera at a point in play-area coordinates, looking at another.</summary>
    private void LockCamera(Vector3 localPosition, Vector3 localTarget)
    {
        CaptureCameraLocked = true;
        var position = _arena.TransformPoint(localPosition);
        var target = _arena.TransformPoint(localTarget);
        _arCamera.fieldOfView = 55f;
        _arCamera.transform.SetPositionAndRotation(position, Quaternion.LookRotation(target - position, _arena.up));
    }

    private void ClosePauseIfOpen()
    {
        if (_screen == UiScreen.Pause) ClosePause();
    }

    /// <summary>
    /// App icon art (-branding), saved to branding/ next to the exe with a transparent background:
    /// the Vortex S in racing red, front three-quarter, with a gold coin standing behind it.
    /// tools/BrandingCompose.ps1 puts it on the icon background.
    /// </summary>
    private IEnumerator BrandingShots()
    {
        var folder = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "branding"));
        Directory.CreateDirectory(folder);
        _screen = UiScreen.Settings;
        yield return new WaitForSecondsRealtime(1f);

        var origin = new Vector3(0f, -160f, 0f);
        var root = new GameObject("Branding").transform;
        root.position = origin;
        var spec = CarCatalog.Get(3);
        var car = ProceduralCarFactory.CreateCar(root, spec, GameSettings.CarColors[0], GameSettings.TrimFor(0),
            new CarLook { Paint = 0, Spoiler = 1, Stripes = true });
        car.transform.localRotation = Quaternion.Euler(0f, 212f, 0f);

        // The coin stands behind the car, its face turned up towards the key light so the gold catches it.
        var coin = ProceduralCarFactory.CreateCoin(root, Vector3.zero);
        var bounds = ObstacleMeshes.Coin.bounds.size;
        var thickness = bounds.x < bounds.y && bounds.x < bounds.z ? Vector3.right : bounds.y < bounds.z ? Vector3.up : Vector3.forward;
        var diameter = Mathf.Max(bounds.x, bounds.y, bounds.z);
        coin.transform.localScale = Vector3.one * (0.15f / diameter);
        coin.transform.localRotation = Quaternion.Euler(20f, 30f, 0f) * Quaternion.FromToRotation(thickness, Vector3.back);
        coin.transform.localPosition = new Vector3(0.105f, 0.115f, 0.13f);
        // The studio has no reflection cubemap, so the in-game metallic gold reads brown here:
        // render it mostly diffuse, in the same three tones.
        coin.GetComponent<MeshRenderer>().sharedMaterials = new[]
        {
            ProceduralCarFactory.GetMaterial(new Color(0.98f, 0.78f, 0.36f), 0.62f, 0.12f),
            ProceduralCarFactory.GetMaterial(new Color(0.86f, 0.64f, 0.30f), 0.45f, 0.12f),
            ProceduralCarFactory.GetMaterial(new Color(0.52f, 0.37f, 0.15f), 0.35f, 0.1f)
        };

        var texture = new RenderTexture(1024, 1024, 24, RenderTextureFormat.ARGB32) { antiAliasing = 8 };
        var cameraObject = new GameObject("Branding Camera");
        var shot = cameraObject.AddComponent<Camera>();
        shot.targetTexture = texture;
        shot.clearFlags = CameraClearFlags.SolidColor;
        shot.backgroundColor = new Color(0f, 0f, 0f, 0f);
        shot.nearClipPlane = 0.05f;
        shot.farClipPlane = 5f;
        shot.fieldOfView = 30f;
        shot.enabled = false;
        cameraObject.transform.position = origin + new Vector3(0f, 0.16f, -0.62f);
        cameraObject.transform.LookAt(origin + new Vector3(0.01f, 0.07f, 0.04f));
        yield return null;
        GaragePreview.StudioRender(shot);

        var previous = RenderTexture.active;
        RenderTexture.active = texture;
        var image = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false);
        image.ReadPixels(new Rect(0f, 0f, texture.width, texture.height), 0, 0);
        image.Apply();
        RenderTexture.active = previous;
        File.WriteAllBytes(Path.Combine(folder, "icon-hero.png"), image.EncodeToPNG());
        Object.Destroy(image);
        texture.Release();
        Object.Destroy(cameraObject);
        Object.Destroy(root.gameObject);
        Debug.Log("BRANDING_DONE " + folder);
    }

    /// <summary>
    /// The AR tracks as a phone would see them (-artrack), saved to artrack/ next to the exe: each
    /// layout laid on a plain wooden floor far below the play area, with the grid of cars, seen from
    /// standing height and from low behind the cars.
    /// </summary>
    private IEnumerator ArTrackShots()
    {
        var folder = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "artrack"));
        Directory.CreateDirectory(folder);
        _screen = UiScreen.Settings;
        yield return new WaitForSecondsRealtime(1f);
        var texture = new RenderTexture(1600, 900, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
        var cameraObject = new GameObject("AR Track Camera");
        var shot = cameraObject.AddComponent<Camera>();
        shot.targetTexture = texture;
        shot.clearFlags = CameraClearFlags.SolidColor;
        shot.backgroundColor = new Color(0.12f, 0.13f, 0.14f, 1f);
        shot.nearClipPlane = 0.02f;
        shot.farClipPlane = 30f;
        shot.enabled = false;
        var origin = new Vector3(0f, -120f, 0f);
        foreach (var layout in new[] { TrackLayout.Stadium, TrackLayout.Hairpin, TrackLayout.GrandPrix })
        {
            var root = new GameObject("AR Track Preview").transform;
            root.position = origin;
            var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
            floor.transform.SetParent(root, false);
            floor.transform.localScale = Vector3.one * 1.4f;
            floor.GetComponent<Renderer>().sharedMaterial = ProceduralCarFactory.GetMaterial(new Color(0.55f, 0.43f, 0.31f), 0.35f);
            var track = RaceTrack.Get(layout, TrackSize.L);
            track.CreateVisual(root);
            for (var slot = 0; slot < 4; slot++)
            {
                var spec = CarCatalog.Get(new[] { 0, 3, 4, 6 }[slot]);
                var car = ProceduralCarFactory.CreateCar(root, spec, GameSettings.CarColors[spec.DefaultColor], GameSettings.TrimFor(spec.DefaultColor), CarLook.Stock(spec.DefaultColor));
                var at = track.GridPosition(slot);
                car.transform.localPosition = new Vector3(at.x, 0f, at.y);
                car.transform.localRotation = Quaternion.Euler(0f, track.StartHeading, 0f);
                car.transform.localScale = Vector3.one * CarCatalog.GameScale;
            }

            var start = track.CenterLine[0];
            var heading = Quaternion.Euler(0f, track.StartHeading, 0f);
            var views = new[]
            {
                ("stand", origin + new Vector3(0f, 1.45f, -2.4f), origin, 50f),
                ("low", origin + new Vector3(start.x, 0f, start.y) + heading * new Vector3(0.05f, 0.16f, -0.75f), origin + new Vector3(start.x, 0.02f, start.y) + heading * new Vector3(0f, 0f, 0.6f), 55f)
            };
            foreach (var (name, eye, target, fov) in views)
            {
                cameraObject.transform.position = eye;
                cameraObject.transform.LookAt(target);
                shot.fieldOfView = fov;
                shot.Render();
                SavePreview(texture, Path.Combine(folder, layout + "-" + name + ".png"));
                yield return null;
            }

            root.gameObject.SetActive(false);
            Object.Destroy(root.gameObject);
            yield return null;
        }

        texture.Release();
        Debug.Log("ARTRACK_DONE " + folder);
    }

    /// <summary>
    /// Every car on the garage turntable (-cars), saved to cars/ next to the exe: stock (own wheels,
    /// stock spoiler) from one side, then with the GT wing, another rim and stripes from the other.
    /// </summary>
    private IEnumerator CarSheet()
    {
        var folder = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "cars"));
        Directory.CreateDirectory(folder);
        // The game's own turntable (a second one would stand in the same spot); a screen that
        // does not draw it, so the menu does not swap the car back.
        _screen = UiScreen.Settings;
        yield return new WaitForSecondsRealtime(1f);
        if (_garage == null) _garage = new GaragePreview();
        var preview = _garage;
        for (var i = 0; i < CarCatalog.All.Length; i++)
        {
            var spec = CarCatalog.Get(i);
            for (var variant = 0; variant < 2; variant++)
            {
                var look = new CarLook { Paint = spec.DefaultColor, Spoiler = variant == 0 ? 1 : 2, Rim = variant == 0 ? 0 : 1 + i % 3, Stripes = variant == 1 };
                // Each call turns the turntable half way round, so the two shots show both sides.
                preview.Show(i, look.Paint, PlayerProfile.PackBuild(default, look), new Vector2(720f, 450f), 0f, 180f);
                SavePreview(preview.Texture as RenderTexture, Path.Combine(folder, "car" + i + "-" + spec.Id + "-" + variant + ".png"));
                yield return null;
            }
        }

        preview.Release();
        Debug.Log("CARS_DONE " + folder);
    }

    /// <summary>
    /// Every car in a race at Pine Valley (-cockpits): a few seconds behind the car, then the
    /// driver view, to check how each model reads on the circuit and where its eye point sits.
    /// </summary>
    private IEnumerator CockpitShots()
    {
        var folder = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "cockpits"));
        Directory.CreateDirectory(folder);
        Screen.SetResolution(1280, 720, FullScreenMode.Windowed);
        yield return new WaitForSecondsRealtime(1f);
        CaptureHideUi = true;
        GameSettings.Bots = 3;
        GameSettings.Location = GameLocation.Forest;
        PlayerProfile.Earn(50000);
        for (var i = 0; i < CarCatalog.All.Length; i++)
        {
            PlayerProfile.GrantCar(i);
            PlayerProfile.TryRepair(i);
            GameSettings.CarType = i;
            var first = !_virtualMode;
            EnterVirtualMode();
            yield return new WaitForSecondsRealtime(first ? 3f : 0.5f);
            _screen = UiScreen.Game;
            if (_mode != GameMode.Race) ChangeMode(GameMode.Race);
            else StartRound();
            _view = ViewMode.Chase;
            _snapChaseCamera = true;
            yield return DriveFor(6f);
            yield return Shot(folder, "car" + i, CarCatalog.Get(i).Id + "-chase");
            _view = ViewMode.Driver;
            _snapChaseCamera = true;
            yield return Shot(folder, "car" + i, CarCatalog.Get(i).Id + "-cockpit");
        }

        CaptureHideUi = false;
        CaptureAutopilot = false;
        Debug.Log("COCKPITS_DONE " + folder);
    }

    /// <summary>Saves a transparent preview render over a dark studio grey.</summary>
    private static void SavePreview(RenderTexture texture, string path)
    {
        if (texture == null) return;
        var previous = RenderTexture.active;
        RenderTexture.active = texture;
        var image = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false);
        image.ReadPixels(new Rect(0f, 0f, texture.width, texture.height), 0, 0);
        RenderTexture.active = previous;
        var pixels = image.GetPixels32();
        var back = new Color32(30, 32, 36, 255);
        for (var p = 0; p < pixels.Length; p++)
            pixels[p] = Color32.Lerp(back, new Color32(pixels[p].r, pixels[p].g, pixels[p].b, 255), pixels[p].a / 255f);
        image.SetPixels32(pixels);
        image.Apply();
        File.WriteAllBytes(path, image.EncodeToPNG());
        Object.Destroy(image);
    }

    private IEnumerator Shot(string folder, string tag, string name)
    {
        // Let the screen's fade/slide-in finish and the garage turntable render.
        yield return new WaitForSecondsRealtime(0.9f);
        if (!_captureKeepHint) _hint = null;
        yield return new WaitForEndOfFrame();
        ScreenCapture.CaptureScreenshot(Path.Combine(folder, tag + "-" + name + ".png"));
        yield return null;
        yield return null;
    }
}
#else
public sealed partial class ARDemoController
{
    // Phone builds: the store-art hooks are always off.
    private static readonly bool CaptureAutopilot = false;
    private static readonly bool CaptureHideUi = false;
    private static readonly bool CaptureCameraLocked = false;
}
#endif
