using PiDev.NodeGraph.Views;
using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using PiDev.NodeGraph.Editor.Views;

namespace PiDev.NodeGraph.Editor
{
    /// <summary>An IMGUI editor window host with serialized per-window state.</summary>
    public abstract class GraphWindowBase : EditorWindow, IHasCustomMenu
    {
        private const string DomainReloadSessionKey = "PiDev.NodeGraph.DomainReload";

        static GraphWindowBase()
        {
            AssemblyReloadEvents.beforeAssemblyReload += MarkDomainReload;
        }

        [SerializeField] private UnityEngine.Object graphAsset;
        [SerializeField] private string lastGraphAssetGuid;
        [SerializeField] private bool debugRectsEnabled;
        [SerializeField] private Vector2 savedGraphPan;
        [SerializeField] private float savedGraphZoom = 1f;
        private ScriptableObject defaultGraph;
        private GraphEditorWidget widget;
        private IGraphViewVisuals visuals;
        private NodeInspectorSelection inspectorSelection;
        private ConnectionInspectorSelection connectionInspectorSelection;
        private GraphConnection inspectedConnection;
        private UnityEngine.Object boundOwner;

        protected abstract Type GraphAssetType { get; }
        protected abstract string WindowTitle { get; }
        protected abstract IGraphViewVisuals CreateVisuals(INodeGraph graph, NodeGraphView view);
        protected virtual bool ShowAssetControls => true;
        protected virtual ScriptableObject CreateDefaultGraph() => null;
        protected virtual GraphEditorWidget CreateWidget() => new GraphEditorWidget();
        protected virtual void AddActions(GraphEditorWidget graphWidget, INodeGraph graph) { }
        protected virtual NodeInspectorBinding GetNodeInspectorBinding(INodeGraph graph, int index) => null;

        public virtual void AddItemsToMenu(GenericMenu menu)
        {
            if (widget == null) return;
            menu.AddItem(new GUIContent("Reset Zoom"), false, () => { widget.View.ResetZoom(); Repaint(); });
            menu.AddItem(new GUIContent("Fit All"), false, () => { widget.View.FitAll(); Repaint(); });
            menu.AddItem(new GUIContent("Center View"), false, () => { widget.View.CenterView(); Repaint(); });
            menu.AddItem(new GUIContent("Debug/Draw Rect Boundaries"), debugRectsEnabled,
                () =>
                {
                    debugRectsEnabled = !debugRectsEnabled;
                    widget.View.DebugRectsEnabled = debugRectsEnabled;
                    Repaint();
                });
        }

        protected void OnEnable()
        {
            Undo.undoRedoPerformed += RefreshGraph;
            EditorApplication.projectChanged += CheckGraphLifetime;
            minSize = new Vector2(540, 380);
            bool domainReloaded = SessionState.GetBool(DomainReloadSessionKey, false);
            if (domainReloaded)
                EditorApplication.delayCall += ClearDomainReloadMarker;
            if (graphAsset == null && !string.IsNullOrEmpty(lastGraphAssetGuid))
            {
                string path = AssetDatabase.GUIDToAssetPath(lastGraphAssetGuid);
                if (!string.IsNullOrEmpty(path))
                    graphAsset = AssetDatabase.LoadAssetAtPath(path, GraphAssetType);
            }
            if (graphAsset != null && string.IsNullOrEmpty(lastGraphAssetGuid))
            {
                string path = AssetDatabase.GetAssetPath(graphAsset);
                if (!string.IsNullOrEmpty(path)) lastGraphAssetGuid = AssetDatabase.AssetPathToGUID(path);
            }
            RebuildWindow(domainReloaded);
        }

        protected void OnDisable()
        {
            Undo.undoRedoPerformed -= RefreshGraph;
            EditorApplication.projectChanged -= CheckGraphLifetime;
            DetachGraph();
            if (defaultGraph != null) UnityEngine.Object.DestroyImmediate(defaultGraph);
            defaultGraph = null;
        }

        public void OpenGraph(UnityEngine.Object asset)
        {
            if (asset != null && !GraphAssetType.IsInstanceOfType(asset)) return;
            graphAsset = asset;
            string assetPath = asset == null ? null : AssetDatabase.GetAssetPath(asset);
            lastGraphAssetGuid = string.IsNullOrEmpty(assetPath) ? null : AssetDatabase.AssetPathToGUID(assetPath);
            if (asset != null && defaultGraph != null)
            {
                UnityEngine.Object.DestroyImmediate(defaultGraph);
                defaultGraph = null;
            }
            RebuildWindow();
            Show();
            Focus();
        }

