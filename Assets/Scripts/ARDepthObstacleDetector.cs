using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

/// <summary>
/// Builds a floor map of real obstacles so the virtual car bumps into shoes, furniture and walls
/// like a real RC car.
///
/// The play surface is split into 4 cm cells. Each sample votes per cell: points standing above the
/// floor (car height) mark the cell, points lying on the floor clear it. A cell blocks only after
/// several samples agree, and cells that are in view but no longer seen as solid fade out, so a
/// single noisy reading never leaves an orange square behind.
///
/// Sources, best first:
/// - ARCore raw depth with its confidence image: sparse but measured, used for geometry;
/// - the smoothed depth image (no confidence), with a stricter height test;
/// - ARCore feature points on phones without the Depth API: only points tracked over several
///   samples count, and an obstacle needs two of them close together.
/// Depth is geometric only (no object recognition) and depends on the device.
/// </summary>
public sealed class ARDepthObstacleDetector : MonoBehaviour
{
    public const float CellSize = 0.04f;
    public const float HalfExtent = 3f;
    private const int Cells = (int)(HalfExtent * 2f / CellSize);

    private const float SampleInterval = 0.12f;
    private const float MinimumDepth = 0.2f;
    private const float MaximumDepth = 2.2f;     // depth error grows with the square of distance
    private const float ObstacleMaxHeight = 0.35f;
    // The height a point must stand above the floor to count, plus a margin per metre of distance.
    private const float DepthMinHeight = 0.045f;
    private const float DepthNoisePerMetre = 0.02f;
    private const float SmoothedMinHeight = 0.06f; // smoothed depth fills holes by guessing
    private const float PointMinHeight = 0.06f;
    private const float PointNoisePerMetre = 0.03f;
    private const float FloorBand = 0.025f;
    private const float SolidThreshold = 3f;
    private const float MaxEvidence = 6f;
    private const byte MinimumConfidence = 160;
    private const float BorderMargin = 0.06f;    // depth is weakest at the image edges

    private AROcclusionManager _occlusionManager;
    private ARPointCloudManager _pointClouds;
    private ARCameraManager _cameraManager;
    private Camera _camera;
    private Transform _arena;
    private float _nextSampleTime;

    private readonly float[] _evidence = new float[Cells * Cells];
    private readonly ushort[] _frameHits = new ushort[Cells * Cells];
    private readonly ushort[] _frameFloor = new ushort[Cells * Cells];
    private readonly int[] _raisedStamp = new int[Cells * Cells];
    private int _sampleStamp;
    private readonly List<int> _touched = new List<int>(4096);
    private readonly List<int> _raise = new List<int>(1024);
    private int _solidCount;
    // The real floor relative to the play area (metres). The placed plane can sit a few cm off the
    // real floor; measured from the data so the floor itself never reads as an obstacle.
    private float _floorOffset;
    private float _offsetAtClear;
    private const int FloorBins = 16;            // 1 cm bins from -8 to +8 cm
    private readonly int[] _floorHistogram = new int[FloorBins];

    // Feature points by ARCore id: how many samples in a row each stayed in place.
    private struct TrackedPoint
    {
        public Vector3 Position;
        public int Seen;
        public float LastTime;
    }

    private const int PointMinSeen = 2;
    private readonly Dictionary<ulong, TrackedPoint> _points = new Dictionary<ulong, TrackedPoint>(1024);
    private readonly List<ulong> _stalePoints = new List<ulong>(256);
    private float _nextPointPrune;

    private bool _showOverlay = true;
    private GameObject _overlayObject;
    private Mesh _overlayMesh;
    private Material _overlayMaterial;
    private bool _overlayDirty;
    private readonly List<Vector3> _overlayVertices = new List<Vector3>();
    private readonly List<Color32> _overlayColors = new List<Color32>();
    private readonly List<int> _overlayTriangles = new List<int>();

