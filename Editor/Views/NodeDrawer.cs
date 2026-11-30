using System;
using PiDev.NodeGraph.Views;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using Newtonsoft.Json.Linq;

namespace PiDev.NodeGraph.Editor.Views
{
    /// <summary>
    /// Layout distances are node units; stroke widths, glow width and minimum socket radius are canvas pixels.
    /// Nullable colors inherit the active editor theme. The settings instance may be shared between drawers.
    /// </summary>
    public class NodeDrawerSettings
    {
        public NodeDrawerSettings Copy() => (NodeDrawerSettings)MemberwiseClone();
        // Node-local geometry. Hit bounds and socket registration use these same values.
        public float Width = 0f, MinimumFieldWidth = 120f, MinimumHeight = 74f;
        public float CornerRadius = 5f, HeaderHeight = 26f;
        public float TitlePaddingX = 10f, TitlePaddingY = 4f, TitleHeight = 22f;
        public float BodyPaddingX = 8f, BodyGap = 4f, BottomPadding = 10f;
        public float RowHeight = 22f, FieldHeight = 18f, LabelPadding = 8f;
        public float InspectorLabelWidth = 44f;
        public float SocketHitSize = 12f, SocketRadius = 7f, MinimumSocketRadius = 3f;
        public float SocketBorderWidth = 1.2f;
        // Frame strokes remain a consistent thickness at every zoom.
        public float BorderWidth = 1f, SelectedBorderWidth = 1.5f, DividerWidth = 1f;
        public Color? PanelTint, SelectedTint;
        // Selected-node glow.
        public float GlowWidth = 12f, GlowOpacity = 0.035f;
        public int GlowLayers = 6;
        public bool GlowEnabled = true;
        public Color? GlowColor;
        // Frame geometry and theme colors.
        public int CornerSegments = 8;
        public bool DrawDivider = true, DrawBorder = true;
        // Theme-derived defaults can be overridden independently, without replacing any callbacks.
        public Color? BackgroundColor, HeaderColor, BorderColor, SelectedBorderColor, DividerColor;
        public Color? SelectionColor, TitleColor, InputLabelColor, OutputLabelColor;
        public Color SocketBorderColor = new Color(0f, 0f, 0f, 0.8f);
        public Color MissingPortColor = Color.red;
        public Color DefaultPortColor = new Color(0.65f, 0.82f, 0.83f);
        // PortColorAction can provide per-object colors beyond this per-type palette.
        public Dictionary<string, Color> PortColors = new Dictionary<string, Color>
        {
            { "float", new Color(0.96f, 0.67f, 0.3f) },
            { "int", new Color(0.7f, 0.75f, 0.8f) },
            { "Vector3", new Color(0.4f, 0.65f, 0.95f) },
            { "Color", new Color(0.84f, 0.45f, 0.72f) }
        };
        // Styles are cloned before colors/alignment are applied; supplied styles are never mutated.
        public GUIStyle TitleStyle, InputLabelStyle, OutputLabelStyle;
    }

