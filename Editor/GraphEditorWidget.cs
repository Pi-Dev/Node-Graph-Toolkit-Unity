using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using PiDev.NodeGraph.Editor.Views;

namespace PiDev.NodeGraph.Editor
{
    /// <summary>IMGUI graph canvas, picker and editor interactions.</summary>
    public class GraphEditorWidget : IDisposable
    {
        private readonly NodeGraphView view;
        private readonly List<GraphNodeType> available = new List<GraphNodeType>();
        private readonly List<GraphNodeType> menuEntries = new List<GraphNodeType>();
        private EditorGraphActions actions;
        private INodeMenu nodeMenu;
        private INodeDrawerFactory nodeDrawerFactory;
        private INodeGraph graph;
        private IGraphViewVisuals currentVisuals;
        private int pendingSource = -1;
        private string pendingOutput;
        private bool pendingFromInput;
        private GraphConnection pendingReconnect;
        private Vector2 canvasSize;
        private NodeSearchPopup searchPopup;
        private NodeSearchPopup pendingSearchPopup;
        private Vector2 pendingSearchScreenPosition;
        private PopupWindowContent customPopup;
        private PopupWindowContent pendingCustomPopup;
        private Vector2 pendingCustomPopupScreenPosition;
        private bool awaitingPortChoice;
        private Vector2 pickerScreenPosition;
        private GenericMenu pendingPortMenu;
        private Vector2 popupScreenPosition;
        private GenericMenu pendingPopupMenu;
        private bool disposed;

        public NodeGraphView View => view;
        public Action RepaintRequested { get; set; }

        public GraphEditorWidget(NodeGraphView graphView = null, INodeMenu menu = null,
            INodeDrawerFactory nodeDrawers = null)
        {
            view = graphView ?? new NodeGraphView();
            nodeMenu = menu ?? new SearchNodeMenu();
            nodeDrawerFactory = nodeDrawers ?? new InspectorNodeDrawerFactory();
            view.QueuePopupAtScreenPosition = QueuePopupAtScreenPosition;
            view.AddNodeRequested += position => OpenMenu(position);
            view.ConnectionDropped += (source, output, fromInput, position) =>
            {
                pendingSource = source;
                pendingOutput = output;
                pendingFromInput = fromInput;
                pendingReconnect = view.PendingReconnect;
                OpenMenu(position, true);
            };
        }