    private int _depthFrames;
    private int _pointFrames;
    private string _depthKind = "none";
    private bool _loggedDepthImage;

    public bool DepthSupported { get; private set; }
    public bool HasDepthFrame { get; private set; }
    /// <summary>Feature points are feeding the map (works without the Depth API).</summary>
    public bool HasPointFrame { get; private set; }
    /// <summary>Some source is mapping obstacles: depth or feature points.</summary>
    public bool Mapping => DepthSupported || HasPointFrame;
    public int SolidCellCount => _solidCount;
    /// <summary>Measured height of the real floor above the placed play area, in metres.</summary>
    public float FloorOffset => _floorOffset;

    /// <summary>Races and battles run on a virtual track: real obstacles are not mapped or shown.</summary>
    public bool Paused { get; set; }

    public bool ShowOverlay
    {
        get => _showOverlay;
        set
        {
            _showOverlay = value;
            _overlayDirty = true;
            if (_overlayObject != null) _overlayObject.SetActive(value);
        }
    }

    private void Awake()
    {
        _occlusionManager = GetComponent<AROcclusionManager>();
        _cameraManager = GetComponent<ARCameraManager>();
        _camera = GetComponent<Camera>();
    }

    /// <summary>Forgets every mapped obstacle (scan switched back on).</summary>
    public void ClearMap()
    {
        Array.Clear(_evidence, 0, _evidence.Length);
        _solidCount = 0;
        _overlayDirty = true;
    }

    public void SetArena(Transform arena)
    {
        _arena = arena;
        Array.Clear(_evidence, 0, _evidence.Length);
        _floorOffset = 0f;
        _offsetAtClear = 0f;
        _solidCount = 0;
        _points.Clear();
        HasDepthFrame = false;
        HasPointFrame = false;
        if (_overlayObject != null) Destroy(_overlayObject);
        _overlayObject = null;
        _overlayDirty = true;
    }

    /// <summary>One line for the log and the debug overlay: what feeds the map and how it is doing.</summary>
    public string Describe()
    {
        var descriptor = _occlusionManager != null ? _occlusionManager.descriptor : null;
        var support = descriptor == null ? "no descriptor" : descriptor.environmentDepthImageSupported.ToString();
        var mode = _occlusionManager == null ? "no manager"
            : _occlusionManager.requestedEnvironmentDepthMode + "->" + _occlusionManager.currentEnvironmentDepthMode;
        return "depth " + support + " (" + mode + ", " + _depthKind + ", " + _depthFrames + " frames) points "
               + _pointFrames + " (" + _points.Count + " tracked) floor " + (_floorOffset * 100f).ToString("0.0")
               + " cm solid " + _solidCount;
    }

    private void Update()
    {
        RefreshDepthSupport();
        if (_overlayObject != null) _overlayObject.SetActive(_showOverlay && !Paused);
        if (_arena == null || Paused || !_showOverlay) return;

        if (Time.unscaledTime >= _nextSampleTime)
        {
            _nextSampleTime = Time.unscaledTime + SampleInterval;
            _sampleStamp++;
            if (DepthSupported) SampleEnvironmentDepth();
            // Feature points are much noisier than depth: only a fallback for phones without it.
            if (!HasDepthFrame) SamplePointClouds();
            else HasPointFrame = false;
        }

        if (_overlayDirty && _showOverlay) RebuildOverlay();
    }

    private void RefreshDepthSupport()
    {
        var descriptor = _occlusionManager != null ? _occlusionManager.descriptor : null;
        DepthSupported = _occlusionManager != null && _occlusionManager.enabled && descriptor != null
            && descriptor.environmentDepthImageSupported == Supported.Supported;
        if (!DepthSupported) HasDepthFrame = false;
    }

    // ------------------------------------------------------------------ queries

    public bool IsSolid(Vector2 local)
    {
        var index = CellIndex(local.x, local.y);
        return index >= 0 && _evidence[index] >= SolidThreshold;
    }