    /// <summary>
    /// The default visual node is settings plus replaceable callbacks, not an inheritance requirement.
    /// All drawing callbacks use graph coordinates under the canvas's single zoom transform.
    /// They may draw outside the node's interaction Rect.
    /// Set a callback to null to omit its stage, or invoke the matching public default from your replacement.
    /// Callbacks must restore GUI/Handles state they change. The canvas still owns interaction and ordering.
    /// </summary>
    public class NodeDrawer : BaseNodeDrawer, INodeFrameDrawer, INodeDrawerLayout, INodeDebugRects
    {
        public NodeDrawerSettings Settings { get; }
        public NodeDrawerSettings DefaultSettings { get; }
        public IGraphNodeData NodeData => node;
        public int Index => nodeIndex;
        public IReadOnlyList<PortState> Ports => ports;
        public Rect DebugBodyRect { get; set; }
        public Rect DebugOverlayRect { get; private set; }
        // Draw stages run in this order for every node: frame, controls, overlay.
        public Action<NodeGraphView, Rect> FrameAction { get; set; }
        public Action<NodeGraphView, IGraphViewVisuals> DrawAction { get; set; }
        public Action<Rect> HeaderAction { get; set; }
        public Action<NodeGraphView, IGraphViewVisuals, Rect> BodyAction { get; set; }
        public Action<NodeGraphView, IGraphViewVisuals, Rect> PortsAction { get; set; }
        public Action<PortState, Rect> PortLabelAction { get; set; }
        public Action<NodeGraphView, Rect> OverlayAction { get; set; }
        public Action<NodeGraphView, PortState, Rect> SocketAction { get; set; }
        public Func<PortState, Color> PortColorAction { get; set; }
        public Func<IGraphViewVisuals, Vector2> LayoutAction { get; set; }
        public Func<IGraphViewVisuals, float> BodyHeightAction { get; set; }
        public Func<PortState, float?> PortRowAction { get; set; }
        public Func<FieldInfo, bool> FieldSizingFilter { get; set; }
        private static Texture2D socketTexture, multiInputSocketTexture;
        private readonly NodeGraphView owner;
        private readonly List<NodeCustomProperty> customProperties = new List<NodeCustomProperty>();
        protected IReadOnlyList<NodeCustomProperty> CustomProperties => customProperties;
        private string titleDraft;
        private bool titleEditing;
        private bool titleFocusPending;
        private bool titleLayoutReady;
        private Vector3[] outline, fill, header;

        public NodeDrawer(NodeGraphView owner, IGraphNodeData node, int index,
            IReadOnlyList<PortState> ports, IGraphViewVisuals visuals, NodeDrawerSettings settings = null)
            : base(node, index, ports)
        {
            this.owner = owner;
            if (node.model is INodeFixedSize sizeProvider) Sizing.FixedSize = sizeProvider.GetNodeSize();
            else if (node.model?.GetType().GetCustomAttribute<NodeSizeAttribute>(true) is NodeSizeAttribute size)
                Sizing.FixedSize = new Vector2(size.Width, size.Height);
            if (Sizing.FixedSize.x > 0f) Sizing.Horizontal = SizingMode.Fixed;
            if (Sizing.FixedSize.y > 0f) Sizing.Vertical = SizingMode.Fixed;
            DefaultSettings = settings ?? new NodeDrawerSettings();
            Settings = DefaultSettings.Copy();
            if (node.model is INodeCustomPropertySource customPropertySource)
                customPropertySource.GetCustomProperties(customProperties);
            AppearanceInspectorAction = records => AppearanceJson.DrawNode(records,
                DefaultSettings, owner.SelectionColor);
            FrameAction = DrawDefaultFrame;
            DrawAction = DrawDefault;
            HeaderAction = DrawDefaultHeader;
            BodyAction = (graph, visual, body) => graph.DrawNodeBody(nodeIndex, body);
            PortsAction = DrawDefaultPorts;
            PortLabelAction = DrawDefaultPortLabel;
            OverlayAction = DrawDefaultOverlay;
            SocketAction = DrawDefaultSocket;
            PortColorAction = GetDefaultPortColor;
            BodyHeightAction = visual => Mathf.Max(Settings.FieldHeight, visual?.GetNodeBodyHeight(node, index) ?? Settings.FieldHeight);
            LayoutAction = GetDefaultSize;
            // Unity does not initialize EditorStyles during EditorWindow.OnEnable.
            // NodeGraphView measures layouts in OnGUI, before drawing or framing.
        }

        public override void ApplyAppearance(JObject values)
        {
            Settings.BackgroundColor = DefaultSettings.BackgroundColor;
            Settings.HeaderColor = DefaultSettings.HeaderColor;
            Settings.PanelTint = DefaultSettings.PanelTint;
            Settings.SelectedTint = DefaultSettings.SelectedTint;
            Settings.BorderColor = DefaultSettings.BorderColor;
            Settings.SelectedBorderColor = DefaultSettings.SelectedBorderColor;
            Settings.GlowColor = DefaultSettings.GlowColor;
            Settings.DefaultPortColor = DefaultSettings.DefaultPortColor;
            Settings.SocketBorderColor = DefaultSettings.SocketBorderColor;
            Settings.CornerRadius = DefaultSettings.CornerRadius;
            Settings.BorderWidth = DefaultSettings.BorderWidth;
            Settings.SelectedBorderWidth = DefaultSettings.SelectedBorderWidth;
            Settings.DrawBorder = DefaultSettings.DrawBorder;
            Settings.DrawDivider = DefaultSettings.DrawDivider;
            AppearanceJson.ApplyNode(values, Settings);
        }

