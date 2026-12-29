using System.Collections.Generic;
using UnityEngine;

/// <summary>Cars, rounds, race and battle rules, the computer drivers and the driving physics.</summary>
public sealed partial class ARDemoController
{
    /// <summary>One buggy: the player on this phone, another player over the network, or a computer driver.</summary>
    private sealed class Car
    {
        public int Id;              // 0 = host player, 1-3 = guests, 4+ = computer drivers
        public string Name;
        public int ColorIndex;
        public bool IsLocal;
        public bool IsBot;
        public Transform Root;
        public ProceduralCarRig Rig;
        public GameAudio.EngineVoice Voice;
        public CarSpec Spec;
        public int SpecIndex;
        public int Build;           // upgrades and look (PlayerProfile.PackBuild)
        public float Lateral;       // sideways slide speed (drift)

        public Vector2 Position;
        public float Heading;
        public float Speed;
        public float Drive;
        public float Steer;
        public float Brake;         // circuits: brake pedal 0-1 (computer drivers and the brake assist)
        public int RailHits;        // barrier contacts this round (test runs)
        public bool OnRail;
        public Vector2 Knock;
        public float Fall;
        public bool Out;
        public float Health = MaxHealth; // battle: 0 = wrecked
        public float Wreck;                // battle: seconds since the car was wrecked (flip animation)
        public float HitCooldown;          // battle: no new damage before this time (one crash, one hit)
        public float BoostUntil;

        // Body pose sent to guests (kept for the network format; always level on flat tracks).
        public float Height;
        public float Pitch;
        public float Spin;

        public float Laps;
        public float LastProgress;
        public bool Finished;
        public float FinishTime;
        public int Place;
        public int Wins;
        public int Coins;

        // Network smoothing on guests.
        public Vector2 TargetPosition;
        public float TargetHeading;
        public bool Seen;
    }

    private const float HalfArena = 0.75f;
    private const int CoinCount = 6; // race coins on the shortest tracks (longer ones get more)
    // Laps depend on the track's length (see RaceTrack.Laps): about the same race distance on every track.
    private static int LapCount => RaceTrack.Shared.Laps;
    private const float CountdownSeconds = 3f;
    private const float BoostSeconds = 1.6f;
    private const float BoostMultiplier = 1.35f;
    private const float CoinRespawnSeconds = 5f;
    /// <summary>Height of a coin's centre over the road (game metres; about 1.2 m real on a circuit).</summary>
    private const float CoinHeight = 0.048f;
    private const float CarContactDistance = 0.165f;
    private const float RaceFinishGrace = 15f;

    // Driving feel: the car accelerates, brakes and only turns while rolling, like an RC car.
    private const float MaxSpeed = 1.0f;
    private const float ReverseInput = -0.65f;
    private const float Acceleration = 0.9f;
    private const float Braking = 2.8f;
    private const float RollingFriction = 1.1f;
    private const float TurnSpeed = 140f;
    private const float FullSteerSpeed = 0.16f;

    // Free drive: the car is quicker than on the track and roams the room.
    // CPU rivals by level (catalogue indices): easy = slow stock cars, hard = the fast ones, tuned.
    private static readonly int[][] BotCars = { new[] { 5, 4, 1, 2 }, new[] { 1, 4, 2, 5, 3 }, new[] { 3, 2, 1, 4 } };
    private static readonly int[] BotTuneLevel = { 0, 1, 2 };
    // How hard the computer drives at each level (share of its car's pace).
    private static readonly float[] BotPace = { 0.90f, 0.95f, 0.99f };

    private const float FreeSpeedMultiplier = 1.25f;
    // Battle rings are small: a little slower than on the track keeps the shoving readable.
    private const float BattleSpeedMultiplier = 0.85f;
    private const int FreeCoinCount = 8;

    // Full-size circuits (virtual mode), cars at 1:25.7. Speeds are game m/s (x92.5 = km/h).
    // Cars run about 1.9x their room-track pace, pull like road cars instead of RC motors and
    // corner on tyre grip: into a bend too fast and the car runs wide onto the grass.
    private const float CircuitSpeedMultiplier = 1.9f;
    private const float CircuitAccelScale = 0.12f;
    private const float CircuitBraking = 1.5f;
    private const float CircuitCoast = 0.22f;
    private const float CircuitBoost = 1.15f;
    private const float KmhPerSpeed = 3.6f * RaceTrack.WorldScale;
    /// <summary>Race and free drive on a circuit use the full-size car physics; battles keep the arena feel.</summary>
    private bool CircuitPhysics => OnCircuit && _mode != GameMode.Battle;

    /// <summary>Sideways acceleration the tyres hold (game m/s²): about 2.5 g for a sports car.</summary>
    private static float LateralGrip(CarSpec spec, bool onRoad) => (0.55f + 0.04f * spec.Grip) * (onRoad ? 1f : 0.7f);

    /// <summary>Distance needed to brake from this speed to a stop, plus a margin (game m).</summary>
    private static float BrakeLookAhead(float speed) => Mathf.Min(4.5f, speed * speed / (2f * CircuitBraking) + 0.35f);

    // Push-out battle: last car in the shrinking ring scores; first to three wins.
    private const int BattleWinsNeeded = 3;
    // Battle damage: HP lost per m/s of closing speed in a clean nose-into-side hit.
    private const float MaxHealth = 100f;
    private const float DamagePerSpeed = 34f;
    private const float MinImpactSpeed = 0.18f;
    private ArenaShape _arenaShape;
    private int _arenaSize = 1;
    private float BattleStartRadius => BattleArena.SizeRadius[_arenaSize];
    private float BattleEndRadius => BattleStartRadius * 0.48f;
    private const float BattleShrinkSeconds = 40f;
    private float BattleStartOffset => BattleStartRadius * 0.58f;

    private readonly List<Car> _cars = new List<Car>();
    private Car _player;
    private readonly List<Transform> _coins = new List<Transform>();
    private readonly List<float> _coinRespawnAt = new List<float>();
    private readonly List<Vector2> _coinLayout = new List<Vector2>();
    private float _battleRadius = 0.62f;
    private float _knockoutUntil;
    private string _knockoutText;
    private float _firstFinishTime = -1f;
    private int _finishCounter;
    private int _lastCountdownBeep;

    private bool IsSimulating => !IsClient;
    private float SpeedScale => CircuitPhysics ? CircuitSpeedMultiplier
        : _mode == GameMode.Free ? FreeSpeedMultiplier : _mode == GameMode.Battle ? BattleSpeedMultiplier : 1f;

    // ------------------------------------------------------------------ rounds

