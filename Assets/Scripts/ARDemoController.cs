using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

/// <summary>
/// AR Coin Drive: scan and tap the floor (or play in the virtual living room), then drive an RC
/// buggy. FREE DRIVE lets it roam the room, bump into real obstacles seen by the depth sensor
/// and into cones, tyres and walls the player places; RACE is five laps of an RC track; BATTLE
/// pushes the others out of a shrinking ring. Up to four players on the local network.
///
/// This file: start-up, screens, AR placement, the virtual room, camera, building and world
/// collisions. See the .Cars, .Network and .UI parts for the rest.
/// Real obstacle sensing is approximate and device-dependent.
/// </summary>
public sealed partial class ARDemoController : MonoBehaviour
{
    private enum GameState { Placing, Ready, Countdown, Racing, Finished }
    // Values are sent over the network: keep Race = 0 and Battle = 1.
    private enum GameMode { Race, Battle, Free }
    private enum UiScreen { Menu, Lobby, Settings, Game, Pause, Garage, Tracks, Locations, Modes }

    private const float FreeARHalfExtent = ARDepthObstacleDetector.HalfExtent - 0.15f;
    private const float ARStartTimeout = 12f;
    private const float RcScale = 18f;

    // AR rig
    private ARSession _session;
    private Camera _arCamera;
    private ARRaycastManager _raycastManager;
    private ARPlaneManager _planeManager;
    private ARCameraManager _cameraManager;
    private ARAnchorManager _anchorManager;
    private ARAnchor _anchor;
    private ARDepthObstacleDetector _depthDetector;
    private int _cameraFrameCount;
    private bool _arChecked;
    private bool _arSupported = true;
    private float _scanStartTime;

    // Virtual venue (a full-size circuit)
    private bool _virtualMode;
    private Transform _virtualTable;
    private VenueInfo _venue;
    private enum ViewMode { Tv, Chase, Driver }
    private ViewMode _view = ViewMode.Chase;
    private int _tvSpot = -1;
    private float _chaseHeading;
    private static RenderTexture _venueReflections;
    private bool OnCircuit => _virtualMode && RaceTrack.Shared.IsCircuit;
    private bool _snapChaseCamera;

    // Play area and round
    private Light _keyLight;
    private Transform _arena;
    private Transform _roundRoot;
    private GameObject _trackVisual;
    private Transform _battleRing;
    private Rect _bounds = Rect.MinMaxRect(-HalfArena, -HalfArena, HalfArena, HalfArena);
    private GameMode _mode = GameMode.Free;
    private GameState _state = GameState.Placing;
    private float _countdown;
    private float _raceTime;
    private float _goFlashUntil;
    private float _bestTime;
    private bool _newBest;

    // Garage coins earned this round.
    private int _roundEarned;
    private int _adBonus; // coins added by the rewarded ad this round (0 = not watched)
    private int _placePrize;
    private int _coinsRewarded;
    private bool _prizeGiven;
    private float _earnFlashAt = -10f;

    // Free-drive building
    private readonly List<WorldObstacle> _placed = new List<WorldObstacle>();
    private readonly List<GameObject> _placedObjects = new List<GameObject>();
    private Transform _placedRoot;
    private bool _buildMode;
    private ObstacleKind _buildKind = ObstacleKind.Cone;

    // Input
    private float _driveInput;
    private float _steerInput;

    // Messages
    private string _message = "";
    private float _messageTime;
    private string _hint;
    private float _hintUntil;
    private float _hintStart;
    private string _toast;
    private float _toastUntil;

    private void Awake()
    {
        GameSettings.ApplyOrientation();
        GameSettings.ApplyFrameRate();
        Input.compensateSensors = true;
        _ui = new UiKit();
        _arCamera = Camera.main;
        ARRigSetup.EnsureRig(_arCamera);
        _session = FindAnyObjectByType<ARSession>();
        _raycastManager = FindAnyObjectByType<ARRaycastManager>();
        _planeManager = FindAnyObjectByType<ARPlaneManager>();
        // The scene still holds an old flat-tint plane prefab; without it ARRigSetup gives each plane the
        // dot grid and a white edge, which read much better as "found floor".
        if (_planeManager != null) _planeManager.planePrefab = null;
        _cameraManager = FindAnyObjectByType<ARCameraManager>();
        if (_cameraManager != null) _cameraManager.frameReceived += OnCameraFrameReceived;
        _anchorManager = FindAnyObjectByType<ARAnchorManager>();
        _depthDetector = FindAnyObjectByType<ARDepthObstacleDetector>();
        _bestTime = GameSettings.BestTime("Race");
        CircuitArt.ApplyIndoor();
        _keyLight = EnsureSceneLight();
        ConfigureShadows(4f);
        SetAmbient(new Color(0.62f, 0.63f, 0.66f), new Color(0.48f, 0.46f, 0.44f), new Color(0.26f, 0.24f, 0.22f));

        // Match the virtual light to the real room on AR devices.
        if (_cameraManager != null && !_cameraManager.TryGetComponent<ARLightEstimation>(out _))
            _cameraManager.gameObject.AddComponent<ARLightEstimation>().Configure(_keyLight);
        if (_arCamera != null)
        {
            _arCamera.nearClipPlane = 0.03f;
            _arCamera.cullingMask &= ~(1 << GaragePreview.Layer);
        }
        _ = GameAudio.Instance;
        _screen = UiScreen.Menu;
    }

    private void Start()
    {
        GameStore.Init();
        GameAds.Init();
        StartCoroutine(CheckARSupport());
#if UI_CAPTURE
        StartCoroutine(CaptureAllScreens());
#endif
    }

