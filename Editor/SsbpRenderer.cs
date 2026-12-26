using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace SpriteStudioExporter
{
    /// <summary>A camera, and a pool of meshes that is refilled for every .ssbp frame.</summary>
    public sealed class SsbpRenderer : IDisposable
    {
        private readonly SsbpReader ssbp;
        private readonly SsbpReader.Pack pack;
        private readonly float ppu;
        private readonly Camera camera;
        private readonly int size;
        private readonly RenderTexture target, output;
        private readonly Material outputMaterial;
        private readonly bool gamma;
        private readonly Texture2D readback;
        private readonly float extent;
        private readonly Scene scene;
        private readonly SsbpImages images;
        private readonly Shader shader;
        private readonly Dictionary<string, Texture2D> textures = new Dictionary<string, Texture2D>();
        private readonly Dictionary<(string image, int blend), Material> materials = new Dictionary<(string, int), Material>();
        private readonly List<Shape> shapes = new List<Shape>();

        private class Shape { public Mesh mesh; public MeshRenderer renderer; }

        /// <param name="ppu">Pixels per world unit. Only matters when the scene also holds Unity objects.</param>
        /// <param name="centre">Middle of the picture, in .ssbp pixels.</param>
        /// <param name="extent">Width and height shown, in .ssbp pixels.</param>
        /// <param name="images">Where the PNG files are; by default next to the .ssbp in <paramref name="folder"/>.</param>
        /// <param name="likeGame">Blends in gamma space like Cocos2d-x. Otherwise uses the Unity project's color space.</param>
        public SsbpRenderer(Scene scene, SsbpReader ssbp, SsbpReader.Pack pack, string folder, int size, float ppu, Vector2 centre, float extent, Color background, bool likeGame = false, SsbpImages images = null)
        {
            this.ssbp = ssbp; this.pack = pack; this.ppu = ppu; this.size = size; this.extent = extent;
            gamma = likeGame && QualitySettings.activeColorSpace == ColorSpace.Linear;
            target = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32, gamma ? RenderTextureReadWrite.Linear : RenderTextureReadWrite.sRGB) { antiAliasing = 4, hideFlags = HideFlags.HideAndDontSave };
            output = target;
            if (gamma)
            {
                output = new RenderTexture(size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { hideFlags = HideFlags.HideAndDontSave };
                outputMaterial = new Material(Shader.Find("Hidden/SpriteStudioExporter/SsbpPreviewOutput")) { hideFlags = HideFlags.HideAndDontSave };
            }
            readback = new Texture2D(size, size, TextureFormat.RGB24, false) { hideFlags = HideFlags.HideAndDontSave };
            camera = Create(scene, "Camera").AddComponent<Camera>();
            camera.scene = scene;
            camera.enabled = false;
            camera.orthographic = true;
            camera.orthographicSize = extent / ppu / 2;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = gamma ? background.gamma : background;   // Unity converts it back
            camera.targetTexture = target;
            camera.transform.position = new Vector3(centre.x / ppu, centre.y / ppu, -10);
            this.scene = scene; this.images = images ?? new SsbpImages(ssbp, folder);
            shader = Shader.Find("Hidden/SpriteStudioExporter/SsbpPreview");
        }

        private static GameObject Create(Scene scene, string name)
        {
            var g = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave };
            SceneManager.MoveGameObjectToScene(g, scene);
            return g;
        }

        /// <summary>False after Unity destroyed the scene objects or textures, for example while opening a scene.</summary>
        public bool Alive => camera != null && target != null && output != null && shapes.All(s => s.renderer != null && s.mesh != null) && textures.Values.All(t => t != null) && materials.Values.All(m => m != null);

        /// <summary>Scales the picture; 1 shows the extent given at creation.</summary>
        public float Zoom { set => camera.orthographicSize = extent / ppu / 2 / value; }

        public void Hide() { foreach (Shape s in shapes) s.renderer.enabled = false; }

        public void Show(SsbpReader.Animation a, int frame)
        {
            List<SsbpDrawCall> calls = SsbpPlayback.Frame(ssbp, pack, a, frame);
            while (shapes.Count < calls.Count) AddShape();
            for (int i = 0; i < shapes.Count; i++)
            {
                Shape shape = shapes[i];
                shape.renderer.enabled = i < calls.Count;
                if (i >= calls.Count) continue;
                SsbpDrawCall call = calls[i];
                shape.mesh.Clear();
                shape.mesh.vertices = call.points.Select(p => (Vector3)(p / ppu)).ToArray();
                shape.mesh.uv = call.uvs.Select(p => new Vector2(p.x, 1 - p.y)).ToArray();
                shape.mesh.uv2 = Enumerable.Repeat(new Vector2(call.opacity, call.colorBlend), call.points.Length).ToArray();
                shape.mesh.colors32 = call.colors;
                shape.mesh.triangles = call.triangles;
                shape.renderer.sharedMaterial = Material(call);
                shape.renderer.sortingOrder = i;
            }
        }

        private void AddShape()
        {
            GameObject g = Create(scene, "Shape");
            var shape = new Shape { mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave }, renderer = g.AddComponent<MeshRenderer>() };
            g.AddComponent<MeshFilter>().sharedMesh = shape.mesh;
            shapes.Add(shape);
        }

        private Material Material(SsbpDrawCall call)
        {
            if (materials.TryGetValue((call.image, call.partBlend), out Material material)) return material;
            if (!textures.TryGetValue(call.image, out Texture2D texture))
            {
                texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, gamma) { hideFlags = HideFlags.HideAndDontSave };
                string path = images.Find(call.image);
                if (path == null || !texture.LoadImage(File.ReadAllBytes(path)))
                {
                    texture.Reinitialize(1, 1);
                    texture.SetPixel(0, 0, new Color(.5f, .5f, .5f, .5f));
                    texture.Apply();
                }
                texture.wrapMode = call.wrap == 1 ? TextureWrapMode.Repeat : call.wrap == 2 ? TextureWrapMode.Mirror : TextureWrapMode.Clamp;
                textures[call.image] = texture;
            }
            // Mix, multiply, add, subtract, with the factors of the official player.
            var (source, target, premultiply) = call.partBlend switch
            {
                1 => (BlendMode.DstColor, BlendMode.OneMinusSrcAlpha, true),
                2 => (BlendMode.SrcAlpha, BlendMode.One, false),
                3 => (BlendMode.Zero, BlendMode.OneMinusSrcColor, true),
                _ => (BlendMode.SrcAlpha, BlendMode.OneMinusSrcAlpha, false)
            };
            material = new Material(shader) { mainTexture = texture, hideFlags = HideFlags.HideAndDontSave };
            material.SetFloat("_Source", (float)source);
            material.SetFloat("_Target", (float)target);
            material.SetFloat("_Premultiply", premultiply ? 1 : 0);
            return materials[(call.image, call.partBlend)] = material;
        }

        public Texture Render()
        {
            camera.Render();
            if (gamma)
            {
                RenderTexture previous = RenderTexture.active;
                Graphics.Blit(target, output, outputMaterial);
                RenderTexture.active = previous;
            }
            return output;
        }

        public Color32[] ReadPixels()
        {
            Render();
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = output;
            readback.ReadPixels(new Rect(0, 0, size, size), 0, 0);
            RenderTexture.active = previous;
            return readback.GetPixels32();
        }

        public void Dispose()
        {
            // Unity may already have destroyed some of these, so nothing here can assume they still exist.
            if (camera != null) camera.targetTexture = null;
            foreach (RenderTexture t in new[] { output, target }.Distinct()) if (t != null) t.Release();
            Destroy(output); Destroy(target); Destroy(outputMaterial); Destroy(readback);
            foreach (Shape shape in shapes)
            {
                Destroy(shape.mesh);
                if (shape.renderer != null) Destroy(shape.renderer.gameObject);
            }
            foreach (Material m in materials.Values) Destroy(m);
            foreach (Texture2D t in textures.Values) Destroy(t);
            if (camera != null) Destroy(camera.gameObject);
        }

        private static void Destroy(UnityEngine.Object o) { if (o != null) UnityEngine.Object.DestroyImmediate(o); }
    }
}
