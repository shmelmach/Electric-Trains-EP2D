using System;
using System.Collections.Generic;

namespace UnityEngine
{
    public struct Vector2
    {
        public float x, y;
        public Vector2(float x, float y) { this.x = x; this.y = y; }
        public static Vector2 zero => new Vector2(0, 0);
    }

    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public static Vector3 zero => new Vector3(0, 0, 0);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
    }

    public struct Color
    {
        public float r, g, b, a;
        public Color(float r, float g, float b, float a) { this.r = r; this.g = g; this.b = b; this.a = a; }
        public static Color white => new Color(1, 1, 1, 1);
    }

    public class Object
    {
        public string name;
        public static void Destroy(Object o) { }
    }

    public class Texture : Object { }

    public enum TextureFormat { RGBA32 }

    public class Texture2D : Texture
    {
        public Texture2D(int w, int h, TextureFormat f, bool mip) { }
        public int ByteCount;
        public bool LoadImage(byte[] data, bool nonReadable)
        {
            ByteCount = data.Length;
            return data.Length > 8 && data[0] == 137 && data[1] == 80;
        }
    }

    public class Shader : Object
    {
        public static Shader Find(string name) => new Shader { name = name };
    }

    public class Material : Object
    {
        public Material(Shader shader) { }
        public Material(Material source) { color = source.color; mainTexture = source.mainTexture; }
        public Color color;
        public Texture mainTexture;
        public int renderQueue;
        public bool HasProperty(string n) => n == "_Mode";
        public void SetColor(string n, Color c) { }
        public void SetFloat(string n, float v) { }
        public void SetInt(string n, int v) { }
        public void SetTexture(string n, Texture t) { }
        public void EnableKeyword(string k) { }
    }

    public class Mesh : Object
    {
        public List<Vector3> Points;
        public List<int> Faces = new List<int>();
        public int VertexCount, TriangleCount;
        public int subMeshCount;
        public Rendering.IndexFormat indexFormat;
        public void SetVertices(List<Vector3> v) { Points=v; VertexCount = v.Count; }
        public void SetUVs(int ch, List<Vector2> v) { }
        public void SetNormals(List<Vector3> v) { }
        public void SetTriangles(List<int> t, int sub, bool calcBounds) { Faces.AddRange(t); TriangleCount += t.Count; }
        public void RecalculateNormals() { }
        public void RecalculateBounds() { }
        public void UploadMeshData(bool markNoLongerReadable) { }
    }
}

namespace UnityEngine.Rendering
{
    public enum IndexFormat { UInt16, UInt32 }
    public enum BlendMode { One, OneMinusSrcAlpha }
    public enum RenderQueue { Transparent = 3000 }
}
