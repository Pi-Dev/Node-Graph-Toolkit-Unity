using PiDev.NodeGraph.Views;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace PiDev.NodeGraph.Editor.Views
{
    /// <summary>Owns the node's serialized-property loop; the selection Inspector remains separate.</summary>
    public class InspectorNodeDrawer : NodeDrawer
    {
        public class PropertyRule
        {
            // Null Draw hides the property. Unmapped properties use Unity's custom property drawers.
            public Action<Rect, SerializedProperty> Draw;
            public Func<SerializedProperty, float> Height;
        }

        public Dictionary<string, PropertyRule> PropertyDrawers { get; } = new Dictionary<string, PropertyRule>();
        public Action<Rect> BeforePropertiesAction { get; set; }
        public Action<Rect> AfterPropertiesAction { get; set; }
        public Action NodeBodyChanged { get; set; }
        public float BeforePropertiesHeight { get; set; }
        public float AfterPropertiesHeight { get; set; }
        private readonly NodeGraphView graphView;
        private readonly IInspectorNodePropertySource source;
        private readonly List<PropertyLayout> propertyLayout = new List<PropertyLayout>();
        private readonly Dictionary<(string name, PortDirection direction), float> portRows =
            new Dictionary<(string name, PortDirection direction), float>();
        private bool layoutValid;
        private float cachedBeforeHeight, cachedAfterHeight, cachedBodyHeight, cachedAfterOffset;
        private RenderTexture bodyTexture;
        private float bodyTextureScale;
        private float capturedZoom = float.NaN;
        private Vector2 capturedBodySize;
        private CacheLease cacheLease;

        // Drawers are recreated on graph refresh. Weak ownership lets this file release
        // their native RenderTextures after the old drawers are collected.
        private class CacheLease
        {
            public WeakReference<InspectorNodeDrawer> owner;
            public RenderTexture texture;
        }

        private static readonly List<CacheLease> cacheLeases = new List<CacheLease>();
        private static double nextCacheCleanup;

        static InspectorNodeDrawer()
        {
            EditorApplication.update += CleanupOrphanedTextures;
            AssemblyReloadEvents.beforeAssemblyReload += ReleaseAllTextures;
        }

        private class PropertyLayout
        {
            public string path;
            public string name;
            public string controlName;
            public float offset;
            public float height;
            public float labelWidth;
            public bool hideLabel;
            public NodeCustomProperty customProperty;
        }

        public InspectorNodeDrawer(NodeGraphView graphView, IGraphNodeData node, int index,
            IReadOnlyList<PortState> ports, IGraphViewVisuals visuals, NodeDrawerSettings settings = null)
            : base(graphView, node, index, ports, visuals, settings)
        {
            this.graphView = graphView;
            source = visuals as IInspectorNodePropertySource;
            BodyHeightAction = MeasureBody;
            FieldSizingFilter = field => IsPropertyVisible(field.Name);
            if (source != null) PortRowAction = ResolvePortRow;
        }

        public void HideProperty(string name)
        {
            PropertyDrawers[name] = new PropertyRule();
            InvalidatePropertyLayout();
        }

        public void SetPropertyDrawer(string name, Action<Rect, SerializedProperty> draw,
            Func<SerializedProperty, float> height = null)
        {
            PropertyDrawers[name] = new PropertyRule { Draw = draw, Height = height };
            InvalidatePropertyLayout();
        }

        public void InvalidatePropertyLayout()
        {
            layoutValid = false;
        }

        public void InvalidateBodyCapture() => capturedZoom = float.NaN;

        public bool IsPropertyVisible(string name) =>
            !PropertyDrawers.TryGetValue(name, out PropertyRule rule) || rule.Draw != null;

        private float PropertyHeight(SerializedProperty property)
        {
            if (PropertyDrawers.TryGetValue(property.name, out PropertyRule rule))
                return rule.Draw == null ? 0f : rule.Height?.Invoke(property) ??
                    EditorGUI.GetPropertyHeight(property, true);
            return EditorGUI.GetPropertyHeight(property, true);
        }

        private float? ResolvePortRow(PortState port)
        {
            // Once an inactive node has a snapshot, its port geometry stays cached too.
            if (!layoutValid && (graphView.IsSelected(nodeIndex) || !HasBodyTexture()))
                EnsurePropertyLayout();
            return portRows.TryGetValue((port.port.name, port.port.direction), out float row)
                ? row : (float?)null;
        }

        private float MeasureBody(IGraphViewVisuals visuals)
        {
            if (source == null) return visuals?.GetNodeBodyHeight(node, nodeIndex) ?? 0f;
            // The first layout is required to size a new texture. Later inactive draws
            // never walk SerializedProperty until the node is selected again.
            if (!layoutValid && (graphView.IsSelected(nodeIndex) || !HasBodyTexture()))
                EnsurePropertyLayout();
            return cachedBodyHeight;
        }

        // A single serialized-property walk supplies body height, drawing rows and port offsets.
        private void EnsurePropertyLayout()
        {
            if (source == null) return;
            if (layoutValid && cachedBeforeHeight == BeforePropertiesHeight &&
                cachedAfterHeight == AfterPropertiesHeight) return;

            propertyLayout.Clear();
            portRows.Clear();
            SerializedProperty root = source.GetNodeBodyRoot(nodeIndex);
            if (root == null) return;
            SerializedProperty field = root.Copy();
            SerializedProperty end = root.GetEndProperty();
            bool enter = true;
            float offset = BeforePropertiesHeight;
            int rendered = 0;
            while (field.Next(enter))
            {
                if (SerializedProperty.EqualContents(field, end) || field.depth <= root.depth) break;
                enter = false;
                FieldInfo member = node.model.GetType().GetField(field.name);
                if (member != null && member.IsDefined(typeof(HideInInspector), true)) continue;
                if (AttributePortSource.IsResult(member)) continue;
                float height = PropertyHeight(field);
                if (height <= 0f) continue;
                if (rendered++ > 0) offset += 4f;
                propertyLayout.Add(new PropertyLayout
                {
                    path = field.propertyPath,
                    name = field.name,
                    controlName = "NodeBody-" + nodeIndex + "-" + field.propertyPath,
                    offset = offset,
                    height = height,
                    hideLabel = member != null && member.IsDefined(typeof(NodeHideLabelAttribute), true),
                    labelWidth = EditorStyles.label.CalcSize(new GUIContent(
                        ObjectNames.NicifyVariableName(field.name))).x + 8f
                });
                PortAttribute attribute = member?.GetCustomAttribute<PortAttribute>();
                if (attribute != null)
                    portRows[(attribute.Name ?? member.Name, attribute.Direction)] = offset;
                offset += height;
            }
            foreach (NodeCustomProperty customProperty in CustomProperties)
            {
                if (customProperty == null || customProperty.valueType == null) continue;
                if (rendered++ > 0) offset += 4f;
                propertyLayout.Add(new PropertyLayout
                {
                    name = customProperty.name,
                    controlName = "NodeBody-" + nodeIndex + "-" + customProperty.name,
                    offset = offset,
                    height = Settings.FieldHeight,
                    labelWidth = EditorStyles.label.CalcSize(new GUIContent(customProperty.label)).x + 8f,
                    customProperty = customProperty
                });
                if (!string.IsNullOrEmpty(customProperty.portName) && customProperty.portDirection.HasValue)
                    portRows[(customProperty.portName, customProperty.portDirection.Value)] = offset;
                offset += Settings.FieldHeight;
            }
            cachedAfterOffset = offset + (AfterPropertiesHeight > 0f && rendered > 0 ? 4f : 0f);
            cachedBodyHeight = cachedAfterOffset + Mathf.Max(0f, AfterPropertiesHeight);
            cachedBeforeHeight = BeforePropertiesHeight;
            cachedAfterHeight = AfterPropertiesHeight;
            layoutValid = true;
        }

        private bool HasBodyTexture() => bodyTexture != null && bodyTexture.IsCreated();

        // A graph refresh rebuilds drawers after an Inspector edit. Keep the image
        // and measured rows for the same model so focused Inspector controls do
        // not leave unrelated nodes without a body until editing ends.
        internal void TakeBodyCacheFrom(InspectorNodeDrawer previous)
        {
            if (previous == null || !previous.HasBodyTexture()) return;
            bodyTexture = previous.bodyTexture;
            bodyTextureScale = previous.bodyTextureScale;
            capturedZoom = previous.capturedZoom;
            capturedBodySize = previous.capturedBodySize;
            cacheLease = previous.cacheLease;
            cacheLease.owner = new WeakReference<InspectorNodeDrawer>(this);
            propertyLayout.AddRange(previous.propertyLayout);
            foreach (var row in previous.portRows) portRows.Add(row.Key, row.Value);
            cachedBeforeHeight = previous.cachedBeforeHeight;
            cachedAfterHeight = previous.cachedAfterHeight;
            cachedBodyHeight = previous.cachedBodyHeight;
            cachedAfterOffset = previous.cachedAfterOffset;
            layoutValid = previous.layoutValid;
            previous.bodyTexture = null;
            previous.cacheLease = null;
        }

        // Pan does not change the body image. Zoom and body size do, so an
        // inactive node only recaptures when one of those values changes.
        private bool HasCurrentBodyTexture(Rect body) => layoutValid && HasBodyTexture() &&
            capturedZoom == graphView.Zoom && capturedBodySize.x == body.width &&
            capturedBodySize.y == body.height;

        private void EnsureBodyTexture(Rect body)
        {
            // Match the RT pixel density to the current graph zoom.
            // Cap the scale before allocating so oversized nodes remain valid RTs.
            float requestedScale = Mathf.Max(0.01f, graphView.Zoom);
            float maxScale = Mathf.Min(SystemInfo.maxTextureSize / Mathf.Max(1f, body.width),
                SystemInfo.maxTextureSize / Mathf.Max(1f, body.height));
            bodyTextureScale = Mathf.Min(requestedScale, maxScale);
            int width = Mathf.Clamp(Mathf.CeilToInt(body.width * bodyTextureScale),
                1, SystemInfo.maxTextureSize);
            int height = Mathf.Clamp(Mathf.CeilToInt(body.height * bodyTextureScale),
                1, SystemInfo.maxTextureSize);
            if (HasBodyTexture() && bodyTexture.width == width && bodyTexture.height == height) return;

            ReleaseBodyTexture();
            bodyTexture = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32);
            bodyTexture.filterMode = FilterMode.Bilinear;
            bodyTexture.Create();
            cacheLease = new CacheLease
            {
                owner = new WeakReference<InspectorNodeDrawer>(this),
                texture = bodyTexture
            };
            cacheLeases.Add(cacheLease);
        }

        private void ReleaseBodyTexture()
        {
            if (cacheLease != null) cacheLeases.Remove(cacheLease);
            cacheLease = null;
            if (bodyTexture == null) return;
            bodyTexture.Release();
            UnityEngine.Object.DestroyImmediate(bodyTexture);
            bodyTexture = null;
            capturedZoom = float.NaN;
        }

        private static void CleanupOrphanedTextures()
        {
            if (EditorApplication.timeSinceStartup < nextCacheCleanup) return;
            nextCacheCleanup = EditorApplication.timeSinceStartup + 1.0;
            for (int i = cacheLeases.Count - 1; i >= 0; i--)
            {
                CacheLease lease = cacheLeases[i];
                if (lease.owner.TryGetTarget(out InspectorNodeDrawer owner) &&
                    ReferenceEquals(owner.bodyTexture, lease.texture)) continue;
                lease.texture.Release();
                UnityEngine.Object.DestroyImmediate(lease.texture);
                cacheLeases.RemoveAt(i);
            }
        }

        private static void ReleaseAllTextures()
        {
            foreach (CacheLease lease in cacheLeases)
            {
                lease.texture.Release();
                UnityEngine.Object.DestroyImmediate(lease.texture);
            }
            cacheLeases.Clear();
        }

        // The graph draws each node inside a scrolled node clip and a canvas clip.
        // Their scissor may also affect GL.Clear on a RenderTexture. Suspend exactly
        // those two clips, draw in an RT-sized clip at (0, 0), then restore them
        // before the graph resumes its ordinary drawing path.
        private void CaptureBody(Rect body, bool releaseFocus)
        {
            bool debugDrawing = graphView.DebugRectsEnabled;
            if (debugDrawing)
            {
                string name = string.IsNullOrEmpty(node.title) ? node.typeName : node.title;
                Debug.Log($"Redrawing node {nodeIndex}: {name}");
            }

            RenderTexture previousTarget = RenderTexture.active;
            Matrix4x4 previousMatrix = GUI.matrix;
            bool previousEnabled = GUI.enabled;
            Color previousColor = GUI.color;
            float zoom = graphView.Zoom;
            Vector2 canvasSize = graphView.CanvasSize;
            Vector2 clipOrigin = graphView.GuiClipOrigin;
            Vector2 scroll = graphView.Pan / zoom;
            Rect nodeClip = new Rect(Vector2.zero, canvasSize / zoom);
            Rect parentClip = new Rect(clipOrigin, zoom < 1f ? canvasSize / zoom : canvasSize);
            Matrix4x4 nodeTransform = Matrix4x4.Translate(-clipOrigin * (zoom - 1f)) *
                Matrix4x4.Scale(new Vector3(zoom, zoom, 1f));
            Matrix4x4 clipMatrix = previousMatrix * nodeTransform.inverse;
            int suspendedClips = 0;
            try
            {
                GUI.matrix = clipMatrix;
                GUI.EndClip(); // Node clip, including its pan/zoom scroll offset.
                suspendedClips++;
                GUI.EndClip(); // Canvas clip (expanded canvas when zoomed out).
                suspendedClips++;

                RenderTexture.active = bodyTexture;
                GL.PushMatrix();
                try
                {
                    GL.LoadPixelMatrix(0f, bodyTexture.width, bodyTexture.height, 0f);
                    GUI.matrix = Matrix4x4.identity;
                    // GUI.matrix scales this clip as well as the controls. Express
                    // its bounds in logical units so the scaled clip spans the RT
                    // at both zoomed-in and zoomed-out resolutions.
                    GUI.BeginClip(new Rect(0f, 0f, bodyTexture.width / bodyTextureScale,
                        bodyTexture.height / bodyTextureScale));
                    try
                    {
                        GUI.enabled = true;
                        GUI.color = Color.white;
                        GL.Clear(true, true, debugDrawing
                            ? new Color(1f, 0f, 1f, 0.25f) : Color.clear);
                        // Controls keep their logical body rect; GUI.matrix maps it
                        // into the higher resolution RT before the graph blits it.
                        GUI.matrix = Matrix4x4.Scale(new Vector3(bodyTextureScale,
                            bodyTextureScale, 1f));
                        Rect localBody = new Rect(0f, 0f, body.width, body.height);
                        if (releaseFocus) DrawBodyControlsWithoutFocus(localBody);
                        else DrawBodyControls(localBody);
                    }
                    // Keep the RT bound through EndClip: IMGUI may submit its
                    // controls when closing the clip rather than at PropertyField.
                    finally { GUI.EndClip(); }
                }
                finally { GL.PopMatrix(); }
            }
            finally
            {
                GUI.enabled = previousEnabled;
                GUI.color = previousColor;
                RenderTexture.active = previousTarget;
                GUI.matrix = clipMatrix;
                if (suspendedClips >= 2) GUI.BeginClip(parentClip);
                if (suspendedClips >= 1)
                    GUI.BeginClip(nodeClip, scroll, Vector2.zero, false);
                GUI.matrix = previousMatrix;
            }
        }

        volatile bool debugCachedTexture = false;
        private void DrawCachedBody(Rect body)
        {
            if (Event.current.type != EventType.Repaint) return;
            bool previousEnabled = GUI.enabled;
            Color previousColor = GUI.color;
            try
            {
                GUI.enabled = true;
                GUI.color = graphView.DebugRectsEnabled ? Color.green : Color.white;
                GUI.DrawTexture(body, bodyTexture);
                
                if (debugCachedTexture)
                {
                    RenderTexture previousTarget = RenderTexture.active;
                    var pixels = new Texture2D(
                        bodyTexture.width, bodyTexture.height, TextureFormat.RGBA32, false);

                    try
                    {
                        RenderTexture.active = bodyTexture;
                        pixels.ReadPixels(new Rect(0, 0, bodyTexture.width, bodyTexture.height), 0, 0, false);
                        pixels.Apply(false, false);
                        var data = pixels.EncodeToPNG();
                        System.IO.File.WriteAllBytes("C:\\DEVELOPMENT\\QSGAME\\cachedTexture.png", data);
                    }
                    finally
                    {
                        RenderTexture.active = previousTarget;
                        UnityEngine.Object.DestroyImmediate(pixels);
                    }
                }
            }
            finally
            {
                GUI.enabled = previousEnabled;
                GUI.color = previousColor;
            }
        }

        // The active node draws directly, including Repaint, so editing never
        // waits for a RenderTexture blit. Its final inactive Layout/Repaint fills
        // the cache once; other inactive nodes reuse their existing snapshots.
        protected override void DrawBody(NodeGraphView graph, IGraphViewVisuals visuals, Rect body)
        {
            if (source == null) { base.DrawBody(graph, visuals, body); return; }
            bool selected = graph.IsSelected(nodeIndex) || graph.IsTextEditingNode(nodeIndex);
            bool releaseFocus = graph.NeedsFocusReleasePass(nodeIndex);
            // Text editing must not invoke another node's IMGUI property controls.
            // Even an outdated snapshot is safer than reallocating/capturing here:
            // the focused field keeps the same control-ID sequence across events.
            if (graph.UseCachedBodyDuringTextEdit(nodeIndex))
            {
                if (HasBodyTexture()) DrawCachedBody(body);
                return;
            }
            if (releaseFocus)
            {
                EnsurePropertyLayout();
                if (Event.current.type == EventType.Repaint &&
                    graph.FocusReleaseLayoutComplete(nodeIndex))
                {
                    EnsureBodyTexture(body);
                    CaptureBody(body, true);
                    capturedZoom = graphView.Zoom;
                    capturedBodySize = body.size;
                    DrawCachedBody(body);
                    graph.FinishFocusReleasePass(nodeIndex, EventType.Repaint);
                }
                else
                {
                    DrawBodyControlsWithoutFocus(body);
                    graph.FinishFocusReleasePass(nodeIndex, Event.current.type);
                }
                return;
            }
            if (selected)
            {
                EnsurePropertyLayout();
                DrawBodyControls(body);
                return;
            }
            if (HasCurrentBodyTexture(body))
            {
                DrawCachedBody(body);
                return;
            }

            EnsurePropertyLayout();
            if (Event.current.type == EventType.Repaint)
            {
                EnsureBodyTexture(body);
                CaptureBody(body, false);
                capturedZoom = graphView.Zoom;
                capturedBodySize = body.size;
                DrawCachedBody(body);
            }
            else if (Event.current.type == EventType.Layout)
                DrawBodyControls(body); // Match the first capture's IMGUI control IDs.
        }

        // The old node gets one final Layout/Repaint without borrowing the new
        // text field's keyboard or hot control. Its RT then contains no stale caret.
        private void DrawBodyControlsWithoutFocus(Rect body)
        {
            int keyboard = GUIUtility.keyboardControl;
            int hot = GUIUtility.hotControl;
            bool editing = EditorGUIUtility.editingTextField;
            GUIUtility.keyboardControl = 0;
            GUIUtility.hotControl = 0;
            EditorGUIUtility.editingTextField = false;
            try { DrawBodyControls(body); }
            finally
            {
                GUIUtility.keyboardControl = keyboard;
                GUIUtility.hotControl = hot;
                EditorGUIUtility.editingTextField = editing;
            }
        }

        // All serialized fields are still drawn through the host's property drawers.
        // Active nodes call this for input; capture calls it on Repaint.
        private void DrawBodyControls(Rect body)
        {
            EventType eventType = Event.current.type;
            if (BeforePropertiesHeight > 0f)
                BeforePropertiesAction?.Invoke(new Rect(body.x, body.y, body.width, BeforePropertiesHeight));
            SerializedProperty root = source.GetNodeBodyRoot(nodeIndex);
            if (root == null) return;
            EditorGUI.BeginChangeCheck();
            foreach (PropertyLayout rowLayout in propertyLayout)
            {
                if (rowLayout.customProperty != null)
                {
                    Rect customRect = new Rect(body.x, body.y + rowLayout.offset, body.width, rowLayout.height);
                    float previousLabelWidth = EditorGUIUtility.labelWidth;
                    EditorGUIUtility.labelWidth = rowLayout.labelWidth;
                    try
                    {
                        GUI.SetNextControlName(rowLayout.controlName);
                        DrawCustomProperty(customRect, rowLayout.customProperty);
                    }
                    finally { EditorGUIUtility.labelWidth = previousLabelWidth; }
                    continue;
                }
                SerializedProperty field = root.serializedObject.FindProperty(rowLayout.path);
                if (field == null)
                {
                    InvalidatePropertyLayout();
                    break;
                }
                Rect row = new Rect(body.x, body.y + rowLayout.offset, body.width, rowLayout.height);
                float previous = EditorGUIUtility.labelWidth;
                EditorGUIUtility.labelWidth = rowLayout.labelWidth;
                try
                {
                    GUI.SetNextControlName(rowLayout.controlName);
                    if (PropertyDrawers.TryGetValue(rowLayout.name, out PropertyRule rule)) rule.Draw(row, field);
                    else if (field.propertyType == SerializedPropertyType.Enum) DrawEnumPopup(row, field);
                    else if (rowLayout.hideLabel) EditorGUI.PropertyField(row, field, GUIContent.none, true);
                    else source.DrawNodeProperty(row, field, node, nodeIndex);
                }
                finally { EditorGUIUtility.labelWidth = previous; }
            }
            if (EditorGUI.EndChangeCheck())
            {
                InvalidatePropertyLayout();
                InvalidateBodyCapture();
                source.CommitNodeBody(nodeIndex);
                NodeBodyChanged?.Invoke();
            }
            if (AfterPropertiesHeight > 0f)
                AfterPropertiesAction?.Invoke(new Rect(body.x, body.y + cachedAfterOffset,
                    body.width, AfterPropertiesHeight));
            if (eventType == EventType.MouseUp || eventType == EventType.KeyUp)
                InvalidatePropertyLayout();
        }

        private void DrawCustomProperty(Rect rect, NodeCustomProperty property)
        {
            Type type = property.valueType;
            GUIContent label = new GUIContent(property.label);
            if (TryGetConnectedInput(property, out string connectedName))
            {
                using (new EditorGUI.DisabledScope(true)) EditorGUI.TextField(rect, label, connectedName);
                return;
            }

            EditorGUI.BeginChangeCheck();
            object edited = property.value;
            if (type == typeof(float)) edited = EditorGUI.FloatField(rect, label, property.value == null ? 0f : (float)property.value);
            else if (type == typeof(int)) edited = EditorGUI.IntField(rect, label, property.value == null ? 0 : (int)property.value);
            else if (type == typeof(bool)) edited = EditorGUI.Toggle(rect, label, property.value != null && (bool)property.value);
            else if (type == typeof(string)) edited = EditorGUI.TextField(rect, label, (string)property.value ?? string.Empty);
            else if (type == typeof(Color)) edited = EditorGUI.ColorField(rect, label, property.value == null ? Color.white : (Color)property.value);
            else if (type == typeof(Vector2)) edited = EditorGUI.Vector2Field(rect, label, property.value == null ? Vector2.zero : (Vector2)property.value);
            else if (type == typeof(Vector3)) edited = EditorGUI.Vector3Field(rect, label, property.value == null ? Vector3.zero : (Vector3)property.value);
            else if (type == typeof(Vector4)) edited = EditorGUI.Vector4Field(rect, label, property.value == null ? Vector4.zero : (Vector4)property.value);
            else if (type.IsEnum) edited = EditorGUI.EnumPopup(rect, label,
                property.value == null ? (Enum)Activator.CreateInstance(type) : (Enum)property.value);
            else if (typeof(UnityEngine.Object).IsAssignableFrom(type))
                edited = EditorGUI.ObjectField(rect, label, property.value as UnityEngine.Object, type, true);
            else EditorGUI.LabelField(rect, label, new GUIContent("Unsupported type: " + type.Name));

            if (!EditorGUI.EndChangeCheck() || property.setValue == null) return;
            UnityEngine.Object undoTarget = graphView.Graph as UnityEngine.Object;
            if (undoTarget != null) Undo.RecordObject(undoTarget, "Edit node property");
            property.setValue(edited);
            property.value = edited;
        }

        private bool TryGetConnectedInput(NodeCustomProperty property, out string connectedName)
        {
            connectedName = null;
            if (property.portDirection != PortDirection.Input || string.IsNullOrEmpty(property.portName))
                return false;
            INodeGraph graph = graphView.Graph;
            if (graph == null || graph is UnityEngine.Object unityGraph && unityGraph == null) return false;
            foreach (GraphConnection connection in graph.Connections)
            {
                if (connection == null) continue;
                if (connection.targetNode != nodeIndex || !string.Equals(connection.inputName,
                    property.portName, StringComparison.OrdinalIgnoreCase) || connection.sourceNode < 0 ||
                    connection.sourceNode >= graph.NodeCount) continue;
                IGraphNodeData sourceNode = graph.GetNode(connection.sourceNode);
                if (sourceNode == null) continue;
                string sourceTitle = string.IsNullOrEmpty(sourceNode.title) ? sourceNode.typeName : sourceNode.title;
                string outputLabel = connection.outputName;
                if (graphView.GetNodeDrawer(connection.sourceNode) is NodeDrawer sourceDrawer)
                    foreach (PortState port in sourceDrawer.Ports)
                        if (port != null && port.port != null && port.port.direction == PortDirection.Output &&
                            string.Equals(port.port.name, connection.outputName, StringComparison.OrdinalIgnoreCase))
                        {
                            outputLabel = port.port.label ?? port.port.name;
                            break;
                        }
                connectedName = string.IsNullOrEmpty(sourceTitle) ? outputLabel : sourceTitle + "." + outputLabel;
                return true;
            }
            return false;
        }

        private void DrawEnumPopup(Rect rect, SerializedProperty property)
        {
            int selected = property.enumValueIndex;
            string[] names = property.enumNames;
            string[] displayNames = property.enumDisplayNames;
            if (names == null || names.Length == 0)
            {
                EditorGUI.PropertyField(rect, property, true);
                return;
            }

            string label = selected >= 0 && selected < displayNames.Length
                ? displayNames[selected] : names[0];
            Rect valueRect = EditorGUI.PrefixLabel(rect, new GUIContent(GetPropertyLabel(property)));
            if (!EditorGUI.DropdownButton(valueRect, new GUIContent(label), FocusType.Keyboard, EditorStyles.popup)) return;
            Vector2 mouseScreenPosition = graphView.MouseScreenPosition;

            SerializedObject serializedObject = property.serializedObject;
            string propertyPath = property.propertyPath;
            var menu = new GenericMenu();
            for (int i = 0; i < names.Length; i++)
            {
                int value = i;
                string item = i < displayNames.Length ? displayNames[i] : names[i];
                menu.AddItem(new GUIContent(item), selected == i, () =>
                {
                    serializedObject.Update();
                    SerializedProperty target = serializedObject.FindProperty(propertyPath);
                    if (target == null) return;
                    target.enumValueIndex = value;
                    serializedObject.ApplyModifiedProperties();
                    source.CommitNodeBody(nodeIndex);
                    NodeBodyChanged?.Invoke();
                    graphView.RefreshNodeAndDownstream(nodeIndex);
                    EditorWindow focused = EditorWindow.focusedWindow;
                    if (focused != null) focused.Repaint();
                });
            }
            graphView.QueuePopupAtScreenPosition?.Invoke(menu, mouseScreenPosition);
        }

        private string GetPropertyLabel(SerializedProperty property)
        {
            FieldInfo member = node.model.GetType().GetField(property.name);
            PortAttribute port = member?.GetCustomAttribute<PortAttribute>();
            return port?.Label ?? port?.Name ?? ObjectNames.NicifyVariableName(property.name);
        }
    }

    public class InspectorNodeDrawerFactory : INodeDrawerFactory
    {
        public NodeDrawerSettings Settings { get; set; } = new NodeDrawerSettings();
        public Action<InspectorNodeDrawer> ConfigureDrawer { get; set; }

        public virtual INodeDrawer Create(NodeGraphView owner, IGraphNodeData node, int index,
            IReadOnlyList<PortState> ports, IGraphViewVisuals visuals)
        {
            var drawer = new InspectorNodeDrawer(owner, node, index, ports, visuals, Settings);
            ConfigureDrawer?.Invoke(drawer);
            return drawer;
        }
    }
}