    /// <summary>Starts a new round: cars on the grid / ring / floor, coins laid out.</summary>
    private void StartRound()
    {
        ClearRound();
        _roundRoot = new GameObject("Round").transform;
        _roundRoot.SetParent(_arena, false);
        UpdateBounds();
        _raceTime = 0f;
        _goFlashUntil = 0f;
        _knockoutUntil = 0f;
        _firstFinishTime = -1f;
        _finishCounter = 0;
        _newBest = false;
        _hint = null;
        _roundEarned = 0;
        _placePrize = 0;
        CommitWear(); // a round left early still wears the car
        _coinsRewarded = 0;
        _prizeGiven = false;
        _adBonus = 0;

        if (IsClient)
        {
            // Guests build their cars from the host's state packets.
            if (_mode == GameMode.Race) CreateRaceCoins();
            _state = GameState.Ready;
            return;
        }

        CreateCars();
        if (_mode == GameMode.Free)
        {
            PlaceFreeDrive();
            _state = GameState.Racing;
            SetMessage(FreeDriveMessage());
        }
        else if (_mode == GameMode.Battle)
        {
            ResetBattleRound();
            _state = GameState.Ready;
            SetMessage("Battle! Ram with your nose, side hits hurt most. Wreck rivals or push them out. First to " + BattleWinsNeeded + " wins. " + GoHint + ".");
        }
        else
        {
            var track = RaceTrack.Shared;
            for (var i = 0; i < _cars.Count; i++)
            {
                _cars[i].Position = track.GridPosition(i);
                _cars[i].Heading = track.StartHeading;
                StartLapCounter(_cars[i].Position, out _cars[i].Laps, out _cars[i].LastProgress);
            }

            CreateRaceCoins();
            _state = GameState.Ready;
            SetMessage(LapCount + " laps. Brake before the corners and stay on the asphalt: grass and gravel slow you down. " + GoHint + ".");
        }

        foreach (var car in _cars) ApplyTransform(car);
        _snapChaseCamera = true;
        _tvSpot = -1;
    }

    private void ClearRound()
    {
        if (_roundRoot != null) Destroy(_roundRoot.gameObject);
        _roundRoot = null;
        _cars.Clear();
        _player = null;
        _coins.Clear();
        _coinRespawnAt.Clear();
    }

    /// <summary>The local player, the network players (host only) and computer drivers.</summary>
    private void CreateCars()
    {
        var used = new HashSet<int>();
        var playerBuild = PlayerProfile.BuildOf(GameSettings.CarType);
        _player = AddCar(0, GameSettings.PlayerName, GameSettings.CarColor, GameSettings.CarType, playerBuild, true, false);
        _wearCarIndex = GameSettings.CarType;
        used.Add(_player.ColorIndex);

        if (IsHost)
        {
            foreach (var peer in _net.Peers)
            {
                var color = used.Contains(peer.Color) ? FreeColor(used) : peer.Color;
                used.Add(color);
                AddCar(peer.Slot, peer.Name, color, peer.CarType, peer.Build, false, false);
            }
        }

        if (_mode == GameMode.Free) return;
        var bots = Mathf.Min(GameSettings.Bots, LanSession.MaxPlayers - _cars.Count);
        if (_cars.Count == 1) bots = Mathf.Max(bots, 1); // racing alone is no race
        // Rivals come from the chosen level, not from the player's car: a better car wins more.
        var level = GameSettings.Difficulty;
        var pool = BotCars[level];
        var first = Random.Range(0, pool.Length);
        for (var i = 0; i < bots; i++)
        {
            var color = FreeColor(used);
            used.Add(color);
            var spec = pool[(first + i) % pool.Length];
            var stage = BotTuneLevel[level] + (level == 2 && i % 2 == 1 ? 1 : 0);
            var tune = new CarTune { Engine = stage, Tyres = stage, Weight = Mathf.Max(0, stage - 1) };
            var botLook = CarLook.Stock(color);
            botLook.Rim = (i + 1) % CarLook.RimNames.Length;
            AddCar(4 + i, "CPU " + (i + 1), color, spec, PlayerProfile.PackBuild(tune, botLook), false, true);
        }
    }

    private static int FreeColor(HashSet<int> used)
    {
        foreach (var preferred in new[] { 1, 2, 3, 4, 5, 0, 6, 7, 8, 9, 10, 11 })
            if (!used.Contains(preferred)) return preferred;
        return 0;
    }

    private Car AddCar(int id, string name, int colorIndex, int specIndex, int build, bool local, bool bot)
    {
        specIndex = Mathf.Clamp(specIndex, 0, CarCatalog.All.Length - 1);
        PlayerProfile.UnpackBuild(build, colorIndex, out var tune, out var look);
        var spec = CarTuning.Worn(CarTuning.Apply(specIndex, tune), PlayerProfile.ConditionOf(build));
        var car = new Car { Id = id, Name = name, ColorIndex = colorIndex, IsLocal = local, IsBot = bot, Spec = spec, SpecIndex = specIndex, Build = build };
        car.Root = ProceduralCarFactory.CreateCar(_roundRoot, spec, GameSettings.CarColors[colorIndex], GameSettings.TrimFor(colorIndex), look).transform;
        car.Rig = car.Root.GetComponent<ProceduralCarRig>();
        car.Root.localScale = Vector3.one * CarCatalog.GameScale;
        if (car.Rig != null) car.Rig.SizeScale = CarCatalog.GameScale;
        if (car.Rig != null) car.Rig.ReferenceSpeed = spec.TopSpeed * SpeedScale;
        car.Voice = GameAudio.Instance.AttachEngine(car.Root, local);
        _cars.Add(car);
        return car;
    }

    private void RemoveCar(Car car)
    {
        if (car.Root != null) Destroy(car.Root.gameObject);
        _cars.Remove(car);
    }

    /// <summary>Where the car may drive: the circuit or room track, the ring, the depth map area in AR free drive.</summary>
    private void UpdateBounds()
    {
        if (_mode == GameMode.Race || (_mode == GameMode.Free && OnCircuit))
            _bounds = RaceTrack.Shared.Bounds;
        else if (_mode == GameMode.Battle)
        {
            var edge = BattleStartRadius * 1.3f;
            _bounds = Rect.MinMaxRect(-edge, -edge, edge, edge);
        }
        else
            _bounds = Rect.MinMaxRect(-FreeARHalfExtent, -FreeARHalfExtent, FreeARHalfExtent, FreeARHalfExtent);
    }

    /// <summary>
    /// Free drive. On a circuit: practice from pole with coins along the lap. In AR the car faces
    /// away from the phone and coins are scattered around the tapped spot.
    /// </summary>
    private void PlaceFreeDrive()
    {
        if (OnCircuit)
        {
            var track = RaceTrack.Shared;
            _player.Position = track.GridPosition(0);
            _player.Heading = track.StartHeading;
            CreateRaceCoins();
            return;
        }

        _player.Position = Vector2.zero;
        _player.Heading = 0f;
        if (_arCamera != null)
        {
            var forward = _arena.InverseTransformDirection(_arCamera.transform.forward);
            if (forward.x * forward.x + forward.z * forward.z > 0.0001f)
                _player.Heading = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
        }

        var random = new System.Random();
        for (var attempt = 0; attempt < 400 && _coins.Count < FreeCoinCount; attempt++)
        {
            var angle = (float)random.NextDouble() * Mathf.PI * 2f;
            var point = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * (Mathf.Sqrt((float)random.NextDouble()) * 1.3f);
            if (IsGoodCoinSpot(point)) AddCoin(point);
        }
    }

    private bool IsGoodCoinSpot(Vector2 point)
    {
        var inner = new Rect(_bounds.xMin + 0.15f, _bounds.yMin + 0.15f, _bounds.width - 0.3f, _bounds.height - 0.3f);
        if (!inner.Contains(point) || (point - _player.Position).magnitude < 0.4f) return false;
        foreach (var coin in _coins)
            if ((new Vector2(coin.localPosition.x, coin.localPosition.z) - point).magnitude < 0.3f) return false;
        foreach (var obstacle in _placed)
            if (obstacle.Contains(point, 0.12f)) return false;
        return _depthDetector == null || !_depthDetector.IsSolid(point);
    }