    /// <summary>
    /// Solid cells under the car's rectangle. The normal points from the touched cells toward
    /// the car centre; depth is a conservative push-out distance.
    /// </summary>
    public bool Overlap(Vector2 carCenter, float heading, float halfWidth, float halfLength,
        out Vector2 normal, out float depth)
    {
        normal = Vector2.zero;
        depth = 0f;
        if (_arena == null || _solidCount == 0) return false;

        var forward = CarCollision.Forward(heading);
        var right = CarCollision.Right(heading);
        var reach = Mathf.Sqrt(halfWidth * halfWidth + halfLength * halfLength) + CellSize;
        var minX = ToCell(carCenter.x - reach);
        var maxX = ToCell(carCenter.x + reach);
        var minZ = ToCell(carCenter.y - reach);
        var maxZ = ToCell(carCenter.y + reach);
        var inflate = CellSize * 0.5f;
        var hits = 0;
        var push = Vector2.zero;
        var deepest = 0f;

        for (var z = Mathf.Max(0, minZ); z <= Mathf.Min(Cells - 1, maxZ); z++)
        {
            for (var x = Mathf.Max(0, minX); x <= Mathf.Min(Cells - 1, maxX); x++)
            {
                if (_evidence[z * Cells + x] < SolidThreshold) continue;
                var cell = CellCenter(x, z);
                var delta = cell - carCenter;
                var alongRight = Vector2.Dot(delta, right);
                var alongForward = Vector2.Dot(delta, forward);
                var penetrationSide = halfWidth + inflate - Mathf.Abs(alongRight);
                var penetrationEnd = halfLength + inflate - Mathf.Abs(alongForward);
                if (penetrationSide <= 0f || penetrationEnd <= 0f) continue;

                hits++;
                var away = -delta;
                push += away.sqrMagnitude > 0.000001f ? away.normalized : -forward;
                deepest = Mathf.Max(deepest, Mathf.Min(penetrationSide, penetrationEnd));
            }
        }

        if (hits == 0) return false;
        normal = push.sqrMagnitude > 0.000001f ? push.normalized : -forward;
        depth = Mathf.Min(deepest, CellSize * 1.5f);
        return true;
    }

    private static int ToCell(float coordinate) => Mathf.FloorToInt((coordinate + HalfExtent) / CellSize);

    private static int CellIndex(float x, float z)
    {
        var cx = ToCell(x);
        var cz = ToCell(z);
        if (cx < 0 || cz < 0 || cx >= Cells || cz >= Cells) return -1;
        return cz * Cells + cx;
    }

    private static Vector2 CellCenter(int x, int z) =>
        new Vector2((x + 0.5f) * CellSize - HalfExtent, (z + 0.5f) * CellSize - HalfExtent);

    // ------------------------------------------------------------------ depth

    private void SampleEnvironmentDepth()
    {
        if (_cameraManager == null || _camera == null || !_cameraManager.TryGetIntrinsics(out var intrinsics))
        {
            HasDepthFrame = false;
            return;
        }

        // Raw depth comes with a confidence image and is not filled in by guessing, so it is the one
        // to measure geometry with. The smoothed image (used to hide the car behind real things) is a
        // fallback.
        var raw = false;
        XRCpuImage image;
        try
        {
            raw = _occlusionManager.TryAcquireRawEnvironmentDepthCpuImage(out image);
        }
        catch (Exception)
        {
            raw = false;
            image = default;
        }

        if (!raw && !_occlusionManager.TryAcquireEnvironmentDepthCpuImage(out image))
        {
            HasDepthFrame = false;
            return;
        }

        XRCpuImage confidence = default;
        var hasConfidence = false;
        if (raw)
        {
            try
            {
                hasConfidence = _occlusionManager.TryAcquireEnvironmentDepthConfidenceCpuImage(out confidence);
            }
            catch (Exception)
            {
                hasConfidence = false;
            }
        }

        using (image)
        {
            try
            {
                Integrate(image, intrinsics, confidence, hasConfidence, raw);
            }
            finally
            {
                if (hasConfidence) confidence.Dispose();
            }
        }
    }

