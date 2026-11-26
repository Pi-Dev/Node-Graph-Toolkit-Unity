using System;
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
        private AdvancedDemoGraph demoGraph;
        private PreviewRenderUtility meshPreview;
        private Mesh previewSphere;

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
        internal void DrawMaterialPreview(Rect rect, Material material, Quaternion rotation, float zoom)
        {
            if (material == null || Event.current.type != EventType.Repaint) return;
            if (previewSphere == null) previewSphere = CreatePreviewSphere();
            DrawMeshPreview(rect, previewSphere, material, rotation, zoom);
        }

        internal void DrawMeshPreview(Rect rect, Mesh mesh, Material material, Quaternion rotation, float zoom)
        {
            if (mesh == null || material == null || Event.current.type != EventType.Repaint) return;
            if (meshPreview == null) meshPreview = new PreviewRenderUtility();
            float radius = Mathf.Max(0.01f, mesh.bounds.extents.magnitude);
            Camera camera = meshPreview.camera;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.clear;
            camera.fieldOfView = 30f;
            camera.nearClipPlane = 0.01f;
            camera.farClipPlane = radius * 20f + 10f;
            camera.transform.position = new Vector3(0f, 0f,
                -radius / Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad) * 0.8f);
            camera.transform.LookAt(Vector3.zero);
            meshPreview.ambientColor = Color.gray;
            meshPreview.lights[0].intensity = 1.4f;
            meshPreview.lights[0].transform.rotation = Quaternion.Euler(30f, -35f, 0f);
            meshPreview.BeginPreview(new Rect(0f, 0f,
                Mathf.Max(1f, rect.width * zoom), Mathf.Max(1f, rect.height * zoom)), GUIStyle.none);
            meshPreview.DrawMesh(mesh,
                Matrix4x4.Rotate(rotation) * Matrix4x4.Translate(-mesh.bounds.center), material, 0);
            meshPreview.Render(true);
            Texture image = meshPreview.EndPreview();
            GUI.DrawTexture(rect, image, ScaleMode.ScaleToFit);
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
            meshPreview?.Cleanup();
            meshPreview = null;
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