    /// <summary>Boost coins spread around the lap (deterministic, so every phone sees the same).</summary>
    private void CreateRaceCoins()
    {
        _coinLayout.Clear();
        var track = RaceTrack.Shared;
        // Room tracks: about one coin every 2 m of road. Circuits: a coin every 8 game metres
        // (200 m real). At most 12: the state packet carries 16.
        var count = track.IsCircuit ? 12 : Mathf.Clamp(Mathf.RoundToInt(track.Length / 2.2f), CoinCount, 12);
        var spread = track.IsCircuit ? track.RoadHalfWidth * 0.45f : 0.07f;
        for (var i = 0; i < count; i++)
        {
            var lapFraction = (i + 0.5f) / count;
            _coinLayout.Add(track.PointAt(lapFraction, Mathf.Sin(i * 2.3f + 0.7f) * spread));
        }

        foreach (var point in _coinLayout) AddCoin(point);
    }

    private void AddCoin(Vector2 point)
    {
        var coin = ProceduralCarFactory.CreateCoin(_roundRoot, new Vector3(point.x, CoinHeight, point.y));
        _coins.Add(coin.transform);
        _coinRespawnAt.Add(0f);
    }

    // ------------------------------------------------------------------ simulation step

    /// <summary>One frame of the game on this phone (host or single player).</summary>
    private void SimulateGame(float dt)
    {
        if (_state == GameState.Ready && _player != null && (_driveInput > 0.01f || _stickInput.sqrMagnitude > 0.09f) && !_buildMode)
        {
            _state = GameState.Countdown;
            _countdown = CountdownSeconds;
            _lastCountdownBeep = 4;
            SetMessage("Get ready...");
        }

        if (_state == GameState.Countdown)
        {
            _countdown -= dt;
            var second = Mathf.CeilToInt(_countdown);
            if (second < _lastCountdownBeep && second > 0)
            {
                _lastCountdownBeep = second;
                GameAudio.Instance.Play(GameAudio.Sfx.Beep);
            }

            if (_countdown <= 0f)
            {
                _state = GameState.Racing;
                _goFlashUntil = Time.time + 0.9f;
                GameAudio.Instance.Play(GameAudio.Sfx.Go);
                SetMessage(_mode == GameMode.Race
                    ? LapCount + " laps! Drive through coins for a speed boost."
                    : "Push the others out of the ring! It keeps shrinking.");
            }
        }

        if (_state == GameState.Racing && _knockoutUntil <= 0f) _raceTime += dt;

        var canDrive = _state == GameState.Racing && _knockoutUntil <= 0f;
        foreach (var car in _cars)
        {
            car.Brake = 0f;
            if (!canDrive || car.Out || car.Fall > 0f)
            {
                car.Drive = 0f;
                car.Steer = 0f;
            }
            else if (car.IsLocal && CaptureAutopilot)
            {
                BotInput(car, out car.Drive, out car.Steer);
            }
            else if (car.IsLocal)
            {
                car.Drive = _buildMode || _screen != UiScreen.Game ? 0f : _driveInput;
                car.Steer = _buildMode || _screen != UiScreen.Game ? 0f : _steerInput;
                car.Brake = BrakeAssist(car);
            }
            else if (car.IsBot)
            {
                BotInput(car, out car.Drive, out car.Steer);
            }
            else
            {
                var peer = _net?.FindPeer(car.Id);
                car.Drive = peer != null ? Mathf.Clamp(peer.Drive, ReverseInput, 1f) : 0f;
                car.Steer = peer != null ? peer.Steer : 0f;
                car.Brake = BrakeAssist(car);
            }

            if (car.Finished && _mode == GameMode.Race && !car.IsBot)
                car.Drive = Mathf.Min(car.Drive, 0.4f); // cool-down lap
            DriveCar(car, dt);
        }

        ResolveContacts();
        foreach (var car in _cars) ApplyTransform(car);

        if (_mode == GameMode.Race)
        {
            UpdateRaceProgress();
            AnimateAndCollectCoins(true);
        }
        else if (_mode == GameMode.Battle)
        {
            UpdateBattle(dt);
        }
        else
        {
            AnimateAndCollectCoins(true);
        }
    }

    private void UpdateCarVisuals(float dt)
    {
        // Circuit start lights: one red light per 0.6 s of the countdown, all out at GO.
        if (OnCircuit)
        {
            var lit = _mode == GameMode.Race && _state == GameState.Countdown
                ? Mathf.Clamp(Mathf.FloorToInt((CountdownSeconds - _countdown) / 0.6f) + 1, 1, 5) : 0;
            RaceTrack.Shared.SetStartLights(lit);
        }

        var paused = _screen == UiScreen.Pause && !IsOnline;
        foreach (var car in _cars)
        {
            if (car.Rig != null) car.Rig.UpdateVisual(car.Speed, car.Steer, dt);
            var ratio = car.Speed / (car.Spec.TopSpeed * SpeedScale);
            car.Voice?.Update(ratio, car.Drive, car.Steer, Mathf.Max(dt, 0.0001f), !paused && car.Fall <= 0f && _arena != null);
        }
    }

    // ------------------------------------------------------------------ race

    private static void StartLapCounter(Vector2 position, out float laps, out float lastProgress)
    {
        lastProgress = RaceTrack.Shared.Progress(position);
        // Cars start just behind the line, so their progress begins slightly below zero.
        laps = lastProgress > 0.5f ? lastProgress - 1f : lastProgress;
    }

    private static void AdvanceLapCounter(Vector2 position, ref float laps, ref float lastProgress)
    {
        var progress = RaceTrack.Shared.Progress(position);
        var delta = progress - lastProgress;
        if (delta > 0.5f) delta -= 1f;
        if (delta < -0.5f) delta += 1f;
        laps += delta; // driving backwards subtracts, so laps cannot be faked
        lastProgress = progress;
    }

    private void UpdateRaceProgress()
    {
        if (_state != GameState.Racing) return;

        foreach (var car in _cars)
        {
            if (car.Finished) continue;
            var lapBefore = Mathf.FloorToInt(car.Laps);
            AdvanceLapCounter(car.Position, ref car.Laps, ref car.LastProgress);
            var lapAfter = Mathf.FloorToInt(car.Laps);
            if (car.Laps >= LapCount)
            {
                car.Finished = true;
                car.FinishTime = _raceTime;
                car.Place = ++_finishCounter;
                if (!car.IsBot && _firstFinishTime < 0f) _firstFinishTime = _raceTime;
                if (car.IsLocal)
                {
                    GameAudio.Instance.Play(car.Place == 1 ? GameAudio.Sfx.Win : GameAudio.Sfx.Lap);
                    ShowHint(car.Place == 1 ? "1ST PLACE!" : "Finished " + Ordinal(car.Place));
                }
            }
            else if (car.IsLocal && lapAfter > lapBefore && lapAfter > 0)
            {
                GameAudio.Instance.Play(GameAudio.Sfx.Lap);
                ShowHint(lapAfter == LapCount - 1 ? "FINAL LAP!" : "LAP " + (lapAfter + 1) + "/" + LapCount);
            }
        }

        // The race ends when every player has finished (bots may still be driving), or a while
        // after the first player finished so nobody waits forever.
        var humansDone = _cars.TrueForAll(c => c.IsBot || c.Finished);
        var timedOut = _firstFinishTime >= 0f && _raceTime - _firstFinishTime > RaceFinishGrace;
        if (humansDone || timedOut) FinishRace();
    }