        public void Draw(Rect rect, Vector2 clipOrigin = default)
        {
            if (disposed) return;
            EventType eventType = Event.current.type;
            if (awaitingPortChoice && (eventType == EventType.MouseDown ||
                eventType == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape))
            {
                awaitingPortChoice = false;
                CancelPendingCreation();
                if (eventType == EventType.MouseDown && Event.current.button == 1)
                    view.SuppressNextContextClick();
            }
            Vector2 canvasMousePosition = Event.current.mousePosition - rect.position;
            view.MouseScreenPosition = GUIUtility.GUIToScreenPoint(Event.current.mousePosition);
            view.CanvasOrigin = rect.position;
            view.GuiClipOrigin = clipOrigin;
            Matrix4x4 oldMatrix = GUI.matrix;
            GUI.matrix = oldMatrix * Matrix4x4.Translate(rect.position);
            try
            {
                Rect local = new Rect(0f, 0f, rect.width, rect.height);
                canvasSize = local.size;
                view.GridColor = EditorGUIUtility.isProSkin
                    ? new Color(1f, 1f, 1f, 0.06f) : new Color(0f, 0f, 0f, 0.09f);
                view.GridMajorColor = EditorGUIUtility.isProSkin
                    ? new Color(1f, 1f, 1f, 0.13f) : new Color(0f, 0f, 0f, 0.18f);
                view.Draw(local, canvasMousePosition);
                HandleKeyboard();
            }
            finally { GUI.matrix = oldMatrix; }
            if (pendingPortMenu != null && eventType == EventType.Repaint)
            {
                GenericMenu menu = pendingPortMenu;
                pendingPortMenu = null;
                menu.DropDown(new Rect(GUIUtility.ScreenToGUIPoint(pickerScreenPosition), Vector2.zero));
            }
            if (pendingPopupMenu != null && eventType == EventType.Repaint)
            {
                GenericMenu menu = pendingPopupMenu;
                pendingPopupMenu = null;
                menu.DropDown(new Rect(GUIUtility.ScreenToGUIPoint(popupScreenPosition), Vector2.zero));
            }
            if (pendingSearchPopup != null && eventType == EventType.Repaint)
            {
                NodeSearchPopup popup = pendingSearchPopup;
                pendingSearchPopup = null;
                if (ReferenceEquals(searchPopup, popup))
                    PopupWindow.Show(new Rect(GUIUtility.ScreenToGUIPoint(pendingSearchScreenPosition),
                        Vector2.zero), popup);
            }
            if (pendingCustomPopup != null && eventType == EventType.Repaint)
            {
                PopupWindowContent popup = pendingCustomPopup;
                pendingCustomPopup = null;
                if (ReferenceEquals(customPopup, popup))
                    PopupWindow.Show(new Rect(GUIUtility.ScreenToGUIPoint(pendingCustomPopupScreenPosition),
                        Vector2.zero), popup);
            }
            if (eventType == EventType.MouseDown || eventType == EventType.MouseDrag ||
                eventType == EventType.MouseUp || eventType == EventType.ScrollWheel ||
                eventType == EventType.KeyDown || eventType == EventType.MouseMove)
                RepaintRequested?.Invoke();
        }

        private void HandleKeyboard()
        {
            Event evt = Event.current;
            if (evt.type != EventType.KeyDown) return;
            bool fieldFocused = GUIUtility.keyboardControl != 0;
            if (!fieldFocused && evt.control && evt.keyCode == KeyCode.Space)
            {
                OpenMenu((canvasSize * 0.5f - view.Pan) / view.Zoom);
                evt.Use();
            }
            else if (!fieldFocused && (evt.keyCode == KeyCode.Delete || evt.keyCode == KeyCode.Backspace) && view.SelectedNodes.Count > 0)
            {
                actions?.DeleteNodes(view.SelectedNodes);
                view.ClearSelection();
                view.Refresh();
                evt.Use();
            }
            else if (!fieldFocused && evt.control && evt.keyCode == KeyCode.D && view.SelectedNodes.Count > 0)
            {
                actions?.DuplicateNodes(view.SelectedNodes, new Vector2(24f, 24f));
                view.Refresh();
                evt.Use();
            }
        }

        private void QueuePopupAtScreenPosition(GenericMenu menu, Vector2 screenPosition)
        {
            pendingPopupMenu = menu;
            popupScreenPosition = screenPosition;
            RepaintRequested?.Invoke();
        }

        public void Bind(INodeGraph graph, UnityEngine.Object undoTarget,
            IGraphViewActions graphActions, INodeCatalog catalog, IGraphViewVisuals visuals = null,
            bool frameAll = true)
        {
            NodeSearchPopup previousPopup = searchPopup;
            searchPopup = null;
            pendingSearchPopup = null;
            if (previousPopup?.editorWindow != null) previousPopup.editorWindow.Close();
            PopupWindowContent previousCustomPopup = customPopup;
            customPopup = null;
            pendingCustomPopup = null;
            if (previousCustomPopup?.editorWindow != null) previousCustomPopup.editorWindow.Close();
            pendingPopupMenu = null;
            this.graph = graph;
            currentVisuals = visuals;
            pendingSource = -1;
            pendingOutput = null;
            pendingFromInput = false;
            pendingReconnect = null;
            awaitingPortChoice = false;
            pendingPortMenu = null;
            view.ClearPendingConnection();
            actions = graphActions == null ? null : new EditorGraphActions(graphActions, undoTarget, graph);
            available.Clear();
            if (catalog == null)
                Debug.LogError("PdNodeGraph graph was bound without an INodeCatalog; the node picker cannot populate.");
            else catalog.GetNodeTypes(available);
            available.Sort((a, b) => string.Compare(a.category + "/" + a.label,
                b.category + "/" + b.label, StringComparison.OrdinalIgnoreCase));
            view.Bind(graph, actions, visuals, nodeDrawerFactory, frameAll);
            RepaintRequested?.Invoke();
        }