        /// <summary>Recalculate size without moving the node. Settings changes therefore affect rendering and hit bounds together.</summary>
        public virtual void UpdateLayout(IGraphViewVisuals visuals)
        {
            if (LayoutAction == null) return;
            Vector2 measured = LayoutAction(visuals);
            Vector2 stored = node is IGraphNodeSizingData data ? data.size : Vector2.zero;
            bool initializeWidth = Sizing.Horizontal == SizingMode.InitFixed &&
                !Sizing.ManuallySizedHorizontal && stored.x <= 0f && Rect.width <= 0f;
            bool initializeHeight = Sizing.Vertical == SizingMode.InitFixed &&
                !Sizing.ManuallySizedVertical && stored.y <= 0f && Rect.height <= 0f;
            Vector2 size = new Vector2(
                ResolveSize(Sizing.Horizontal, Sizing.AllowHorizontalResize && Sizing.ManuallySizedHorizontal,
                    Sizing.FixedSize.x,
                    stored.x, Rect.width, measured.x),
                ResolveSize(Sizing.Vertical, Sizing.AllowVerticalResize && Sizing.ManuallySizedVertical,
                    Sizing.FixedSize.y,
                    stored.y, Rect.height, measured.y));
            Rect = new Rect(Rect.position, size);
            if (initializeWidth || initializeHeight)
                owner.InitializeNodeSize(nodeIndex, size);
        }

        private static float ResolveSize(SizingMode mode, bool manuallySized, float fixedSize,
            float stored, float current, float measured)
        {
            if (manuallySized) return current > 0f ? current : stored > 0f ? stored : measured;
            if (mode == SizingMode.Fixed) return fixedSize > 0f ? fixedSize :
                stored > 0f ? stored : current > 0f ? current : measured;
            if (mode == SizingMode.InitFixed) return stored > 0f ? stored :
                current > 0f ? current : measured;
            return measured;
        }

        public Vector2 GetDefaultSize(IGraphViewVisuals visuals)
        {
            int inputs = 0, outputs = 0;
            foreach (PortState port in ports)
            {
                if (port == null || port.port == null) continue;
                bool consumed = !port.missing && (PortRowAction != null
                    ? PortRowAction(port).HasValue
                    : visuals is IGraphBodyPortLayout layout &&
                        layout.TryGetPortRow(node, nodeIndex, port.port, out _));
                if (consumed) continue;
                if (port.port.direction == PortDirection.Input) inputs++; else outputs++;
            }
            float height = Settings.HeaderHeight + Settings.BodyGap + (BodyHeightAction?.Invoke(visuals) ?? 0f) +
                Mathf.Max(inputs, outputs) * Settings.RowHeight + Settings.BottomPadding;
            float width = Rect.width;
            if (Sizing.Horizontal == SizingMode.Automatic || width <= 0f)
            {
                string title = titleEditing && titleDraft != null
                    ? titleDraft : string.IsNullOrEmpty(node.title) ? node.typeName : node.title;
                float titleWidth = (Settings.TitleStyle ?? EditorStyles.boldLabel).CalcSize(new GUIContent(title)).x +
                    Settings.TitlePaddingX * 2f;
                float bodyWidth = Settings.BodyPaddingX * 2f + Settings.MinimumFieldWidth;
                if (node.model != null)
                    foreach (FieldInfo field in node.model.GetType().GetFields(BindingFlags.Instance |
                        BindingFlags.Public | BindingFlags.NonPublic))
                    {
                        if (field.IsNotSerialized || field.IsDefined(typeof(ResultAttribute), true) ||
                            field.IsDefined(typeof(HideInInspector), true) ||
                            !field.IsPublic && !field.IsDefined(typeof(SerializeField), true) ||
                            FieldSizingFilter != null && !FieldSizingFilter(field)) continue;
                        float label = field.IsDefined(typeof(NodeHideLabelAttribute), true) ? 0f :
                            EditorStyles.label.CalcSize(new GUIContent(
                                ObjectNames.NicifyVariableName(field.Name))).x + 8f;
                        float value = field.FieldType == typeof(string)
                            ? Mathf.Clamp(EditorStyles.textField.CalcSize(new GUIContent(field.GetValue(node.model) as string ?? "")).x + 18f,
                                Settings.MinimumFieldWidth, 280f)
                            : 70f;
                        bodyWidth = Mathf.Max(bodyWidth, Settings.BodyPaddingX * 2f + label + value +
                            Settings.LabelPadding);
                    }
                if (customProperties.Count > 0)
                {
                    foreach (NodeCustomProperty property in customProperties)
                    {
                        if (property == null) continue;
                        float label = EditorStyles.label.CalcSize(new GUIContent(property.label)).x + 8f;
                        bodyWidth = Mathf.Max(bodyWidth, Settings.BodyPaddingX * 2f + label + 70f +
                            Settings.LabelPadding);
                    }
                }
                width = Mathf.Max(1f, Settings.Width, titleWidth, bodyWidth);
            }
            return new Vector2(width,
                Mathf.Max(Settings.MinimumHeight, height));
        }