    private void Integrate(XRCpuImage image, XRCameraIntrinsics intrinsics, XRCpuImage confidence, bool hasConfidence, bool raw)
    {
        if (image.planeCount < 1 || image.width <= 0 || image.height <= 0
            || intrinsics.resolution.x <= 0 || intrinsics.resolution.y <= 0) return;

        var plane = image.GetPlane(0);
        var bytes = plane.data;
        if (!DepthIntrinsics(intrinsics, image.width, image.height, out var focalX, out var focalY, out var principalX, out var principalY))
            return;

        var confidenceBytes = default(NativeArray<byte>);
        var confidenceStride = 0;
        var confidenceScaleX = 1f;
        var confidenceScaleY = 1f;
        if (hasConfidence && confidence.planeCount > 0 && confidence.format == XRCpuImage.Format.OneComponent8)
        {
            var confidencePlane = confidence.GetPlane(0);
            confidenceBytes = confidencePlane.data;
            confidenceStride = confidencePlane.rowStride;
            confidenceScaleX = confidence.width / (float)image.width;
            confidenceScaleY = confidence.height / (float)image.height;
        }
        else
        {
            hasConfidence = false;
        }

        _depthKind = raw ? (hasConfidence ? "raw+confidence" : "raw") : "smoothed";
        if (!_loggedDepthImage)
        {
            _loggedDepthImage = true;
            Debug.Log("[ARDiag] depth image " + image.width + "x" + image.height + " " + image.format + " " + _depthKind
                      + ", camera image " + intrinsics.resolution.x + "x" + intrinsics.resolution.y
                      + ", focal " + focalX.ToString("0.0") + "/" + focalY.ToString("0.0")
                      + ", centre " + principalX.ToString("0.0") + "/" + principalY.ToString("0.0"));
        }

        // Camera space (as the display sees it) straight into play-area space.
        var cameraToArena = _arena.worldToLocalMatrix * _camera.transform.localToWorldMatrix;
        var orientation = Screen.orientation;
        var step = raw ? 1 : 2;
        var minHeightBase = raw ? DepthMinHeight : SmoothedMinHeight;
        var marginX = Mathf.CeilToInt(image.width * BorderMargin);
        var marginY = Mathf.CeilToInt(image.height * BorderMargin);
        _touched.Clear();
        Array.Clear(_floorHistogram, 0, FloorBins);

        for (var y = marginY; y < image.height - marginY; y += step)
        {
            for (var x = marginX; x < image.width - marginX; x += step)
            {
                if (hasConfidence)
                {
                    var ci = Mathf.FloorToInt(y * confidenceScaleY) * confidenceStride + Mathf.FloorToInt(x * confidenceScaleX);
                    if (ci < 0 || ci >= confidenceBytes.Length || confidenceBytes[ci] < MinimumConfidence) continue;
                }

                var depth = ReadDepthMeters(image.format, bytes, plane.rowStride, plane.pixelStride, x, y);
                if (depth < MinimumDepth || depth > MaximumDepth) continue;

                var u = (x - principalX) * depth / focalX;
                var v = (y - principalY) * depth / focalY;
                var point = cameraToArena.MultiplyPoint3x4(SensorToDisplayCamera(u, v, depth, orientation));
                var index = CellIndex(point.x, point.z);
                if (index < 0) continue;

                if (depth < 1.6f) AddFloorSample(point.y);
                var height = point.y - _floorOffset;
                if (height >= minHeightBase + DepthNoisePerMetre * depth && height <= ObstacleMaxHeight)
                    Vote(_frameHits, index);
                else if (Mathf.Abs(height) <= FloorBand)
                    Vote(_frameFloor, index);
            }
        }

        UpdateFloorOffset(raw ? 80 : 200);
        var minHits = raw ? 2 : 4;
        for (var i = 0; i < _touched.Count; i++)
        {
            var index = _touched[i];
            if (_frameHits[index] >= minHits) RaiseCell(index);
        }

        Commit(3, raw ? 1.5f : 1f);
        FadeUnseen(0.12f);
        _depthFrames++;
        HasDepthFrame = true;
    }