        public INodeMenu NodeMenu { get => nodeMenu; set => nodeMenu = value ?? new SearchNodeMenu(); }
        public INodeDrawerFactory NodeDrawers
        {
            get => nodeDrawerFactory;
            set
            {
                nodeDrawerFactory = value ?? new InspectorNodeDrawerFactory();
                if (graph != null) view.Bind(graph, actions, currentVisuals, nodeDrawerFactory);
            }
        }

        public void OpenMenu(Vector2 graphPosition, bool fromConnection = false)
        {
            if (disposed)
            {
                Debug.LogError("PdNodeGraph cannot open the node picker because its GraphEditorWidget is disposed.");
                return;
            }
            if (graph == null || actions == null || nodeMenu == null)
            {
                Debug.LogError("PdNodeGraph cannot open the node picker: " +
                    $"graph={(graph != null)}, actions={(actions != null)}, menu={(nodeMenu != null)}.");
                return;
            }
            if (searchPopup?.editorWindow != null)
            {
                NodeSearchPopup previous = searchPopup;
                searchPopup = null;
                if (ReferenceEquals(pendingSearchPopup, previous)) pendingSearchPopup = null;
                previous.editorWindow.Close();
            }
            if (!fromConnection) CancelPendingCreation();
            menuEntries.Clear();
            string outputType = null;
            if (pendingSource >= 0 && graph != null && pendingSource < graph.NodeCount)
            {
                var scratch = new List<PortState>();
                GraphPortResolver.GetPorts(graph, pendingSource, scratch);
                foreach (PortState port in scratch)
                    if (port != null && port.port != null &&
                        port.port.direction == (pendingFromInput ? PortDirection.Input : PortDirection.Output) &&
                        port.port.name == pendingOutput)
                    { outputType = port.port.typeName; break; }
            }
            foreach (GraphNodeType type in available)
            {
                if (type == null) continue;
                if (pendingSource >= 0 && graph is INodeTypePortCatalog catalog)
                {
                    var typePorts = new List<Port>();
                    catalog.GetPortsForType(type.typeName, typePorts);
                    bool compatible = false;
                    foreach (Port port in typePorts)
                    {
                        if (port == null) continue;
                        if (port.direction != (pendingFromInput ? PortDirection.Output : PortDirection.Input))
                            continue;
                        bool portCompatible = pendingFromInput
                            ? GraphPortResolver.ArePortTypesCompatible(graph, port.typeName, outputType)
                            : GraphPortResolver.ArePortTypesCompatible(graph, outputType, port.typeName);
                        if (!portCompatible) continue;
                        compatible = true;
                        break;
                    }
                    if (!compatible) continue;
                }
                menuEntries.Add(type);
            }
            if (menuEntries.Count == 0)
            {
                if (!fromConnection)
                    Debug.LogError("PdNodeGraph cannot open the node picker because its catalog returned no available node types. " +
                        $"Graph type: {graph.GetType().FullName}; catalog entries: {available.Count}.");
                CancelPendingCreation();
                return;
            }
            if (Event.current == null)
                throw new InvalidOperationException("PdNodeGraph node-picker requests must originate from an active GUI event.");
            pickerScreenPosition = GUIUtility.GUIToScreenPoint(Event.current.mousePosition);
            nodeMenu.Open(this, graphPosition, menuEntries);
        }

        public void OpenSearch() => OpenMenu((canvasSize * 0.5f - view.Pan) / view.Zoom);