    /// <summary>Learns whether AR can run; the menu disables AR play if it cannot.</summary>
    private IEnumerator CheckARSupport()
    {
        if (ARSession.state == ARSessionState.None || ARSession.state == ARSessionState.CheckingAvailability)
            yield return ARSession.CheckAvailability();
        _arSupported = ARSession.state != ARSessionState.Unsupported;
        _arChecked = true;
    }

    private void OnApplicationPause(bool paused)
    {
        // A full-screen ad also pauses the app; that must not open the pause menu.
        if (paused && _screen == UiScreen.Game && _arena != null && !IsOnline && !GameAds.Showing) OpenPause();
        if (paused) CommitWear(); // the app may be closed from the background
        // A render texture can lose its contents while the app is in the background.
        if (!paused && _virtualMode && _venue != null && _virtualTable != null && _venueReflections != null && !_venueReflections.IsCreated())
            StartCoroutine(RenderVenueReflections(_virtualTable, _venue.Bounds, _venue.FarClip));
    }

    private void OnDestroy()
    {
        if (_cameraManager != null) _cameraManager.frameReceived -= OnCameraFrameReceived;
        _net?.Dispose();
        _net = null;
        Time.timeScale = 1f;
        AudioListener.pause = false;
    }

    private void OnCameraFrameReceived(ARCameraFrameEventArgs args) => _cameraFrameCount++;

    // ------------------------------------------------------------------ lighting

    private static Light EnsureSceneLight()
    {
        foreach (var existing in FindObjectsByType<Light>())
            if (existing.type == LightType.Directional) return existing;

        var lightObject = new GameObject("AR Key Light");
        lightObject.transform.rotation = Quaternion.Euler(55f, -35f, 0f);
        var keyLight = lightObject.AddComponent<Light>();
        keyLight.type = LightType.Directional;
        keyLight.intensity = 1.05f;
        return keyLight;
    }

    /// <summary>Real-time soft shadows sized for a car a few metres from the camera.</summary>
    private void ConfigureShadows(float distance)
    {
        QualitySettings.shadows = ShadowQuality.All;
        QualitySettings.shadowResolution = ShadowResolution.High;
        QualitySettings.shadowCascades = 1;
        QualitySettings.shadowDistance = distance;
        QualitySettings.shadowProjection = ShadowProjection.StableFit;
        if (_keyLight == null) return;
        _keyLight.shadows = LightShadows.Soft;
        _keyLight.shadowStrength = 0.85f;
        // Default biases are tuned for metre-sized objects and detach a 20 cm car's shadow.
        _keyLight.shadowBias = 0.01f;
        _keyLight.shadowNormalBias = 0.08f;
        _keyLight.shadowNearPlane = 0.1f;
    }

    /// <summary>Sky / horizon / ground ambient written straight into the ambient probe.</summary>
    private static void SetAmbient(Color sky, Color equator, Color ground)
    {
        var sh = new UnityEngine.Rendering.SphericalHarmonicsL2();
        sh.AddAmbientLight(equator);
        sh.AddDirectionalLight(Vector3.up, (sky - equator) * 1.3f, 1f);
        sh.AddDirectionalLight(Vector3.down, (ground - equator) * 1.3f, 1f);
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Skybox;
        RenderSettings.ambientProbe = sh;
    }

    // ------------------------------------------------------------------ frame

    private void Update()
    {
        var dt = Time.deltaTime;
        _ui.BeginInput();
        ARRigSetup.EnsurePlaneVisuals(_planeManager);
        UpdatePlaneVisuals();

        UpdateNetwork();
        _leftHeld = _rightHeld = _goHeld = _backHeld = false;
        _stickInput = Vector2.zero;
        HandleBackButton();
        RunUi();
        HandleFreeTouches();
        ReadDriveInput();
        UpdateReticle();
        if (_depthDetector != null) _depthDetector.Paused = _mode != GameMode.Free;
        if (_arena != null && !_virtualMode && _screen == UiScreen.Game && ARSession.state == ARSessionState.SessionInitializing)
            ShowHint("AR lost track. Point the phone at the play area.");

        if (_arena != null)
        {
            if (IsClient) UpdateClient(dt);
            else SimulateGame(dt);
            UpdateCarVisuals(dt);
            UpdateRewards();
        }
    }

    private void OnGUI()
    {
        if (Event.current.type != EventType.Repaint) return;
        if (CaptureHideUi) return;
        _ui.BeginDraw();
        RunUi();
    }

    /// <summary>Taps and drags that no button used: placing the floor, building, looking around.</summary>
    private void HandleFreeTouches()
    {
        if (_screen != UiScreen.Game) return;

        foreach (var tap in _ui.FreeTaps())
        {
            if (_arena == null && !_virtualMode) TryPlaceArena(tap);
            else if (_buildMode) HandleBuildTap(tap);
        }
    }

    private void ReadDriveInput()
    {
        var steer = (_rightHeld ? 1f : 0f) - (_leftHeld ? 1f : 0f);
        if (GameSettings.Steering == SteeringSetting.Tilt)
        {
            // Tilt like a steering wheel: gravity along the screen's x axis.
            var tilt = Input.acceleration.x;
            steer = Mathf.Abs(tilt) < 0.06f ? 0f : Mathf.Clamp((tilt - Mathf.Sign(tilt) * 0.06f) * 2.6f, -1f, 1f);
        }

#if UNITY_EDITOR
        var keySteer = Input.GetAxisRaw("Horizontal");
        var keyDrive = Input.GetAxisRaw("Vertical");
        if (Mathf.Abs(keySteer) > 0.1f) steer = Mathf.Sign(keySteer);
        if (keyDrive > 0.1f) _goHeld = true;
        if (keyDrive < -0.1f) _backHeld = true;
#endif
        _steerInput = steer;
        _driveInput = _goHeld == _backHeld ? 0f : _goHeld ? 1f : ReverseInput;
        if (GameSettings.Steering == SteeringSetting.Stick && _stickInput != Vector2.zero) StickToDrive(_stickInput, out _driveInput, out _steerInput);
    }