    /// <summary>
    /// Camera intrinsics describe the CPU camera image; ARCore's depth image matches the camera
    /// texture, which can be a crop of it (16:9 out of 4:3). Scale uniformly and shift for the crop
    /// instead of stretching each axis, or a flat floor bends up into fake obstacles.
    /// </summary>
    private static bool DepthIntrinsics(XRCameraIntrinsics intrinsics, int width, int height,
        out float focalX, out float focalY, out float principalX, out float principalY)
    {
        var cameraWidth = (float)intrinsics.resolution.x;
        var cameraHeight = (float)intrinsics.resolution.y;
        var cameraAspect = cameraWidth / cameraHeight;
        var depthAspect = width / (float)height;
        float scale;
        var offsetX = 0f;
        var offsetY = 0f;
        if (depthAspect > cameraAspect * 1.02f)
        {
            // Wider than the camera image: same width, top and bottom cropped.
            scale = width / cameraWidth;
            offsetY = (cameraHeight * scale - height) * 0.5f;
        }
        else if (depthAspect < cameraAspect / 1.02f)
        {
            // Narrower: same height, sides cropped.
            scale = height / cameraHeight;
            offsetX = (cameraWidth * scale - width) * 0.5f;
        }
        else
        {
            scale = width / cameraWidth;
        }

        focalX = intrinsics.focalLength.x * scale;
        focalY = intrinsics.focalLength.y * scale;
        principalX = intrinsics.principalPoint.x * scale - offsetX;
        principalY = intrinsics.principalPoint.y * scale - offsetY;
        return focalX > 0f && focalY > 0f;
    }

    // ------------------------------------------------------------------ feature points

