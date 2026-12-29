using UnityEngine;

/// <summary>
/// Which model a car uses (see RealCarModel): Buggy = hot hatch, Tuner = sports coupe, Muscle =
/// muscle car, Super = supercar, Rally = rally-raid truck, Offroad = classic wedge supercar, GT = hypercar,
/// Proto = Le Mans prototype. The enum names are historical (saves and the store refer to the ids).
/// </summary>
public enum CarBody { Buggy, Tuner, Muscle, Super, Rally, Offroad, GT, Proto }

/// <summary>
/// One car type: how it looks (a realistic model at its real length, built at 1:18) and how it
/// drives. The footprint matches the model at that size. Stats feed the physics; the 0-10 ratings
/// are only for the garage screen.
/// </summary>
public sealed class CarSpec
{
    public string Id;
    public string Name;
    public string Class;
    public CarBody Body;
    public int DefaultColor;

    // Driving
    public float TopSpeed;      // m/s at toy scale on the race track (1 m/s is about 65 km/h at 1:18)
    public float Acceleration;  // m/s²
    public float TurnRate;      // degrees per second at full lock
    public float Grip;          // how fast sideways slide is killed (1/s)
    public float Drift;         // 0..1: how easily the rear lets go at speed
    public float Mass;          // battle pushing weight
    public float OffRoad;       // speed kept on astroturf / grass (0..1)
    public float SizeFactor = 1f; // unused by the current models (each has its own real length)

    // Footprint at toy scale (half sizes, metres)
    public float HalfWidth;
    public float HalfLength;

    // Garage ratings 0..10
    public int SpeedRating => Mathf.RoundToInt(Mathf.InverseLerp(0.95f, 1.95f, TopSpeed) * 9f + 1f);
    public int AccelRating => Mathf.RoundToInt(Mathf.InverseLerp(2.3f, 4.6f, Acceleration) * 9f + 1f);
    public int HandlingRating => Mathf.RoundToInt(Mathf.InverseLerp(140f, 245f, TurnRate) * 5f + Mathf.InverseLerp(7f, 14f, Grip) * 4f + 1f);
    public int WeightRating => Mathf.RoundToInt(Mathf.InverseLerp(0.8f, 1.7f, Mass) * 9f + 1f);
}

public static class CarCatalog
{
    public const float Scale = 1f / 18f;

    /// <summary>
    /// Cars in races, battles and free drive are this much smaller than in the garage, so several fit
    /// side by side on the track and can overtake. Applies to the model and the collision footprint.
    /// </summary>
    public const float GameScale = 0.7f;

    // Footprints are the models' real sizes at 1:18 (half width without mirrors, half length).
    public static readonly CarSpec[] All =
    {
        new CarSpec
        {
            Id = "buggy", Name = "Kestrel HS", Class = "Hot hatch", Body = CarBody.Buggy, DefaultColor = 0,
            TopSpeed = 1.01f, Acceleration = 2.70f, TurnRate = 205f, Grip = 11.5f, Drift = 0.35f, Mass = 0.9f, OffRoad = 0.6f,
            HalfWidth = 0.049f, HalfLength = 0.118f
        },
        new CarSpec
        {
            Id = "kaze", Name = "Kaze R", Class = "Sports coupe", Body = CarBody.Tuner, DefaultColor = 6,
            TopSpeed = 1.18f, Acceleration = 2.84f, TurnRate = 201f, Grip = 10.5f, Drift = 0.7f, Mass = 1.0f, OffRoad = 0.55f,
            HalfWidth = 0.051f, HalfLength = 0.122f
        },
        new CarSpec
        {
            Id = "brute", Name = "Brute V8", Class = "Muscle car", Body = CarBody.Muscle, DefaultColor = 7,
            TopSpeed = 1.34f, Acceleration = 3.46f, TurnRate = 156f, Grip = 8.5f, Drift = 0.55f, Mass = 1.35f, OffRoad = 0.5f,
            HalfWidth = 0.054f, HalfLength = 0.141f
        },
        new CarSpec
        {
            Id = "vortex", Name = "Vortex S", Class = "Supercar", Body = CarBody.Super, DefaultColor = 2,
            TopSpeed = 1.46f, Acceleration = 3.29f, TurnRate = 193f, Grip = 13.5f, Drift = 0.25f, Mass = 1.05f, OffRoad = 0.4f,
            HalfWidth = 0.056f, HalfLength = 0.129f
        },
        new CarSpec
        {
            Id = "dune", Name = "Dune R", Class = "Rally raid", Body = CarBody.Rally, DefaultColor = 1,
            TopSpeed = 1.14f, Acceleration = 3.10f, TurnRate = 210f, Grip = 10f, Drift = 0.45f, Mass = 1.2f, OffRoad = 0.95f,
            HalfWidth = 0.058f, HalfLength = 0.129f
        },
        new CarSpec
        {
            Id = "titan", Name = "Titan X", Class = "Classic supercar", Body = CarBody.Offroad, DefaultColor = 3,
            TopSpeed = 1.38f, Acceleration = 3.00f, TurnRate = 172f, Grip = 11f, Drift = 0.5f, Mass = 1.3f, OffRoad = 0.45f,
            HalfWidth = 0.056f, HalfLength = 0.123f
        },
        // Premium cars (bought in the store for real money).
        new CarSpec
        {
            Id = "stinger", Name = "Stinger GT", Class = "Hypercar", Body = CarBody.GT, DefaultColor = 5,
            TopSpeed = 1.49f, Acceleration = 3.45f, TurnRate = 192f, Grip = 13.5f, Drift = 0.3f, Mass = 1.15f, OffRoad = 0.4f,
            HalfWidth = 0.056f, HalfLength = 0.131f
        },
        new CarSpec
        {
            Id = "apex", Name = "Apex LM", Class = "Le Mans prototype", Body = CarBody.Proto, DefaultColor = 8,
            TopSpeed = 1.53f, Acceleration = 3.51f, TurnRate = 198f, Grip = 14.5f, Drift = 0.15f, Mass = 1.0f, OffRoad = 0.35f,
            HalfWidth = 0.055f, HalfLength = 0.136f
        }
    };