        public void OpenSearchAt(Vector2 graphPosition) => OpenSearchAt(graphPosition, menuEntries);

        public void OpenSearchAt(Vector2 graphPosition, IReadOnlyList<GraphNodeType> entries)
        {
            if (actions == null || entries == null || entries.Count == 0) return;
            Vector2 anchor = GUIUtility.GUIToScreenPoint(Event.current.mousePosition);
            NodeSearchPopup popup = null;
            popup = new NodeSearchPopup(entries, type => CreateNode(type, graphPosition), outsideClick =>
            {
                if (!ReferenceEquals(searchPopup, popup)) return;
                bool chosen = popup.WasChosen;
                searchPopup = null;
                if (ReferenceEquals(pendingSearchPopup, popup)) pendingSearchPopup = null;
                if (outsideClick) view.SuppressNextContextClick();
                if (!chosen) CancelPendingCreation();
            });
            searchPopup = popup;
            pendingSearchPopup = popup;
            pendingSearchScreenPosition = anchor;
            RepaintRequested?.Invoke();
        }

        public void OpenPopupAtMouse(PopupWindowContent popup)
        {
            if (disposed)
            {
                Debug.LogError("PdNodeGraph cannot show a custom node picker because its GraphEditorWidget is disposed.");
                return;
            }
            if (popup == null)
                throw new ArgumentNullException(nameof(popup), "PdNodeGraph custom node picker content cannot be null.");
            if (Event.current == null)
                throw new InvalidOperationException("PdNodeGraph custom node pickers must open during an active GUI event.");
            PopupWindowContent previousPopup = customPopup;
            customPopup = popup;
            pendingCustomPopup = popup;
            pendingCustomPopupScreenPosition = GUIUtility.GUIToScreenPoint(Event.current.mousePosition);
            if (previousPopup != null && previousPopup.editorWindow != null)
                previousPopup.editorWindow.Close();
            RepaintRequested?.Invoke();
        }

        public void CancelNodeCreation() => CancelPendingCreation();

        private void CancelPendingCreation()
        {
            pendingPortMenu = null;
            pendingSource = -1;
            pendingOutput = null;
            pendingFromInput = false;
            pendingReconnect = null;
            view.ClearPendingConnection();
            RepaintRequested?.Invoke();
        }