        public void DrawFrame(NodeGraphView graph, Rect graphRect) => FrameAction?.Invoke(graph, graphRect);
        public override void Draw(NodeGraphView graph, IGraphViewVisuals visuals) => DrawAction?.Invoke(graph, visuals);
        public void DrawOverlay(NodeGraphView graph, Rect graphRect)
        {
            DebugOverlayRect = graphRect;
            OverlayAction?.Invoke(graph, graphRect);
        }

        /// <summary>Draw the frame in graph coordinates shared with ports and connections.</summary>
        public void DrawDefaultFrame(NodeGraphView graph, Rect rect)
        {
            if (Event.current.type != EventType.Repaint) return;
            rect = graph.GraphToCanvas(rect);
            int corners = Mathf.Max(2, Settings.CornerSegments);
            int count = corners * 4;
            if (fill == null || fill.Length != count)
            {
                fill = new Vector3[count]; header = new Vector3[count];
                outline = new Vector3[count + 1];
            }
            bool selected = graph.IsSelected(nodeIndex);
            Color selection = Settings.SelectionColor ?? graph.SelectionColor;
            Color background = Settings.BackgroundColor ?? (EditorGUIUtility.isProSkin
                ? new Color(0.28f, 0.28f, 0.28f, 0.7f) : new Color(0.82f, 0.82f, 0.82f, 0.7f));
            Color title = Settings.HeaderColor ?? (EditorGUIUtility.isProSkin
                ? new Color(0.23f, 0.23f, 0.23f, 0.7f) : new Color(0.73f, 0.73f, 0.73f, 0.7f));
            Color border = Settings.BorderColor ?? new Color(EditorStyles.label.normal.textColor.r,
                EditorStyles.label.normal.textColor.g, EditorStyles.label.normal.textColor.b, 0.45f);
            float radius = Mathf.Clamp(Settings.CornerRadius * graph.Zoom, 0f,
                Mathf.Min(rect.width, rect.height) * 0.5f);
            BuildRoundedRect(rect, radius, fill, false, corners);
            Array.Copy(fill, outline, count); outline[count] = outline[0];
            Color old = Handles.color;
            using var canvas = graph.BeginCanvasDrawing();
            try
            {
                if (selected && Settings.GlowEnabled)
                    for (int layer = Mathf.Max(1, Settings.GlowLayers); layer >= 1; layer--)
                    {
                        Color glow = Settings.GlowColor ?? selection;
                        glow.a *= Mathf.Clamp01(Settings.GlowOpacity);
                        Handles.color = glow;
                        Handles.DrawAAPolyLine(Settings.SelectedBorderWidth + Settings.GlowWidth *
                            layer / Mathf.Max(1, Settings.GlowLayers), outline);
                    }
                Color tint = selected
                    ? Settings.SelectedTint ?? new Color(selection.r, selection.g, selection.b, 0.18f)
                    : Settings.PanelTint ?? Color.clear;
                Handles.color = tint.a > 0f
                    ? Color.Lerp(background, new Color(tint.r, tint.g, tint.b, background.a), Mathf.Clamp01(tint.a))
                    : background;
                Handles.DrawAAConvexPolygon(fill);
                Rect titleRect = new Rect(rect.x, rect.y, rect.width,
                    Mathf.Min(rect.height, Settings.HeaderHeight * graph.Zoom));
                BuildRoundedRect(titleRect, Mathf.Min(radius, titleRect.height), header, true, corners);
                Handles.color = tint.a > 0f
                    ? Color.Lerp(title, new Color(tint.r, tint.g, tint.b, title.a), Mathf.Clamp01(tint.a))
                    : title;
                Handles.DrawAAConvexPolygon(header);
                if (Settings.DrawDivider)
                {
                    Handles.color = Settings.DividerColor ?? border;
                    Handles.DrawAAPolyLine(Settings.DividerWidth, new Vector3(titleRect.x, titleRect.yMax),
                        new Vector3(titleRect.xMax, titleRect.yMax));
                }
                if (Settings.DrawBorder)
                {
                    Handles.color = selected ? Settings.SelectedBorderColor ?? selection : border;
                    Handles.DrawAAPolyLine(selected ? Settings.SelectedBorderWidth : Settings.BorderWidth, outline);
                }
            }
            finally { Handles.color = old; }
        }