    private void FinishRace()
    {
        _state = GameState.Finished;
        // Unfinished cars are ranked by how far they got.
        var order = RaceOrder();
        for (var i = 0; i < order.Count; i++)
            if (!order[i].Finished) order[i].Place = i + 1;

        var player = _player;
        var bestKey = "Race";
        _newBest = player != null && player.Finished && (_bestTime <= 0f || player.FinishTime < _bestTime);
        if (_newBest)
        {
            _bestTime = player.FinishTime;
            GameSettings.SetBestTime(bestKey, _bestTime);
        }

        if (player != null && player.Place != 1) GameAudio.Instance.Play(GameAudio.Sfx.Lose);
        SetMessage(player == null ? "Race over." : (player.Place == 1 ? "You won! " : Ordinal(player.Place) + " place. ")
            + (player != null && player.Finished ? "Time " + FormatTime(player.FinishTime) : "") + (_newBest ? "  NEW BEST!" : ""));
    }

    /// <summary>Cars from first to last: finishers by finish order, then by laps driven.</summary>
    private List<Car> RaceOrder()
    {
        var order = new List<Car>(_cars);
        order.Sort((a, b) =>
        {
            if (a.Finished != b.Finished) return a.Finished ? -1 : 1;
            if (a.Finished) return a.Place.CompareTo(b.Place);
            return b.Laps.CompareTo(a.Laps);
        });
        return order;
    }

    private List<Car> BattleOrder()
    {
        var order = new List<Car>(_cars);
        order.Sort((a, b) => b.Wins.CompareTo(a.Wins));
        return order;
    }

    private int PlayerPosition()
    {
        if (_player == null) return 1;
        if (_state == GameState.Finished && _player.Place > 0) return _player.Place;
        var order = _mode == GameMode.Battle ? BattleOrder() : RaceOrder();
        return order.IndexOf(_player) + 1;
    }

    private static string Ordinal(int place) =>
        place + (place == 1 ? "st" : place == 2 ? "nd" : place == 3 ? "rd" : "th");

    // ------------------------------------------------------------------ battle

    /// <summary>Cars evenly around the ring facing the centre, the ring at full size.</summary>
    private void ResetBattleRound()
    {
        _battleRadius = BattleStartRadius;
        BattleArena.SetRadius(_battleRing, _battleRadius);
        _raceTime = 0f;
        for (var i = 0; i < _cars.Count; i++)
        {
            var car = _cars[i];
            // Player 0 starts nearest the phone (-z), the rest spread evenly around.
            var angle = Mathf.PI * 1.5f + i * Mathf.PI * 2f / _cars.Count;
            car.Position = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * BattleStartOffset;
            car.Heading = Mathf.Atan2(-car.Position.x, -car.Position.y) * Mathf.Rad2Deg;
            car.Speed = 0f;
            car.Knock = Vector2.zero;
            car.Lateral = 0f;
            car.Fall = 0f;
            car.Out = false;
            car.Health = MaxHealth;
            car.Wreck = 0f;
            car.HitCooldown = 0f;
            ApplyTransform(car);
        }
    }

    private void UpdateBattle(float dt)
    {
        foreach (var car in _cars)
        {
            if (car.Fall > 0f) car.Fall += dt;
            if (car.Wreck > 0f) car.Wreck += dt;
        }

        if (_state != GameState.Racing) return;

        if (_knockoutUntil > 0f)
        {
            if (Time.time < _knockoutUntil) return;
            _knockoutUntil = 0f;
            if (_cars.Exists(c => c.Wins >= BattleWinsNeeded))
            {
                FinishBattle();
                return;
            }

            ResetBattleRound();
            _state = GameState.Countdown;
            _countdown = 2f;
            _lastCountdownBeep = 3;
            SetMessage("Next round!  " + ScoreLine());
            return;
        }

        // After the main shrink the ring keeps closing, so a crowded centre always ends the round.
        _battleRadius = _raceTime <= BattleShrinkSeconds
            ? Mathf.Lerp(BattleStartRadius, BattleEndRadius, _raceTime / BattleShrinkSeconds)
            : Mathf.Lerp(BattleEndRadius, BattleStartRadius * 0.1f, (_raceTime - BattleShrinkSeconds) / 20f);
        BattleArena.SetRadius(_battleRing, _battleRadius);

        foreach (var car in _cars)
        {
            if (car.Out || BattleArena.Norm(car.Position, _arenaShape) <= _battleRadius + 0.015f) continue;
            car.Out = true;
            car.Fall = 0.0001f;
            GameAudio.Instance.Play(GameAudio.Sfx.Knockout, car.IsLocal ? 1f : 0.6f);
            if (car.IsLocal)
            {
                GameAudio.Haptic(120);
                ShowHint("OUT!");
            }
            else
            {
                ShowHint(car.Name + " is out!");
            }
        }

        var alive = _cars.FindAll(c => !c.Out);
        if (alive.Count > 1) return;

        if (alive.Count == 1) alive[0].Wins++;
        _knockoutText = alive.Count == 1 ? (alive[0].IsLocal ? "ROUND WON!" : alive[0].Name.ToUpperInvariant() + " SCORES") : "DRAW";
        _knockoutUntil = Time.time + 1.8f;
        SetMessage(ScoreLine());
    }

    private string ScoreLine()
    {
        var parts = new List<string>();
        foreach (var car in BattleOrder()) parts.Add((car.IsLocal ? "YOU" : car.Name) + " " + car.Wins);
        return string.Join("  •  ", parts);
    }

    private void FinishBattle()
    {
        _state = GameState.Finished;
        var order = BattleOrder();
        for (var i = 0; i < order.Count; i++) order[i].Place = i + 1;
        var won = _player != null && _player.Place == 1;
        GameAudio.Instance.Play(won ? GameAudio.Sfx.Win : GameAudio.Sfx.Lose);
        SetMessage((won ? "You win the battle!  " : order[0].Name + " wins the battle.  ") + ScoreLine());
    }

    // ------------------------------------------------------------------ computer drivers