    /// <summary>
    /// Feature points: a point counts only after it stayed in place for a few samples, and an
    /// obstacle needs two such points close together, so stray points on a rug do nothing.
    /// </summary>
    private void SamplePointClouds()
    {
        if (_pointClouds == null) _pointClouds = FindAnyObjectByType<ARPointCloudManager>();
        if (_pointClouds == null || !_pointClouds.enabled || _camera == null) { HasPointFrame = false; return; }

        var arenaFromWorld = _arena.worldToLocalMatrix;
        var cameraLocal = _arena.InverseTransformPoint(_camera.transform.position);
        var now = Time.unscaledTime;
        _touched.Clear();
        var any = false;
        foreach (var cloud in _pointClouds.trackables)
        {
            if (!cloud.positions.HasValue) continue;
            var positions = cloud.positions.Value;
            var ids = cloud.identifiers;
            // Positions are in session space: relative to the XR Origin's trackables parent.
            var space = cloud.transform.parent != null ? cloud.transform.parent.localToWorldMatrix : Matrix4x4.identity;
            var toArena = arenaFromWorld * space;
            for (var i = 0; i < positions.Length; i++)
            {
                var point = toArena.MultiplyPoint3x4(positions[i]);
                var distance = new Vector2(point.x - cameraLocal.x, point.z - cameraLocal.z).magnitude;
                if (distance > MaximumDepth) continue;
                var index = CellIndex(point.x, point.z);
                if (index < 0) continue;

                var seen = 1;
                if (ids.HasValue && i < ids.Value.Length)
                {
                    var id = ids.Value[i];
                    if (_points.TryGetValue(id, out var tracked) && (tracked.Position - point).sqrMagnitude < 0.03f * 0.03f)
                        seen = tracked.Seen + 1;
                    _points[id] = new TrackedPoint { Position = point, Seen = seen, LastTime = now };
                }
                else
                {
                    seen = PointMinSeen; // no ids on this platform: nothing to track
                }

                any = true;
                if (seen < PointMinSeen) continue;
                var height = point.y - _floorOffset;
                if (height >= PointMinHeight + PointNoisePerMetre * distance && height <= ObstacleMaxHeight)
                    Vote(_frameHits, index);
                else if (Mathf.Abs(height) <= FloorBand * 1.5f)
                    Vote(_frameFloor, index);
            }
        }

        if (now >= _nextPointPrune) PrunePoints(now);
        // No floor offset from feature points: ARCore fits the floor plane to these same points far
        // better, and our estimate wandered by several cm (reflections, rugs), wiping the map each time.
        _floorOffset = 0f;
        _offsetAtClear = 0f;

        // An obstacle needs two steady points within one cell of each other; it then blocks that cell
        // and the four around it, since points are sparse.
        for (var i = 0; i < _touched.Count; i++)
        {
            var index = _touched[i];
            if (_frameHits[index] == 0) continue;
            var cx = index % Cells;
            var cz = index / Cells;
            var support = 0;
            for (var dz = -1; dz <= 1; dz++)
            for (var dx = -1; dx <= 1; dx++)
            {
                var nx = cx + dx;
                var nz = cz + dz;
                if (nx < 0 || nz < 0 || nx >= Cells || nz >= Cells) continue;
                support += _frameHits[nz * Cells + nx];
            }

            if (support < 2) continue;
            RaiseCell(index);
            if (cx > 0) RaiseCell(index - 1);
            if (cx < Cells - 1) RaiseCell(index + 1);
            if (cz > 0) RaiseCell(index - Cells);
            if (cz < Cells - 1) RaiseCell(index + Cells);
        }

        Commit(2, 1f);
        FadeUnseen(0.2f);
        if (any)
        {
            HasPointFrame = true;
            _pointFrames++;
        }
    }

    private void PrunePoints(float now)
    {
        _nextPointPrune = now + 2f;
        _stalePoints.Clear();
        foreach (var pair in _points)
            if (now - pair.Value.LastTime > 1.5f) _stalePoints.Add(pair.Key);
        for (var i = 0; i < _stalePoints.Count; i++) _points.Remove(_stalePoints[i]);
    }

    // ------------------------------------------------------------------ evidence

    private void AddFloorSample(float height)
    {
        var bin = Mathf.FloorToInt(height * 100f) + FloorBins / 2;
        if (bin >= 0 && bin < FloorBins) _floorHistogram[bin]++;
    }

    /// <summary>
    /// The most common height near the placed floor is the real floor: follow it slowly.
    /// If it moved, earlier evidence was measured against the wrong floor, so start over.
    /// </summary>
    private void UpdateFloorOffset(int minSamples)
    {
        var best = -1;
        var total = 0;
        for (var i = 0; i < FloorBins; i++)
        {
            total += _floorHistogram[i];
            if (best < 0 || _floorHistogram[i] > _floorHistogram[best]) best = i;
        }

        if (best < 0 || total < minSamples || _floorHistogram[best] < total * 0.2f) return;
        // Refine to the centre of mass of the peak and its neighbours.
        var weight = 0f;
        var sum = 0f;
        for (var i = Mathf.Max(0, best - 1); i <= Mathf.Min(FloorBins - 1, best + 1); i++)
        {
            weight += _floorHistogram[i];
            sum += _floorHistogram[i] * (i - FloorBins / 2 + 0.5f) * 0.01f;
        }

        var measured = weight > 0f ? sum / weight : 0f;
        _floorOffset = Mathf.Lerp(_floorOffset, measured, 0.25f);
        if (Mathf.Abs(_floorOffset - _offsetAtClear) > 0.025f)
        {
            _offsetAtClear = _floorOffset;
            Array.Clear(_evidence, 0, _evidence.Length);
            _solidCount = 0;
            _overlayDirty = true;
        }
    }