    private bool _stickReversing;

    /// <summary>
    /// Camera-relative driving: the stick points where the car should go as seen on screen.
    /// The car steers towards that direction; when it points behind the stopped car it backs
    /// up instead (like pulling back on an RC remote), which also frees a car stuck at a wall.
    /// </summary>
    private static string GoHint => GameSettings.Steering == SteeringSetting.Stick ? "Push the stick" : "Hold GO";

    private void StickToDrive(Vector2 stick, out float drive, out float steer)
    {
        drive = steer = 0f;
        var amount = Mathf.Clamp01((stick.magnitude - 0.18f) / 0.72f);
        if (amount <= 0f || _player == null || _arena == null || _arCamera == null)
        {
            _stickReversing = false;
            return;
        }

        var up = _arena.up;
        var view = _arCamera.transform;
        // Looking straight down, the top of the screen is "forward".
        var forward = Vector3.ProjectOnPlane(view.forward, up);
        if (forward.sqrMagnitude < 0.04f) forward = Vector3.ProjectOnPlane(view.up, up);
        forward.Normalize();
        var right = Vector3.Cross(up, forward);
        var local = _arena.InverseTransformDirection(right * stick.x + forward * stick.y);
        var wanted = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
        var error = Mathf.DeltaAngle(_player.Heading, wanted);
        var behind = Mathf.Abs(error);

        if (_stickReversing) _stickReversing = behind > 100f;
        else _stickReversing = behind > 145f && _player.Speed < 0.08f;

        if (_stickReversing)
        {
            // Swing the tail towards the stick: in reverse the steering works the other way.
            var tailError = Mathf.DeltaAngle(_player.Heading + 180f, wanted);
            steer = Mathf.Clamp(-tailError / 28f, -1f, 1f);
            drive = ReverseInput * amount;
            return;
        }

        steer = Mathf.Clamp(error / 28f, -1f, 1f);
        // Ease off in sharp turns so the car tightens its line instead of running wide.
        drive = amount * Mathf.Lerp(1f, 0.55f, Mathf.InverseLerp(35f, 120f, behind));
    }

    // ------------------------------------------------------------------ messages

    private void SetMessage(string text)
    {
        if (text == _message) return;
        _message = text;
        _messageTime = Time.unscaledTime;
    }

    /// <summary>
    /// Pops a short message over the race. Repeating the one already showing only keeps it up, so a
    /// hint sent every frame does not restart its pop and stay stuck at the enlarged size.
    /// </summary>
    private void ShowHint(string text)
    {
        if (text != _hint || Time.time >= _hintUntil) _hintStart = Time.time;
        _hint = text;
        _hintUntil = Time.time + 1.4f;
    }

    private void ShowToast(string text)
    {
        _toast = text;
        _toastUntil = Time.unscaledTime + 3.5f;
    }

    // ------------------------------------------------------------------ entering play

    /// <summary>Starts scanning the real floor (AR) for single player or a network game.</summary>
    private void BeginAR()
    {
        _garage?.Release();
        _screen = UiScreen.Game;
        _scanStartTime = Time.unscaledTime;
        _state = GameState.Placing;
        SetMessage("Move your phone slowly over the floor, then tap it to place your play area.");
    }

    private GameLocation _location;

    /// <summary>Builds (or rebuilds) the virtual venue: the circuit, its surroundings, light and sky.</summary>
    private void BuildLocation(GameLocation location)
    {
        if (_virtualTable != null)
        {
            _virtualTable.gameObject.SetActive(false);
            Destroy(_virtualTable.gameObject);
            CircuitVenue.Release();
        }

        _location = location;
        _virtualTable = new GameObject("Venue " + location).transform;
        RaceTrack.Select(CircuitVenue.CircuitOf(location), TrackSize.XL);
        _venue = CircuitVenue.Build(_virtualTable, location);
        _tvSpot = -1;
        var look = _venue.Look;
        if (_arCamera != null)
        {
            _arCamera.clearFlags = CameraClearFlags.Skybox;
            _arCamera.nearClipPlane = 0.02f;
            _arCamera.farClipPlane = _venue.FarClip;
        }

        if (_keyLight != null)
        {
            _keyLight.transform.rotation = Quaternion.LookRotation(look.SunDirection);
            _keyLight.color = look.SunColor;
            _keyLight.intensity = look.SunIntensity;
        }

        ConfigureShadows(_venue.ShadowDistance);
        SetAmbient(look.AmbientSky, look.AmbientEquator, look.AmbientGround);
        CircuitArt.ApplyOutdoor(look);
        StartCoroutine(RenderVenueReflections(_virtualTable, _venue.Bounds, _venue.FarClip));
    }