    private void BotInput(Car car, out float drive, out float steer)
    {
        if (_mode == GameMode.Battle)
        {
            // Ram the nearest car toward the edge, but back off to the centre near the edge.
            Car target = null;
            var best = float.MaxValue;
            foreach (var other in _cars)
            {
                if (other == car || other.Out) continue;
                var distance = (other.Position - car.Position).sqrMagnitude;
                if (distance < best) { best = distance; target = other; }
            }

            var aim = Vector2.zero;
            if (BattleArena.Norm(car.Position, _arenaShape) < _battleRadius - 0.11f && target != null)
                aim = target.Position + (target.Position.sqrMagnitude > 0.0001f ? target.Position.normalized * 0.08f : Vector2.zero);
            var toAim = aim - car.Position;
            var error = Mathf.DeltaAngle(car.Heading, Mathf.Atan2(toAim.x, toAim.y) * Mathf.Rad2Deg);
            steer = Mathf.Clamp(error / 25f, -1f, 1f);
            drive = Mathf.Abs(error) < 75f ? 0.9f : 0.5f;
            return;
        }

        var track = RaceTrack.Shared;
        if (CircuitPhysics)
        {
            CircuitBotInput(car, track, out drive, out steer);
            return;
        }

        // Racing line follower with a personal lane, easing off in corners and rubber-banding
        // against the leading player so races stay close.
        var lane = Mathf.Sin(_raceTime * 0.45f + car.Id * 1.7f) * track.RoadHalfWidth * 0.45f;
        var targetPoint = track.PointAt(track.Progress(car.Position) + 0.055f, lane);
        var toTarget = targetPoint - car.Position;
        steer = Mathf.Clamp(Mathf.DeltaAngle(car.Heading, Mathf.Atan2(toTarget.x, toTarget.y) * Mathf.Rad2Deg) / 20f, -1f, 1f);

        var leadingHuman = -1f;
        foreach (var other in _cars)
            if (!other.IsBot) leadingHuman = Mathf.Max(leadingHuman, other.Laps);
        var gap = car.Laps - leadingHuman;
        // The car decides the race: rivals never get a speed-up when behind, and only ease off a
        // little when far ahead so the race stays in sight.
        var skill = BotPace[GameSettings.Difficulty] + (car.Id % 3) * 0.015f;
        if (gap > 0.35f) skill *= 0.94f;
        drive = car.Finished ? 0.4f : skill * (1f - 0.35f * Mathf.Abs(steer));
    }

    /// <summary>
    /// Computer driver on a full-size circuit: aims a speed-dependent distance down the road on
    /// its own lane and brakes in time for every corner, like a driver who knows the track.
    /// </summary>
    private void CircuitBotInput(Car car, RaceTrack track, out float drive, out float steer)
    {
        var speed = Mathf.Max(0f, car.Speed);
        var aim = Mathf.Clamp(0.5f + 0.32f * speed, 0.5f, 1.4f);
        var lane = Mathf.Sin(_raceTime * 0.21f + car.Id * 1.7f) * track.RoadHalfWidth * 0.3f;
        var targetPoint = track.PointAt(track.Progress(car.Position) + aim / track.Length, lane);
        var toTarget = targetPoint - car.Position;
        steer = Mathf.Clamp(Mathf.DeltaAngle(car.Heading, Mathf.Atan2(toTarget.x, toTarget.y) * Mathf.Rad2Deg) / 12f, -1f, 1f);

        var leadingHuman = -1f;
        foreach (var other in _cars)
            if (!other.IsBot) leadingHuman = Mathf.Max(leadingHuman, other.Laps);
        var skill = BotPace[GameSettings.Difficulty] + (car.Id % 3) * 0.012f;
        if (car.Laps - leadingHuman > 0.35f) skill *= 0.95f;
        if (car.Finished) skill = 0.45f;

        var top = car.Spec.TopSpeed * SpeedScale;
        var limit = track.SpeedLimitAhead(car.Position, LateralGrip(car.Spec, true), CircuitBraking * 0.8f, BrakeLookAhead(speed));
        var wanted = Mathf.Min(top, limit) * skill;
        if (speed > wanted + 0.03f)
        {
            drive = 0f;
            car.Brake = Mathf.Clamp01((speed - wanted) / 0.18f);
        }
        else
        {
            drive = Mathf.Clamp01(wanted / Mathf.Max(0.01f, top) + 0.02f);
        }
    }

    /// <summary>
    /// Brake assist (circuits, on by default in SETTINGS): brakes for the corner ahead when the
    /// car comes in too fast, so a new player can hold GO and still make the turn.
    /// </summary>
    private float BrakeAssist(Car car)
    {
        if (!CircuitPhysics || !GameSettings.BrakeAssist || car.Speed < 0.4f || car.Drive < 0f) return 0f;
        var track = RaceTrack.Shared;
        // Only when driving the right way round.
        var along = Vector2.Dot(CarCollision.Forward(car.Heading), track.TangentAt(track.NearestSample(car.Position)));
        if (along < 0.5f) return 0f;
        var limit = track.SpeedLimitAhead(car.Position, LateralGrip(car.Spec, true) * 1.05f, CircuitBraking * 0.85f, BrakeLookAhead(car.Speed));
        var over = car.Speed - limit;
        return over <= 0.02f ? 0f : Mathf.Clamp01(over / 0.25f);
    }

    // ------------------------------------------------------------------ driving

    private void DriveCar(Car car, float dt)
    {
        if (car.Fall > 0f)
        {
            car.Position += (car.Position.sqrMagnitude > 0.0001f ? car.Position.normalized : Vector2.up) * (0.2f * dt);
            return;
        }

        var start = car.Position;
        var startHeading = car.Heading;
        var position = start;
        var heading = startHeading;
        var boost = (Time.time < car.BoostUntil ? (CircuitPhysics ? CircuitBoost : BoostMultiplier) : 1f) * SpeedScale;
        // Circuits keep every car between the barriers, also in free practice.
        StepCar(car, ref position, ref heading, boost, dt, _mode == GameMode.Race || CircuitPhysics);
        if (_mode == GameMode.Battle)
            ApplyKnock(car, ref position, dt);

        // Real and placed obstacles only exist around this phone, so they stop the local car.
        if (car.IsLocal)
            ResolveWorldCollision(car, start, startHeading, ref position, ref heading, dt);

        car.Position = position;
        car.Heading = heading;
    }

    private void ResolveWorldCollision(Car car, Vector2 start, float startHeading, ref Vector2 position, ref float heading, float dt)
    {
        var travel = position - start;
        if (!CollidesWithWorld(car, position, heading, travel, out var normal, out _)) return;

        if (CollidesWithWorld(car, start, startHeading, travel, out var startNormal, out var startDepth))
        {
            // Already touching (a new obstacle appeared in the depth map, or one was placed):
            // let the car ease out instead of freezing it.
            position += startNormal * Mathf.Min(startDepth, 0.6f * dt);
            return;
        }

        // Slide along the surface: drop the part of the move that goes into it.
        var into = Vector2.Dot(travel, normal);
        var slide = start + (into < 0f ? travel - normal * into : travel);
        if (!CollidesWithWorld(car, slide, heading, travel, out _, out _)) position = slide;
        else if (!CollidesWithWorld(car, start, heading, travel, out _, out _)) position = start;
        else
        {
            position = start;
            heading = startHeading;
        }

        // Head-on hits bounce the car back and rock the body; glancing hits scrape.
        var velocity = CarCollision.Forward(startHeading) * car.Speed + CarCollision.Right(startHeading) * car.Lateral;
        var approach = -Vector2.Dot(velocity, normal);
        car.Lateral *= 0.4f;
        if (approach > 0.3f)
        {
            var strength = approach / Mathf.Max(0.1f, car.Spec.TopSpeed * FreeSpeedMultiplier);
            if (car.Rig != null) car.Rig.Bump(Mathf.Sign(car.Speed) * strength);
            car.Speed = -car.Speed * 0.25f;
            var crash = approach > 0.45f;
            ShowHint(crash ? "CRASH!" : "Bump!");
            GameAudio.Instance.Play(crash ? GameAudio.Sfx.Crash : GameAudio.Sfx.Bump, Mathf.Clamp01(strength + 0.3f));
            GameAudio.Haptic(crash ? 70 : 35);
        }
        else
        {
            car.Speed *= Mathf.Exp(-(4f + 10f * Mathf.Clamp01(-Vector2.Dot(CarCollision.Forward(startHeading), normal))) * dt);
        }
    }