        public void DrawDefault(NodeGraphView graph, IGraphViewVisuals visuals)
        {
            HeaderAction?.Invoke(new Rect(Rect.x + Settings.TitlePaddingX, Rect.y + Settings.TitlePaddingY,
                Mathf.Max(0f, Rect.width - Settings.TitlePaddingX * 2f), Settings.TitleHeight));
            Rect body = new Rect(Rect.x + Settings.BodyPaddingX, Rect.y + Settings.HeaderHeight + Settings.BodyGap,
                Mathf.Max(0f, Rect.width - Settings.BodyPaddingX * 2f), BodyHeightAction?.Invoke(visuals) ?? 0f);
            DebugBodyRect = body;
            DrawBody(graph, visuals, body);
            PortsAction?.Invoke(graph, visuals, body);
        }

        // The base drawer delegates controls to BodyAction. Specialized drawers may own this stage.
        protected virtual void DrawBody(NodeGraphView graph, IGraphViewVisuals visuals, Rect body) =>
            BodyAction?.Invoke(graph, visuals, body);

        public void DrawDefaultHeader(Rect rect)
        {
            var style = new GUIStyle(Settings.TitleStyle ?? EditorStyles.boldLabel);
            style.normal.textColor = Settings.TitleColor ?? EditorStyles.boldLabel.normal.textColor;
            string controlName = "NodeTitle-" + nodeIndex;
            bool focused = GUI.GetNameOfFocusedControl() == controlName;
            Event evt = Event.current;
            bool startEditing = evt.type == EventType.MouseDown && evt.button == 0 &&
                evt.clickCount == 2 && owner.IsPointerOverGraphRect(rect);
            var labelRect = rect; labelRect.xMin -= 4; labelRect.yMin -= 4;
            if (startEditing)
            {
                titleEditing = true;
                titleFocusPending = true;
                titleLayoutReady = false;
                GUI.FocusControl(null);
                EditorGUIUtility.editingTextField = false;
                evt.Use(); // Let the next Layout register the title's text control.
                GUI.Label(labelRect, string.IsNullOrEmpty(node.title) ? node.typeName : node.title, style);
                return;
            }
            if (titleEditing && !titleFocusPending && !focused && evt.type == EventType.Repaint)
                titleEditing = false;
            string title = titleEditing && titleDraft != null ? titleDraft :
                string.IsNullOrEmpty(node.title) ? node.typeName : node.title;
            if (!titleEditing)
            {
                titleDraft = null;
                GUI.Label(labelRect, title, style);
                return;
            }
            if (titleFocusPending && evt.type == EventType.Layout)
                titleLayoutReady = true;
            if (titleFocusPending && !titleLayoutReady)
            {
                GUI.Label(labelRect, title, style);
                return;
            }
            GUI.SetNextControlName(controlName);
            string edited = GUI.TextField(rect, title, style);
            if (titleFocusPending && evt.type == EventType.Repaint)
            {
                GUI.FocusControl(controlName);
                EditorGUIUtility.editingTextField = true;
                titleFocusPending = false;
            }
            if (edited != title)
            {
                titleDraft = edited;
                owner.SetNodeTitle(nodeIndex, edited);
            }
        }

