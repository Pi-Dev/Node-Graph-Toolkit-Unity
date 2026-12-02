using System;
using System.Collections.Generic;
using PiDev.NodeGraph.Editor;
using PiDev.NodeGraph.Editor.Views;
using PiDev.NodeGraph.Views;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEngine;

namespace PiDev.NodeGraph.Demos
{
    public class AdvancedDemoWindow : SerializableGraphWindow
    {
        private const float MaterialPreviewResolution = 256f;
        private const float MeshPreviewResolution = 2048f;
        private const int MaterialPreviewCacheResolution = 256;
        private const int MeshPreviewCacheResolution = 512;
        private AdvancedDemoGraph demoGraph;
        private PreviewRenderUtility materialPreview;
        private PreviewRenderUtility meshPreview;
        private Mesh previewSphere;
        private readonly Dictionary<int, PreviewCache> previewCaches = new Dictionary<int, PreviewCache>();
        private AdvancedDemoGraph previewCacheGraph;
        private int previewCacheNodeCount = -1;

        private class PreviewCache
        {
            public Mesh mesh;
            public Material material;
            public Quaternion rotation;
            public Bounds meshBounds;
            public int materialCrc;
            public RenderTexture texture;
            public bool materialBall;
            public bool valid;
        }

        protected override Type GraphAssetType => typeof(AdvancedDemoGraph);
        protected override string WindowTitle => "Advanced NodeGraph Demo";
        protected override bool ShowAssetControls => false;

        protected override IGraphViewVisuals CreateVisuals(INodeGraph graph, NodeGraphView view)
        {
            demoGraph = (AdvancedDemoGraph)graph;
            return base.CreateVisuals(graph, view);
        }

        protected override GraphEditorWidget CreateWidget() =>
            new GraphEditorWidget(nodeDrawers: new AdvancedDrawerFactory(this));

        protected override ScriptableObject CreateDefaultGraph()
        {
            var graph = CreateInstance<AdvancedDemoGraph>();
            graph.hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSave;
            graph.SeedDemo();
            return graph;
        }

        internal void Edit(string label, Action change)
        {
            if (demoGraph == null) return;
            Undo.RecordObject(demoGraph, label);
            change();
            EditorUtility.SetDirty(demoGraph);
            Repaint();
        }

        // One preview scene belongs to the window, not to drawers recreated on graph refresh.
        internal void DrawMaterialPreview(int nodeIndex, Rect rect, Material material, Quaternion rotation)
        {
            if (Event.current.type != EventType.Repaint) return;
            PreparePreviewCaches();
            if (material == null)
            {
                ReleasePreviewCache(nodeIndex);
                return;
            }
            if (previewSphere == null) previewSphere = CreatePreviewSphere();
            DrawPreview(nodeIndex, rect, previewSphere, material, rotation, true);
        }

        internal void DrawMeshPreview(int nodeIndex, Rect rect, Mesh mesh, Material material, Quaternion rotation)
        {
            DrawPreview(nodeIndex, rect, mesh, material, rotation, false);
        }

        private void DrawPreview(int nodeIndex, Rect rect, Mesh mesh, Material material,
            Quaternion rotation, bool materialBall)
        {
            if (Event.current.type != EventType.Repaint) return;
            PreparePreviewCaches();
            if (mesh == null || material == null)
            {
                ReleasePreviewCache(nodeIndex);
                return;
            }

            PreviewCache cache = GetPreviewCache(nodeIndex);
            Bounds bounds = mesh.bounds;
            int materialCrc = material.ComputeCRC();
            if (cache.valid && cache.texture != null && cache.texture.IsCreated() &&
                cache.materialBall == materialBall &&
                cache.mesh == mesh && cache.material == material &&
                cache.rotation == rotation && cache.meshBounds.Equals(bounds) &&
                cache.materialCrc == materialCrc)
            {
                GUI.DrawTexture(rect, cache.texture, ScaleMode.ScaleToFit);
                return;
            }

            PreviewRenderUtility previewUtility = materialBall ? materialPreview : meshPreview;
            if (previewUtility == null)
            {
                previewUtility = new PreviewRenderUtility();
                if (materialBall) materialPreview = previewUtility;
                else meshPreview = previewUtility;
            }
            float previewResolution = materialBall ? MaterialPreviewResolution : MeshPreviewResolution;
            int cacheResolution = materialBall ? MaterialPreviewCacheResolution : MeshPreviewCacheResolution;
            float radius = Mathf.Max(0.01f, bounds.extents.magnitude);
            Camera camera = previewUtility.camera;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.clear;
            camera.fieldOfView = 30f;
            camera.nearClipPlane = 0.01f;
            camera.farClipPlane = radius * 20f + 10f;
            camera.transform.position = new Vector3(0f, 0f,
                -radius / Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad) * 0.8f);
            camera.transform.LookAt(Vector3.zero);
            previewUtility.ambientColor = Color.gray;
            previewUtility.lights[0].intensity = 1.4f;
            previewUtility.lights[0].transform.rotation = Quaternion.Euler(30f, -35f, 0f);
            Texture image = null;
            bool previewStarted = false;
            try
            {
                // Each utility keeps one stable target size for its preview type.
                float previewPoints = previewResolution / EditorGUIUtility.pixelsPerPoint;
                previewUtility.BeginPreview(new Rect(0f, 0f, previewPoints, previewPoints), GUIStyle.none);
                previewStarted = true;
                previewUtility.DrawMesh(mesh,
                    Matrix4x4.Rotate(rotation) * Matrix4x4.Translate(-bounds.center), material, 0);
                previewUtility.Render(true);
            }
            finally
            {
                if (previewStarted) image = previewUtility.EndPreview();
            }
            if (image == null) return;