    /// <summary>Marks a cell to gain evidence this sample (once, however many votes it got).</summary>
    private void RaiseCell(int index)
    {
        if (_raisedStamp[index] == _sampleStamp) return;
        _raisedStamp[index] = _sampleStamp;
        _raise.Add(index);
    }

    /// <summary>
    /// Raised cells gain evidence; cells seen as bare floor (and not raised) lose it. A cell blocks
    /// once its evidence reaches SolidThreshold.
    /// </summary>
    private void Commit(int minFloor, float clearRate)
    {
        var changed = false;
        for (var i = 0; i < _raise.Count; i++)
            changed |= SetEvidence(_raise[i], Mathf.Min(MaxEvidence, _evidence[_raise[i]] + 1f));

        for (var i = 0; i < _touched.Count; i++)
        {
            var index = _touched[i];
            if (_raisedStamp[index] != _sampleStamp && _frameFloor[index] >= minFloor && _frameHits[index] == 0)
                changed |= SetEvidence(index, Mathf.Max(0f, _evidence[index] - clearRate));
            _frameHits[index] = 0;
            _frameFloor[index] = 0;
        }

        _touched.Clear();
        _raise.Clear();
        if (changed) _overlayDirty = true;
    }

    /// <summary>
    /// Cells in plain view that this sample did not confirm fade slowly: a real obstacle keeps being
    /// confirmed, a reading that was noise disappears after a second or two of looking at it.
    /// </summary>
    private void FadeUnseen(float rate)
    {
        var arenaToCamera = _camera.transform.worldToLocalMatrix * _arena.localToWorldMatrix;
        var projection = _camera.projectionMatrix;
        var tanX = projection.m00 > 0.01f ? 0.85f / projection.m00 : 1f;
        var tanY = projection.m11 > 0.01f ? 0.85f / projection.m11 : 1f;
        var changed = false;
        for (var index = 0; index < _evidence.Length; index++)
        {
            var value = _evidence[index];
            if (value <= 0f || _raisedStamp[index] == _sampleStamp) continue;
            var cell = CellCenter(index % Cells, index / Cells);
            var view = arenaToCamera.MultiplyPoint3x4(new Vector3(cell.x, 0.05f, cell.y));
            if (view.z < 0.3f || view.z > 1.8f) continue;
            if (Mathf.Abs(view.x) > view.z * tanX || Mathf.Abs(view.y) > view.z * tanY) continue;
            changed |= SetEvidence(index, Mathf.Max(0f, value - rate));
        }

        if (changed) _overlayDirty = true;
    }

    /// <summary>Stores a cell's evidence; true when that turned it solid or free.</summary>
    private bool SetEvidence(int index, float after)
    {
        var before = _evidence[index];
        _evidence[index] = after;
        var wasSolid = before >= SolidThreshold;
        var isSolid = after >= SolidThreshold;
        if (wasSolid == isSolid) return false;
        _solidCount += isSolid ? 1 : -1;
        return true;
    }

    private void Vote(ushort[] counts, int index)
    {
        if (_frameHits[index] == 0 && _frameFloor[index] == 0) _touched.Add(index);
        if (counts[index] < ushort.MaxValue) counts[index]++;
    }

    /// <summary>
    /// CPU depth images and camera intrinsics are in the sensor's native landscape-left
    /// orientation (x right, y down), while the AR camera transform follows the display.
    /// </summary>
    private static Vector3 SensorToDisplayCamera(float u, float v, float depth, ScreenOrientation orientation)
    {
        switch (orientation)
        {
            case ScreenOrientation.Portrait:
                return new Vector3(-v, -u, depth);
            case ScreenOrientation.PortraitUpsideDown:
                return new Vector3(v, u, depth);
            case ScreenOrientation.LandscapeRight:
                return new Vector3(-u, v, depth);
            default:
                return new Vector3(u, -v, depth);
        }
    }

