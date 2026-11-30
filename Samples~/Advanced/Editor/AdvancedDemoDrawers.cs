using System.Collections.Generic;
using System.Reflection;
using System;
using PiDev.NodeGraph.Editor.Views;
using PiDev.NodeGraph.Views;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace PiDev.NodeGraph.Demos
{
    public class AdvancedDrawerFactory : INodeDrawerFactory
    {
        private readonly AdvancedDemoWindow window;

        public AdvancedDrawerFactory(AdvancedDemoWindow window) { this.window = window; }

        public INodeDrawer Create(NodeGraphView owner, IGraphNodeData node, int index,
            IReadOnlyList<PortState> ports, IGraphViewVisuals visuals)
        {
            if (node.model is AdvancedDemoGraph.ColorNode)
                return new ColorConstantDrawer(window, node, index, ports);
            if (node.model is AdvancedDemoGraph.MaterialNode)
                return new MaterialConstantDrawer(window, owner, node, index, ports, visuals);
            if (node.model is AdvancedDemoGraph.MeshRendererNode)
                return new MeshRendererDrawer(window, owner, node, index, ports, visuals);
            if (node.model is AdvancedDemoGraph.TextureNode)
            {
                var drawer = new NodeDrawer(owner, node, index, ports, visuals);
                drawer.Settings.Width = 190f;
                drawer.BodyHeightAction = _ => 120f;
                bool pressed = false;
                bool moved = false;
                bool openSelector = false;
                int selectorId = 0;
                drawer.BodyAction = (graph, _, body) =>
                {
                    var model = (AdvancedDemoGraph.TextureNode)node.model;
                    Event evt = Event.current;
                    int control = GUIUtility.GetControlID(FocusType.Passive);
                    if (evt.type == EventType.ExecuteCommand && selectorId != 0 &&
                        EditorGUIUtility.GetObjectPickerControlID() == selectorId &&
                        (evt.commandName == "ObjectSelectorUpdated" ||
                         evt.commandName == "ObjectSelectorClosed"))
                    {
                        if (evt.commandName == "ObjectSelectorUpdated")
                        {
                            Texture chosen = EditorGUIUtility.GetObjectPickerObject() as Texture;
                            if (chosen != model.texture)
                                window.Edit("Set texture", () => model.texture = chosen);
                        }
                        if (evt.commandName == "ObjectSelectorClosed") selectorId = 0;
                        evt.Use();
                    }
                    else if (evt.type == EventType.MouseDown && evt.button == 0)
                    {
                        pressed = body.Contains(graph.GraphMousePosition);
                        moved = false;
                        Debug.Log($"Moved: {moved}, Pressed: {pressed}");
                    }
                    else if (evt.type == EventType.MouseDrag)
                    {
                        Debug.Log($"MouseDrag");
                        if (pressed && evt.delta.sqrMagnitude > 0f)
                        {
                            moved = true;
                            Debug.Log($"Moved: {moved}, Pressed: {pressed}");
                        }
                    }
                    else if (evt.type == EventType.MouseUp && evt.button == 0 && pressed)
                    {
                        Debug.Log($"Moved: {moved}, Pressed: {pressed}");
                        {
                            openSelector = !moved && body.Contains(graph.GraphMousePosition);
                            pressed = false;
                            if (openSelector) window.Repaint();
                        }
                    }
                    if (evt.type != EventType.Repaint) return;
                    if (model.texture != null) GUI.DrawTexture(body, model.texture, ScaleMode.ScaleToFit);
                    else GUI.Label(body, "Click to select texture", EditorStyles.centeredGreyMiniLabel);
                    if (openSelector)
                    {
                        openSelector = false;
                        selectorId = control;
                        EditorGUIUtility.ShowObjectPicker<Texture>(model.texture, false,
                            "t:Texture", selectorId);
                    }
                };
                return drawer;
            }
            return new InspectorNodeDrawer(owner, node, index, ports, visuals);
        }
    }

    /// <summary>A BaseNodeDrawer example: the entire rounded panel displays and edits one color.</summary>
    public class ColorConstantDrawer : BaseNodeDrawer, INodeFrameDrawer
    {
        private static Texture2D socketTexture;
        private static readonly MethodInfo showColorPicker = typeof(UnityEditor.Editor).Assembly
            .GetType("UnityEditor.ColorPicker")?.GetMethod("Show", BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(System.Action<Color>), typeof(Color), typeof(bool), typeof(bool), typeof(bool) }, null);
        private readonly AdvancedDemoWindow window;
        private bool panelPressed;
        private bool panelMoved;

        public ColorConstantDrawer(AdvancedDemoWindow window, IGraphNodeData node, int index,
            IReadOnlyList<PortState> ports) : base(node, index, ports)
        {
            this.window = window;
            Rect = new Rect(node.position,
                new Vector2(Rect.width > 0f ? Rect.width : 120f, Rect.height > 0f ? Rect.height : 52f));
        }

        public void DrawFrame(NodeGraphView graph, Rect graphRect)
        {
            if (Event.current.type != EventType.Repaint) return;
            Rect canvas = graph.GraphToCanvas(graphRect);
            var outline = new Vector3[21];
            float radius = Mathf.Min(10f * graph.Zoom, canvas.width * 0.5f, canvas.height * 0.5f);
            for (int corner = 0; corner < 4; corner++)
            {
                Vector2 center = corner switch
                {
                    0 => new Vector2(canvas.xMin + radius, canvas.yMin + radius),
                    1 => new Vector2(canvas.xMax - radius, canvas.yMin + radius),
                    2 => new Vector2(canvas.xMax - radius, canvas.yMax - radius),
                    _ => new Vector2(canvas.xMin + radius, canvas.yMax - radius)
                };
                for (int step = 0; step < 5; step++)
                {
                    float angle = (180f + corner * 90f + step * 22.5f) * Mathf.Deg2Rad;
                    outline[corner * 5 + step] = new Vector3(center.x + Mathf.Cos(angle) * radius,
                        center.y + Mathf.Sin(angle) * radius);
                }
            }
            outline[20] = outline[0];
            Color previous = Handles.color;
            using (graph.BeginCanvasDrawing())
            {
                Handles.color = ((AdvancedDemoGraph.ColorNode)node.model).value;
                Handles.DrawAAConvexPolygon(outline);
                Handles.color = graph.IsSelected(nodeIndex) ? graph.SelectionColor :
                    EditorStyles.label.normal.textColor;
                Handles.DrawAAPolyLine(1.5f, outline);
            }
            Handles.color = previous;
        }

        public void DrawOverlay(NodeGraphView graph, Rect graphRect) { }

        public override void Draw(NodeGraphView graph, IGraphViewVisuals visuals)
        {
            var model = (AdvancedDemoGraph.ColorNode)node.model;
            Rect socket = new Rect(Rect.xMax - 6f, Rect.center.y - 6f, 12f, 12f);
            graph.RegisterPort(nodeIndex, "Color", PortDirection.Output, socket, false, "Color");
            Event evt = Event.current;
            if (evt.type == EventType.MouseDown && evt.button == 0)
            {
                panelPressed = Rect.Contains(graph.GraphMousePosition) &&
                    !socket.Contains(graph.GraphMousePosition);
                panelMoved = false;
            }
            else if (evt.type == EventType.MouseDrag && panelPressed && evt.delta.sqrMagnitude > 0f)
                panelMoved = true;
            else if (evt.type == EventType.MouseUp && evt.button == 0 && panelPressed)
            {
                bool clicked = !panelMoved && Rect.Contains(graph.GraphMousePosition) &&
                    !socket.Contains(graph.GraphMousePosition);
                panelPressed = false;
                if (clicked)
                {
                    if (showColorPicker == null)
                        Debug.LogError("Unity's ColorPicker.Show API is unavailable.");
                    else
                        showColorPicker.Invoke(null, new object[]
                        {
                            new System.Action<Color>(color =>
                            {
                                if (window != null && color != model.value)
                                    window.Edit("Set color", () => model.value = color);
                            }), model.value, true, false, false
                        });
                }
            }
            if (evt.type == EventType.Repaint) GUI.DrawTexture(socket, SocketTexture);
        }

        // The dark ring and fill share one mipmapped texture and one IMGUI draw call.
        private static Texture2D SocketTexture
        {
            get
            {
                if (socketTexture != null) return socketTexture;
                socketTexture = new Texture2D(32, 32, TextureFormat.RGBA32, true)
                { filterMode = FilterMode.Trilinear, hideFlags = HideFlags.HideAndDontSave };
                var pixels = new Color[32 * 32];
                for (int y = 0; y < 32; y++)
                    for (int x = 0; x < 32; x++)
                    {
                        float distance = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f),
                            new Vector2(16f, 16f));
                        pixels[y * 32 + x] = distance > 15f ? Color.clear :
                            distance > 12.5f ? Color.black : new Color(0.96f, 0.67f, 0.3f);
                    }
                socketTexture.SetPixels(pixels);
                socketTexture.Apply(true, true);
                return socketTexture;
            }
        }
    }

    public class MaterialConstantDrawer : NodeDrawer
    {
        private readonly AdvancedDemoWindow window;
        private readonly AdvancedDemoGraph.MaterialNode model;
        private Vector2 angles = new Vector2(15f, -25f);

        public MaterialConstantDrawer(AdvancedDemoWindow window, NodeGraphView owner, IGraphNodeData node,
            int index, IReadOnlyList<PortState> ports, IGraphViewVisuals visuals)
            : base(owner, node, index, ports, visuals)
        {
            this.window = window;
            model = (AdvancedDemoGraph.MaterialNode)node.model;
            Settings.Width = 210f;
            BodyHeightAction = _ => 110f;
        }

        protected override void DrawBody(NodeGraphView graph, IGraphViewVisuals visuals, Rect body)
        {
            Rect picker = new Rect(body.x, body.y, body.width, 19f);
            Material chosen = (Material)EditorGUI.ObjectField(picker, model.material, typeof(Material), false);
            if (chosen != model.material) window.Edit("Set material", () => model.material = chosen);
            Rect preview = new Rect(body.x, body.y + 23f, body.width, body.height - 23f);
            int control = GUIUtility.GetControlID(FocusType.Passive);
            Event evt = Event.current;
            if (evt.type == EventType.MouseDown && evt.button == 0 &&
                preview.Contains(graph.GraphMousePosition))
            {
                GUIUtility.hotControl = control;
                evt.Use();
            }
            else if (evt.type == EventType.MouseDrag && GUIUtility.hotControl == control)
            {
                angles += evt.delta / Mathf.Max(0.25f, graph.Zoom) * 0.7f; window.Repaint();
                evt.Use();
            }
            else if (evt.type == EventType.MouseUp && GUIUtility.hotControl == control)
            {
                GUIUtility.hotControl = 0;
                evt.Use();
            }

            if (evt.type == EventType.Repaint && graph.Graph is AdvancedDemoGraph asset &&
                asset.TryGetOutputValue(nodeIndex, "Material", out object value))
                window.DrawMaterialPreview(preview, value as Material,
                    Quaternion.Euler(angles.y, angles.x, 0f), graph.Zoom);
        }

        public override bool CanAcceptConnectionDrop(PortDirection direction, string typeName) =>
            direction == PortDirection.Input ? typeName == "Material" :
            HasMatchingProperty(typeName);

        public override void AcceptConnectionDrop(PortDirection direction, string typeName,
            Action<string> complete)
        {
            if (direction == PortDirection.Input) { complete("Material"); return; }
            if (model.material == null || model.material.shader == null) return;
            Shader shader = model.material.shader;
            var menu = new GenericMenu();
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                if (!IsConnectableProperty(shader, i, typeName)) continue;
                string propertyName = shader.GetPropertyName(i);
                string propertyLabel = shader.GetPropertyDescription(i);
                string menuLabel = propertyLabel + " (" + propertyName + ")";
                menu.AddItem(new GUIContent(menuLabel.Replace('/', '∕')), false, () =>
                {
                    string port = null;
                    if (model.material != null && model.material.shader == shader)
                        window.Edit("Add material input", () =>
                            port = model.AddInput(propertyName, propertyLabel, typeName));
                    complete(port);
                });
            }
            // ShowAsContext anchors the deferred choice at this mouse-up, not at a node edge.
            menu.ShowAsContext();
        }

        private bool HasMatchingProperty(string typeName)
        {
            if (model.material == null || model.material.shader == null) return false;
            Shader shader = model.material.shader;
            for (int i = 0; i < shader.GetPropertyCount(); i++)
                if (IsConnectableProperty(shader, i, typeName)) return true;
            return false;
        }

        private static bool IsConnectableProperty(Shader shader, int index, string typeName) =>
            (shader.GetPropertyFlags(index) & ShaderPropertyFlags.HideInInspector) == 0 &&
            Matches(typeName, shader.GetPropertyType(index));

        private static bool Matches(string typeName, ShaderPropertyType propertyType) =>
            typeName == "float" && (propertyType == ShaderPropertyType.Float ||
                propertyType == ShaderPropertyType.Range) ||
            (typeName == "Vector2" || typeName == "Vector3" || typeName == "Vector4") &&
                propertyType == ShaderPropertyType.Vector ||
            typeName == "Color" && propertyType == ShaderPropertyType.Color ||
            typeName == "Texture" && propertyType == ShaderPropertyType.Texture;
    }

    public class MeshRendererDrawer : NodeDrawer
    {
        private readonly AdvancedDemoWindow window;
        private readonly AdvancedDemoGraph.MeshRendererNode model;
        private Vector2 angles = new Vector2(15f, -25f);

        public MeshRendererDrawer(AdvancedDemoWindow window, NodeGraphView owner, IGraphNodeData node,
            int index, IReadOnlyList<PortState> ports, IGraphViewVisuals visuals)
            : base(owner, node, index, ports, visuals)
        {
            this.window = window;
            model = (AdvancedDemoGraph.MeshRendererNode)node.model;
            Settings.Width = 230f;
            BodyHeightAction = _ => 220f;
        }

        protected override void DrawBody(NodeGraphView graph, IGraphViewVisuals visuals, Rect body)
        {
            Rect picker = new Rect(body.x, body.y, body.width, 19f);
            var properties = (IInspectorNodePropertySource)visuals;
            SerializedProperty mesh = properties.GetNodeBodyRoot(nodeIndex).FindPropertyRelative("mesh");
            EditorGUI.BeginChangeCheck();
            EditorGUI.PropertyField(picker, mesh, GUIContent.none);
            if (EditorGUI.EndChangeCheck()) properties.CommitNodeBody(nodeIndex);

            Rect preview = new Rect(body.x, body.y + 24f, body.width, body.height - 24f);
            int control = GUIUtility.GetControlID(FocusType.Passive);
            Event evt = Event.current;
            if (evt.type == EventType.MouseDown && evt.button == 0 &&
                preview.Contains(graph.GraphMousePosition))
            {
                GUIUtility.hotControl = control;
                evt.Use();
            }
            else if (evt.type == EventType.MouseDrag && GUIUtility.hotControl == control)
            {
                angles += evt.delta / Mathf.Max(0.25f, graph.Zoom) * 0.7f;
                window.Repaint();
                evt.Use();
            }
            else if (evt.type == EventType.MouseUp && GUIUtility.hotControl == control)
            {
                GUIUtility.hotControl = 0;
                evt.Use();
            }

            Material material = null;
            if (graph.Graph is AdvancedDemoGraph asset)
                foreach (GraphConnection link in asset.Connections)
                    if (link != null && link.targetNode == nodeIndex && link.inputName == "Material" &&
                        asset.TryGetOutputValue(link.sourceNode, link.outputName, out object value))
                    { material = value as Material; break; }
            window.DrawMeshPreview(preview, model.mesh, material,
                Quaternion.Euler(angles.y, angles.x, 0f), graph.Zoom);
            if (material == null) GUI.Label(preview, "Connect a Material", EditorStyles.centeredGreyMiniLabel);
        }
    }
}
