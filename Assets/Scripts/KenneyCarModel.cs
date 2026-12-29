using System.Collections.Generic;
using System.IO;
using UnityEngine;

/// <summary>
/// The cars, built from Kenney's Car Kit (CC0, www.kenney.nl). tools/KenneyCarConvert turns the kit's
/// models into vertex-coloured meshes (Resources/Cars/*.bytes) for the one-material "AR Coin Drive/Car"
/// shader: panels in the car's main colour are flagged as paint, so the garage paint, finish, rims,
/// wing and stripes still apply. Each car is scaled to a real-world length at 1:18, so the pickup and
/// the off-roader are bigger than the hatchback and the kart is the smallest; the collision footprints
/// in CarCatalog match these sizes.
/// </summary>
public static class KenneyCarModel
{
    private enum PartKind : byte { Body = 0, WheelFL = 1, WheelFR = 2, WheelBL = 3, WheelBR = 4, Spoiler = 5, Stripes = 6, Single = 7 }

    private sealed class Model
    {
        public Vector3 Min, Max;
        public float WheelRadius;
        public Vector3 WingMount;
        public Vector3 Eye;
        public Mesh Body, Spoiler, Stripes, Single;
        public float SingleWidth;
        public readonly Mesh[] Wheels = new Mesh[4];
        public readonly Vector3[] Pivots = new Vector3[4];
        public readonly float[] WheelWidths = new float[4];
        public float Length => Max.z - Min.z;
        public float Width => Max.x - Min.x;
    }

    private struct CarModel
    {
        public readonly string File;
        public readonly float RealLength; // metres at full size
        public readonly bool OwnWing;     // the racers keep their own wings, so the wing option does nothing

        public CarModel(string file, float realLength, bool ownWing = false)
        {
            File = file;
            RealLength = realLength;
            OwnWing = ownWing;
        }
    }

    private static readonly Dictionary<CarBody, CarModel> Cars = new Dictionary<CarBody, CarModel>
    {
        { CarBody.Buggy, new CarModel("kart", 3.0f) },
        { CarBody.Tuner, new CarModel("hatchback", 4.2f) },
        { CarBody.Muscle, new CarModel("pickup", 5.2f) },
        { CarBody.Super, new CarModel("coupe", 4.5f) },
        { CarBody.Rally, new CarModel("crossover", 4.6f) },
        { CarBody.Offroad, new CarModel("offroader", 5.5f) },
        { CarBody.GT, new CarModel("future", 4.9f, true) },
        { CarBody.Proto, new CarModel("formula", 5.0f, true) }
    };

    /// <summary>Rim options (CarLook.RimNames): the car's own wheels, then the kit's loose wheels.</summary>
    private static readonly string[] RimFiles = { null, "rim-racing", "rim-default", "rim-dark" };

    private static readonly Dictionary<string, Model> Models = new Dictionary<string, Model>();

    /// <summary>True for the racers that already carry a wing (the wing option is hidden for them).</summary>
    public static bool HasOwnWing(CarBody body) => Cars[body].OwnWing;