        protected void OnGUI()
        {
            // Debug.Log("Hc = " + GUIUtility.hotControl);

            Vector2 editorClipOrigin = GUIUtility.GUIToScreenPoint(Vector2.zero);
            GUI.EndClip();
            // Unity's initial EditorWindow clip begins below the dock tab. Restore
            // that offset when opening our graph clip in the unwrapped window space.
            Vector2 graphClipOffset = editorClipOrigin - GUIUtility.GUIToScreenPoint(Vector2.zero);
            try
            {
                CheckGraphLifetime();
                INodeGraph graph = GetLiveGraph();
                if (ShowAssetControls)
                {
                    EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
                    UnityEngine.Object selected = EditorGUILayout.ObjectField("Graph", graphAsset,
                        GraphAssetType, false, GUILayout.MinWidth(200f));
                    if (selected != graphAsset)
                    {
                        EditorGUILayout.EndHorizontal();
                        OpenGraph(selected);
                        return;
                    }
                    if (GUILayout.Button("New", EditorStyles.toolbarButton, GUILayout.Width(48f)))
                        CreateGraphAsset();
                    GUILayout.FlexibleSpace();
                    if (graph != null) AddActions(widget, graph);
                    EditorGUILayout.EndHorizontal();
                }

                Rect graphRect = GUILayoutUtility.GetRect(0f, position.width, 0f, position.height,
                    GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
                if (graph == null)
                {
                    EditorGUI.HelpBox(graphRect, "Select a graph asset or create one.", MessageType.Info);
                    return;
                }
                Rect graphClipRect = new Rect(graphRect.position + graphClipOffset, graphRect.size);
                GUI.BeginClip(graphClipRect);
                try
                {
                    if (widget == null)
                        throw new InvalidOperationException("GraphWindowBase has a live graph but no bound GraphEditorWidget.");
                    widget.Draw(new Rect(0f, 0f, graphRect.width, graphRect.height), graphClipRect.position);
                    savedGraphPan = widget.View.Pan;
                    savedGraphZoom = widget.View.Zoom;
                    UpdateConnectionInspector(graph);
                }
                finally
                {
                    GUI.EndClip();
                }
            }
            finally
            {
                GUI.BeginClip(new Rect(0f, 0f, position.width, position.height));
            }
        }

        private void RebuildWindow(bool preserveGraphView = false)
        {
            DetachGraph();
            titleContent = new GUIContent(WindowTitle);

            if (graphAsset == null && defaultGraph == null) defaultGraph = CreateDefaultGraph();
            INodeGraph graph = GetLiveGraph();
            if (graph == null)
            {
                widget = null;
                return;
            }

            widget = CreateWidget();
            widget.View.DebugRectsEnabled = debugRectsEnabled;
            boundOwner = graphAsset != null ? graphAsset : defaultGraph;
            widget.RepaintRequested = Repaint;
            visuals = CreateVisuals(graph, widget.View);
            widget.Bind(graph, graphAsset != null ? graphAsset : defaultGraph,
                graph as IGraphViewActions, graph as INodeCatalog, visuals, !preserveGraphView);
            if (preserveGraphView)
            {
                widget.View.Pan = savedGraphPan;
                widget.View.Zoom = savedGraphZoom;
            }
            widget.View.SelectionChanged += index => InspectNode(graph, index);
        }

        private static void MarkDomainReload() => SessionState.SetBool(DomainReloadSessionKey, true);

        private static void ClearDomainReloadMarker() => SessionState.SetBool(DomainReloadSessionKey, false);

        private void RefreshGraph()
        {
            CheckGraphLifetime();
            widget?.View.Refresh();
            Repaint();
        }

        private INodeGraph GetLiveGraph() => graphAsset != null ? graphAsset as INodeGraph :
            defaultGraph != null ? defaultGraph as INodeGraph : null;

        private void CheckGraphLifetime()
        {
            // Unity's destroyed objects remain non-null when held through an interface.
            if (ReferenceEquals(boundOwner, null) || boundOwner != null) return;
            DetachGraph();
            graphAsset = null;
            lastGraphAssetGuid = null;
            defaultGraph = null;
            Repaint();
        }

        private void DetachGraph()
        {
            widget?.Dispose();
            widget = null;
            if (inspectorSelection != null)
            {
                inspectorSelection.Binding = null;
                if (Selection.activeObject == inspectorSelection) Selection.activeObject = null;
                DestroyImmediate(inspectorSelection);
            }
            inspectorSelection = null;
            if (connectionInspectorSelection != null)
            {
                connectionInspectorSelection.Binding = null;
                if (Selection.activeObject == connectionInspectorSelection) Selection.activeObject = null;
                DestroyImmediate(connectionInspectorSelection);
            }
            connectionInspectorSelection = null;
            inspectedConnection = null;
            (visuals as IDisposable)?.Dispose();
            visuals = null;
            boundOwner = null;
        }

        private void InspectNode(INodeGraph graph, int index)
        {
            inspectedConnection = null;
            if (index < 0)
            {
                Selection.activeObject = graphAsset != null ? graphAsset : defaultGraph;
                return;
            }
            IGraphNodeData node = graph.GetNode(index);
            if (node?.model is UnityEngine.Object unityObject)
            {
                Selection.activeObject = unityObject;
                return;
            }
            NodeInspectorBinding binding = GetNodeInspectorBinding(graph, index);
            if (binding == null) return;
            if (inspectorSelection == null)
            {
                inspectorSelection = CreateInstance<NodeInspectorSelection>();
                inspectorSelection.hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSave;
            }
            Action changed = binding.Changed;
            binding.Changed = () =>
            {
                changed?.Invoke();
                widget?.View.RefreshNodeAndDownstream(index);
                Repaint();
            };
            if (graph is IGraphAppearanceStore && binding.DrawAppearance == null)
                binding.DrawAppearance = () => DrawNodeAppearance(graph, index);
            inspectorSelection.Binding = binding;
            inspectorSelection.name = binding.Title ?? node.title;
            Selection.activeObject = inspectorSelection;
        }

        private void DrawNodeAppearance(INodeGraph graph, int selectedIndex)
        {
            if (!(graph is IGraphAppearanceStore appearance) || boundOwner == null || widget == null) return;
            var indices = new List<int>();
            var records = new List<JObject>();
            foreach (int index in widget.View.SelectedNodes)
                if (index >= 0 && index < graph.NodeCount &&
                    widget.View.GetNodeDrawer(index) is BaseNodeDrawer)
                {
                    indices.Add(index);
                    records.Add(AppearanceJson.Parse(appearance.GetNodeAppearance(index)));
                }
            if (indices.Count == 0 && selectedIndex >= 0 && selectedIndex < graph.NodeCount)
            {
                indices.Add(selectedIndex);
                records.Add(AppearanceJson.Parse(appearance.GetNodeAppearance(selectedIndex)));
            }
            if (indices.Count == 0 || !(widget.View.GetNodeDrawer(indices[0]) is BaseNodeDrawer primary)) return;
            EditorGUI.BeginChangeCheck();
            primary.DrawVisualInspector(records);
            if (!EditorGUI.EndChangeCheck()) return;
            Undo.RecordObject(boundOwner, "Edit node appearance");
            for (int i = 0; i < indices.Count; i++)
            {
                appearance.SetNodeAppearance(indices[i], AppearanceJson.Save(records[i]));
                if (widget.View.GetNodeDrawer(indices[i]) is BaseNodeDrawer drawer)
                    drawer.ApplyAppearance(records[i]);
            }
            EditorUtility.SetDirty(boundOwner);
            Repaint();
        }

        private void UpdateConnectionInspector(INodeGraph graph)
        {
            GraphConnection selected = widget?.View.SelectedConnection;
            if (selected != null && !graph.Connections.Contains(selected)) selected = null;
            if (selected == null ? inspectedConnection == null : selected.Equals(inspectedConnection)) return;
            inspectedConnection = selected;
            if (selected == null)
            {
                if (Selection.activeObject == connectionInspectorSelection)
                {
                    bool foundNode = false;
                    foreach (int index in widget.View.SelectedNodes)
                    {
                        InspectNode(graph, index);
                        foundNode = true;
                        break;
                    }
                    if (!foundNode) Selection.activeObject = graphAsset != null ? graphAsset : defaultGraph;
                }
                return;
            }
            if (connectionInspectorSelection == null)
            {
                connectionInspectorSelection = CreateInstance<ConnectionInspectorSelection>();
                connectionInspectorSelection.hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSave;
            }
            GraphConnection link = selected;
            var appearance = graph as IGraphAppearanceStore;
            connectionInspectorSelection.Binding = new ConnectionInspectorBinding
            {
                Owner = boundOwner,
                Connection = () =>
                {
                    GraphConnection current = widget?.View.SelectedConnection;
                    return current != null && graph.Connections.Contains(current) ? current : null;
                },
                GetAppearance = appearance == null ? null : () => appearance.GetConnectionAppearance(link),
                SetAppearance = appearance == null ? null : json => appearance.SetConnectionAppearance(link, json),
                Defaults = widget.View.ConnectionDrawer?.Settings,
                DefaultColor = widget.View.GetConnectionDefaultColor(link),
                DrawAppearance = widget.View.ConnectionDrawer?.AppearanceInspectorAction,
                Changed = () => { widget.View.ConnectionDrawer?.ClearAppearanceCache(); Repaint(); }
            };
            connectionInspectorSelection.name = "Connection";
            Selection.activeObject = connectionInspectorSelection;
        }

        private void CreateGraphAsset()
        {
            string path = EditorUtility.SaveFilePanelInProject(
                "Create " + WindowTitle, WindowTitle.Replace(' ', '_'), "asset", "Choose a graph asset path.");
            if (string.IsNullOrEmpty(path)) return;
            var asset = ScriptableObject.CreateInstance(GraphAssetType);
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssets();
            Selection.activeObject = asset;
            OpenGraph(asset);
        }
    }
}