        public void CreateNode(GraphNodeType type, Vector2 graphPosition)
        {
            if (disposed || type == null) return;
            // Node selection happens in the picker window. Its mouse position is
            // the anchor for the port menu, which opens after that window closes.
            if (Event.current != null)
                pickerScreenPosition = GUIUtility.GUIToScreenPoint(Event.current.mousePosition);
            int sourceNode = pendingSource;
            string sourcePort = pendingOutput;
            bool fromInput = pendingFromInput;
            GraphConnection oldLink = pendingReconnect;
            int index = graph?.NodeCount ?? 0;
            actions?.CreateNode(type.typeName, graphPosition);
            view.Refresh(); // THIS REBUILDS EVERYTHING! This is not how we code!
            if (graph == null || index >= graph.NodeCount || sourceNode < 0)
            {
                CancelPendingCreation();
                RepaintRequested?.Invoke();
                return;
            }
            var ports = new List<PortState>();
            GraphPortResolver.GetPorts(graph, index, ports);
            string requiredType = null;
            var existingPorts = new List<PortState>();
            GraphPortResolver.GetPorts(graph, sourceNode, existingPorts);
            foreach (PortState existing in existingPorts)
                if (existing != null && existing.port != null && existing.port.name == sourcePort && existing.port.direction ==
                    (fromInput ? PortDirection.Input : PortDirection.Output))
                { requiredType = existing.port.typeName; break; }
            var compatiblePorts = new List<Port>();
            foreach (PortState port in ports)
            {
                if (port == null || port.port == null) continue;
                if (port.missing || port.port.direction !=
                    (fromInput ? PortDirection.Output : PortDirection.Input)) continue;
                bool portCompatible = fromInput
                    ? GraphPortResolver.ArePortTypesCompatible(graph, port.port.typeName, requiredType)
                    : GraphPortResolver.ArePortTypesCompatible(graph, requiredType, port.port.typeName);
                if (portCompatible) compatiblePorts.Add(port.port);
            }
            Port defaultPort = null;
            int defaultPortCount = 0;
            foreach (Port port in compatiblePorts)
                if (port != null && port.defaultConnection)
                {
                    defaultPort = port;
                    defaultPortCount++;
                }
            if (compatiblePorts.Count == 1 || defaultPortCount == 1)
            {
                Port selectedPort = compatiblePorts.Count == 1 ? compatiblePorts[0] : defaultPort;
                CancelPendingCreation();
                ConnectCreatedNode(index, selectedPort, sourceNode, sourcePort, fromInput,
                    graphPosition, oldLink);
            }
            else if (compatiblePorts.Count > 1)
            {
                INodeGraph createdIn = graph;
                EditorApplication.delayCall += () =>
                {
                    if (disposed || graph != createdIn || index >= graph.NodeCount)
                    { CancelPendingCreation(); return; }
                    var menu = new GenericMenu();
                    foreach (Port port in compatiblePorts)
                    {
                        if (port == null) continue;
                        Port choice = port;
                        menu.AddItem(new GUIContent(choice.label ?? choice.name), false,
                            () => ConnectCreatedNode(index, choice, sourceNode, sourcePort,
                                fromInput, graphPosition, oldLink));
                    }
                    awaitingPortChoice = true;
                    // GenericMenu.DropDown converts a window-local rect to screen space.
                    // Open during this window's next OnGUI, after the search popup closes.
                    pendingPortMenu = menu;
                    RepaintRequested?.Invoke();
                };
            }
            else CancelPendingCreation();
            RepaintRequested?.Invoke();
        }

        private void ConnectCreatedNode(int index, Port port, int sourceNode, string sourcePort,
            bool fromInput, Vector2 graphPosition, GraphConnection oldLink)
        {
            if (disposed || graph == null || index >= graph.NodeCount || sourceNode >= graph.NodeCount)
            { awaitingPortChoice = false; CancelPendingCreation(); return; }
            awaitingPortChoice = false;
            if (view.TryGetPortOffset(index, port.name, port.direction, out Vector2 offset))
                actions.MoveNode(index, graphPosition - offset);
            if (oldLink != null) actions.Disconnect(oldLink);
            GraphConnection connection = fromInput
                ? new GraphConnection(index, port.name, sourceNode, sourcePort)
                : new GraphConnection(sourceNode, sourcePort, index, port.name);
            if (oldLink != null) connection.appearanceJson = oldLink.appearanceJson;
            actions.Connect(connection);
            view.Refresh();
            CancelPendingCreation();
            RepaintRequested?.Invoke();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            NodeSearchPopup previousPopup = searchPopup;
            searchPopup = null;
            pendingSearchPopup = null;
            if (previousPopup?.editorWindow != null) previousPopup.editorWindow.Close();
            PopupWindowContent previousCustomPopup = customPopup;
            customPopup = null;
            pendingCustomPopup = null;
            if (previousCustomPopup?.editorWindow != null) previousCustomPopup.editorWindow.Close();
            pendingSource = -1;
            pendingOutput = null;
            pendingReconnect = null;
            awaitingPortChoice = false;
            pendingPortMenu = null;
            pendingPopupMenu = null;
            view.QueuePopupAtScreenPosition = null;
            view.Detach();
            graph = null;
            actions = null;
            currentVisuals = null;
            available.Clear();
            menuEntries.Clear();
            RepaintRequested = null;
        }