    /// <summary>A catalogue car with its look, rigged for wheel spin, steering and body roll.</summary>
    public static GameObject Create(Transform parent, CarSpec spec, Color paint, CarLook look)
    {
        var car = Cars[spec.Body];
        var model = Load(car.File);
        var root = new GameObject(spec.Name);
        root.transform.SetParent(parent, false);
        if (model == null) return root;

        var scale = car.RealLength * CarCatalog.Scale / model.Length;
        var holder = new GameObject("Model").transform;
        holder.SetParent(root.transform, false);
        holder.localScale = Vector3.one * scale;
        CarModelBuilder.AddContactShadow(holder, new Vector3(model.Width * 0.58f, 1f, model.Length * 0.55f), 0.0015f / scale);
        var material = CarModelBuilder.PaintMaterial(paint, look.Finish);

        // Extras sit on the sprung body so they lean and rock with it.
        var body = AddPart(holder, "Body", model.Body, material);
        if (!car.OwnWing)
        {
            if (look.Spoiler == 1 && model.Spoiler != null) AddPart(body, "Spoiler", model.Spoiler, material);
            else if (look.Spoiler == 2) AddWing(body, model, material);
        }

        if (look.Stripes && model.Stripes != null) AddPart(body, "Stripes", model.Stripes, material);

        var rim = look.Rim > 0 && look.Rim < RimFiles.Length ? Load(RimFiles[look.Rim]) : null;
        var steer = new List<Transform>();
        var spinners = new List<Transform>();
        for (var i = 0; i < 4; i++)
        {
            if (model.Wheels[i] == null) continue;
            var pivot = new GameObject("Wheel").transform;
            pivot.SetParent(holder, false);
            pivot.localPosition = model.Pivots[i];
            var spin = new GameObject("Spin").transform;
            spin.SetParent(pivot, false);
            var visual = AddPart(spin, "Wheel Mesh", model.Wheels[i], material);
            if (rim != null && rim.Single != null)
            {
                visual.GetComponent<MeshFilter>().sharedMesh = rim.Single;
                var k = model.WheelRadius / Mathf.Max(0.001f, rim.WheelRadius);
                visual.localScale = new Vector3(model.WheelWidths[i] / Mathf.Max(0.001f, rim.SingleWidth), k, k);
                // The kit's loose wheels have their hub face on the left; right-hand wheels turn round.
                if (model.Pivots[i].x > 0f) visual.localRotation = Quaternion.Euler(0f, 180f, 0f);
            }

            spinners.Add(spin);
            if (i < 2) steer.Add(pivot);
        }

        root.AddComponent<ProceduralCarRig>().Configure(body, steer.ToArray(), spinners.ToArray(), model.WheelRadius * scale);
        return root;
    }

    /// <summary>
    /// Roof camera point in the car body's own space (the driver view follows the body, so it leans
    /// with body roll). Just above the roof, a little forward of the middle.
    /// </summary>
    public static Vector3 EyeInBody(CarBody body)
    {
        var model = Load(Cars[body].File);
        return model != null ? model.Eye : new Vector3(0f, 1f, 0.2f);
    }

    /// <summary>
    /// A parked full-size car as scenery (no rig or sound), at a real length in metres. Returns the
    /// wheel contact points (floor x, z, relative to the parent's position) so they can be made solid,
    /// and a circle radius that covers one tyre.
    /// </summary>
    public static Vector2[] CreateParked(Transform parent, string file, Color paint, Vector2 position, float heading, float realLength, out float tyreRadius)
    {
        tyreRadius = 0f;
        var root = new GameObject(file + " (parked)").transform;
        root.SetParent(parent, false);
        root.localPosition = new Vector3(position.x, 0f, position.y);
        root.localRotation = Quaternion.Euler(0f, heading, 0f);
        var model = Load(file);
        if (model == null) return new Vector2[0];

        var scale = realLength / model.Length;
        var holder = new GameObject("Model").transform;
        holder.SetParent(root, false);
        holder.localScale = Vector3.one * scale;
        var material = CarModelBuilder.PaintMaterial(paint);
        AddPart(holder, "Body", model.Body, material);
        var contacts = new List<Vector2>();
        for (var i = 0; i < 4; i++)
        {
            if (model.Wheels[i] == null) continue;
            AddPart(holder, "Wheel", model.Wheels[i], material).localPosition = model.Pivots[i];
            var world = holder.TransformPoint(new Vector3(model.Pivots[i].x, 0f, model.Pivots[i].z)) - parent.position;
            contacts.Add(new Vector2(world.x, world.z));
        }

        tyreRadius = model.WheelRadius * scale * 0.55f;
        return contacts.ToArray();
    }

    // ------------------------------------------------------------------ building

    private static Transform AddPart(Transform parent, string name, Mesh mesh, Material material)
    {
        var part = new GameObject(name);
        part.transform.SetParent(parent, false);
        part.AddComponent<MeshFilter>().sharedMesh = mesh;
        part.AddComponent<MeshRenderer>().sharedMaterial = material;
        return part.transform;
    }