    /// <summary>
    /// Real reflections in the car paint and glass: the venue (sky, tree line, stands, track) rendered
    /// once into a cubemap from above the middle of the circuit. The car shader switches from its
    /// sky gradient to the cubemap when it is ready. A camera of our own rather than a reflection
    /// probe: probes only reach renderers inside their box and fall back to a black sky otherwise.
    /// </summary>
    private System.Collections.IEnumerator RenderVenueReflections(Transform venue, Rect bounds, float farClip)
    {
        Shader.SetGlobalFloat("_EnvProbe", 0f);
        yield return null; // the venue's first frame: everything in it has started
        if (venue == null || venue != _virtualTable) yield break;
        if (_venueReflections == null)
        {
            _venueReflections = new RenderTexture(128, 128, 16, RenderTextureFormat.ARGB32)
            {
                dimension = UnityEngine.Rendering.TextureDimension.Cube,
                useMipMap = true,
                autoGenerateMips = false,
                name = "Venue Reflections"
            };
        }

        var cameraObject = new GameObject("Venue Reflection Camera");
        cameraObject.transform.position = venue.TransformPoint(new Vector3(bounds.center.x, 0.15f, bounds.center.y));
        var reflectionCamera = cameraObject.AddComponent<Camera>();
        reflectionCamera.enabled = false;
        reflectionCamera.clearFlags = CameraClearFlags.Skybox;
        reflectionCamera.nearClipPlane = 0.05f;
        reflectionCamera.farClipPlane = farClip;
        var shadows = QualitySettings.shadows;
        QualitySettings.shadows = ShadowQuality.Disable;
        var rendered = reflectionCamera.RenderToCubemap(_venueReflections, 63);
        QualitySettings.shadows = shadows;
        Destroy(cameraObject);
        if (!rendered) yield break;
        _venueReflections.GenerateMips();
        Shader.SetGlobalTexture("_EnvCube", _venueReflections);
        Shader.SetGlobalFloat("_EnvProbe", 1f);
    }

    private void EnterVirtualMode()
    {
        _garage?.Release();
        _screen = UiScreen.Game;
        if (_virtualMode)
        {
            if (GameSettings.Location != _location)
            {
                BuildLocation(GameSettings.Location);
                ApplyTrackChoice(); // every venue has its own circuit
                StartRound();
            }

            return;
        }

        if (_arena != null) ResetToScanning();
        _virtualMode = true;

        // Shut down every AR feature so nothing keeps waiting for tracking or the camera feed.
        if (_planeManager != null)
        {
            _planeManager.SetTrackablesActive(false);
            _planeManager.enabled = false;
            _planeManager = null;
        }

        if (_raycastManager != null) _raycastManager.enabled = false;
        if (_anchorManager != null) _anchorManager.enabled = false;
        _anchorManager = null;
        if (_depthDetector != null)
        {
            _depthDetector.SetArena(null);
            _depthDetector.enabled = false;
            _depthDetector = null;
        }

        if (_arCamera != null)
        {
            if (_arCamera.TryGetComponent<ARCameraBackground>(out var background)) background.enabled = false;
            if (_arCamera.TryGetComponent<AROcclusionManager>(out var occlusion)) occlusion.enabled = false;
            if (_arCamera.TryGetComponent<ARLightEstimation>(out var estimation)) estimation.enabled = false;
            if (_arCamera.TryGetComponent<ARCameraManager>(out var cameraManager)) cameraManager.enabled = false;
            ARRigSetup.SetPoseDriverEnabled(_arCamera, false);
        }

        if (_session != null) _session.enabled = false;

        BuildLocation(GameSettings.Location);
        _arena = new GameObject("Bounded Play Area").transform;
        _arena.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        CreateArenaVisuals();
        StartRound();
    }

    /// <summary>Back to the main menu: reloading the scene restarts AR cleanly.</summary>
    private void ReturnToMenu()
    {
        _net?.Dispose();
        _net = null;
        Time.timeScale = 1f;
        AudioListener.pause = false;
        CircuitVenue.Release(); // runtime meshes outlive the scene
        SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
    }

    private void OpenPause()
    {
        _screen = UiScreen.Pause;
        _buildMode = false;
        if (!IsOnline)
        {
            Time.timeScale = 0f;
            AudioListener.pause = true;
        }
    }

    private void ClosePause()
    {
        _screen = UiScreen.Game;
        Time.timeScale = 1f;
        AudioListener.pause = false;
    }

    // ------------------------------------------------------------------ AR placement

    /// <summary>Explains AR start-up problems while scanning instead of leaving the player stuck.</summary>
    private string GetPlacingMessage()
    {
        switch (ARSession.state)
        {
            case ARSessionState.NeedsInstall:
            case ARSessionState.Installing:
                return "Google Play Services for AR is needed. Install it, or race on the circuits.";
            case ARSessionState.Unsupported:
                return "AR is not available on this phone. Race on the circuits instead.";
        }

        if (_cameraFrameCount == 0 && Time.unscaledTime - _scanStartTime > ARStartTimeout)
            return "The AR camera is not starting. Check the camera permission, or race on the circuits.";
        return ScanAdvice();
    }