    public static CarSpec Get(int index) => All[Mathf.Clamp(index, 0, All.Length - 1)];

    public static int IndexOf(string id)
    {
        for (var i = 0; i < All.Length; i++)
            if (All[i].Id == id) return i;
        return 0;
    }
}

/// <summary>How a car looks: paint, finish, rims, spoiler and stripes (all purely visual).</summary>
public struct CarLook
{
    public static readonly string[] FinishNames = { "GLOSS", "METALLIC", "MATTE" };
    public static readonly string[] RimNames = { "STOCK", "SPORT", "MESH", "DEEP DISH" };
    public static readonly string[] SpoilerNames = { "NONE", "STOCK", "GT WING" };

    public int Paint;
    public int Finish;
    public int Rim;
    public int Spoiler;
    public bool Stripes;

    public static CarLook Stock(int paint) => new CarLook { Paint = paint, Spoiler = 1 };
}

/// <summary>Performance upgrades, each 0..3.</summary>
public struct CarTune
{
    public const int MaxLevel = 3;
    public int Engine;
    public int Tyres;
    public int Weight;
}

public static class CarTuning
{
    private static readonly System.Collections.Generic.Dictionary<(int, int, int, int), CarSpec> Cache =
        new System.Collections.Generic.Dictionary<(int, int, int, int), CarSpec>();

    /// <summary>
    /// The car's stats with its upgrades applied: engine adds top speed and acceleration, tyres
    /// add grip, steering and off-road pace, weight reduction adds acceleration and steering but
    /// makes the car easier to push around in battle.
    /// </summary>
    public static CarSpec Apply(int specIndex, CarTune tune)
    {
        var key = (specIndex, tune.Engine, tune.Tyres, tune.Weight);
        if (Cache.TryGetValue(key, out var tuned)) return tuned;
        var b = CarCatalog.Get(specIndex);
        tuned = new CarSpec
        {
            Id = b.Id, Name = b.Name, Class = b.Class, Body = b.Body, DefaultColor = b.DefaultColor,
            TopSpeed = b.TopSpeed * (1f + 0.09f * tune.Engine),
            Acceleration = b.Acceleration * (1f + 0.10f * tune.Engine + 0.05f * tune.Weight),
            TurnRate = b.TurnRate * (1f + 0.05f * tune.Tyres + 0.03f * tune.Weight),
            Grip = b.Grip * (1f + 0.10f * tune.Tyres),
            Drift = b.Drift,
            Mass = b.Mass * (1f - 0.05f * tune.Weight),
            OffRoad = Mathf.Min(1f, b.OffRoad * (1f + 0.04f * tune.Tyres)),
            SizeFactor = b.SizeFactor,
            HalfWidth = b.HalfWidth * CarCatalog.GameScale,
            HalfLength = b.HalfLength * CarCatalog.GameScale
        };
        Cache[key] = tuned;
        return tuned;
    }

    /// <summary>
    /// A worn car (condition below 100 %): up to 15 % less top speed, 22 % less acceleration, 15 % less
    /// grip and 8 % less steering when completely worn out.
    /// </summary>
    public static CarSpec Worn(CarSpec spec, int condition)
    {
        if (condition >= 100) return spec;
        var c = Mathf.Clamp01(condition / 100f);
        return new CarSpec
        {
            Id = spec.Id, Name = spec.Name, Class = spec.Class, Body = spec.Body, DefaultColor = spec.DefaultColor,
            TopSpeed = spec.TopSpeed * (0.85f + 0.15f * c),
            Acceleration = spec.Acceleration * (0.78f + 0.22f * c),
            TurnRate = spec.TurnRate * (0.92f + 0.08f * c),
            Grip = spec.Grip * (0.85f + 0.15f * c),
            Drift = spec.Drift, Mass = spec.Mass, OffRoad = spec.OffRoad, SizeFactor = spec.SizeFactor,
            HalfWidth = spec.HalfWidth, HalfLength = spec.HalfLength
        };
    }
}