    private static void AddWing(Transform body, Model model, Material material)
    {
        var wing = Load("wing");
        if (wing == null || wing.Spoiler == null) return;
        var part = AddPart(body, "GT Wing", wing.Spoiler, material);
        part.localPosition = model.WingMount - new Vector3(0f, 0.03f, 0f);
        part.localScale = Vector3.one * (model.Width * 0.72f / Mathf.Max(0.01f, wing.Width));
    }

    // ------------------------------------------------------------------ loading

    private static Model Load(string file)
    {
        if (Models.TryGetValue(file, out var cached)) return cached;
        var asset = Resources.Load<TextAsset>("Cars/" + file);
        if (asset == null)
        {
            Debug.LogError("AR Coin Drive: missing car model Resources/Cars/" + file + ".bytes");
            Models[file] = null;
            return null;
        }

        Model model;
        try
        {
            model = Parse(asset.bytes, file);
        }
        catch (System.Exception e)
        {
            Debug.LogError("AR Coin Drive: bad car model " + file + ": " + e.Message);
            model = null;
        }

        Resources.UnloadAsset(asset);
        Models[file] = model;
        return model;
    }

    private static Model Parse(byte[] bytes, string file)
    {
        var model = new Model();
        using (var reader = new BinaryReader(new MemoryStream(bytes)))
        {
            if (reader.ReadByte() != 'K' || reader.ReadByte() != 'C' || reader.ReadByte() != 'M' || reader.ReadByte() != '1')
                throw new InvalidDataException("not a KCM1 file");
            model.Min = ReadVector(reader);
            model.Max = ReadVector(reader);
            model.WheelRadius = reader.ReadSingle();
            model.WingMount = ReadVector(reader);
            model.Eye = ReadVector(reader);
            var parts = reader.ReadInt32();
            for (var p = 0; p < parts; p++)
            {
                var kind = (PartKind)reader.ReadByte();
                var pivot = ReadVector(reader);
                var count = reader.ReadInt32();
                var vertices = new Vector3[count];
                var normals = new Vector3[count];
                var colors = new Color32[count];
                var surface = new Vector3[count];
                for (var i = 0; i < count; i++)
                {
                    vertices[i] = ReadVector(reader);
                    normals[i] = ReadVector(reader);
                    colors[i] = new Color32(reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte());
                    var gloss = reader.ReadByte() / 255f;
                    var metal = reader.ReadByte() / 255f;
                    var glow = reader.ReadByte() / 255f;
                    reader.ReadByte();
                    surface[i] = new Vector3(gloss, metal, glow);
                }

                var indexCount = reader.ReadInt32();
                var indices = new int[indexCount];
                for (var i = 0; i < indexCount; i++) indices[i] = reader.ReadUInt16();

                var mesh = new Mesh { name = file + " " + kind };
                mesh.vertices = vertices;
                mesh.normals = normals;
                mesh.colors32 = colors;
                mesh.SetUVs(1, surface);
                mesh.triangles = indices;
                mesh.RecalculateBounds();
                var width = mesh.bounds.size.x;
                mesh.UploadMeshData(true);

                switch (kind)
                {
                    case PartKind.Body: model.Body = mesh; break;
                    case PartKind.Spoiler: model.Spoiler = mesh; break;
                    case PartKind.Stripes: model.Stripes = mesh; break;
                    case PartKind.Single:
                        model.Single = mesh;
                        model.SingleWidth = width;
                        break;
                    default:
                        var wheel = (int)kind - 1;
                        if (wheel < 0 || wheel > 3) break;
                        model.Wheels[wheel] = mesh;
                        model.Pivots[wheel] = pivot;
                        model.WheelWidths[wheel] = width;
                        break;
                }
            }
        }

        return model;
    }

    private static Vector3 ReadVector(BinaryReader reader) => new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
}