            EnsurePreviewCacheTexture(cache, cacheResolution);
            RenderTexture previousActive = RenderTexture.active;
            try
            {
                Graphics.Blit(image, cache.texture);
                cache.texture.GenerateMips();
            }
            finally
            {
                RenderTexture.active = previousActive;
            }
            cache.mesh = mesh;
            cache.material = material;
            cache.rotation = rotation;
            cache.meshBounds = bounds;
            cache.materialCrc = materialCrc;
            cache.materialBall = materialBall;
            cache.valid = true;
            GUI.DrawTexture(rect, cache.texture, ScaleMode.ScaleToFit);
        }

        private void PreparePreviewCaches()
        {
            if (previewCacheGraph != demoGraph)
            {
                ReleaseAllPreviewCaches();
                previewCacheGraph = demoGraph;
                previewCacheNodeCount = -1;
            }

            if (demoGraph == null || previewCacheNodeCount == demoGraph.NodeCount) return;
            for (int i = demoGraph.NodeCount; i < previewCacheNodeCount; i++)
                ReleasePreviewCache(i);
            previewCacheNodeCount = demoGraph.NodeCount;
        }

        private PreviewCache GetPreviewCache(int nodeIndex)
        {
            if (!previewCaches.TryGetValue(nodeIndex, out PreviewCache cache))
            {
                cache = new PreviewCache();
                previewCaches.Add(nodeIndex, cache);
            }
            return cache;
        }

        private static void EnsurePreviewCacheTexture(PreviewCache cache, int resolution)
        {
            if (cache.texture != null && cache.texture.width != resolution)
            {
                ReleasePreviewCacheTexture(cache);
            }
            if (cache.texture == null)
            {
                cache.texture = new RenderTexture(resolution, resolution, 0, RenderTextureFormat.ARGB32)
                {
                    name = "Advanced Node Graph Preview Cache",
                    hideFlags = HideFlags.HideAndDontSave,
                    filterMode = FilterMode.Trilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    useMipMap = true,
                    autoGenerateMips = false
                };
            }
            if (cache.texture.IsCreated()) return;
            cache.texture.Create();
        }

        private void ReleasePreviewCache(int nodeIndex)
        {
            if (!previewCaches.TryGetValue(nodeIndex, out PreviewCache cache)) return;
            ReleasePreviewCacheTexture(cache);
            previewCaches.Remove(nodeIndex);
        }

        private void ReleaseAllPreviewCaches()
        {
            foreach (PreviewCache cache in previewCaches.Values)
                ReleasePreviewCacheTexture(cache);
            previewCaches.Clear();
        }

        private static void ReleasePreviewCacheTexture(PreviewCache cache)
        {
            if (cache.texture == null) return;
            cache.texture.Release();
            DestroyImmediate(cache.texture);
            cache.texture = null;
        }

        private static Mesh CreatePreviewSphere()
        {
            const int segments = 24;
            const int rings = 16;
            var vertices = new Vector3[(segments + 1) * (rings + 1)];
            var normals = new Vector3[vertices.Length];
            var uv = new Vector2[vertices.Length];
            var triangles = new int[segments * rings * 6];
            for (int y = 0; y <= rings; y++)
                for (int x = 0; x <= segments; x++)
                {
                    float longitude = x * Mathf.PI * 2f / segments;
                    float latitude = y * Mathf.PI / rings;
                    int index = y * (segments + 1) + x;
                    Vector3 normal = new Vector3(Mathf.Sin(latitude) * Mathf.Cos(longitude),
                        Mathf.Cos(latitude), Mathf.Sin(latitude) * Mathf.Sin(longitude));
                    vertices[index] = normal * 0.5f;
                    normals[index] = normal;
                    uv[index] = new Vector2((float)x / segments, (float)y / rings);
                }
            for (int y = 0; y < rings; y++)
                for (int x = 0; x < segments; x++)
                {
                    int first = y * (segments + 1) + x;
                    int next = first + segments + 1;
                    int index = (y * segments + x) * 6;
                    triangles[index] = first;
                    triangles[index + 1] = first + 1;
                    triangles[index + 2] = next;
                    triangles[index + 3] = first + 1;
                    triangles[index + 4] = next + 1;
                    triangles[index + 5] = next;
                }
            var sphere = new Mesh { name = "Material Preview Sphere", hideFlags = HideFlags.HideAndDontSave };
            sphere.vertices = vertices;
            sphere.normals = normals;
            sphere.uv = uv;
            sphere.triangles = triangles;
            sphere.RecalculateBounds();
            return sphere;
        }

        protected new void OnDisable()
        {
            materialPreview?.Cleanup();
            materialPreview = null;
            meshPreview?.Cleanup();
            meshPreview = null;
            ReleaseAllPreviewCaches();
            previewCacheGraph = null;
            previewCacheNodeCount = -1;
            if (previewSphere != null) DestroyImmediate(previewSphere);
            previewSphere = null;
            base.OnDisable();
        }

        [MenuItem("Window/Pi-Dev NodeGraph/Advanced Demo")]
        public static void OpenWindow() => GetWindow<AdvancedDemoWindow>(typeof(SceneView)).Show();

        public static void Open(AdvancedDemoGraph asset) =>
            GetWindow<AdvancedDemoWindow>(typeof(SceneView)).OpenGraph(asset);
    }

    public static class AdvancedDemoAssetOpen
    {
        [OnOpenAsset]
        public static bool OpenAsset(int instanceID, int line)
        {
            var asset = EditorUtility.InstanceIDToObject(instanceID) as AdvancedDemoGraph;
            if (asset == null) return false;
            AdvancedDemoWindow.Open(asset);
            return true;
        }
    }
}
