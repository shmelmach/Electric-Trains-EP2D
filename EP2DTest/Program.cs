using System;
using System.IO;
using System.Linq;

internal static class Program
{
    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidDataException(message);
    }

    private static void CheckLens(UnityEngine.Mesh body, UnityEngine.Vector3 lens)
    {
        for (int i = 0; i < body.Faces.Count; i += 3)
        {
            var a = body.Points[body.Faces[i]];
            var b = body.Points[body.Faces[i+1]] - a;
            var c = body.Points[body.Faces[i+2]] - a;
            var d = lens - a;
            float det = b.x*c.y - b.y*c.x;
            if (Math.Abs(det) < 1e-8f) continue;
            float u = (d.x*c.y - d.y*c.x)/det;
            float v = (b.x*d.y - b.y*d.x)/det;
            if (u < 0 || v < 0 || u+v > 1) continue;
            Check(b.z*u + c.z*v >= d.z, $"blocked lamp x={lens.x} y={lens.y} depth={d.z-b.z*u-c.z*v}");
        }
    }

    private static void CheckUpperWindows(ObjModel.Part body)
    {
        var mesh = body.Mesh;
        foreach (int side in new[] { -1, 1 })
        foreach (float offset in new[] { -.38f, 0f, .38f })
        foreach (float y in new[] { 2.92f, 2.98f, 3.06f })
        {
            float z = -side * 7.24f + offset;
            float outer = 0;
            for (int i = 0; i < mesh.Faces.Count; i += 3)
            {
                var a = mesh.Points[mesh.Faces[i]];
                var b = mesh.Points[mesh.Faces[i + 1]] - a;
                var c = mesh.Points[mesh.Faces[i + 2]] - a;
                float det = b.z * c.y - b.y * c.z;
                if (Math.Abs(det) < 1e-8f) continue;
                float u = ((z - a.z) * c.y - (y - a.y) * c.z) / det;
                float v = (b.z * (y - a.y) - b.y * (z - a.z)) / det;
                if (u < 0 || v < 0 || u + v > 1) continue;
                outer = Math.Max(outer, side * (a.x + b.x * u + c.x * v));
            }
            Check(Math.Abs(outer - 1.715f) < .0001f, $"upper pane blocked: side={side} y={y} z={z} x={outer}");
        }
    }

    private static void Main()
    {
        var gameRoot = Environment.GetEnvironmentVariable("ElectricTrainsDir") ??
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..");
        ObjModel.Directory = Path.GetFullPath(Path.Combine(gameRoot,
            "Models", "assets", "immersiverailroading", "models", "rolling_stock", "zeotq_ep2d"));
        var models = new ObjModel[3];
        foreach (var n in new[] { 379, 380, 381 })
        {
            var model = models[n - 379] = ObjModel.Load(n);
            var body = model.Parts[0];
            if (n == 380) CheckUpperWindows(body);
            Check((model.HeadLights != null) == (n == 379) && (model.TailLights != null) == (n == 379), "cab lights");
            if (n == 379)
            {
                var white = model.HeadLights.Mesh.Points;
                var red = model.TailLights.Mesh.Points;
                Check(white.Count == 600 && red.Count == 48, "lamp count");
                var leds = white.Where(v => v.y > 3.9f).ToArray();
                var origin = model.HeadlightCenter;
                Check(Math.Abs((leds.Min(v => v.x) + leds.Max(v => v.x)) / 2 - origin.x) < .0001f &&
                      Math.Abs((leds.Min(v => v.y) + leds.Max(v => v.y)) / 2 - origin.y) < .0001f &&
                      leds.All(v => Math.Abs(v.z - origin.z) < .0001f), "beam must start at upper lens center");
                Check(model.TailLights.Materials[0].color.g < .05f, "red marker");
                foreach (var group in new[] { white, red })
                {
                    for (int i = 0; i < group.Count;)
                    {
                        int size = i < 48 ? 24 : 12;
                        var center = group[i];
                        center.x -= size == 24 ? .087f : .019f;
                        CheckLens(body.Mesh, center);
                        i += size;
                    }
                }
            }
            float height = (model.Collector ?? body).Mesh.Points.Max(p => p.y);
            foreach (float scale in new[] { .75f, .9f, 1f, 1.05f })
            {
                float y = model.BodyY(scale);
                Check(Math.Abs(y + scale * body.Mesh.Points.Min(v => v.y) - .241f) < .001f, "rail contact");
                if (n != 380) continue;
                float dy = model.CollectorShift(scale, y);
                Check(Math.Abs(y + (height + dy) * scale - 5.849f) < .001f, "wire contact");
            }
            Console.WriteLine($"{n}: length={model.Length:F2}, top={height:F3}, coupling={model.FrontCouple:F3}/{model.BackCouple:F3}");
            Check(n == 380 ? Math.Abs(height - 6.113f) < .005f : height < 5.4f, "pantograph");
            Check(model.Parts.Length == 5, "part count");
            foreach (var part in model.Parts)
            {
                Check(part.Mesh.TriangleCount > 0 && part.Materials.All(m => m != null), "geometry");
                Check(part.Materials.Any(m => m.name == "EP2D dark" && m.color.a == 1) &&
                    part.Lit.Any(m => m.name == "EP2D lit" && m.color.a == 1), "opaque glazing");
            }
            foreach (int side in new[] { -1, 1 })
            {
                var leaves = model.Parts.Where(p => p.Side == side).OrderBy(p => p.Direction).ToArray();
                Check(leaves.Length == 2, "side");
                foreach (var leaf in leaves)
                {
                    Check(leaf.Mesh.Points.All(p => p.x * side > 1.74f), "lateral orientation");
                    Check(leaf.Offset(1,-side).z == 0 && leaf.Offset(0,side).x == 0, "inactive door");
                    Check(leaf.Offset(1,0).z == leaf.Direction * .70f, "travel");
                }
                foreach (int end in new[] { -1, 1 })
                {
                    float seam = leaves[1].Mesh.Points.Where(v => v.z*end > 0).Min(v=>v.z)
                               - leaves[0].Mesh.Points.Where(v => v.z*end > 0).Max(v=>v.z);
                    Check(Math.Abs(seam) < .002f, $"closed seam {seam}");
                    float gap = seam + leaves[1].Offset(1,side).z - leaves[0].Offset(1,side).z;
                    Check(Math.Abs(gap - 1.4f) < .002f, "opening");
                }
            }
        }
        var expected = new[] { "GMMG", "GMPPMG", "GMPMMPMG", "GMPMPMMPMPMG" };
        Check(ObjModel.Formations.Count == expected.Length, "variant count");
        foreach (var pattern in expected)
        {
            string key = pattern.Length == 6 ? "EP2D" : "EP2D_" + pattern.Length;
            var layout = ObjModel.Formations[key].Select(i => models[i]).Select(m =>
                m.HeadLights != null ? 'G' : m.Collector != null ? 'M' : 'P');
            var actual = new string(layout.ToArray());
            Check(actual == pattern, actual);
            var folders = new[] { "", "rex_0087", "rzd_0188" };
            Check(ObjModel.Swatches.Length == folders.Length, "color buttons");
            foreach (int i in ObjModel.Formations[key])
            foreach (var part in models[i].Parts)
            foreach (int version in new[] { 1, 2, 3, 1 })
            foreach (bool light in new[] { false, true })
            {
                var set = part.ForLivery(version, light);
                Check(set.Any(m => m.name == (light ? "EP2D lit" : "EP2D dark")), "window light");
                var names = part.Side != 0 ? new[] { "door_main.png" } :
                    i == 0 ? new[] { "body79l.png", "body79r.png", "cab.png" } :
                    new[] { i == 1 ? "body80.png" : "body81.png" };
                foreach (var name in names)
                {
                    var path = Path.Combine(ObjModel.Directory, "62_379", folders[version-1], name);
                    var texture = (UnityEngine.Texture2D)set.First(m =>
                        string.Equals(m.mainTexture?.name, name, StringComparison.OrdinalIgnoreCase)).mainTexture;
                    Check(texture.ByteCount == new FileInfo(path).Length, path);
                }
            }
            Console.WriteLine(key + " " + actual + " x 3 liveries x 2 light states OK");
        }
    }
}