        private class EditorGraphActions : IGraphViewActions, IGraphNodeMoveTransaction,
            IGraphNodeEditActions, IGraphNodeTitleActions, IGraphNodeSizingActions,
            IGraphNodeResizeTransaction
        {
            private readonly IGraphViewActions target;
            private readonly UnityEngine.Object undoTarget;
            private readonly INodeGraph graph;
            private bool moving;
            private bool resizing;

            public EditorGraphActions(IGraphViewActions target, UnityEngine.Object undoTarget, INodeGraph graph)
            { this.target = target; this.undoTarget = undoTarget; this.graph = graph; }

            public void BeginNodeMove(int index)
            {
                if (undoTarget != null) Undo.RecordObject(undoTarget, "Move node");
                moving = true;
            }
            public void EndNodeMove(int index) => moving = false;
            public void BeginNodeResize(int index)
            {
                if (undoTarget != null) Undo.RecordObject(undoTarget, "Resize node");
                resizing = true;
            }
            public void EndNodeResize(int index) => resizing = false;
            public void InitializeNodeSize(int index, Vector2 size)
            {
                if (target is IGraphNodeSizingActions sizing) sizing.InitializeNodeSize(index, size);
            }
            public void ResizeNode(int index, Vector2 position, Vector2 size,
                bool horizontal, bool vertical)
            {
                if (!resizing && undoTarget != null) Undo.RecordObject(undoTarget, "Resize node");
                if (target is IGraphNodeSizingActions sizing)
                    sizing.ResizeNode(index, position, size, horizontal, vertical);
                else target.MoveNode(index, position);
                Dirty();
            }
            public void MoveNode(int index, Vector2 position)
            {
                if (!moving && undoTarget != null) Undo.RecordObject(undoTarget, "Move node");
                target.MoveNode(index, position);
                Dirty();
            }
            public void SetNodeTitle(int index, string title)
            {
                if (!(target is IGraphNodeTitleActions titles)) return;
                if (undoTarget != null) Undo.RecordObject(undoTarget, "Rename node");
                titles.SetNodeTitle(index, title);
                Dirty();
            }
            public void Connect(GraphConnection connection)
            {
                if (connection == null) return;
                if (undoTarget != null) Undo.RecordObject(undoTarget, "Connect nodes");
                // Inputs declare their capacity; outputs may fan out freely.
                if (graph != null)
                {
                    int capacity = GraphPortResolver.GetInputCapacity(graph, connection.targetNode,
                        connection.inputName);
                    if (capacity > 0 && !graph.Connections.Contains(connection))
                    {
                        var occupants = new List<GraphConnection>();
                        foreach (GraphConnection old in graph.Connections)
                            if (old != null && old.targetNode == connection.targetNode &&
                                old.inputName == connection.inputName) occupants.Add(old);
                        for (int i = 0; i <= occupants.Count - capacity; i++)
                            target.Disconnect(occupants[i]);
                    }
                }
                target.Connect(connection);
                Dirty();
            }
            public void Disconnect(GraphConnection connection)
            {
                if (undoTarget != null) Undo.RecordObject(undoTarget, "Disconnect nodes");
                target.Disconnect(connection);
                Dirty();
            }
            public void CreateNode(string typeName, Vector2 position)
            {
                if (undoTarget != null) Undo.RecordObject(undoTarget, "Create node");
                target.CreateNode(typeName, position);
                Dirty();
            }
            public void DeleteNodes(IReadOnlyCollection<int> indices)
            {
                if (!(target is IGraphNodeEditActions edit)) return;
                if (undoTarget != null) Undo.RecordObject(undoTarget, "Delete nodes");
                edit.DeleteNodes(indices);
                Dirty();
            }
            public void DuplicateNodes(IReadOnlyCollection<int> indices, Vector2 offset)
            {
                if (!(target is IGraphNodeEditActions edit)) return;
                if (undoTarget != null) Undo.RecordObject(undoTarget, "Duplicate nodes");
                edit.DuplicateNodes(indices, offset);
                Dirty();
            }
            private void Dirty()
            {
                if (undoTarget != null) EditorUtility.SetDirty(undoTarget);
            }
        }
    }
}