        public void DrawDefaultPorts(NodeGraphView graph, IGraphViewVisuals visuals, Rect body)
        {
            RegisterPorts(graph, visuals, body, true);
        }

        // Offscreen nodes still supply connection endpoints without drawing controls or labels.
        public void RegisterPortsForCulling(NodeGraphView graph, IGraphViewVisuals visuals)
        {
            Rect body = new Rect(Rect.x + Settings.BodyPaddingX, Rect.y + Settings.HeaderHeight + Settings.BodyGap,
                Mathf.Max(0f, Rect.width - Settings.BodyPaddingX * 2f), BodyHeightAction?.Invoke(visuals) ?? 0f);
            RegisterPorts(graph, visuals, body, false);
        }

        private void RegisterPorts(NodeGraphView graph, IGraphViewVisuals visuals, Rect body, bool drawLabels)
        {
            int inputRow = 0, outputRow = 0;
            foreach (PortState state in ports)
            {
                if (state == null || state.port == null) continue;
                bool input = state.port.direction == PortDirection.Input;
                float offset = 0f;
                bool consumed = false;
                if (!state.missing && PortRowAction != null)
                {
                    float? row = PortRowAction(state);
                    consumed = row.HasValue;
                    if (consumed) offset = row.Value;
                }
                else if (!state.missing && visuals is IGraphBodyPortLayout layout)
                    consumed = layout.TryGetPortRow(node, nodeIndex, state.port, out offset);
                float y = consumed ? body.y + offset : body.yMax + (input ? inputRow++ : outputRow++) * Settings.RowHeight;
                float size = Mathf.Max(0f, Settings.SocketHitSize);
                Rect socket = new Rect((input ? Rect.x : Rect.xMax) - size * 0.5f,
                    y + (Settings.FieldHeight - size) * 0.5f, size, size);
                graph.RegisterPort(nodeIndex, state.port.name, state.port.direction,
                    socket, state.missing, state.port.typeName);
                if (drawLabels && !consumed)
                {
                    Rect label = new Rect(input ? Rect.x + Settings.LabelPadding : Rect.x + Rect.width * 0.5f, y,
                        Mathf.Max(0f, Rect.width * 0.5f - Settings.LabelPadding), Settings.RowHeight);
                    PortLabelAction?.Invoke(state, label);
                }
            }
        }

        public void DrawDefaultPortLabel(PortState port, Rect rect)
        {
            bool input = port.port.direction == PortDirection.Input;
            var style = new GUIStyle((input ? Settings.InputLabelStyle : Settings.OutputLabelStyle) ?? EditorStyles.label);
            style.alignment = input ? TextAnchor.MiddleLeft : TextAnchor.MiddleRight;
            style.normal.textColor = port.missing ? Settings.MissingPortColor :
                (input ? Settings.InputLabelColor : Settings.OutputLabelColor) ?? EditorStyles.label.normal.textColor;
            GUI.Label(rect, new GUIContent(port.port.label ?? port.port.name, port.error), style);
        }