    /// <summary>
    /// Car physics with the car's own stats: throttle and brakes along the car, steering that
    /// grows with speed, and a sideways slide. When the car turns, its velocity is carried over
    /// into the new direction, so part of it becomes sideways; grip then kills the slide. At
    /// speed with the wheel turned, drift-happy cars lose rear grip and slide longer.
    /// </summary>
    private void StepCar(Car car, ref Vector2 position, ref float heading, float speedMultiplier, float dt, bool onTrack)
    {
        var spec = car.Spec;
        var circuit = CircuitPhysics;
        bool onRoad;
        if (!onTrack) onRoad = true;
        else if (circuit) onRoad = RaceTrack.Shared.OnRoadSurface(position, spec.HalfWidth * 0.5f);
        else onRoad = Mathf.Abs(RaceTrack.Shared.LateralOffset(position)) <= RaceTrack.Shared.RoadHalfWidth + 0.016f;

        if (circuit)
        {
            CircuitSpeed(car, speedMultiplier, onRoad, dt);
        }
        else
        {
            var topSpeed = spec.TopSpeed * speedMultiplier * (onRoad ? 1f : spec.OffRoad);
            var targetSpeed = car.Drive * topSpeed;
            float rate;
            if (Mathf.Abs(targetSpeed) < 0.001f)
                rate = RollingFriction;
            else if (Mathf.Abs(car.Speed) > 0.01f && Mathf.Sign(targetSpeed) != Mathf.Sign(car.Speed))
                rate = Braking;
            else
            {
                // Electric-motor pull: hardest off the line, tapering towards top speed.
                var pace = Mathf.Clamp01(Mathf.Abs(car.Speed) / Mathf.Max(0.01f, topSpeed));
                rate = spec.Acceleration * Mathf.Max(1f, speedMultiplier * 0.8f) * Mathf.Lerp(1.45f, 0.55f, pace);
            }
            car.Speed = Mathf.MoveTowards(car.Speed, targetSpeed, rate * dt);
        }

        if (Mathf.Abs(car.Speed) < 0.0005f && Mathf.Abs(car.Drive) < 0.001f && Mathf.Abs(car.Lateral) < 0.0005f)
        {
            car.Speed = 0f;
            car.Lateral = 0f;
            return;
        }

        // Steering: authority grows with speed, flips in reverse, eases off at very high speed.
        var steerAuthority = Mathf.Clamp01(Mathf.Abs(car.Speed) / FullSteerSpeed) * Mathf.Sign(car.Speed);
        float turn;
        if (circuit)
        {
            // Tyres decide how hard the car turns: full lock is the most the grip holds at this
            // speed (yaw rate = sideways grip / speed). Faster than the corner allows, it runs wide.
            var gripYaw = LateralGrip(spec, onRoad) / Mathf.Max(0.05f, Mathf.Abs(car.Speed)) * Mathf.Rad2Deg;
            var yaw = Mathf.Min(spec.TurnRate * Mathf.Abs(steerAuthority), gripYaw * 1.08f);
            turn = car.Steer * yaw * Mathf.Sign(car.Speed) * dt;
        }
        else
        {
            var highSpeedEase = Mathf.Lerp(1f, 0.72f, Mathf.Clamp01((Mathf.Abs(car.Speed) - MaxSpeed) / MaxSpeed));
            turn = car.Steer * spec.TurnRate * steerAuthority * highSpeedEase * dt;
        }

        // Carry the velocity into the rotated frame: some forward speed becomes slide.
        if (Mathf.Abs(turn) > 0.0001f)
        {
            var radians = turn * Mathf.Deg2Rad;
            var cos = Mathf.Cos(radians);
            var sin = Mathf.Sin(radians);
            var speed = car.Speed;
            var lateral = car.Lateral;
            car.Speed = speed * cos + lateral * sin;
            car.Lateral = lateral * cos - speed * sin;
            heading += turn;
        }

        var speedRatio = Mathf.Clamp01(Mathf.Abs(car.Speed) / Mathf.Max(0.01f, spec.TopSpeed * (circuit ? CircuitSpeedMultiplier : 1f)));
        var looseness = spec.Drift * Mathf.Clamp01((speedRatio - 0.55f) / 0.45f) * Mathf.Abs(car.Steer);
        var grip = spec.Grip * (onRoad ? 1f : 0.7f) * (1f - 0.75f * looseness);
        car.Lateral *= Mathf.Exp(-grip * dt);
        // Sliding scrubs speed.
        car.Speed -= Mathf.Sign(car.Speed) * Mathf.Min(Mathf.Abs(car.Speed), Mathf.Abs(car.Lateral) * 0.6f * dt);

        position += (CarCollision.Forward(heading) * car.Speed + CarCollision.Right(heading) * car.Lateral) * dt;
        if (onTrack && RaceTrack.Shared.ConstrainToRails(ref position, spec.HalfWidth))
        {
            if (!car.OnRail) car.RailHits++;
            car.OnRail = true;
            // Scraping the barrier fast wears the car (about 1.5 % per second).
            if (car.IsLocal && Mathf.Abs(car.Speed) > (circuit ? 0.9f : 0.45f)) _roundWear += 1.5f * dt;
            // Scrape along the barrier, but keep enough speed to steer back onto the road.
            var scrapeSpeed = Mathf.Sign(car.Speed) * Mathf.Min(Mathf.Abs(car.Speed), spec.TopSpeed * 0.4f);
            car.Speed = Mathf.MoveTowards(car.Speed, scrapeSpeed, 2.5f * dt);
            car.Lateral *= 0.5f;
        }
        else car.OnRail = false;

        var clamped = ClampInsideArena(car, position, heading);
        if ((clamped - position).sqrMagnitude > 0.0000001f && _mode == GameMode.Free)
        {
            car.Speed *= Mathf.Exp(-8f * dt); // the edge of the mapped area / the room wall
            car.Lateral *= 0.5f;
        }

        position = clamped;
    }

    /// <summary>
    /// Full-size circuits: a road car's pull (strong low down, fading towards top speed), real
    /// brakes on BACK or the brake pedal, engine braking when lifting off, and grass that drags.
    /// </summary>
    private static void CircuitSpeed(Car car, float speedMultiplier, bool onRoad, float dt)
    {
        var spec = car.Spec;
        var offRoad = Mathf.Lerp(0.45f, 0.75f, spec.OffRoad);
        var topSpeed = spec.TopSpeed * speedMultiplier * (onRoad ? 1f : offRoad);
        var speed = car.Speed;
        float target;
        float rate;
        if (car.Brake > 0.01f && speed > 0f)
        {
            target = 0f;
            rate = CircuitBraking * car.Brake;
        }
        else if (car.Drive < -0.01f && speed > 0.02f)
        {
            target = 0f; // BACK while rolling forwards is the brake pedal
            rate = CircuitBraking;
        }
        else if (car.Drive < -0.01f)
        {
            target = car.Drive * Mathf.Min(0.7f, topSpeed * 0.3f);
            rate = speed > 0.02f ? CircuitBraking : 0.45f;
        }
        else
        {
            target = car.Drive * topSpeed;
            if (speed > target + 0.001f)
                rate = onRoad ? CircuitCoast + 0.25f * (1f - car.Drive) : 1.1f;
            else if (speed < -0.01f)
                rate = CircuitBraking;
            else
            {
                var pace = Mathf.Clamp01(speed / Mathf.Max(0.01f, topSpeed));
                rate = spec.Acceleration * CircuitAccelScale * Mathf.Lerp(1.5f, 0.35f, pace) * (onRoad ? 1f : 0.6f);
            }
        }

        if (Mathf.Abs(target) < 0.001f && Mathf.Abs(car.Drive) < 0.01f && car.Brake <= 0.01f)
            rate = Mathf.Max(rate, onRoad ? CircuitCoast : 1.1f);
        car.Speed = Mathf.MoveTowards(speed, target, rate * dt);
    }

