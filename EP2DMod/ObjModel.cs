using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

internal sealed class ObjModel
{
    // Model indices: 0 = cab (379), 1 = motor (380), 2 = trailer (381).
    internal static readonly Dictionary<string, int[]> Formations = new Dictionary<string, int[]>
    {
        ["EP2D_4"] = new[] { 0, 1, 1, 0 },
        ["EP2D"] = new[] { 0, 1, 2, 2, 1, 0 },
        ["EP2D_8"] = new[] { 0, 1, 2, 1, 1, 2, 1, 0 },
        ["EP2D_12"] = new[] { 0, 1, 2, 1, 2, 1, 1, 2, 1, 2, 1, 0 }
    };
    internal static string Directory;
    internal static readonly string[] Swatches = { "f2cc38", "1b5c99", "cf3443" };
    private static readonly string[] Liveries = { "", "rex_0087", "rzd_0188" };
    private static readonly Dictionary<(Material, int), Material> Painted = new Dictionary<(Material, int), Material>();

    private static Texture2D ReadTexture(string path)
    {
        if (Textures.TryGetValue(path, out var texture)) return texture;
        if (!File.Exists(path)) return null;
        texture = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = Path.GetFileName(path) };
        if (!texture.LoadImage(File.ReadAllBytes(path), true))
        {
            UnityEngine.Object.Destroy(texture);
            return null;
        }
        Textures.Add(path, texture);
        return texture;
    }

    private static Material Paint(Material source, int version)
    {
        if (source.mainTexture == null) return source;
        var key = (source, version);
        if (Painted.TryGetValue(key, out var cached)) return cached;
        var path = Path.Combine(Directory, "62_379", Liveries[version - 1], source.mainTexture.name);
        var texture = ReadTexture(path);
        if (texture == null) return Painted[key] = source;
        var copy = new Material(source) { name = source.name, mainTexture = texture };
        if (copy.HasProperty("_BaseMap")) copy.SetTexture("_BaseMap", texture);
        return Painted[key] = copy;
    }

    private static readonly Dictionary<string, Texture2D> Textures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
    internal sealed class Part
    {
        internal Mesh Mesh;
        internal Material[] Materials, Lit;
        private readonly Dictionary<(int, bool), Material[]> variants = new Dictionary<(int, bool), Material[]>();
        internal Material[] ForLivery(int version, bool lit)
        {
            var original = lit ? Lit : Materials;
            if (version <= 1 || version > Liveries.Length) return original;
            var key = (version, lit);
            if (!variants.TryGetValue(key, out var result))
                variants[key] = result = original.Select(m => Paint(m, version)).ToArray();
            return result;
        }
        internal int Side, Direction;
        internal Vector3 Offset(float t, int side)
        {
            if (side != 0 && side != Side) return Vector3.zero;
            return new Vector3(Side * .045f * Math.Min(1, t * 5), 0, Direction * .70f * Math.Max(0, (t - .2f) / .8f));
        }
    }
    internal Part[] Parts;
    internal Part HeadLights, TailLights, Arms, Collector;
    internal float WheelBottom, CollectorTop;
    internal const float RailHeight = .241f, WireHeight = 5.849f;
    internal const float ArmBase = 4.77f, ArmEnd = 5.96f;

    internal float BodyY(float scale) =>
        RailHeight - WheelBottom * scale;

    internal float CollectorShift(float scale, float bodyY)
    {
        float shift = (WireHeight - bodyY) / scale - CollectorTop;
        // Never invert the linkage if the roof is above the wire.
        return Math.Max(shift, -.85f * (ArmEnd - ArmBase));
    }
    internal Vector3 HeadlightCenter;
    private sealed class Builder
    {
        internal Part output = new Part();
        internal List<Vector3> vertices = new List<Vector3>();
        internal List<Vector2> uv = new List<Vector2>();
        internal List<Vector3> vertexNormals = new List<Vector3>();
        internal Dictionary<(int, int, int), int> indices = new Dictionary<(int, int, int), int>();
        internal Dictionary<string, List<int>> submeshes = new Dictionary<string, List<int>>();
        internal List<int> Group(string key)
        {
            if (!submeshes.TryGetValue(key, out var list)) submeshes[key] = list = new List<int>();
            return list;
        }

        // Lens faces sit just ahead of the recessed lamps in the 62-379 cab.
        internal void Lens(string key, float x, float y, float z, float radius, int sides = 24)
        {
            var triangles = Group(key);
            int start = vertices.Count;
            for (int i = 0; i < sides; i++)
            {
                double angle = -2 * Math.PI * i / sides;
                vertices.Add(new Vector3(x + radius * (float)Math.Cos(angle), y + radius * (float)Math.Sin(angle), z));
                vertexNormals.Add(new Vector3(0, 0, -1));
                uv.Add(Vector2.zero);
                if (i < 2) continue;
                triangles.Add(start);
                triangles.Add(start + i - 1);
                triangles.Add(start + i);
            }
        }

        internal void Pane(float x, float from, float to, float low, float high, bool fixedDark = false)
        {
            int n = vertices.Count;
            vertices.Add(new Vector3(x, low, from));
            vertices.Add(new Vector3(x, high, from));
            vertices.Add(new Vector3(x, high, to));
            vertices.Add(new Vector3(x, low, to));
            for (int i = 0; i < 4; i++) { uv.Add(Vector2.zero); vertexNormals.Add(new Vector3(Math.Sign(x), 0, 0)); }
            Group(fixedDark ? "FixedDark" : "Glass").AddRange(x > 0
                ? new[] { n, n + 1, n + 2, n, n + 2, n + 3 } : new[] { n, n + 2, n + 1, n, n + 3, n + 2 });
        }
        internal Part Finish(float center, int number, bool allNormals, Dictionary<string, Material> materials)
        {
            for (int i = 0; i < vertices.Count; i++) vertices[i] -= new Vector3(0, 0, center);
            var mesh = new Mesh { name = $"EP2D {number}", indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uv);
            if (allNormals) mesh.SetNormals(vertexNormals);
            var sections = submeshes.Where(p => p.Value.Count != 0).ToArray();
            mesh.subMeshCount = sections.Length;
            var result = new Material[sections.Length];
            for (int i = 0; i < sections.Length; i++)
            {
                mesh.SetTriangles(sections[i].Value, i, false);
                result[i] = materials.TryGetValue(sections[i].Key, out var material) ? material : materials[""];
            }
            if (!allNormals) mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            mesh.UploadMeshData(true);
            output.Mesh = mesh;
            output.Materials = result;
            output.Lit = sections.Select((g, i) => g.Key == "Glass" ? materials["LitGlass"] : result[i]).ToArray();
            return output;
        }
    }
    internal float Length;
    // Локальные Z-границы сцепления: у средних вагонов это наружные плоскости гармошек,
    // у головного с одной стороны — край носа. Используются для плотной сцепки вагонов.
    internal float FrontCouple;
    internal float BackCouple;

    internal static ObjModel Load(int number)
    {
        var path = Path.Combine(Directory, $"zeotq_ep2d_62_{number}");
        var materials = LoadMaterials(path + ".mtl");
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var texcoords = new List<Vector2>();
        var builders = Enumerable.Range(0, 5).Select(i => new Builder()).ToArray();
        var part = builders[0];
        var arms = new Builder();
        var collector = new Builder();
        var pose = new Dictionary<string, float[]>();
        if (number == 380)
        {
            var anim = Path.Combine(Directory, "..", "..", "anims", "zeotq_62_380", "pant2.anim");
            string target = "";
            foreach (var row in File.ReadLines(anim))
            {
                if (row.StartsWith("O ")) target = row.Substring(2).Trim();
                if (row.StartsWith("M ")) pose[target] = row.Substring(2).Split(',').Select(Number).ToArray();
            }
        }
        float[] matrix = null;
        string materialKey = "";
        int start = 0;
        void CloseObject()
        {
            if (part.output.Side == 0 || part.vertices.Count == start) return;
            var leaf = part.vertices.Skip(start);
            // A recessed dark surface hides the vestibule when both leaves slide apart.
            if (part.output.Direction < 0)
            {
                float seam = leaf.Max(v => v.z);
                builders[0].Pane(part.output.Side * 1.59f, seam - .78f, seam + .78f, 1.18f, 3.51f, true);
            }
            part.Pane(part.output.Side * 1.762f, leaf.Min(v => v.z) + .01f, leaf.Max(v => v.z) - .01f, 2.16f, 3.14f);
        }
        var face = new List<int>(8);
        bool allNormals = true;
        var currentObject = "";
        var waflaMinZ = float.PositiveInfinity;
        var waflaMaxZ = float.NegativeInfinity;
        foreach (var line in File.ReadLines(path + ".obj"))
        {
            if (line.Length < 3 || line[0] == '#') continue;
            var separator = line.IndexOf(' ');
            if (separator < 0) continue;
            var command = line.Substring(0, separator);
            if (command == "usemtl")
            {
                materialKey = line.Substring(separator + 1).Trim();
            }
            else if (command == "o")
            {
                CloseObject();
                currentObject = line.Substring(separator + 1).Trim();
                pose.TryGetValue(currentObject, out matrix);
                part = matrix == null ? builders[0] :
                    currentObject == "PANT2_CONTAKT" ? collector : arms;
                if (currentObject.StartsWith("DOOR_") && currentObject.Contains("_CG_") && currentObject.EndsWith("_TOGGLE"))
                {
                    int id = int.Parse(currentObject.Split('_')[1], CultureInfo.InvariantCulture) - 1;
                    part = builders[1 + (id / 4) * 2 + id % 2];
                    part.output.Side = id < 4 ? 1 : -1;
                    part.output.Direction = id % 2 == 0 ? -1 : 1;
                }
                start = part.vertices.Count;
            }
            else if (command == "v" || command == "vn" || command == "vt" || command == "f")
            {
                var value = Split(line);
                if (command == "v") positions.Add(Axes(value, matrix, command == "v"));
                else if (command == "vn") normals.Add(Axes(value, matrix, command == "v"));
                else if (command == "vt") texcoords.Add(new Vector2(Number(value[1]), Number(value[2])));
                else
                {
                    // On 62-380 the unused side destination boards cover two upper panes.
                    // Skip faces only so global OBJ vertex and UV indices remain valid.
                    if (number == 380 && (currentObject == "tablo_2" ||
                        (materialKey == "tablo_text" && currentObject.StartsWith("WIDGET_"))))
                        continue;
                    var triangles = part.Group(materialKey);
                    face.Clear();
                    for (int i = 1; i < value.Length; i++)
                    {
                        var v = value[i].Split('/');
                        var key = (Index(v[0], positions.Count), v.Length > 1 ? Index(v[1], texcoords.Count) : -1,
                            v.Length > 2 ? Index(v[2], normals.Count) : -1);
                        if (!part.indices.TryGetValue(key, out int index))
                        {
                            part.indices.Add(key, index = part.vertices.Count);
                            var position = positions[key.Item1];
                            position.z -= part.output.Direction * .70f;
                            if (currentObject.StartsWith("WAFLA", StringComparison.OrdinalIgnoreCase))
                            {
                                if (position.z < waflaMinZ) waflaMinZ = position.z;
                                if (position.z > waflaMaxZ) waflaMaxZ = position.z;
                            }
                            part.vertices.Add(position);
                            part.uv.Add(key.Item2 < 0 ? Vector2.zero : texcoords[key.Item2]);
                            part.vertexNormals.Add(key.Item3 < 0 ? Vector3.zero : normals[key.Item3]);
                            allNormals &= key.Item3 >= 0;
                        }
                        face.Add(index);
                    }
                    for (int i = 2; i < face.Count; i++)
                    {
                        triangles.Add(face[0]);
                        triangles.Add(face[i]);
                        triangles.Add(face[i - 1]);
                    }
                }
            }
        }
        CloseObject();
        var body = builders[0];
        var vertices = body.vertices;
        if (vertices.Count == 0) throw new InvalidDataException(path);
        var front = vertices.Max(v => v.z);
        var back = vertices.Min(v => v.z);
        var center = (front + back) / 2;
        var half = (front - back) / 2;
        var frontCouple = -half;
        var backCouple = half;
        if (waflaMaxZ > waflaMinZ)
        {
            var waflaFront = waflaMinZ - center;
            var waflaBack = waflaMaxZ - center;
            if (waflaFront < -0.5f * half) frontCouple = waflaFront;
            if (waflaBack > 0.5f * half) backCouple = waflaBack;
        }
        foreach (int side in new[] { -1, 1 })
        {
            body.Pane(side * 1.715f, number == 379 ? -3.60f : -7.94f, 7.96f, 2.20f, 3.22f);
            if (number != 379) continue;
            body.Pane(side * 1.685f, -8.4f, -7.12f, 2.14f, 3.26f, true);
            body.Pane(side * 1.49f, -9.76f, -8.36f, 2.18f, 3.46f, true);
        }
        if (number == 379)
        {
            int n = vertices.Count;
            foreach (var point in new[]{new Vector3(-1.16f,2.33f,-10.65f),new Vector3(-1.16f,3.71f,-9.78f),
                                       new Vector3(1.16f,3.71f,-9.78f),new Vector3(1.16f,2.33f,-10.65f)})
            {
                vertices.Add(point); body.uv.Add(Vector2.zero); body.vertexNormals.Add(new Vector3(0, .533f, -.846f));
            }
            body.Group("FixedDark").AddRange(new[] { n, n + 1, n + 2, n, n + 2, n + 3 });
        }
        var parts = builders.Select(b => b.Finish(center, number, allNormals, materials)).ToArray();
        var model = new ObjModel { Parts = parts, Length = front - back, FrontCouple = frontCouple, BackCouple = backCouple };
        model.WheelBottom = vertices.Min(v => v.y);
        if (number == 380)
        {
            model.CollectorTop = collector.vertices.Max(v => v.y);
            model.Arms = arms.Finish(center, number, allNormals, materials);
            model.Collector = collector.Finish(center, number, allNormals, materials);
        }
        if (number == 379)
        {
            var white = new Builder();
            var red = new Builder();
            foreach (int side in new[] { -1, 1 })
            {
                white.Lens("Head", side * .967f, 1.429f, -10.876f, .087f);
                red.Lens("Tail", side * 1.195f, 1.429f, -10.689f, .087f);
            }
            // Four rows of LEDs in the trapezoidal housing above the windscreen.
            const float bottom = 3.987f, pitch = .043f, lensZ = -9.228f;
            model.HeadlightCenter = new Vector3(0, bottom + 1.5f * pitch, lensZ - center);
            for (int row = 0; row < 4; row++)
            {
                int count = 10 + row;
                for (int col = 0; col < count; col++)
                    white.Lens("Head", (col - (count - 1) * .5f) * .044f, bottom + row * pitch, lensZ, .019f, 12);
            }
            materials["Head"] = Luminous("EP2D headlights", new Color(1f, .97f, .88f, 1));
            materials["Tail"] = Luminous("EP2D markers", new Color(1f, .018f, .008f, 1));
            model.HeadLights = white.Finish(center, number, true, materials);
            model.TailLights = red.Finish(center, number, true, materials);
        }
        return model;
    }

    private static Dictionary<string, Material> LoadMaterials(string path)
    {
        var shader = Shader.Find("Standard") ?? Shader.Find("Universal Render Pipeline/Lit")
            ?? Shader.Find("Legacy Shaders/Diffuse") ?? Shader.Find("Unlit/Texture");
        if (shader == null) throw new InvalidOperationException("No compatible material shader found");
        var current = new Material(shader);
        var result = new Dictionary<string, Material> { [""] = current };
        foreach (var line in File.ReadLines(path))
        {
            var parts = Split(line);
            if (parts.Length == 0) continue;
            switch (parts[0])
            {
                case "newmtl":
                    current = new Material(shader) { name = parts[1] };
                    result[parts[1]] = current;
                    break;
                case "Kd":
                    current.color = new Color(Number(parts[1]), Number(parts[2]), Number(parts[3]), current.color.a);
                    break;
                case "map_Kd":
                    var texturePath = Path.Combine(Directory, parts[parts.Length - 1]);
                    var texture = ReadTexture(texturePath);
                    if (texture == null) break;
                    current.mainTexture = texture;
                    if (current.HasProperty("_BaseMap")) current.SetTexture("_BaseMap", texture);
                    current.color = Color.white;
                    break;
                case "d":
                    var alpha = Number(parts[1]);
                    if (alpha >= 0.999f || !current.HasProperty("_Mode")) break;
                    var color = current.color;
                    color.a = alpha;
                    current.color = color;
                    current.SetFloat("_Mode", 3);
                    current.SetInt("_SrcBlend", (int)BlendMode.One);
                    current.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                    current.SetInt("_ZWrite", 0);
                    current.EnableKeyword("_ALPHAPREMULTIPLY_ON");
                    current.renderQueue = (int)RenderQueue.Transparent;
                    break;
            }
        }
        result["FixedDark"] = result["Glass"] = new Material(shader) { name = "EP2D dark", color = new Color(.034f, .052f, .078f, 1) };
        result["LitGlass"] = Luminous("EP2D lit", new Color(1, .89f, .46f, 1));
        return result;
    }

    private static Material Luminous(string name, Color color)
    {
        var shader = Shader.Find("Unlit/Color") ?? Shader.Find("Standard") ?? Shader.Find("Universal Render Pipeline/Lit")
            ?? Shader.Find("Legacy Shaders/Diffuse") ?? Shader.Find("Unlit/Texture");
        var lit = new Material(shader) { name = name, color = color };
        if (lit.HasProperty("_EmissionColor"))
        {
            lit.EnableKeyword("_EMISSION");
            lit.SetColor("_EmissionColor", lit.color);
        }
        return lit;
    }

    private static string[] Split(string line) => line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
    private static float Number(string text) => float.Parse(text, CultureInfo.InvariantCulture);
    // OBJ -> Unity changes handedness. Reverse triangle winding as well.
    private static Vector3 Axes(string[] v, float[] m, bool point)
    {
        float x = Number(v[1]), y = Number(v[2]), z = Number(v[3]);
        if (m == null) return new Vector3(z, y, x);
        float Row(int i) => m[i] * x + m[i + 1] * y + m[i + 2] * z + (point ? m[i + 3] : 0);
        return new Vector3(Row(8), Row(4), Row(0));
    }
    private static int Index(string value, int count)
    {
        if (value.Length == 0) return -1;
        var index = int.Parse(value, CultureInfo.InvariantCulture);
        return index < 0 ? count + index : index - 1;
    }
}