        public void DrawDefaultOverlay(NodeGraphView graph, Rect graphRect)
        {
            if (Event.current.type != EventType.Repaint) return;
            foreach (PortState port in ports)
            {
                if (port == null || port.port == null) continue;
                if (!graph.TryGetPortRect(nodeIndex, port.port.name, port.port.direction, out Rect rect)) continue;
                Vector2 center = rect.center;
                float radius = Mathf.Max(Settings.MinimumSocketRadius / graph.Zoom, Settings.SocketRadius);
                SocketAction?.Invoke(graph, port, new Rect(center - Vector2.one * radius, Vector2.one * radius * 2f));
            }
        }

        /// <summary>Draws the fill and baked black outline together so both always share one rasterized edge.</summary>
        public void DrawDefaultSocket(NodeGraphView graph, PortState port, Rect graphRect)
        {
            EnsureSocketTexture();
            Color previous = GUI.color;
            try
            {
                GUI.color = PortColorAction?.Invoke(port) ?? Settings.DefaultPortColor;
                bool multipleInput = port.port.direction == PortDirection.Input &&
                    port.port.maxConnections != 1;
                GUI.DrawTexture(graphRect, multipleInput ? multiInputSocketTexture : socketTexture);
            }
            finally { GUI.color = previous; }
        }

        public Color GetDefaultPortColor(PortState port) => port.missing ? Settings.MissingPortColor :
            port.port.typeName != null && Settings.PortColors.TryGetValue(port.port.typeName, out Color color)
                ? color : Settings.DefaultPortColor;

        private static void EnsureSocketTexture()
        {
            if (socketTexture != null && multiInputSocketTexture != null) return;
            socketTexture = CreateSocketTexture(false);
            multiInputSocketTexture = CreateSocketTexture(true);
            AssemblyReloadEvents.beforeAssemblyReload += ReleaseSocketTexture;
            EditorApplication.quitting += ReleaseSocketTexture;
        }

        private static Texture2D CreateSocketTexture(bool multipleInput)
        {
            // The center is white and the outline is black. GUI.color tints the center while preserving
            // a black ring, and a single draw keeps both regions pixel-aligned at every zoom level.
            var texture = new Texture2D(64, 64, TextureFormat.RGBA32, true)
            { name = multipleInput ? "NodeGraph Multi-Input Socket" : "NodeGraph Socket",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color[64 * 64];
            for (int y = 0; y < 64; y++)
                for (int x = 0; x < 64; x++)
                {
                    float distance = new Vector2(x - 31.5f, y - 31.5f).magnitude;
                    float outer = 31.5f - distance;
                    float coverage = Mathf.SmoothStep(0f, 1f, outer);
                    float fill = Mathf.SmoothStep(0f, 1f, outer - 4f);
                    if (multipleInput)
                        fill *= Mathf.SmoothStep(0f, 1f, Mathf.Abs(distance - 15f) - 1f);
                    // Black outline coverage is the difference between the complete circle and its fill.
                    pixels[y * 64 + x] = new Color(fill, fill, fill, coverage);
                }
            texture.SetPixels(pixels); texture.Apply(true, true);
            return texture;
        }

        private static void ReleaseSocketTexture()
        {
            if (socketTexture != null) UnityEngine.Object.DestroyImmediate(socketTexture);
            if (multiInputSocketTexture != null) UnityEngine.Object.DestroyImmediate(multiInputSocketTexture);
            socketTexture = null;
            multiInputSocketTexture = null;
            AssemblyReloadEvents.beforeAssemblyReload -= ReleaseSocketTexture;
            EditorApplication.quitting -= ReleaseSocketTexture;
        }

        private static void BuildRoundedRect(Rect rect, float radius, Vector3[] points, bool topOnly, int segments)
        {
            for (int corner = 0; corner < 4; corner++)
            {
                float r = topOnly && corner >= 2 ? 0f : radius;
                Vector2 center = new Vector2(corner == 0 || corner == 3 ? rect.xMin + r : rect.xMax - r,
                    corner < 2 ? rect.yMin + r : rect.yMax - r);
                for (int step = 0; step < segments; step++)
                {
                    float angle = (180f + corner * 90f + step * 90f / (segments - 1)) * Mathf.Deg2Rad;
                    points[corner * segments + step] = center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * r;
                }
            }
        }
    }
}