    /// <summary>Knock-back from hits slides a car and fades out quickly.</summary>
    private void ApplyKnock(Car car, ref Vector2 position, float dt)
    {
        position += car.Knock * dt;
        car.Knock *= Mathf.Exp(-3.2f * dt);
        position = ClampInsideArena(car, position, car.Heading);
    }

    /// <summary>Keeps the whole rotated car body inside the current bounds.</summary>
    private Vector2 ClampInsideArena(Car car, Vector2 position, float heading)
    {
        var forward = CarCollision.Forward(heading);
        var right = CarCollision.Right(heading);
        var spec = car.Spec;
        var extentX = spec.HalfWidth * Mathf.Abs(right.x) + spec.HalfLength * Mathf.Abs(forward.x);
        var extentZ = spec.HalfWidth * Mathf.Abs(right.y) + spec.HalfLength * Mathf.Abs(forward.y);
        const float inset = 0.012f;
        position.x = Mathf.Clamp(position.x, _bounds.xMin + inset + extentX, _bounds.xMax - inset - extentX);
        position.y = Mathf.Clamp(position.y, _bounds.yMin + inset + extentZ, _bounds.yMax - inset - extentZ);
        return position;
    }

    /// <summary>Cars bump and push each other apart instead of driving through one another.</summary>
    private void ResolveContacts()
    {
        for (var i = 0; i < _cars.Count; i++)
            for (var j = i + 1; j < _cars.Count; j++)
                ResolveContact(_cars[i], _cars[j]);
    }

    private static float ContactRadius(Car car) => (car.Spec.HalfWidth + car.Spec.HalfLength) * 0.45f;

    private void ResolveContact(Car a, Car b)
    {
        if (a.Fall > 0f || b.Fall > 0f) return;
        var delta = b.Position - a.Position;
        var distance = delta.magnitude;
        var contact = ContactRadius(a) + ContactRadius(b);
        if (distance >= contact || distance < 0.0001f) return;

        // Heavier cars get pushed less.
        var normal = delta / distance;
        var overlap = contact - distance;
        var aShare = b.Spec.Mass / (a.Spec.Mass + b.Spec.Mass);
        a.Position -= normal * overlap * aShare;
        b.Position += normal * overlap * (1f - aShare);

        var aVelocity = CarCollision.Forward(a.Heading) * a.Speed + CarCollision.Right(a.Heading) * a.Lateral + a.Knock;
        var bVelocity = CarCollision.Forward(b.Heading) * b.Speed + CarCollision.Right(b.Heading) * b.Lateral + b.Knock;
        var aAttack = Mathf.Max(0f, Vector2.Dot(aVelocity, normal));
        var bAttack = Mathf.Max(0f, Vector2.Dot(bVelocity, -normal));

        if (_mode == GameMode.Battle)
        {
            // Ramming transfers momentum, scaled by weight: a heavy car hits harder and moves less.
            if (aAttack + bAttack < 0.02f) return;
            CrashDamage(a, b, normal, aAttack, bAttack);
            var ratio = a.Spec.Mass / b.Spec.Mass;
            b.Knock += normal * (aAttack * 1.45f * ratio + bAttack * 0.2f);
            a.Knock -= normal * (bAttack * 1.45f / ratio + aAttack * 0.2f);
            a.Speed *= 0.55f;
            b.Speed *= 0.55f;
            return;
        }

        if (_mode == GameMode.Race)
        {
            RaceTrack.Shared.ConstrainToRails(ref a.Position, a.Spec.HalfWidth);
            RaceTrack.Shared.ConstrainToRails(ref b.Position, b.Spec.HalfWidth);
        }

        a.Speed *= 0.93f;
        b.Speed *= 0.93f;
        if (aAttack + bAttack > 0.25f) ContactFeedback(a, b, aAttack, bAttack);
    }

    private void ContactFeedback(Car a, Car b, float aAttack, float bAttack)
    {
        if (!a.IsLocal && !b.IsLocal) return;
        var mine = a.IsLocal ? aAttack : bAttack;
        var theirs = a.IsLocal ? bAttack : aAttack;
        ShowHint(mine >= theirs ? "SMASH!" : "Ouch!");
        GameAudio.Instance.Play(GameAudio.Sfx.Bump, Mathf.Clamp01(mine + theirs));
        GameAudio.Haptic(40);
    }

    // ------------------------------------------------------------------ battle damage

    /// <summary>
    /// Battle crash damage, like a demolition derby. Damage grows with the closing speed; the car that
    /// drove into the other deals most of it. What hits matters (nose full, tail half, a side swipe
    /// little) and so does what is hit (side hurts most, tail a bit more than normal, nose to nose
    /// least). Heavier cars hit harder. <paramref name="normal"/> points from a to b.
    /// </summary>
    private void CrashDamage(Car a, Car b, Vector2 normal, float aAttack, float bAttack)
    {
        var closing = aAttack + bAttack;
        if (closing < MinImpactSpeed) return;
        var toB = DamageShare(aAttack, bAttack) * StrikeFactor(a, normal) * ReceiveFactor(b, -normal) * Mathf.Sqrt(a.Spec.Mass / b.Spec.Mass);
        var toA = DamageShare(bAttack, aAttack) * StrikeFactor(b, -normal) * ReceiveFactor(a, normal) * Mathf.Sqrt(b.Spec.Mass / a.Spec.Mass);
        var hitB = Hurt(b, closing * DamagePerSpeed * toB);
        var hitA = Hurt(a, closing * DamagePerSpeed * toA);
        if (hitA + hitB < 1f) return;

        // Feedback for this phone's player: what they dealt and what they took.
        if (a.IsLocal || b.IsLocal)
        {
            var dealt = a.IsLocal ? hitB : hitA;
            var taken = a.IsLocal ? hitA : hitB;
            ShowHint(dealt >= taken ? "SMASH!  -" + Mathf.RoundToInt(dealt) : "OUCH!  -" + Mathf.RoundToInt(taken) + " HP");
            GameAudio.Haptic(taken > 15f ? 90 : 40);
        }

        GameAudio.Instance.Play(closing > 0.5f ? GameAudio.Sfx.Crash : GameAudio.Sfx.Bump, Mathf.Clamp01(closing + 0.2f));
    }

    /// <summary>The car doing the hitting deals most of the damage; the one hit still deals some back.</summary>
    private static float DamageShare(float mine, float theirs) => 0.25f + 0.75f * mine / Mathf.Max(0.0001f, mine + theirs);