    private static float ReadDepthMeters(XRCpuImage.Format format, NativeArray<byte> bytes,
        int rowStride, int pixelStride, int x, int y)
    {
        var index = y * rowStride + x * pixelStride;
        if (index < 0 || index >= bytes.Length) return 0f;

        if (format == XRCpuImage.Format.DepthUint16)
        {
            if (index + 1 >= bytes.Length) return 0f;
            return (bytes[index] | (bytes[index + 1] << 8)) * 0.001f;
        }

        if (format == XRCpuImage.Format.DepthFloat32)
        {
            if (index + 3 >= bytes.Length) return 0f;
            var bits = bytes[index] | (bytes[index + 1] << 8) | (bytes[index + 2] << 16) | (bytes[index + 3] << 24);
            return BitConverter.Int32BitsToSingle(bits);
        }

        return 0f;
    }

    // ------------------------------------------------------------------ overlay

    /// <summary>Faint orange tiles on the floor where the car will bump: shows what the scan sees.</summary>
    private void RebuildOverlay()
    {
        _overlayDirty = false;
        if (_arena == null) return;

        if (_overlayObject == null)
        {
            var shader = Shader.Find("AR Coin Drive/Overlay");
            if (shader == null) return;
            if (_overlayMaterial == null)
                _overlayMaterial = new Material(shader) { name = "Depth Scan Overlay" };
            _overlayObject = new GameObject("Depth Scan Overlay");
            _overlayObject.transform.SetParent(_arena, false);
            _overlayMesh = new Mesh { name = "Depth Scan Overlay" };
            _overlayMesh.MarkDynamic();
            _overlayObject.AddComponent<MeshFilter>().sharedMesh = _overlayMesh;
            var meshRenderer = _overlayObject.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterial = _overlayMaterial;
            meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            meshRenderer.receiveShadows = false;
            _overlayObject.SetActive(_showOverlay);
        }

        // Tiles sit on the measured floor, not on the placed plane a few cm off it.
        _overlayObject.transform.localPosition = new Vector3(0f, _floorOffset, 0f);
        _overlayVertices.Clear();
        _overlayColors.Clear();
        _overlayTriangles.Clear();
        var half = CellSize * 0.42f;
        var tint = new Color32(255, 120, 40, 90);
        for (var z = 0; z < Cells && _overlayVertices.Count < 60000; z++)
        {
            for (var x = 0; x < Cells; x++)
            {
                if (_evidence[z * Cells + x] < SolidThreshold) continue;
                var c = CellCenter(x, z);
                var start = _overlayVertices.Count;
                _overlayVertices.Add(new Vector3(c.x - half, 0.004f, c.y - half));
                _overlayVertices.Add(new Vector3(c.x - half, 0.004f, c.y + half));
                _overlayVertices.Add(new Vector3(c.x + half, 0.004f, c.y + half));
                _overlayVertices.Add(new Vector3(c.x + half, 0.004f, c.y - half));
                for (var k = 0; k < 4; k++) _overlayColors.Add(tint);
                _overlayTriangles.Add(start);
                _overlayTriangles.Add(start + 1);
                _overlayTriangles.Add(start + 2);
                _overlayTriangles.Add(start);
                _overlayTriangles.Add(start + 2);
                _overlayTriangles.Add(start + 3);
            }
        }

        _overlayMesh.Clear();
        _overlayMesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        _overlayMesh.SetVertices(_overlayVertices);
        _overlayMesh.SetColors(_overlayColors);
        _overlayMesh.SetTriangles(_overlayTriangles, 0);
        _overlayMesh.RecalculateBounds();
    }
}
