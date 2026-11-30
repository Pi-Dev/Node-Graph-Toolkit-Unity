using PiDev.NodeGraph.Views;
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace PiDev.NodeGraph.Editor.Views
{
    public interface IGraphViewVisuals
    {
        void DrawBackground(Rect canvas);
        float GetNodeBodyHeight(IGraphNodeData node, int index);
        void DrawNodeBody(IGraphNodeData node, int index, Rect bodyRect);
        Color GetConnectionColor(GraphConnection connection, bool unresolved);
    }

    public interface INodeDrawer
    {
        // Frame and interaction bounds only; these never clip the renderer.
        Rect Rect { get; set; }
        // Draw in graph coordinates. Decorations may extend beyond the node Rect.
        void Draw(NodeGraphView graph, IGraphViewVisuals visuals);
    }

    // A body renderer can place a socket beside the field that consumes that port.
    public interface IGraphBodyPortLayout
    {
        bool TryGetPortRow(IGraphNodeData node, int index, Port port, out float offsetY);
    }

    // Supplies Unity's serialized data to InspectorNodeDrawer without owning its drawing loop.
    public interface IInspectorNodePropertySource
    {
        SerializedProperty GetNodeBodyRoot(int index);
        void DrawNodeProperty(Rect rect, SerializedProperty property, IGraphNodeData node, int index);
        void CommitNodeBody(int index);
    }

    public interface INodeDrawerFactory
    {
        INodeDrawer Create(NodeGraphView owner, IGraphNodeData node, int index,
            IReadOnlyList<PortState> ports, IGraphViewVisuals visuals);
    }

    /// <summary>Optional visual layers given graph rects, without node clipping.</summary>
    public interface INodeFrameDrawer
    {
        void DrawFrame(NodeGraphView graph, Rect graphRect);
        void DrawOverlay(NodeGraphView graph, Rect graphRect);
    }

    public interface INodeDrawerLayout
    {
        void UpdateLayout(IGraphViewVisuals visuals);
    }

    // Optional geometry report for the final debug pass. Values are graph-space rects.
    public interface INodeDebugRects
    {
        Rect DebugBodyRect { get; }
        Rect DebugOverlayRect { get; }
    }

    /// <summary>IMGUI canvas and interaction state for an editable node graph.</summary>
    public class NodeGraphView
    {
        private readonly Dictionary<int, INodeDrawer> nodeDrawers = new Dictionary<int, INodeDrawer>();
        private readonly Dictionary<(int, string, PortDirection), Rect> portRects =
            new Dictionary<(int, string, PortDirection), Rect>();
        private readonly HashSet<(int, string, PortDirection)> missingPorts =
            new HashSet<(int, string, PortDirection)>();
        private readonly Dictionary<(int, string, PortDirection), string> portTypes =
            new Dictionary<(int, string, PortDirection), string>();
        private readonly List<PortState> ports = new List<PortState>();
        private readonly List<Port> connectionPortScratch = new List<Port>();
        private readonly HashSet<int> selectedNodes = new HashSet<int>();
        private readonly List<int> nodeOrder = new List<int>();
        private Vector2 canvasSize;
        private Vector2 canvasMousePosition;
        private INodeGraph graph;
        private IGraphViewActions actions;
        private IGraphViewVisuals visuals;
        private INodeDrawerFactory nodeDrawerFactory;
        private bool panning;
        private Vector2 lastMouse;
        private int connectingNode = -1;
        private string connectingOutput;
        private Vector2 connectionStartMouse;
        private int pendingNodeDrag = -1;
        private int resizingNode = -1;
        private ResizeCorner resizeCorner;
        private Rect resizeStartRect;
        private Vector2 resizeStartMouse;
        private enum ResizeCorner { TopLeft, TopRight, BottomLeft, BottomRight }
        private bool needsFraming;
        private bool needsCentering;
        private int dragControl;
        private int textEditingNode = -1;
        private readonly HashSet<int> focusReleaseNodes = new HashSet<int>();
        private readonly HashSet<int> focusReleaseLayoutSeen = new HashSet<int>();
        private bool connectingFromInput;
        private GraphConnection reconnecting;
        private GraphConnection selectedConnection;
        private GraphConnection pendingSplineDrag;
        private Vector2 splineDragStart;
        private int connectionDragButton;
        private (int, string, PortDirection)? rightPort;
        private Vector2 rightPortStart;
        private bool nodeDragMoved;

        public Vector2 Pan { get; set; }
        public float Zoom { get; set; } = 1f;
        public Vector2 CanvasOrigin { get; set; }
        public Vector2 GuiClipOrigin { get; set; }
        public Vector2 MouseScreenPosition { get; set; }
        public Vector2 CanvasSize => canvasSize;
        public Color GridColor { get; set; }
        public Color GridMajorColor { get; set; }
        public float GridSpacing { get; set; } = 32f;
        public float GridLineWidth { get; set; } = 1f;
        public int GridMajorEvery { get; set; } = 4;
        public float PortSnapDistance { get; set; } = 20f;
        public Color SelectionColor { get; set; } = new Color(0.25f, 0.65f, 1f, 1f);
        public ConnectionDrawer ConnectionDrawer { get; set; } = new ConnectionDrawer();
        public INodeGraph Graph => graph;
        public Vector2 GraphMousePosition => (canvasMousePosition - Pan) / Zoom;
        public INodeDrawer GetNodeDrawer(int index) => nodeDrawers.TryGetValue(index, out INodeDrawer drawer)
            ? drawer : null;
        public GraphConnection SelectedConnection => selectedConnection;
        public Color GetConnectionDefaultColor(GraphConnection connection)
        {
            bool resolved = GraphPortResolver.TryResolve(graph, connection, connectionPortScratch, out _);
            return visuals?.GetConnectionColor(connection, !resolved) ??
                (resolved ? EditorStyles.label.normal.textColor : Color.red);
        }
        public Action<GenericMenu, Vector2> QueuePopupAtScreenPosition { get; set; }
        private Matrix4x4 canvasGuiMatrix;
        public bool DebugRectsEnabled { get; set; }
        public IReadOnlyCollection<int> SelectedNodes => selectedNodes;
        public bool IsSelected(int nodeIndex) => selectedNodes.Contains(nodeIndex);
        public bool IsTextEditingNode(int nodeIndex) =>
            EditorGUIUtility.editingTextField && textEditingNode == nodeIndex;
        public bool HasPendingFocusRelease => focusReleaseNodes.Count != 0;
        public bool NeedsFocusReleasePass(int nodeIndex) => focusReleaseNodes.Contains(nodeIndex);
        public bool FocusReleaseLayoutComplete(int nodeIndex) =>
            focusReleaseLayoutSeen.Contains(nodeIndex);
        public void FinishFocusReleasePass(int nodeIndex, EventType eventType)
        {
            if (!focusReleaseNodes.Contains(nodeIndex)) return;
            if (eventType == EventType.Layout) focusReleaseLayoutSeen.Add(nodeIndex);
            else if (eventType == EventType.Repaint && focusReleaseLayoutSeen.Contains(nodeIndex))
            {
                focusReleaseNodes.Remove(nodeIndex);
                focusReleaseLayoutSeen.Remove(nodeIndex);
            }
        }
        // Keep unrelated node controls out of IMGUI while a text field owns focus.
        public bool UseCachedBodyDuringTextEdit(int nodeIndex) =>
            EditorGUIUtility.editingTextField && !focusReleaseNodes.Contains(nodeIndex) && (textEditingNode >= 0
                ? nodeIndex != textEditingNode : !selectedNodes.Contains(nodeIndex));
        public event Action<int> SelectionChanged;
        public event Action<int> NodeDoubleClicked;
        public event Action<Vector2> AddNodeRequested;
        public event Action<int, string, bool, Vector2> ConnectionDropped;
        private int pendingConnectionNode = -1;
        private string pendingConnectionPort;
        private bool pendingConnectionFromInput;
        private Vector2 pendingConnectionEnd;
        private GraphConnection pendingReconnect;
        private bool suppressNextContextClick;
        private double suppressContextUntil;

        public GraphConnection PendingReconnect => pendingReconnect;
        public void ClearPendingConnection()
        {
            pendingConnectionNode = -1;
            pendingReconnect = null;
        }
        public void SuppressNextContextClick()
        {
            suppressNextContextClick = true;
            suppressContextUntil = EditorApplication.timeSinceStartup + 0.25;
        }

        public void SetNodeTitle(int index, string title)
        {
            if (!(actions is IGraphNodeTitleActions titles)) return;
            titles.SetNodeTitle(index, title);
            // Keep the active text field and its keyboard focus while editing.
            if (nodeDrawers.TryGetValue(index, out INodeDrawer drawer) &&
                drawer is NodeDrawer visual && visual.NodeData is NodeViewData data)
                data.title = title;
        }

        public void Bind(INodeGraph graph, IGraphViewActions actions, IGraphViewVisuals visuals,
            INodeDrawerFactory nodeDrawerFactory, bool frameAll = true)
        {
            ConnectionDrawer?.ClearAppearanceCache();
            this.graph = graph;
            this.actions = actions;
            this.visuals = visuals;
            this.nodeDrawerFactory = nodeDrawerFactory;
            nodeDrawers.Clear();
            focusReleaseNodes.Clear();
            focusReleaseLayoutSeen.Clear();
            selectedNodes.RemoveWhere(index => graph == null || index < 0 || index >= graph.NodeCount);
            RebuildNodeViews();
            needsFraming = frameAll;
        }

        public void Refresh()
        {
            RebuildNodeViews();
            InvalidateNodeBodyCaptures();
        }

        public void RefreshNode(int index)
        {
            if (graph == null || nodeDrawerFactory == null || index < 0 || index >= graph.NodeCount) return;
            IGraphNodeData node = graph.GetNode(index);
            if (node == null) return;
            nodeDrawers.TryGetValue(index, out INodeDrawer previous);
            nodeDrawers[index] = CreateNodeDrawer(index, node, previous);
            if (!nodeOrder.Contains(index)) nodeOrder.Add(index);
        }

        public void RefreshNodeAndDownstream(int index)
        {
            if (graph == null || index < 0 || index >= graph.NodeCount) return;
            var pending = new Queue<int>();
            var visited = new HashSet<int>();
            pending.Enqueue(index);
            while (pending.Count > 0)
            {
                int current = pending.Dequeue();
                if (!visited.Add(current)) continue;
                RefreshNode(current);
                IList<GraphConnection> connections = graph.Connections;
                if (connections == null) continue;
                foreach (GraphConnection connection in connections)
                    if (connection != null && connection.sourceNode == current &&
                        !visited.Contains(connection.targetNode))
                        pending.Enqueue(connection.targetNode);
            }
        }

        public void InvalidateNodeBodyCaptures()
        {
            foreach (INodeDrawer drawer in nodeDrawers.Values)
                if (drawer is InspectorNodeDrawer inspector) inspector.InvalidateBodyCapture();
        }

        public void Detach()
        {
            if (pendingNodeDrag >= 0)
                (actions as IGraphNodeMoveTransaction)?.EndNodeMove(pendingNodeDrag);
            if (resizingNode >= 0)
                (actions as IGraphNodeResizeTransaction)?.EndNodeResize(resizingNode);
            if (pendingNodeDrag >= 0 || resizingNode >= 0 || connectingNode >= 0)
                GUIUtility.hotControl = 0;
            pendingNodeDrag = -1;
            resizingNode = -1;
            connectingNode = -1;
            pendingConnectionNode = -1;
            connectingOutput = null;
            reconnecting = null;
            selectedConnection = null;
            pendingSplineDrag = null;
            rightPort = null;
            panning = false;
            textEditingNode = -1;
            focusReleaseNodes.Clear();
            focusReleaseLayoutSeen.Clear();
            graph = null;
            actions = null;
            visuals = null;
            nodeDrawers.Clear();
            nodeOrder.Clear();
            selectedNodes.Clear();
            portRects.Clear();
            portTypes.Clear();
            missingPorts.Clear();
        }

        public void SelectNode(int index, bool additive)
        {
            bool changed = false;
            if (!additive)
            {
                changed = selectedNodes.Count != 1 || !selectedNodes.Contains(index);
                selectedNodes.Clear();
            }
            if (additive && selectedNodes.Contains(index))
            {
                selectedNodes.Remove(index);
                changed = true;
            }
            else if (!selectedNodes.Contains(index))
            {
                selectedNodes.Add(index);
                changed = true;
            }
            if (changed) SelectionChanged?.Invoke(index);
        }

        public void ClearSelection()
        {
            selectedNodes.Clear();
            // Empty-canvas clicks must also clear an Inspector proxy left by a
            // connection selection, even when no node was selected.
            SelectionChanged?.Invoke(-1);
        }

        public void Draw(Rect rect, Vector2? mousePosition = null)
        {
            canvasSize = rect.size;
            canvasMousePosition = mousePosition ?? Event.current.mousePosition - CanvasOrigin;
            // Layout can use EditorStyles and SerializedProperty heights, which are only
            // safe once Unity has entered OnGUI after a domain reload.
            foreach (INodeDrawer drawer in nodeDrawers.Values)
                if (drawer is INodeDrawerLayout layout) layout.UpdateLayout(visuals);
            if (needsFraming) FrameAll(rect.size);
            if (needsCentering)
            {
                needsCentering = false;
                CenterGraphInViewport();
            }
            Matrix4x4 entryMatrix = GUI.matrix;
            try
            {
                Rect local = new Rect(0f, 0f, rect.width, rect.height);
                GUI.Box(local, GUIContent.none, EditorStyles.helpBox);
                visuals?.DrawBackground(local);
                HandleNavigation(local);
                DrawGrid(local);
                const float cullMargin = 64f;
                Rect visibleGraph = Rect.MinMaxRect(
                    (-Pan.x - cullMargin) / Zoom, (-Pan.y - cullMargin) / Zoom,
                    (rect.width - Pan.x + cullMargin) / Zoom,
                    (rect.height - Pan.y + cullMargin) / Zoom);
                Matrix4x4 oldMatrix = GUI.matrix;
                // Nodes use a zoomed IMGUI scope. Frames and connections convert their
                // geometry to canvas coordinates and draw outside that zoom scope.
                // GUI.matrix scales IMGUI controls around the window origin even inside
                // GUI.BeginClip. Cancel the clip origin's extra zoom displacement.
                Matrix4x4 graphMatrix = oldMatrix *
                    Matrix4x4.Translate(Pan - GuiClipOrigin * (Zoom - 1f)) *
                    Matrix4x4.Scale(new Vector3(Zoom, Zoom, 1f));
                canvasGuiMatrix = oldMatrix;
                Handles.matrix = Matrix4x4.identity;
                GUI.matrix = graphMatrix;
                try
                {
                    DrawConnections();
                    portRects.Clear();
                    missingPorts.Clear();
                    portTypes.Clear();
                    if (graph != null)
                    {
                        for (int order = 0; order < nodeOrder.Count; order++)
                        {
                            int i = nodeOrder[order];
                            if (!nodeDrawers.TryGetValue(i, out INodeDrawer nodeDrawer)) continue;
                            if (!visibleGraph.Overlaps(nodeDrawer.Rect) &&
                                !focusReleaseNodes.Contains(i) && nodeDrawer is NodeDrawer visual)
                            {
                                visual.RegisterPortsForCulling(this, visuals);
                                continue;
                            }
                            Rect original = nodeDrawer.Rect;
                            if (nodeDrawer is INodeFrameDrawer frame) frame.DrawFrame(this, original);
                            Event evt = Event.current;
                            EventType originalType = evt.type;
                            bool nodeControlOwnsDrag = GUIUtility.hotControl != 0 &&
                                GUIUtility.hotControl != dragControl &&
                                (evt.type == EventType.MouseDrag || evt.type == EventType.MouseUp);
                            bool obscured = evt.isMouse && !nodeControlOwnsDrag &&
                                FindNodeAt((CanvasMousePosition - Pan) / Zoom) != i;
                            if (obscured) evt.type = EventType.Ignore;
                            GUI.matrix = oldMatrix;
                            bool expandedParent = Zoom < 1f;
                            if (expandedParent)
                            {
                                GUI.EndClip();
                                Rect imguiParent = new Rect(GuiClipOrigin, canvasSize / Zoom);
                                GUI.BeginClip(imguiParent);
                            }
                            GUI.BeginClip(new Rect(Vector2.zero, canvasSize / Zoom),
                                Pan / Zoom, Vector2.zero, false);
                            Matrix4x4 zoomClipMatrix = GUI.matrix;
                            GUI.matrix = zoomClipMatrix *
                                Matrix4x4.Translate(-GuiClipOrigin * (Zoom - 1f)) *
                                Matrix4x4.Scale(new Vector3(Zoom, Zoom, 1f));
                            try
                            {
                                nodeDrawer.Draw(this, visuals);
                                if (nodeDrawer is INodeFrameDrawer overlay) overlay.DrawOverlay(this, original);
                            }
                            finally
                            {
                                GUI.matrix = oldMatrix;
                                GUI.EndClip();
                                if (expandedParent)
                                {
                                    GUI.EndClip();
                                    GUI.BeginClip(new Rect(GuiClipOrigin, canvasSize));
                                }
                                GUI.matrix = graphMatrix;
                                if (obscured) evt.type = originalType;
                            }
                        }
                    }
                    DrawSelectedConnection();
                }
                finally
                {
                    GUI.matrix = oldMatrix;
                    Handles.matrix = Matrix4x4.identity;
                }
                GUI.matrix = oldMatrix;
                HandleCanvasEvents(local);
                if (DebugRectsEnabled) DrawDebugRects(local);
            }
            finally
            {
                GUI.matrix = entryMatrix;
            }
        }

        // This is deliberately the final paint pass. It uses the canvas's unscaled coordinates,
        // so mismatches between the three renderer stages remain visible instead of being hidden
        // by whichever GUI or Handles matrix a particular stage used.
        private void DrawDebugRects(Rect viewport)
        {
            if (Event.current.type != EventType.Repaint) return;
            var label = new GUIStyle(EditorStyles.miniBoldLabel);
            foreach (int index in nodeOrder)
            {
                if (!nodeDrawers.TryGetValue(index, out INodeDrawer drawer)) continue;
                Rect frame = GraphToCanvas(drawer.Rect);
                DrawDebugOutline(frame, new Color(1f, 0.25f, 0.2f, 1f), false);
                label.normal.textColor = new Color(1f, 0.25f, 0.2f);
                GUI.Label(new Rect(frame.x + 2f, frame.y + 1f, 55f, 15f), "FRAME", label);
                if (drawer is INodeDebugRects regions)
                {
                    Rect body = GraphToCanvas(regions.DebugBodyRect);
                    if (body.width > 0f && body.height > 0f)
                    {
                        DrawDebugOutline(body, new Color(1f, 0.85f, 0.15f, 1f), false);
                        label.normal.textColor = new Color(1f, 0.85f, 0.15f);
                        GUI.Label(new Rect(body.x + 2f, body.y + 1f, 45f, 15f), "BODY", label);
                    }
                    Rect overlay = GraphToCanvas(regions.DebugOverlayRect);
                    if (overlay.width > 0f && overlay.height > 0f)
                    {
                        DrawDebugOutline(overlay, new Color(0.15f, 0.85f, 1f, 1f), true);
                        label.normal.textColor = new Color(0.15f, 0.85f, 1f);
                        GUI.Label(new Rect(overlay.x + 2f, overlay.yMax - 16f, 65f, 15f), "OVERLAY", label);
                    }
                }
            }
            DrawDebugOutline(viewport, new Color(1f, 0.2f, 1f, 1f), false);
            label.normal.textColor = new Color(1f, 0.2f, 1f);
            GUI.Label(new Rect(viewport.x + 4f, viewport.y + 2f, 100f, 15f), "CANVAS RECT", label);
        }

        public Vector2 GraphToCanvas(Vector2 point) => point * Zoom + Pan;
        public Rect GraphToCanvas(Rect rect) => new Rect(GraphToCanvas(rect.position), rect.size * Zoom);
        internal void InitializeNodeSize(int index, Vector2 size)
        {
            if (!(graph is IGraphNodeSizingActions sizing)) return;
            sizing.InitializeNodeSize(index, size);
            if (graph is UnityEngine.Object owner) EditorUtility.SetDirty(owner);
        }
        internal bool IsPointerOverGraphRect(Rect rect) =>
            rect.Contains((canvasMousePosition - Pan) / Zoom);
        private Vector2 CanvasMousePosition => canvasMousePosition;

        // Vector drawing uses explicit canvas coordinates, like XNode's window-space
        // noodles. Only the widget's supplied rect clips this scope.
        public CanvasDrawingScope BeginCanvasDrawing() => new CanvasDrawingScope(this);

        public class CanvasDrawingScope : IDisposable
        {
            private readonly Matrix4x4 previousGuiMatrix;
            private bool active;

            internal CanvasDrawingScope(NodeGraphView view)
            {
                previousGuiMatrix = GUI.matrix;
                active = true;
                GUI.matrix = view.canvasGuiMatrix;
                Handles.matrix = Matrix4x4.identity;
            }

            public void Dispose()
            {
                if (!active) return;
                Handles.matrix = Matrix4x4.identity;
                GUI.matrix = previousGuiMatrix;
                active = false;
            }
        }

        private static void DrawDebugOutline(Rect rect, Color color, bool dashed)
        {
            if (rect.width <= 0f || rect.height <= 0f) return;
            if (!dashed)
            {
                EditorGUI.DrawRect(new Rect(rect.xMin, rect.yMin, rect.width, 1f), color);
                EditorGUI.DrawRect(new Rect(rect.xMin, rect.yMax - 1f, rect.width, 1f), color);
                EditorGUI.DrawRect(new Rect(rect.xMin, rect.yMin, 1f, rect.height), color);
                EditorGUI.DrawRect(new Rect(rect.xMax - 1f, rect.yMin, 1f, rect.height), color);
                return;
            }
            const float dash = 6f;
            for (float x = rect.xMin; x < rect.xMax; x += dash * 2f)
            {
                float width = Mathf.Min(dash, rect.xMax - x);
                EditorGUI.DrawRect(new Rect(x, rect.yMin, width, 1f), color);
                EditorGUI.DrawRect(new Rect(x, rect.yMax - 1f, width, 1f), color);
            }
            for (float y = rect.yMin; y < rect.yMax; y += dash * 2f)
            {
                float height = Mathf.Min(dash, rect.yMax - y);
                EditorGUI.DrawRect(new Rect(rect.xMin, y, 1f, height), color);
                EditorGUI.DrawRect(new Rect(rect.xMax - 1f, y, 1f, height), color);
            }
        }

        private void RebuildNodeViews()
        {
            var previousDrawers = new Dictionary<int, INodeDrawer>(nodeDrawers);
            nodeDrawers.Clear();
            nodeOrder.RemoveAll(index => graph == null || index >= graph.NodeCount);
            if (graph == null || nodeDrawerFactory == null) return;
            for (int i = 0; i < graph.NodeCount; i++)
            {
                IGraphNodeData node = graph.GetNode(i);
                if (node == null) continue;
                previousDrawers.TryGetValue(i, out INodeDrawer previous);
                nodeDrawers.Add(i, CreateNodeDrawer(i, node, previous));
                if (!nodeOrder.Contains(i)) nodeOrder.Add(i);
            }
        }

        private INodeDrawer CreateNodeDrawer(int index, IGraphNodeData node, INodeDrawer previous)
        {
            GraphPortResolver.GetPorts(graph, index, ports);
            var nodePorts = new List<PortState>(ports);
            INodeDrawer drawer = nodeDrawerFactory.Create(this, node, index, nodePorts, visuals);
            if (drawer is InspectorNodeDrawer current && previous is InspectorNodeDrawer old &&
                ReferenceEquals(old.NodeData.model, node.model))
            {
                current.TakeBodyCacheFrom(old);
                if (selectedNodes.Contains(index))
                {
                    current.InvalidatePropertyLayout();
                    current.InvalidateBodyCapture();
                }
            }
            if (drawer is BaseNodeDrawer appearanceDrawer && graph is IGraphAppearanceStore appearance)
                appearanceDrawer.ApplyAppearance(AppearanceJson.Parse(appearance.GetNodeAppearance(index)));
            return drawer;
        }

        private void FrameAll(Vector2 canvasSize)
        {
            if (canvasSize.x <= 0f || canvasSize.y <= 0f) return;
            needsFraming = false;
            if (nodeDrawers.Count == 0) return;

            float minX = float.PositiveInfinity;
            float minY = float.PositiveInfinity;
            float maxX = float.NegativeInfinity;
            float maxY = float.NegativeInfinity;
            foreach (INodeDrawer nodeDrawer in nodeDrawers.Values)
            {
                minX = Mathf.Min(minX, nodeDrawer.Rect.xMin);
                minY = Mathf.Min(minY, nodeDrawer.Rect.yMin);
                maxX = Mathf.Max(maxX, nodeDrawer.Rect.xMax);
                maxY = Mathf.Max(maxY, nodeDrawer.Rect.yMax);
            }

            const float margin = 48f;
            float width = Mathf.Max(1f, maxX - minX);
            float height = Mathf.Max(1f, maxY - minY);
            float fitX = Mathf.Max(1f, canvasSize.x - margin * 2f) / width;
            float fitY = Mathf.Max(1f, canvasSize.y - margin * 2f) / height;
            Zoom = Mathf.Clamp(Mathf.Min(fitX, fitY), 0.15f, 1f);
            Pan = (canvasSize - new Vector2(width, height) * Zoom) * 0.5f -
                new Vector2(minX, minY) * Zoom;
        }

        public void DrawNodeBody(int index, Rect bodyRect)
        {
            IGraphNodeData node = graph?.GetNode(index);
            if (node != null) visuals?.DrawNodeBody(node, index, bodyRect);
        }

        public void RegisterPort(int node, string name, PortDirection direction, Rect rect,
            bool missing, string typeName)
        {
            var key = (node, name, direction);
            portRects[key] = rect;
            portTypes[key] = typeName;
            if (missing) missingPorts.Add(key);
        }

        public void StartConnection(int node, string output, Vector2 graphPosition)
        {
            connectingNode = node;
            connectingOutput = output;
            connectingFromInput = false;
            reconnecting = null;
            connectionDragButton = 0;
            connectionStartMouse = graphPosition * Zoom + Pan;
        }

        private void StartNewInputConnection(int node, string input, Vector2 graphPosition, int button)
        {
            connectingNode = node;
            connectingOutput = input;
            connectingFromInput = true;
            reconnecting = null;
            connectionDragButton = button;
            connectionStartMouse = graphPosition * Zoom + Pan;
        }

        private void StartReconnect(GraphConnection link, bool moveInput, int button)
        {
            reconnecting = link;
            selectedConnection = link;
            connectingNode = moveInput ? link.sourceNode : link.targetNode;
            connectingOutput = moveInput ? link.outputName : link.inputName;
            connectingFromInput = !moveInput;
            connectionDragButton = button;
            connectionStartMouse = CanvasMousePosition;
        }

        public bool BeginInputReconnect(int node, string input, Vector2 graphPosition)
        {
            if (graph?.Connections == null || actions == null) return false;
            IList<GraphConnection> connections = graph.Connections;
            for (int i = 0; i < connections.Count; i++)
            {
                GraphConnection connection = connections[i];
                if (connection == null) continue;
                if (connection.targetNode != node || connection.inputName != input) continue;
                StartReconnect(connection, true, 0);
                return true;
            }
            StartNewInputConnection(node, input, graphPosition, 0);
            return true;
        }

        public void CompleteConnection(int node, string input)
        {
            if (connectingNode < 0 || actions == null) return;
            actions.Connect(new GraphConnection(connectingNode, connectingOutput, node, input));
            connectingNode = -1;
            connectingOutput = null;
            Refresh();
        }

        private void MoveSelectedNodes(Vector2 delta, int alreadyMoved)
        {
            foreach (int index in selectedNodes)
            {
                if (index == alreadyMoved || !nodeDrawers.TryGetValue(index, out INodeDrawer selected)) continue;
                selected.Rect = new Rect(selected.Rect.position + delta, selected.Rect.size);
                actions?.MoveNode(index, selected.Rect.position);
            }
        }

        /// <summary>Query a registered socket in graph coordinates; node views own its rendering.</summary>
        public bool TryGetPortRect(int node, string name, PortDirection direction, out Rect rect) =>
            portRects.TryGetValue((node, name, direction), out rect);

        public bool TryGetPortOffset(int nodeIndex, string name, PortDirection direction, out Vector2 offset)
        {
            offset = default;
            if (!nodeDrawers.TryGetValue(nodeIndex, out INodeDrawer drawer) ||
                !(drawer is NodeDrawer visual)) return false;
            visual.UpdateLayout(visuals);
            visual.RegisterPortsForCulling(this, visuals);
            if (!TryGetPortRect(nodeIndex, name, direction, out Rect port)) return false;
            offset = port.center - drawer.Rect.position;
            return true;
        }

        private void DrawGrid(Rect rect)
        {
            if (GridSpacing <= 0f || Zoom <= 0f) return;
            float screenSpacing = GridSpacing * Zoom;
            int stride = screenSpacing < 8f ? Mathf.CeilToInt(8f / screenSpacing) : 1;
            float spacing = screenSpacing * stride;
            float left = (Pan.x % spacing + spacing) % spacing;
            float top = (Pan.y % spacing + spacing) % spacing;
            Color oldColor = Handles.color;
            Handles.matrix = Matrix4x4.identity;
            try
            {
                for (float x = left; x < rect.width; x += spacing)
                {
                    bool major = Mathf.RoundToInt((x - Pan.x) / screenSpacing) % Mathf.Max(1, GridMajorEvery) == 0;
                    Handles.color = major ? GridMajorColor : GridColor;
                    Handles.DrawAAPolyLine(GridLineWidth * (major ? 1.5f : 1f),
                        new Vector3(x, 0), new Vector3(x, rect.height));
                }
                for (float y = top; y < rect.height; y += spacing)
                {
                    bool major = Mathf.RoundToInt((y - Pan.y) / screenSpacing) % Mathf.Max(1, GridMajorEvery) == 0;
                    Handles.color = major ? GridMajorColor : GridColor;
                    Handles.DrawAAPolyLine(GridLineWidth * (major ? 1.5f : 1f),
                        new Vector3(0, y), new Vector3(rect.width, y));
                }
            }
            finally
            {
                Handles.color = oldColor;
                Handles.matrix = Matrix4x4.identity;
            }
        }

        private void DrawConnections()
        {
            IList<GraphConnection> connections = graph?.Connections;
            if (connections != null)
            {
                for (int i = 0; i < connections.Count; i++)
                {
                    GraphConnection c = connections[i];
                    if (c == null || reconnecting != null && c.Equals(reconnecting)) continue;
                    bool resolved = GraphPortResolver.TryResolve(graph, c, connectionPortScratch, out _);
                    if (!portRects.TryGetValue((c.sourceNode, c.outputName, PortDirection.Output), out Rect a) ||
                        !portRects.TryGetValue((c.targetNode, c.inputName, PortDirection.Input), out Rect b)) continue;
                    Color color = visuals?.GetConnectionColor(c, !resolved) ??
                        (resolved ? EditorStyles.label.normal.textColor : Color.red);
                    Vector2 start = a.center;
                    Vector2 end = b.center;
                    float tangent = (ConnectionDrawer?.Settings.TangentLength ?? 0f) / Zoom;
                    ConnectionDrawer?.Draw(new ConnectionDrawContext
                    {
                        Start = start, End = end, BeginColor = color, EndColor = color,
                        TangentLimit = tangent, Connection = c, Unresolved = !resolved, Graph = this
                    });
                }
            }
            if (connectingNode >= 0 && portRects.TryGetValue((connectingNode, connectingOutput,
                    connectingFromInput ? PortDirection.Input : PortDirection.Output), out Rect source))
            {
                Vector2 mouse = (CanvasMousePosition - Pan) / Zoom;
                if (TryGetCompatibleDropPort(mouse, out var snapPort))
                    mouse = portRects[snapPort].center;
                Vector2 start = source.center;
                ConnectionDrawer?.DrawPreview(start, mouse, connectingFromInput,
                    EditorStyles.label.normal.textColor, ConnectionDrawer.Settings.TangentLength / Zoom, this);
            }
            if (pendingConnectionNode >= 0 && portRects.TryGetValue((pendingConnectionNode,
                    pendingConnectionPort, pendingConnectionFromInput ? PortDirection.Input : PortDirection.Output),
                    out Rect pendingSource))
                ConnectionDrawer?.DrawPreview(pendingSource.center,
                    pendingConnectionEnd, pendingConnectionFromInput,
                    EditorStyles.label.normal.textColor, ConnectionDrawer.Settings.TangentLength / Zoom, this);
        }

        private void DrawSelectedConnection()
        {
            if (selectedConnection == null || graph == null ||
                !graph.Connections.Contains(selectedConnection) ||
                reconnecting != null && reconnecting.Equals(selectedConnection)) return;
            GraphConnection link = selectedConnection;
            if (!portRects.TryGetValue((link.sourceNode, link.outputName, PortDirection.Output), out Rect a) ||
                !portRects.TryGetValue((link.targetNode, link.inputName, PortDirection.Input), out Rect b)) return;
            ConnectionDrawer?.Draw(new ConnectionDrawContext
            {
                Start = a.center, End = b.center, BeginColor = SelectionColor,
                EndColor = SelectionColor, TangentLimit = ConnectionDrawer.Settings.TangentLength / Zoom,
                Connection = link, Selected = true, Graph = this
            });
        }

        private bool TryFindConnectionAt(Vector2 point, out GraphConnection found, int ignoredNode = -1)
        {
            found = null;
            if (graph == null || ConnectionDrawer?.PathAction == null) return false;
            float best = 8f / Zoom;
            foreach (GraphConnection link in graph.Connections)
            {
                if (link == null) continue;
                // Default or partially serialized records have no real endpoints and
                // must not intercept the empty-canvas picker.
                if (link.sourceNode < 0 || link.sourceNode >= graph.NodeCount ||
                    link.targetNode < 0 || link.targetNode >= graph.NodeCount ||
                    string.IsNullOrEmpty(link.outputName) || string.IsNullOrEmpty(link.inputName)) continue;
                if (link.sourceNode == ignoredNode || link.targetNode == ignoredNode) continue;
                if (!portRects.TryGetValue((link.sourceNode, link.outputName, PortDirection.Output), out Rect a) ||
                    !portRects.TryGetValue((link.targetNode, link.inputName, PortDirection.Input), out Rect b)) continue;
                Vector3[] path = ConnectionDrawer.PathAction(new ConnectionDrawContext
                {
                    Start = a.center, End = b.center,
                    TangentLimit = ConnectionDrawer.Settings.TangentLength / Zoom
                });
                if (path == null) continue;
                for (int i = 1; i < path.Length; i++)
                {
                    Vector2 start = path[i - 1], end = path[i];
                    Vector2 segment = end - start;
                    float t = segment.sqrMagnitude > 0f ?
                        Mathf.Clamp01(Vector2.Dot(point - start, segment) / segment.sqrMagnitude) : 0f;
                    float distance = Vector2.Distance(point, start + segment * t);
                    if (distance >= best) continue;
                    best = distance;
                    found = link;
                }
            }
            return found != null;
        }

        private bool TryFindClosestOutputConnection((int, string, PortDirection) port,
            Vector2 point, out GraphConnection found)
        {
            found = null;
            if (graph?.Connections == null || ConnectionDrawer?.PathAction == null ||
                !portRects.TryGetValue(port, out Rect output)) return false;
            float best = float.PositiveInfinity;
            bool matched = false;
            foreach (GraphConnection link in graph.Connections)
            {
                if (link == null) continue;
                if (link.sourceNode != port.Item1 || link.outputName != port.Item2 ||
                    !portRects.TryGetValue((link.targetNode, link.inputName, PortDirection.Input), out Rect input))
                    continue;
                Vector3[] path = ConnectionDrawer.PathAction(new ConnectionDrawContext
                {
                    Start = output.center, End = input.center,
                    TangentLimit = ConnectionDrawer.Settings.TangentLength / Zoom
                });
                if (path == null || path.Length < 2) continue;
                // Ignore the common socket point; compare the first visible part of
                // each spline, which is where the user's drag begins.
                for (int i = Mathf.Max(1, path.Length / 4); i < path.Length; i++)
                {
                    Vector2 start = path[i - 1], end = path[i];
                    Vector2 segment = end - start;
                    float t = segment.sqrMagnitude > 0f
                        ? Mathf.Clamp01(Vector2.Dot(point - start, segment) / segment.sqrMagnitude) : 0f;
                    float distance = (point - (start + segment * t)).sqrMagnitude;
                    if (distance >= best) continue;
                    best = distance;
                    found = link;
                    matched = true;
                }
            }
            return matched;
        }

        private void TryInsertNodeAtSpline(int nodeIndex, Vector2 point)
        {
            if (!TryFindConnectionAt(point, out GraphConnection old, nodeIndex)) return;
            // Unresolved links have placeholder sockets and no reliable type. Moving
            // a node across one must not turn its missing endpoints into new links.
            if (!GraphPortResolver.TryResolve(graph, old, out _)) return;
            var sourceKey = (old.sourceNode, old.outputName, PortDirection.Output);
            var targetKey = (old.targetNode, old.inputName, PortDirection.Input);
            if (missingPorts.Contains(sourceKey) || missingPorts.Contains(targetKey) ||
                !portTypes.TryGetValue(sourceKey, out string sourceType) ||
                !portTypes.TryGetValue(targetKey, out string targetType)) return;
            var nodePorts = new List<PortState>();
            GraphPortResolver.GetPorts(graph, nodeIndex, nodePorts);
            Port input = null, output = null;
            foreach (PortState state in nodePorts)
            {
                if (state.missing) continue;
                Port port = state.port;
                if (input == null && port.direction == PortDirection.Input &&
                    GraphPortResolver.ArePortTypesCompatible(graph, sourceType, port.typeName)) input = port;
                if (output == null && port.direction == PortDirection.Output &&
                    GraphPortResolver.ArePortTypesCompatible(graph, port.typeName, targetType)) output = port;
            }
            if (input == null) return;
            actions?.Disconnect(old);
            GraphConnection incoming = new GraphConnection(old.sourceNode, old.outputName, nodeIndex,
                input.name) { appearanceJson = old.appearanceJson };
            actions?.Connect(incoming);
            if (output != null)
            {
                GraphConnection outgoing = new GraphConnection(nodeIndex, output.name,
                    old.targetNode, old.inputName) { appearanceJson = old.appearanceJson };
                actions?.Connect(outgoing);
            }
            selectedConnection = null;
            Refresh();
        }

        private void HandleCanvasEvents(Rect rect)
        {
            Event evt = Event.current;
            Vector2 mouse = CanvasMousePosition;
            if (suppressNextContextClick && (evt.type == EventType.MouseDown ||
                evt.type == EventType.MouseDrag || evt.type == EventType.KeyDown))
                suppressNextContextClick = false;
            if (evt.type == EventType.MouseUp && pendingNodeDrag >= 0)
            {
                (actions as IGraphNodeMoveTransaction)?.EndNodeMove(pendingNodeDrag);
                pendingNodeDrag = -1;
            }
            if (evt.type == EventType.MouseUp && pendingSplineDrag != null && !rect.Contains(mouse))
            {
                pendingSplineDrag = null;
                evt.Use();
                return;
            }
            if (!rect.Contains(mouse)) return;
            Vector2 graphMouse = (mouse - Pan) / Zoom;
            bool overNode = IsOverNode(graphMouse);
            if (evt.type == EventType.MouseDown && evt.button == 0 && !overNode &&
                TryFindConnectionAt(graphMouse, out GraphConnection selected))
            {
                selectedConnection = selected;
                pendingSplineDrag = selected;
                splineDragStart = mouse;
                ClearSelection();
                evt.Use();
            }
            else if (evt.type == EventType.MouseDrag && pendingSplineDrag != null)
            {
                if (Vector2.Distance(mouse, splineDragStart) >= 4f)
                {
                    GraphConnection link = pendingSplineDrag;
                    pendingSplineDrag = null;
                    if (portRects.TryGetValue((link.sourceNode, link.outputName,
                        PortDirection.Output), out Rect output) &&
                        portRects.TryGetValue((link.targetNode, link.inputName,
                        PortDirection.Input), out Rect input))
                    {
                        Vector2 start = (splineDragStart - Pan) / Zoom;
                        bool moveInput = Vector2.Distance(start, input.center) <
                            Vector2.Distance(start, output.center);
                        StartReconnect(link, moveInput, 0);
                        connectionStartMouse = splineDragStart;
                        GUIUtility.hotControl = dragControl;
                    }
                }
                evt.Use();
            }
            else if (evt.type == EventType.MouseUp && pendingSplineDrag != null)
            {
                pendingSplineDrag = null;
                evt.Use();
            }
            else if (evt.type == EventType.MouseDown && evt.button == 0 && evt.clickCount == 2 && !overNode)
            {
                AddNodeRequested?.Invoke(graphMouse);
                evt.Use();
            }
            else if (evt.type == EventType.MouseDown && evt.button == 2)
            {
                panning = true;
                lastMouse = mouse;
                evt.Use();
            }
            else if (evt.type == EventType.MouseDrag && panning)
            {
                Pan += mouse - lastMouse;
                lastMouse = mouse;
                evt.Use();
            }
            else if (evt.type == EventType.MouseUp && panning)
            {
                panning = false;
                evt.Use();
            }
            else if (evt.type == EventType.ScrollWheel)
            {
                Vector2 graphPoint = (mouse - Pan) / Zoom;
                Zoom = Mathf.Clamp(Zoom * (evt.delta.y < 0f ? 1.1f : 0.9f), 0.25f, 3f);
                Pan = mouse - graphPoint * Zoom;
                evt.Use();
            }
            else if (evt.type == EventType.MouseDown && evt.button == 0 && GUIUtility.hotControl == 0)
            {
                int hit = FindNodeAt(graphMouse);
                if (hit >= 0)
                {
                    if (evt.clickCount == 2) NodeDoubleClicked?.Invoke(hit);
                    if (!selectedNodes.Contains(hit) || evt.shift || evt.control || evt.command)
                        SelectNode(hit, evt.shift || evt.control || evt.command);
                    pendingNodeDrag = hit;
                    nodeDragMoved = false;
                    lastMouse = mouse;
                    (actions as IGraphNodeMoveTransaction)?.BeginNodeMove(hit);
                    GUIUtility.hotControl = dragControl;
                    GUIUtility.keyboardControl = 0;
                    evt.Use();
                }
                else
                {
                    selectedConnection = null;
                    ClearSelection();
                }
            }
        }

        private void ShowNodeContextMenu(int nodeIndex)
        {
            var menu = new GenericMenu();
            if (actions is IGraphNodeEditActions edit)
            {
                menu.AddItem(new GUIContent("Duplicate"), false, () =>
                {
                    edit.DuplicateNodes(new[] { nodeIndex }, new Vector2(24f, 24f));
                    Refresh();
                });
                menu.AddItem(new GUIContent("Delete"), false, () =>
                {
                    edit.DeleteNodes(new[] { nodeIndex });
                    ClearSelection();
                    selectedConnection = null;
                    Refresh();
                });
            }
            else
            {
                menu.AddDisabledItem(new GUIContent("Duplicate"));
                menu.AddDisabledItem(new GUIContent("Delete"));
            }
            menu.AddItem(new GUIContent("Detach"), false, () =>
            {
                foreach (GraphConnection link in new List<GraphConnection>(graph.Connections))
                    if (link != null && (link.sourceNode == nodeIndex || link.targetNode == nodeIndex))
                        actions?.Disconnect(link);
                selectedConnection = null;
                Refresh();
            });
            menu.ShowAsContext();
        }

        public void RemoveConnection(GraphConnection link)
        {
            actions?.Disconnect(link);
            selectedConnection = null;
            Refresh();
        }

        private bool TryGetResizeCorner(Vector2 point, out int index, out ResizeCorner corner)
        {
            float reach = 10f / Mathf.Max(Zoom, 0.01f);
            float reachSquared = reach * reach;
            for (int order = nodeOrder.Count - 1; order >= 0; order--)
            {
                int candidate = nodeOrder[order];
                if (!nodeDrawers.TryGetValue(candidate, out INodeDrawer view) ||
                    !(view is BaseNodeDrawer drawer)) continue;
                Rect bounds = drawer.Rect;
                if (bounds.width <= 0f || bounds.height <= 0f) continue;

                bool canResize = drawer.Sizing.AllowHorizontalResize || drawer.Sizing.AllowVerticalResize;
                if (!canResize && !bounds.Contains(point)) continue;
                Vector2 topLeft = new Vector2(bounds.xMin, bounds.yMin);
                Vector2 topRight = new Vector2(bounds.xMax, bounds.yMin);
                Vector2 bottomLeft = new Vector2(bounds.xMin, bounds.yMax);
                Vector2 bottomRight = new Vector2(bounds.xMax, bounds.yMax);
                if ((point - topLeft).sqrMagnitude <= reachSquared) corner = ResizeCorner.TopLeft;
                else if ((point - topRight).sqrMagnitude <= reachSquared) corner = ResizeCorner.TopRight;
                else if ((point - bottomLeft).sqrMagnitude <= reachSquared) corner = ResizeCorner.BottomLeft;
                else if ((point - bottomRight).sqrMagnitude <= reachSquared) corner = ResizeCorner.BottomRight;
                else
                {
                    // A visible node owns the cursor anywhere inside its bounds, even if
                    // the cursor is near a resize corner belonging to a covered node.
                    if (bounds.Contains(point)) break;
                    continue;
                }
                if (!canResize)
                {
                    if (bounds.Contains(point)) break;
                    continue;
                }
                index = candidate;
                return true;
            }
            index = -1;
            corner = default;
            return false;
        }

        private void ResizeActiveNode(Vector2 mouse)
        {
            if (!(nodeDrawers[resizingNode] is BaseNodeDrawer drawer)) return;
            const float minimumWidth = 80f, minimumHeight = 48f;
            Vector2 delta = (mouse - resizeStartMouse) / Zoom;
            bool left = resizeCorner == ResizeCorner.TopLeft || resizeCorner == ResizeCorner.BottomLeft;
            bool top = resizeCorner == ResizeCorner.TopLeft || resizeCorner == ResizeCorner.TopRight;
            float xMin = resizeStartRect.xMin, xMax = resizeStartRect.xMax;
            float yMin = resizeStartRect.yMin, yMax = resizeStartRect.yMax;
            if (drawer.Sizing.AllowHorizontalResize)
            {
                if (left) xMin = Mathf.Min(xMin + delta.x, xMax - minimumWidth);
                else xMax = Mathf.Max(xMax + delta.x, xMin + minimumWidth);
            }
            if (drawer.Sizing.AllowVerticalResize)
            {
                if (top) yMin = Mathf.Min(yMin + delta.y, yMax - minimumHeight);
                else yMax = Mathf.Max(yMax + delta.y, yMin + minimumHeight);
            }
            Rect resized = Rect.MinMaxRect(xMin, yMin, xMax, yMax);
            if (resized == drawer.Rect) return;
            drawer.Resize(resized, drawer.Sizing.AllowHorizontalResize,
                drawer.Sizing.AllowVerticalResize);
            if (actions is IGraphNodeSizingActions sizing)
                sizing.ResizeNode(resizingNode, resized.position, resized.size,
                    drawer.Sizing.AllowHorizontalResize, drawer.Sizing.AllowVerticalResize);
            else if (resized.position != resizeStartRect.position)
                actions?.MoveNode(resizingNode, resized.position);
        }

        // Navigation is handled before fields receive events. Node drags start afterward,
        // so a text field or other control can consume its own mouse-down first.
        private void HandleNavigation(Rect rect)
        {
            dragControl = GUIUtility.GetControlID(FocusType.Passive);
            Event evt = Event.current;
            if (suppressNextContextClick && EditorApplication.timeSinceStartup > suppressContextUntil)
                suppressNextContextClick = false;
            if (suppressNextContextClick && evt.type == EventType.MouseDown && evt.button == 1)
            {
                suppressNextContextClick = false;
                evt.Use();
                return;
            }
            Vector2 mouse = CanvasMousePosition;
            Vector2 graphMouse = (mouse - Pan) / Zoom;
            if (evt.type == EventType.Repaint && rect.Contains(mouse) &&
                TryGetResizeCorner(graphMouse, out _, out ResizeCorner hovered))
                EditorGUIUtility.AddCursorRect(new Rect(mouse - Vector2.one * 10f,
                    Vector2.one * 20f), hovered == ResizeCorner.TopLeft ||
                    hovered == ResizeCorner.BottomRight ? MouseCursor.ResizeUpLeft : MouseCursor.ResizeUpRight);
            if (resizingNode >= 0)
            {
                if (evt.type == EventType.MouseDrag && GUIUtility.hotControl == dragControl)
                {
                    ResizeActiveNode(mouse);
                    // evt.Use(); 
                    return;
                }
                if (evt.type == EventType.MouseUp && evt.button == 0)
                {
                    (actions as IGraphNodeResizeTransaction)?.EndNodeResize(resizingNode);
                    resizingNode = -1;
                    GUIUtility.hotControl = 0;
                    evt.Use();
                    return;
                }
            }
            if (rightPort.HasValue && evt.type == EventType.MouseDrag)
            {
                if (Vector2.Distance(mouse, rightPortStart) >= 4f)
                {
                    var port = rightPort.Value;
                    rightPort = null;
                    if (port.Item3 == PortDirection.Input)
                        StartNewInputConnection(port.Item1, port.Item2, portRects[port].center, 1);
                    else
                    {
                        StartConnection(port.Item1, port.Item2, portRects[port].center);
                        connectionDragButton = 1;
                    }
                }
                // evt.Use();
                return;
            }
            if (rightPort.HasValue && evt.type == EventType.MouseUp && evt.button == 1)
            {
                var port = rightPort.Value;
                rightPort = null;
                GUIUtility.hotControl = 0;
                foreach (GraphConnection link in new List<GraphConnection>(graph.Connections))
                    if (link != null && (port.Item3 == PortDirection.Input
                        ? link.targetNode == port.Item1 && link.inputName == port.Item2
                        : link.sourceNode == port.Item1 && link.outputName == port.Item2))
                        actions?.Disconnect(link);
                selectedConnection = null;
                Refresh();
                evt.Use();
                return;
            }
            if (evt.type == EventType.MouseDown)
            {
                int clicked = FindNodeAt(graphMouse);
                if (TryGetPortAt(graphMouse, out var clickedPort)) clicked = clickedPort.Item1;
                if (evt.button == 0)
                {
                    if (textEditingNode >= 0 && textEditingNode != clicked)
                    {
                        if (nodeDrawers.TryGetValue(textEditingNode, out INodeDrawer oldDrawer) &&
                            oldDrawer is InspectorNodeDrawer)
                        {
                            focusReleaseNodes.Add(textEditingNode);
                            focusReleaseLayoutSeen.Remove(textEditingNode);
                        }
                        if (EditorGUIUtility.editingTextField)
                        {
                            // End the old text edit before another node handles it.
                            GUI.FocusControl(null);
                            GUIUtility.keyboardControl = 0;
                            GUIUtility.hotControl = 0;
                            EditorGUIUtility.editingTextField = false;
                        }
                    }
                    textEditingNode = clicked;
                    focusReleaseNodes.Remove(clicked);
                    focusReleaseLayoutSeen.Remove(clicked);
                }
                if (clicked >= 0)
                {
                    if (evt.button == 0) selectedConnection = null;
                    nodeOrder.Remove(clicked);
                    nodeOrder.Add(clicked);
                    if (evt.button == 0 && !selectedNodes.Contains(clicked))
                        SelectNode(clicked, evt.shift || evt.control || evt.command);
                }
            }
            if (evt.type == EventType.MouseDown && evt.button == 0 && rect.Contains(mouse) &&
                TryGetResizeCorner(graphMouse, out int cornerNode, out ResizeCorner corner))
            {
                resizingNode = cornerNode;
                resizeCorner = corner;
                resizeStartRect = nodeDrawers[cornerNode].Rect;
                resizeStartMouse = mouse;
                (actions as IGraphNodeResizeTransaction)?.BeginNodeResize(cornerNode);
                GUIUtility.hotControl = dragControl;
                GUIUtility.keyboardControl = 0;
                evt.Use();
                return;
            }
            if (evt.type == EventType.MouseDown && (evt.button == 0 || evt.button == 1) &&
                rect.Contains(mouse) &&
                TryGetPortAt(graphMouse, out var startPort))
            {
                if (!missingPorts.Contains(startPort))
                {
                    if (evt.button == 1)
                    {
                        rightPort = startPort;
                        rightPortStart = mouse;
                    }
                    else if (evt.shift)
                    {
                        if (startPort.Item3 == PortDirection.Input)
                            StartNewInputConnection(startPort.Item1, startPort.Item2,
                                portRects[startPort].center, 0);
                        else StartConnection(startPort.Item1, startPort.Item2,
                            portRects[startPort].center);
                    }
                    else if (startPort.Item3 == PortDirection.Input)
                        BeginInputReconnect(startPort.Item1, startPort.Item2, portRects[startPort].center);
                    else
                    {
                        if (TryFindClosestOutputConnection(startPort, graphMouse, out GraphConnection closest))
                            StartReconnect(closest, false, 0);
                        else StartConnection(startPort.Item1, startPort.Item2, portRects[startPort].center);
                    }
                    GUIUtility.hotControl = dragControl;
                    GUIUtility.keyboardControl = 0;
                }
                evt.Use();
                return;
            }
            // Unity emits ContextClick after the right-button MouseDown/MouseUp pair.
            // Opening the picker on MouseDown makes that trailing event land outside
            // the popup and immediately close it.
            if (evt.type == EventType.ContextClick && rect.Contains(mouse))
            {
                evt.Use();
                int node = FindNodeAt(graphMouse);
                if (node >= 0) ShowNodeContextMenu(node);
                else if (TryFindConnectionAt(graphMouse, out GraphConnection link))
                    ConnectionDrawer?.RightClickAction?.Invoke(this, link);
                else if (AddNodeRequested != null) AddNodeRequested.Invoke(graphMouse);
                else Debug.LogError("PdNodeGraph received a right-click on empty canvas, but no node-picker handler is registered.");
                return;
            }
            if (connectingNode >= 0)
            {
                if (evt.type == EventType.MouseDrag)
                {
                    evt.Use();
                    return;
                }
                if (evt.type == EventType.KeyDown && evt.keyCode == KeyCode.Escape)
                {
                    CancelConnectionDrag();
                    evt.Use();
                    return;
                }
                if (evt.type == EventType.MouseUp && evt.button == connectionDragButton)
                {
                    bool hit = TryGetCompatibleDropPort(graphMouse, out var endPort);
                    int bodyNode = FindNodeAt(graphMouse);
                    PortDirection startDirection = connectingFromInput ? PortDirection.Input : PortDirection.Output;
                    var startKey = (connectingNode, connectingOutput, startDirection);
                    if (hit && endPort.Item3 != startDirection && !missingPorts.Contains(endPort))
                    {
                        string a = portTypes[startKey];
                        string b = portTypes[endPort];
                        string outputType = connectingFromInput ? b : a;
                        string inputType = connectingFromInput ? a : b;
                        if (GraphPortResolver.ArePortTypesCompatible(graph, outputType, inputType))
                        {
                            GraphConnection link = connectingFromInput
                                ? new GraphConnection(endPort.Item1, endPort.Item2, connectingNode, connectingOutput)
                                : new GraphConnection(connectingNode, connectingOutput, endPort.Item1, endPort.Item2);
                            if (reconnecting != null) link.appearanceJson = reconnecting.appearanceJson;
                            if (reconnecting == null || !reconnecting.Equals(link))
                            {
                                if (reconnecting != null) actions?.Disconnect(reconnecting);
                                actions?.Connect(link);
                                selectedConnection = link;
                                Refresh();
                            }
                        }
                    }
                    else if (!hit && rect.Contains(mouse) &&
                        bodyNode >= 0 &&
                        bodyNode != connectingNode &&
                        nodeDrawers.TryGetValue(bodyNode, out INodeDrawer bodyView) &&
                        bodyView is BaseNodeDrawer bodyDrawer &&
                        bodyDrawer.CanAcceptConnectionDrop(startDirection, portTypes[startKey]))
                    {
                        string sourceType = portTypes[startKey];
                        int sourceNode = connectingNode;
                        string sourcePort = connectingOutput;
                        bool fromInput = connectingFromInput;
                        GraphConnection oldLink = reconnecting;
                        INodeGraph dropGraph = graph;
                        object sourceModel = graph.GetNode(sourceNode).model;
                        object targetModel = graph.GetNode(bodyNode).model;
                        CancelConnectionDrag();
                        evt.Use();
                        bodyDrawer.AcceptConnectionDrop(startDirection, sourceType, port =>
                        {
                            if (string.IsNullOrEmpty(port) || graph != dropGraph ||
                                sourceNode >= graph.NodeCount || bodyNode >= graph.NodeCount ||
                                !ReferenceEquals(graph.GetNode(sourceNode).model, sourceModel) ||
                                !ReferenceEquals(graph.GetNode(bodyNode).model, targetModel)) return;
                            if (graph is UnityEngine.Object asset) Undo.RecordObject(asset, "Connect nodes");
                            GraphPortResolver.RememberCurrentPorts(graph.GetNode(bodyNode));
                            GraphConnection link = fromInput
                                ? new GraphConnection(bodyNode, port, sourceNode, sourcePort)
                                : new GraphConnection(sourceNode, sourcePort, bodyNode, port);
                            if (oldLink != null) link.appearanceJson = oldLink.appearanceJson;
                            if (oldLink != null) actions?.Disconnect(oldLink);
                            actions?.Connect(link);
                            selectedConnection = link;
                            if (graph is UnityEngine.Object changedAsset) EditorUtility.SetDirty(changedAsset);
                            Refresh();
                        });
                        return;
                    }
                    else if (!hit && rect.Contains(mouse) && !IsOverNode(graphMouse) &&
                        Vector2.Distance(mouse, connectionStartMouse) >= 4f)
                    {
                        int sourceNode = connectingNode;
                        string output = connectingOutput;
                        bool fromInput = connectingFromInput;
                        GraphConnection oldLink = reconnecting;
                        CancelConnectionDrag();
                        pendingConnectionNode = sourceNode;
                        pendingConnectionPort = output;
                        pendingConnectionFromInput = fromInput;
                        pendingConnectionEnd = graphMouse;
                        pendingReconnect = oldLink;
                        evt.Use();
                        // PopupWindow.Show can exit OnGUI. Clear the drag before invoking the host.
                        ConnectionDropped?.Invoke(sourceNode, output, fromInput, graphMouse);
                        return;
                    }
                    CancelConnectionDrag();
                    evt.Use();
                    return;
                }
            }
            if (evt.type == EventType.MouseDrag && pendingNodeDrag >= 0 && GUIUtility.hotControl == dragControl)
            {
                Vector2 delta = (mouse - lastMouse) / Zoom;
                if (delta.sqrMagnitude > 0f) nodeDragMoved = true;
                lastMouse = mouse;
                foreach (int index in selectedNodes)
                    if (nodeDrawers.TryGetValue(index, out INodeDrawer nodeDrawer))
                    {
                        nodeDrawer.Rect = new Rect(nodeDrawer.Rect.position + delta, nodeDrawer.Rect.size);
                        actions?.MoveNode(index, nodeDrawer.Rect.position);
                    }
                // evt.Use();
            }
            else if (evt.type == EventType.MouseUp && pendingNodeDrag >= 0)
            {
                if (nodeDragMoved) TryInsertNodeAtSpline(pendingNodeDrag, graphMouse);
                (actions as IGraphNodeMoveTransaction)?.EndNodeMove(pendingNodeDrag);
                pendingNodeDrag = -1;
                nodeDragMoved = false;
                GUIUtility.hotControl = 0;
                //evt.Use(); no uses.. this fucks the main event
            }
            else if (evt.type == EventType.ScrollWheel && rect.Contains(mouse))
            {
                Vector2 point = (mouse - Pan) / Zoom;
                Zoom = Mathf.Clamp(Zoom * Mathf.Exp(-evt.delta.y * 0.035f), 0.15f, 3f);
                Pan = mouse - point * Zoom;
                evt.Use();
            }
        }

        private void CancelConnectionDrag()
        {
            connectingNode = -1;
            connectingOutput = null;
            reconnecting = null;
            connectingFromInput = false;
            GUIUtility.hotControl = 0;
        }

        private bool IsOverNode(Vector2 graphPosition)
        {
            foreach (INodeDrawer nodeDrawer in nodeDrawers.Values)
                if (nodeDrawer.Rect.Contains(graphPosition)) return true;
            return false;
        }

        private bool TryGetPortAt(Vector2 graphPosition, out (int, string, PortDirection) key)
        {
            for (int order = nodeOrder.Count - 1; order >= 0; order--)
            {
                int node = nodeOrder[order];
                foreach (KeyValuePair<(int, string, PortDirection), Rect> port in portRects)
                if (port.Key.Item1 == node && new Rect(port.Value.x - 4f, port.Value.y - 4f,
                    port.Value.width + 8f, port.Value.height + 8f).Contains(graphPosition))
                {
                    key = port.Key;
                    return true;
                }
                if (nodeDrawers.TryGetValue(node, out INodeDrawer view) && view.Rect.Contains(graphPosition)) break;
            }
            key = default;
            return false;
        }

        private bool TryGetCompatibleDropPort(Vector2 graphPosition,
            out (int, string, PortDirection) key)
        {
            key = default;
            PortDirection targetDirection = connectingFromInput
                ? PortDirection.Output : PortDirection.Input;
            if (!portTypes.TryGetValue((connectingNode, connectingOutput,
                connectingFromInput ? PortDirection.Input : PortDirection.Output), out string sourceType))
                return false;

            // The radius is measured on screen, so it feels the same at every zoom.
            float radius = Mathf.Max(0f, PortSnapDistance) / Zoom;
            float closest = radius * radius;
            int hoveredNode = FindNodeAt(graphPosition);
            bool found = false;
            foreach (var port in portRects)
            {
                var candidate = port.Key;
                if (candidate.Item3 != targetDirection || candidate.Item1 == connectingNode ||
                    hoveredNode >= 0 && hoveredNode != candidate.Item1 ||
                    missingPorts.Contains(candidate) ||
                    !portTypes.TryGetValue(candidate, out string targetType) ||
                    !(connectingFromInput
                        ? GraphPortResolver.ArePortTypesCompatible(graph, targetType, sourceType)
                        : GraphPortResolver.ArePortTypesCompatible(graph, sourceType, targetType))) continue;
                float distance = (graphPosition - port.Value.center).sqrMagnitude;
                if (distance > closest) continue;
                closest = distance;
                key = candidate;
                found = true;
            }
            return found;
        }

        private int FindNodeAt(Vector2 point)
        {
            for (int i = nodeOrder.Count - 1; i >= 0; i--)
                if (nodeDrawers.TryGetValue(nodeOrder[i], out INodeDrawer view) && view.Rect.Contains(point))
                    return nodeOrder[i];
            return -1;
        }

        public void FitAll() => needsFraming = true;

        public void ResetZoom()
        {
            Vector2 center = (canvasSize * 0.5f - Pan) / Zoom;
            Zoom = 1f;
            Pan = canvasSize * 0.5f - center;
        }

        public void CenterView()
        {
            Refresh();
            // Defer until the next canvas draw: Unity menu callbacks can run before the view's
            // current viewport size and node layout have been refreshed for this repaint.
            needsCentering = true;
        }

        private void CenterGraphInViewport()
        {
            if (nodeDrawers.Count == 0) { Pan = canvasSize * 0.5f; return; }
            Rect bounds = default;
            bool first = true;
            foreach (INodeDrawer view in nodeDrawers.Values)
            {
                if (first) { bounds = view.Rect; first = false; }
                else bounds = Rect.MinMaxRect(Mathf.Min(bounds.xMin, view.Rect.xMin),
                    Mathf.Min(bounds.yMin, view.Rect.yMin), Mathf.Max(bounds.xMax, view.Rect.xMax),
                    Mathf.Max(bounds.yMax, view.Rect.yMax));
            }
            Vector2 viewportCenter = new Vector2(canvasSize.x * 0.5f, canvasSize.y * 0.5f);
            Pan = viewportCenter - bounds.center * Zoom;
        }
    }
}