    private void TryPlaceArena(Vector2 screenPosition)
    {
        if (_raycastManager == null)
        {
            ShowToast("AR setup is missing. Use Tools > AR Coin Drive > Create Demo Scene.");
            return;
        }

        // A tap on a found floor places it there; any other tap (or PLACE) uses the ring.
        Pose hitPose;
        ARPlane floorPlane;
        if (screenPosition.x < 0f || !FindFloor(screenPosition, out hitPose, out floorPlane))
        {
            if (!_reticleValid)
            {
                ShowToast("No floor found yet. Point at the floor and sweep the phone slowly left and right.");
                return;
            }

            hitPose = _reticlePose;
            floorPlane = _reticlePlane;
        }

        // FindFloor turns the play area to face the player (a plane's own yaw is arbitrary),
        // so the start straight runs across the view instead of at a random angle.
        var arenaPose = new Pose(hitPose.position + hitPose.up * 0.008f, hitPose.rotation);

        _anchor = null;
        var anchorDescriptor = _anchorManager != null ? _anchorManager.descriptor : null;
        if (_anchorManager != null && anchorDescriptor != null && anchorDescriptor.supportsTrackableAttachments)
            _anchor = _anchorManager.AttachAnchor(floorPlane, arenaPose);

        _arena = new GameObject("Bounded Play Area").transform;
        if (_anchor != null)
        {
            _arena.SetParent(_anchor.transform, false);
            _arena.localPosition = Vector3.zero;
            _arena.localRotation = Quaternion.identity;
        }
        else
        {
            _arena.SetPositionAndRotation(arenaPose.position, arenaPose.rotation);
        }

        CreateArenaVisuals();
        CreateShadowCatcher();
        if (_depthDetector != null) _depthDetector.SetArena(_arena);
        GameAudio.Instance.Play(GameAudio.Sfx.Place);
        StartRound();
        if (_anchor == null) ShowToast("Placed without an AR anchor. Avoid walking far from this spot.");
    }