    /// <summary>Which part of the car struck: nose 1, tail 0.5, side 0.2.</summary>
    private static float StrikeFactor(Car car, Vector2 towardOther)
    {
        var facing = Vector2.Dot(CarCollision.Forward(car.Heading), towardOther);
        return facing > 0.5f ? 1f : facing < -0.5f ? 0.5f : 0.2f;
    }

    /// <summary>Where the car was struck: side 1.35, tail 1.1, nose 0.7 (the bumper takes it).</summary>
    private static float ReceiveFactor(Car car, Vector2 towardHitter)
    {
        var facing = Vector2.Dot(CarCollision.Forward(car.Heading), towardHitter);
        return facing > 0.5f ? 0.7f : facing < -0.5f ? 1.1f : 1.35f;
    }

    /// <summary>Takes HP off a car (once per crash); at 0 the car is wrecked and out of the round.</summary>
    private float Hurt(Car car, float amount)
    {
        if (amount < 1f || car.Out || Time.time < car.HitCooldown) return 0f;
        amount = Mathf.Min(amount, car.Health);
        car.Health -= amount;
        if (car.IsLocal) _roundWear += amount * 0.2f; // a full health bar of hits is 20 % wear
        car.HitCooldown = Time.time + 0.3f;
        if (car.Rig != null) car.Rig.Bump(Mathf.Clamp(amount / 30f, 0.2f, 1f));
        if (car.Health > 0.5f) return amount;

        car.Health = 0f;
        car.Out = true;
        car.Wreck = 0.0001f;
        car.Speed = 0f;
        if (car.IsLocal) _roundWear += 5f;
        GameAudio.Instance.Play(GameAudio.Sfx.Knockout, car.IsLocal ? 1f : 0.7f);
        if (car.IsLocal) GameAudio.Haptic(160);
        ShowHint(car.IsLocal ? "WRECKED!" : car.Name + " is wrecked!");
        return amount;
    }

    private void ApplyTransform(Car car)
    {
        if (car.Root == null) return;
        var drop = car.Fall * car.Fall * 1.4f;
        if (car.Wreck > 0f)
        {
            // Wrecked: hops and rolls onto its roof in half a second, then lies there as an obstacle.
            var t = Mathf.Clamp01(car.Wreck * 2f);
            var lift = 0.05f * CarCatalog.GameScale * t + 0.06f * Mathf.Sin(t * Mathf.PI);
            car.Root.localPosition = new Vector3(car.Position.x, 0.002f + lift, car.Position.y);
            car.Root.localRotation = Quaternion.Euler(0f, car.Heading, 0f) * Quaternion.Euler(0f, 0f, 180f * t);
            return;
        }

        car.Root.localPosition = new Vector3(car.Position.x, 0.002f - drop + car.Height, car.Position.y);
        car.Root.localRotation = Quaternion.Euler(0f, car.Heading + car.Spin, 0f) * Quaternion.Euler(car.Fall * 70f - car.Pitch, 0f, 0f);
    }

    // ------------------------------------------------------------------ garage rewards

    /// <summary>
    /// Pays garage coins: a few for every coin the player picks up, and a prize for the final
    /// place in a race or battle. Works the same on the host and on guests (it reads the synced state).
    /// </summary>
    // Wear the player's car picked up this round (percentage points), saved at the end of the round.
    private float _roundWear;
    private int _wearCarIndex = -1;

    private void CommitWear()
    {
        if (_wearCarIndex >= 0 && _roundWear > 0f && !IsClient) PlayerProfile.AddWear(_wearCarIndex, _roundWear);
        _roundWear = 0f;
    }

    private void UpdateRewards()
    {
        if (_player == null) return;
        var picked = _player.Coins - _coinsRewarded;
        if (picked > 0)
        {
            var amount = picked * (_mode == GameMode.Free ? PlayerProfile.CoinPickupFree : PlayerProfile.CoinPickupRound);
            _roundEarned += PlayerProfile.Reward(amount);
            _earnFlashAt = Time.time;
        }

        _coinsRewarded = _player.Coins;
        if (_prizeGiven || _state != GameState.Finished || _mode == GameMode.Free || _player.Place <= 0) return;
        _prizeGiven = true;
        _roundWear += 2f; // every finished race or battle wears the tyres a little
        CommitWear();
        _placePrize = _mode == GameMode.Race ? PlayerProfile.RaceReward(_player.Place, _cars.Count) : PlayerProfile.BattleReward(_player.Place, _cars.Count);
        _placePrize = PlayerProfile.Reward(_placePrize);
        _roundEarned += _placePrize;
        _earnFlashAt = Time.time;
        GameAudio.Instance.Play(GameAudio.Sfx.Coin);
    }

    // ------------------------------------------------------------------ coins

    /// <summary>
    /// Spins the coins and, when this phone runs the simulation, lets any car pick them up.
    /// A network guest only animates; the host tells it which coins are present.
    /// </summary>
    private void AnimateAndCollectCoins(bool simulate)
    {
        for (var i = 0; i < _coins.Count; i++)
        {
            var coin = _coins[i];
            if (coin == null) continue;
            if (!coin.gameObject.activeSelf)
            {
                if (simulate && Time.time >= _coinRespawnAt[i]) coin.gameObject.SetActive(true);
                continue;
            }

            // A slow spin and a barely-there float: a token hanging over the racing line.
            coin.Rotate(0f, 75f * Time.deltaTime, 0f, Space.Self);
            var basePosition = coin.localPosition;
            basePosition.y = CoinHeight + Mathf.Sin(Time.time * 2f + i) * 0.003f;
            coin.localPosition = basePosition;

            if (!simulate || _state != GameState.Racing) continue;
            var coinPoint = new Vector2(basePosition.x, basePosition.z);
            foreach (var car in _cars)
            {
                if (car.Fall > 0f || !TouchesCoin(car, coinPoint)) continue;
                // Coins are boost pads: they vanish for a few seconds and then come back.
                coin.gameObject.SetActive(false);
                _coinRespawnAt[i] = Time.time + CoinRespawnSeconds;
                car.BoostUntil = Time.time + BoostSeconds;
                car.Coins++;
                if (car.IsLocal)
                {
                    ShowHint("BOOST!");
                    GameAudio.Instance.Play(GameAudio.Sfx.Coin);
                }

                break;
            }
        }
    }

    // Collect when any part of the car body touches the coin, not just its centre.
    private static bool TouchesCoin(Car car, Vector2 coinPoint)
    {
        var forward = CarCollision.Forward(car.Heading);
        var right = CarCollision.Right(car.Heading);
        var delta = coinPoint - car.Position;
        var alongRight = Mathf.Clamp(Vector2.Dot(delta, right), -car.Spec.HalfWidth, car.Spec.HalfWidth);
        var alongForward = Mathf.Clamp(Vector2.Dot(delta, forward), -car.Spec.HalfLength, car.Spec.HalfLength);
        var closest = right * alongRight + forward * alongForward;
        return (delta - closest).magnitude <= ProceduralCarFactory.CoinRadius + 0.02f;
    }

    private static string FormatTime(float seconds)
    {
        var minutes = Mathf.FloorToInt(seconds / 60f);
        return minutes + ":" + (seconds - minutes * 60f).ToString("00.0");
    }
}