    /// <summary>Invisible floor that lets virtual shadows fall on the real floor.</summary>
    private void CreateShadowCatcher()
    {
        var shader = Shader.Find("AR Coin Drive/Shadow Catcher");
        if (shader == null || _arena == null) return;
        const float half = ARDepthObstacleDetector.HalfExtent;
        var mesh = new Mesh { name = "Shadow Catcher" };
        mesh.SetVertices(new[]
        {
            new Vector3(-half, 0f, -half), new Vector3(-half, 0f, half), new Vector3(half, 0f, half), new Vector3(half, 0f, -half)
        });
        mesh.SetNormals(new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up });
        mesh.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, 0);
        mesh.RecalculateBounds();
        var catcher = new GameObject("Shadow Catcher");
        catcher.transform.SetParent(_arena, false);
        catcher.transform.localPosition = Vector3.up * 0.0005f;
        catcher.AddComponent<MeshFilter>().sharedMesh = mesh;
        var meshRenderer = catcher.AddComponent<MeshRenderer>();
        meshRenderer.sharedMaterial = new Material(shader) { name = "Shadow Catcher" };
        meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        meshRenderer.receiveShadows = true;
    }

    private void CreateArenaVisuals()
    {
        // Guests use the host's track (set from state packets), not their own saved choice.
        if (!IsClient) LoadTrackChoice();
        _trackVisual = RaceTrack.Shared.CreateVisual(_arena);
        _battleRing = BattleArena.Create(_arena, _arenaShape);
        SetModeVisuals();
    }

    private void LoadTrackChoice()
    {
        // Virtual mode races on the venue's full-size circuit; AR uses the room track picked in TRACKS.
        if (_virtualMode) RaceTrack.Select(CircuitVenue.CircuitOf(_location), TrackSize.XL);
        else RaceTrack.Select(GameSettings.Track, GameSettings.TrackSize);
        _arenaShape = GameSettings.Arena;
        _arenaSize = GameSettings.ArenaSize;
    }

    /// <summary>Swaps the track and arena for the ones picked in the TRACKS screen (or sent by the host).</summary>
    private void ApplyTrackChoice()
    {
        if (_arena == null) return;
        if (_trackVisual != null) Destroy(_trackVisual);
        if (_battleRing != null) Destroy(_battleRing.gameObject);
        CreateArenaVisuals();
    }

    private void SetModeVisuals()
    {
        // A circuit is the venue itself: it stays in view in every mode (battles use the infield).
        if (_trackVisual != null) _trackVisual.SetActive(_mode == GameMode.Race || OnCircuit);
        if (_battleRing != null) _battleRing.gameObject.SetActive(_mode == GameMode.Battle);
        if (_placedRoot != null) _placedRoot.gameObject.SetActive(_mode == GameMode.Free);
        BattleArena.SetRadius(_battleRing, BattleStartRadius);
    }

    private void ChangeMode(GameMode mode)
    {
        if (mode == _mode || IsClient) return;
        if (mode == GameMode.Free && IsOnline) return;
        _mode = mode;
        _buildMode = false;
        SetModeVisuals();
        if (_arena != null) StartRound();
    }

    /// <summary>AR: forget the placed play area and scan for a new spot.</summary>
    private void ResetToScanning()
    {
        ClearRound();
        if (_arena != null) Destroy(_arena.gameObject);
        if (_anchor != null) Destroy(_anchor.gameObject);
        _arena = null;
        _anchor = null;
        _trackVisual = null;
        _battleRing = null;
        _depthDetector?.SetArena(null);
        // Placed obstacles lived under the old play area, which is gone now.
        _placed.Clear();
        _placedObjects.Clear();
        _placedRoot = null;
        _buildMode = false;
        _state = GameState.Placing;
        _scanStartTime = Time.unscaledTime;
    }

    /// <summary>
    /// While scanning, floor patches show their dots and edge. In free drive only the edge stays, as
    /// the border the car cannot cross; races and battles hide both so the track stays readable.
    /// Planes keep tracking either way because they bound free drive and walls feed obstacles.
    /// </summary>
    private void UpdatePlaneVisuals()
    {
        if (_planeManager == null) return;
        var inGame = _screen == UiScreen.Game && !_virtualMode;
        var showFill = inGame && _arena == null;
        var showEdge = showFill || (inGame && _arena != null && _mode == GameMode.Free
                                    && _depthDetector != null && _depthDetector.ShowOverlay);
        if (_arena != null) CollectFloorPlanes();
        foreach (var plane in _planeManager.trackables)
        {
            if (plane == null) continue;
            // Only the floor is shown: walls still feed obstacle detection, and a table or sofa top
            // is not somewhere to drive, so showing it as found floor would mislead.
            var floor = _arena != null ? _floorPlanes.Contains(plane) : IsFloorLevel(plane);
            if (plane.TryGetComponent<MeshRenderer>(out var meshRenderer)) meshRenderer.forceRenderingOff = !(floor && showFill);
            if (plane.TryGetComponent<LineRenderer>(out var lineRenderer)) lineRenderer.forceRenderingOff = !(floor && showEdge);
        }
    }

    // ------------------------------------------------------------------ camera

    /// <summary>
    /// Virtual venue cameras: behind the car (default), the driver's seat, or the trackside TV
    /// camera nearest the car. In AR the phone itself is the camera.
    /// </summary>
    private void LateUpdate()
    {
        if (!_virtualMode || _arCamera == null || _player == null || _player.Root == null) return;
        if (CaptureCameraLocked) return;
        var car = _player.Root;
        var dt = Time.unscaledDeltaTime;
        var landscape = Screen.width > Screen.height;
        var cameraTransform = _arCamera.transform;
        var up = _arena.up;
        var speed = Mathf.Abs(_player.Speed);

        if (_view == ViewMode.Driver)
        {
            // Seat camera just above the bonnet, looking slightly down the road. The view
            // follows the shell, so it leans with body roll and rocks after bumps.
            // Vertical FOV: wide enough in portrait, not fish-eyed in landscape.
            _arCamera.fieldOfView = (landscape ? 54f : 76f) + 6f * Mathf.Clamp01(speed / 2.5f);
            var eyeAnchor = _player.Rig != null ? _player.Rig.Body : car;
            var eyeLocal = RealCarModel.EyeInBody(_player.Spec.Body);
            var eye = eyeAnchor.TransformPoint(eyeLocal);
            var look = eyeAnchor.rotation * Quaternion.Euler(4f, 0f, 0f);
            cameraTransform.position = eye;
            cameraTransform.rotation = _snapChaseCamera ? look : Quaternion.Slerp(cameraTransform.rotation, look, 1f - Mathf.Exp(-22f * dt));
            _snapChaseCamera = false;
            return;
        }

        if (_view == ViewMode.Tv && _venue != null && _venue.TvSpots.Count > 0)
        {
            UpdateTvCamera(car.position + up * 0.025f, dt);
            return;
        }

        // Chase camera: fixed behind and above the car along its (smoothed) heading, like the
        // TV-style chase view of a racing game. It does not lag in distance, so the car stays
        // the same size on screen at 250 km/h; it swings round a little later than the car.
        var heading = _player.Heading;
        _chaseHeading = _snapChaseCamera ? heading : Mathf.LerpAngle(_chaseHeading, heading, 1f - Mathf.Exp(-6.5f * dt));
        _snapChaseCamera = false;
        var forward2 = CarCollision.Forward(_chaseHeading);
        var forward = _arena.TransformDirection(new Vector3(forward2.x, 0f, forward2.y));
        // Longer cars (the muscle car, the prototype) sit the camera a little further back and higher.
        // Close enough that the car fills about a sixth of a landscape screen: its lines, lamps and
        // reflections read instead of a small coloured block.
        var size = Mathf.Clamp(_player.Spec.HalfLength / 0.084f, 0.85f, 1.35f);
        var pace = Mathf.Clamp01(speed / 2.5f);
        var position = car.position - forward * ((0.36f + 0.04f * pace) * size) + up * (0.125f * size);
        var lookTarget = car.position + forward * (0.34f * size) + up * (0.035f * size);
        _arCamera.fieldOfView = (landscape ? 54f : 76f) + 8f * pace;
        cameraTransform.position = position;
        cameraTransform.rotation = Quaternion.LookRotation(lookTarget - position, up);
    }

    /// <summary>
    /// Trackside TV camera: the camera nearest the car follows it with a long lens and cuts to
    /// the next one when the car is clearly closer to it.
    /// </summary>
    private void UpdateTvCamera(Vector3 target, float dt)
    {
        var spots = _venue.TvSpots;
        var best = 0;
        var bestDistance = float.MaxValue;
        for (var i = 0; i < spots.Count; i++)
        {
            var d = (spots[i] - target).sqrMagnitude;
            if (d < bestDistance) { bestDistance = d; best = i; }
        }

        var cut = _snapChaseCamera || _tvSpot < 0 || _tvSpot >= spots.Count;
        if (!cut)
        {
            var current = (spots[_tvSpot] - target).sqrMagnitude;
            cut = best != _tvSpot && (bestDistance < current * 0.45f || current > 16f);
        }

        if (cut) _tvSpot = best;
        _snapChaseCamera = false;
        var eye = spots[_tvSpot];
        var toCar = target - eye;
        var distance = Mathf.Max(0.2f, toCar.magnitude);
        // Zoom so about a metre of track (six car lengths) fills the frame height.
        var wanted = Mathf.Clamp(2f * Mathf.Atan(0.55f / distance) * Mathf.Rad2Deg, 9f, 55f);
        var cameraTransform = _arCamera.transform;
        var rotation = Quaternion.LookRotation(toCar, Vector3.up);
        if (cut)
        {
            cameraTransform.position = eye;
            cameraTransform.rotation = rotation;
            _arCamera.fieldOfView = wanted;
            return;
        }

        var follow = 1f - Mathf.Exp(-9f * dt);
        cameraTransform.position = eye;
        cameraTransform.rotation = Quaternion.Slerp(cameraTransform.rotation, rotation, follow);
        _arCamera.fieldOfView = Mathf.Lerp(_arCamera.fieldOfView, wanted, follow);
    }

    // ------------------------------------------------------------------ building

    private string BuildMessage()
    {
        var name = _buildKind == ObstacleKind.Cone ? "a cone" : _buildKind == ObstacleKind.Tyres ? "a tyre stack" : "a wall";
        return "Tap the floor to place " + name + ". Tap an obstacle to remove it.";
    }

    private string FreeDriveMessage() => _virtualMode
        ? "Free practice. Learn the circuit: brake before the corners, collect coins on the racing line."
        : "Free drive. Real objects (orange squares) stop the car; SCAN OFF turns that off. BUILD adds cones, tyres and walls.";

    /// <summary>Screen tap in build mode: remove the obstacle under the finger or place a new one.</summary>
    private void HandleBuildTap(Vector2 screenPosition)
    {
        if (_arena == null || _arCamera == null || _player == null) return;
        var ray = _arCamera.ScreenPointToRay(screenPosition);
        var plane = new Plane(_arena.up, _arena.position);
        if (!plane.Raycast(ray, out var distance) || distance > 8f)
        {
            ShowHint("Point at the floor");
            return;
        }

        var local = _arena.InverseTransformPoint(ray.GetPoint(distance));
        var point = new Vector2(local.x, local.z);

        for (var i = _placed.Count - 1; i >= 0; i--)
        {
            if (!_placed[i].Contains(point, 0.03f)) continue;
            if (_placedObjects[i] != null) Destroy(_placedObjects[i]);
            _placed.RemoveAt(i);
            _placedObjects.RemoveAt(i);
            GameAudio.Instance.Play(GameAudio.Sfx.Remove);
            ShowHint("Removed");
            return;
        }

        if (!_bounds.Contains(point))
        {
            ShowHint("Too far away");
            return;
        }

        // Walls face the phone: their long side runs across the view.
        var cameraRight = _arena.InverseTransformDirection(_arCamera.transform.right);
        var angle = _buildKind == ObstacleKind.Wall ? Mathf.Atan2(-cameraRight.z, cameraRight.x) * Mathf.Rad2Deg : 0f;
        var footprint = ProceduralCarFactory.Footprint(_buildKind, point, angle);
        if (CarCollision.Overlap(_player.Position, _player.Heading, _player.Spec.HalfWidth,
                _player.Spec.HalfLength, footprint, out _, out _))
        {
            ShowHint("The car is in the way");
            return;
        }

        if (_placedRoot == null)
        {
            _placedRoot = new GameObject("Placed Obstacles").transform;
            _placedRoot.SetParent(_arena, false);
        }

        _placed.Add(footprint);
        _placedObjects.Add(ProceduralCarFactory.CreateObstacle(_placedRoot, _buildKind, point, angle));
        GameAudio.Instance.Play(GameAudio.Sfx.Place);
        ShowHint(_placed.Count + " placed");
    }

    private void ClearPlacedObstacles()
    {
        foreach (var placed in _placedObjects)
            if (placed != null) Destroy(placed);
        _placed.Clear();
        _placedObjects.Clear();
        GameAudio.Instance.Play(GameAudio.Sfx.Remove);
    }

    // ------------------------------------------------------------------ world collisions

    /// <summary>
    /// Everything solid around the car: placed obstacles (free drive), the room's furniture
    /// (virtual room), and in AR the depth map and tracked vertical planes. The normal points
    /// away from what was hit.
    /// </summary>
    private bool CollidesWithWorld(Car car, Vector2 position, float heading, Vector2 travel, out Vector2 normal, out float depth)
    {
        var halfWidth = car.Spec.HalfWidth;
        var halfLength = car.Spec.HalfLength;
        var push = Vector2.zero;
        var deepest = 0f;

        if (_mode == GameMode.Free)
        {
            for (var i = 0; i < _placed.Count; i++)
                Accumulate(CarCollision.Overlap(position, heading, halfWidth, halfLength, _placed[i], out var n, out var d), n, d);
        }

        if (_venue != null)
        {
            for (var i = 0; i < _venue.Obstacles.Count; i++)
                Accumulate(CarCollision.Overlap(position, heading, halfWidth, halfLength, _venue.Obstacles[i], out var n, out var d), n, d);
        }

        // Real things only matter in free drive: races and battles have their own track or ring.
        if (!_virtualMode && _mode == GameMode.Free)
        {
            if (_depthDetector != null && _depthDetector.ShowOverlay)
                Accumulate(_depthDetector.Overlap(position, heading, halfWidth, halfLength, out var n, out var d), n, d);

            if (_depthDetector != null && _depthDetector.ShowOverlay && travel.sqrMagnitude > 0.0000001f
                && IsBlockedByDetectedVerticalSurface(new Vector3(position.x, 0f, position.y), new Vector3(travel.x, 0f, travel.y).normalized, halfLength))
                Accumulate(true, -travel.normalized, 0.01f);

            if (_depthDetector != null && _depthDetector.ShowOverlay
                && LeavesScannedFloor(position, heading, halfWidth, halfLength, out var floorNormal))
                Accumulate(true, floorNormal, 0.006f);
        }

        normal = push.sqrMagnitude > 0.0000001f ? push.normalized : Vector2.zero;
        depth = deepest;
        return deepest > 0f;

        void Accumulate(bool hit, Vector2 n, float d)
        {
            if (!hit) return;
            push += n * Mathf.Max(d, 0.001f);
            deepest = Mathf.Max(deepest, Mathf.Max(d, 0.001f));
        }
    }

    private bool IsBlockedByDetectedVerticalSurface(Vector3 candidateCarPosition, Vector3 localTravelDirection, float halfLength)
    {
        if (_planeManager == null || _arena == null) return false;

        // Probe slightly ahead of the car at bumper height. AR planes are geometric
        // observations, so this only guards against flat surfaces the device has tracked.
        var probeLocal = candidateCarPosition + localTravelDirection * (halfLength + 0.012f) + Vector3.up * 0.05f;
        var probeWorld = _arena.TransformPoint(probeLocal);

        foreach (var plane in _planeManager.trackables)
        {
            if (plane == null || plane.alignment != PlaneAlignment.Vertical) continue;
            var planeLocal = plane.transform.InverseTransformPoint(probeWorld);
            // ARPlane boundaries lie in the plane's local XZ plane; local Y (the plane normal) is
            // the distance from the detected vertical surface.
            if (Mathf.Abs(planeLocal.y) > 0.03f) continue;
            if (IsPointInsidePlaneBoundary(plane, new Vector2(planeLocal.x, planeLocal.z))) return true;
        }

        return false;
    }

    private readonly List<ARPlane> _floorPlanes = new List<ARPlane>();
    private int _floorPlanesFrame = -1;

    /// <summary>
    /// The car may only drive on floor ARCore has actually seen. Walls, beds and sofas end the floor
    /// patches, so this stops the car at them even where no depth or feature point shows the
    /// obstacle itself (plain walls, bed covers). A car placed past the scanned floor is not trapped:
    /// the rule only applies once its centre is on a scanned patch.
    /// </summary>
    private bool LeavesScannedFloor(Vector2 position, float heading, float halfWidth, float halfLength, out Vector2 normal)
    {
        normal = Vector2.zero;
        CollectFloorPlanes();
        if (_floorPlanes.Count == 0 || !OnScannedFloor(position, 0.02f)) return false;

        var forward = CarCollision.Forward(heading);
        var right = CarCollision.Right(heading);
        var push = Vector2.zero;
        var outside = false;
        for (var i = 0; i < 6; i++)
        {
            // Four corners and the middle of both bumpers.
            var along = i < 4 ? (i < 2 ? halfLength : -halfLength) : (i == 4 ? halfLength : -halfLength);
            var side = i < 4 ? (i % 2 == 0 ? halfWidth : -halfWidth) : 0f;
            var point = position + forward * along + right * side;
            if (OnScannedFloor(point, 0.03f)) continue;
            outside = true;
            var away = position - point;
            push += away.sqrMagnitude > 0.000001f ? away.normalized : -forward;
        }

        if (!outside) return false;
        normal = push.sqrMagnitude > 0.000001f ? push.normalized : -forward;
        return true;
    }

    /// <summary>Tracked floor patches at the play area's height, gathered once per frame.</summary>
    private void CollectFloorPlanes()
    {
        if (_floorPlanesFrame == Time.frameCount) return;
        _floorPlanesFrame = Time.frameCount;
        _floorPlanes.Clear();
        if (_planeManager == null || _arena == null) return;
        var floorY = _arena.position.y;
        foreach (var plane in _planeManager.trackables)
        {
            if (plane == null || plane.alignment != PlaneAlignment.HorizontalUp) continue;
            if (plane.subsumedBy != null || plane.trackingState != TrackingState.Tracking) continue;
            if (Mathf.Abs(plane.transform.position.y - floorY) > FloorMatch) continue;
            _floorPlanes.Add(plane);
        }
    }

    /// <summary>A play-area point lies on a floor patch, or within <paramref name="margin"/> of one.</summary>
    private bool OnScannedFloor(Vector2 local, float margin)
    {
        var world = _arena.TransformPoint(new Vector3(local.x, 0f, local.y));
        for (var i = 0; i < _floorPlanes.Count; i++)
        {
            var plane = _floorPlanes[i];
            var planeLocal = plane.transform.InverseTransformPoint(world);
            var point = new Vector2(planeLocal.x, planeLocal.z);
            if (IsPointInsidePlaneBoundary(plane, point) || DistanceToPlaneBoundary(plane, point) <= margin) return true;
        }

        return false;
    }

    private static float DistanceToPlaneBoundary(ARPlane plane, Vector2 point)
    {
        var boundary = plane.boundary;
        if (!boundary.IsCreated || boundary.Length < 2) return float.MaxValue;
        var best = float.MaxValue;
        var previous = boundary.Length - 1;
        for (var current = 0; current < boundary.Length; current++)
        {
            var a = boundary[previous];
            var edge = boundary[current] - a;
            var t = edge.sqrMagnitude > 0.0000001f ? Mathf.Clamp01(Vector2.Dot(point - a, edge) / edge.sqrMagnitude) : 0f;
            best = Mathf.Min(best, (a + edge * t - point).sqrMagnitude);
            previous = current;
        }

        return Mathf.Sqrt(best);
    }

    private static bool IsPointInsidePlaneBoundary(ARPlane plane, Vector2 point)
    {
        var boundary = plane.boundary;
        if (!boundary.IsCreated || boundary.Length < 3) return false;

        var inside = false;
        var previous = boundary.Length - 1;
        for (var current = 0; current < boundary.Length; current++)
        {
            var a = boundary[current];
            var b = boundary[previous];
            var crosses = (a.y > point.y) != (b.y > point.y)
                && point.x < (b.x - a.x) * (point.y - a.y) / (b.y - a.y) + a.x;
            if (crosses) inside = !inside;
            previous = current;
        }

        return inside;
    }
}
