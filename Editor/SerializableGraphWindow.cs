using PiDev.NodeGraph.Views;
using System;
using System.Reflection;
using PiDev.NodeGraph.Editor.Views;
using UnityEditor;
using UnityEngine;

namespace PiDev.NodeGraph.Editor
{
    public abstract class SerializableGraphAssetInspector : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            DrawBeforeDefaultInspector();
            DrawGraphAssetProperties();
            DrawAfterDefaultInspector();
            serializedObject.ApplyModifiedProperties();
            if (GUILayout.Button(EditGraphButtonText)) OpenGraph();
        }

        private void DrawGraphAssetProperties()
        {
            SerializedProperty property = serializedObject.GetIterator();
            bool enterChildren = true;
            while (property.NextVisible(enterChildren))
            {
                enterChildren = false;
                if (property.depth == 0 && (property.name == "nodes" || property.name == "connections"))
                    continue;
                using (new EditorGUI.DisabledScope(property.propertyPath == "m_Script"))
                    EditorGUILayout.PropertyField(property, true);
            }
        }

        protected virtual string EditGraphButtonText => "Edit Graph";
        protected virtual void DrawBeforeDefaultInspector() { }
        protected virtual void DrawAfterDefaultInspector() { }
        protected abstract void OpenGraph();
    }

    /// <summary>Default Inspector nodes and selection Inspector for SerializableGraphAsset hosts.</summary>
    public abstract class SerializableGraphWindow : GraphWindowBase
    {
        protected override IGraphViewVisuals CreateVisuals(INodeGraph graph, NodeGraphView view) =>
            new SerializedNodeVisuals((SerializableGraphAsset)graph, view);

        protected override NodeInspectorBinding GetNodeInspectorBinding(INodeGraph graph, int index)
        {
            var asset = (SerializableGraphAsset)graph;
            IGraphNodeData node = graph.GetNode(index);
            object model = node.model;
            return new NodeInspectorBinding
            {
                Owner = asset, Title = node.title,
                DrawProperty = property =>
                {
                    int currentIndex = FindModel(asset, model);
                    Rect row = EditorGUILayout.GetControlRect(true, EditorGUI.GetPropertyHeight(property, true));
                    DrawInspectorProperty(row, property, model, asset, currentIndex);
                },
                DrawAdditional = () => DrawAdditionalResults(asset, model),
                PropertyPath = () => GetNodePropertyPath(asset, model),
                Changed = () => GraphPortResolver.RememberCurrentPorts(new NodeViewData
                {
                    model = model,
                    savedPorts = node.savedPorts
                })
            };
        }

        // Property paths are editor concerns; the runtime asset only exposes identity lookup.
        private static string GetNodePropertyPath(SerializableGraphAsset asset, object model)
        {
            int index = asset.FindNodeIndex(model);
            return index < 0 ? null : "nodes.Array.data[" + index + "].model";
        }

        private static int FindModel(SerializableGraphAsset asset, object model) => asset.FindNodeIndex(model);

        private static bool IsCalculatedField(object model, SerializedProperty property)
        {
            FieldInfo member = model.GetType().GetField(property.name);
            return AttributePortSource.IsResult(member);
        }

        private static bool IsHiddenField(object model, SerializedProperty property)
        {
            FieldInfo member = model.GetType().GetField(property.name);
            return member != null && member.IsDefined(typeof(HideInInspector), true);
        }

        // Node bodies show authored fields. Computed outputs are represented by sockets.
        private static void DrawNodeProperty(Rect row, SerializedProperty property, object model,
            SerializableGraphAsset asset, int index)
        {
            FieldInfo member = model.GetType().GetField(property.name);
            PortAttribute port = member?.GetCustomAttribute<PortAttribute>();
            string label = port?.Label ?? port?.Name ?? ObjectNames.NicifyVariableName(property.name);
            if (port?.Direction == PortDirection.Input && index >= 0)
            {
                string name = port.Name ?? member.Name;
                foreach (GraphConnection link in asset.Connections)
                    if (link != null && link.targetNode == index && link.inputName == name && GraphPortResolver.TryResolve(asset, link, out _))
                    {
                        string preview = asset.TryGetOutputValue(link.sourceNode, link.outputName, out object value)
                            ? Convert.ToString(value) : asset.GetNode(link.sourceNode).title + "." + link.outputName;
                        using (new EditorGUI.DisabledScope(true)) EditorGUI.TextField(row, label, preview);
                        return;
                    }
            }
            EditorGUI.PropertyField(row, property, new GUIContent(label), true);
        }

        // Selection Inspector adds computed values and their destinations, independently of the node body.
        private static void DrawInspectorProperty(Rect row, SerializedProperty property, object model,
            SerializableGraphAsset asset, int index)
        {
            FieldInfo member = model.GetType().GetField(property.name);
            var output = member?.GetCustomAttribute<OutputAttribute>();
            if (output != null && AttributePortSource.IsResult(member))
                DrawCalculatedPort(row, asset, index, output.Name ?? member.Name, output.Label ?? output.Name ?? member.Name);
            else DrawNodeProperty(row, property, model, asset, index);
        }

        private static void DrawCalculatedPort(Rect row, SerializableGraphAsset asset, int index, string port, string label)
        {
            string preview = asset.TryGetOutputValue(index, port, out object value) ? Convert.ToString(value) : "Not evaluated";
            foreach (GraphConnection link in asset.Connections)
                if (link != null && link.sourceNode == index && link.outputName == port && link.targetNode >= 0 && link.targetNode < asset.NodeCount)
                    preview += " -> " + asset.GetNode(link.targetNode).title + "." + link.inputName;
            using (new EditorGUI.DisabledScope(true)) EditorGUI.TextField(row, label, preview);
        }

        private static void DrawAdditionalResults(SerializableGraphAsset asset, object model)
        {
            int index = FindModel(asset, model);
            if (index < 0) return;
            var ports = new System.Collections.Generic.List<Port>();
            GraphPortResolver.GetCurrentPorts(model, ports);
            foreach (Port port in ports)
            {
                if (port.direction != PortDirection.Output || !port.isResult) continue;
                if (AttributePortSource.GetMember(model.GetType(), port.name, port.direction) is FieldInfo) continue;
                Rect row = EditorGUILayout.GetControlRect();
                DrawCalculatedPort(row, asset, index, port.name, port.label ?? port.name);
            }
        }

        private class SerializedNodeVisuals : IGraphViewVisuals, IGraphBodyPortLayout,
            IInspectorNodePropertySource, IDisposable
        {
            private readonly SerializableGraphAsset asset;
            private readonly NodeGraphView view;
            private readonly SerializedObject serializedGraph;
            private bool disposed;
            private bool refreshAfterTextEdit;

            public SerializedNodeVisuals(SerializableGraphAsset asset, NodeGraphView view)
            {
                this.asset = asset;
                this.view = view;
                serializedGraph = new SerializedObject(asset);
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                EditorApplication.delayCall -= RefreshView;
                EditorApplication.update -= RefreshWhenTextEditEnds;
                serializedGraph.Dispose();
            }

            private void RefreshView()
            {
                if (!disposed && asset != null) view.Refresh();
            }

            private void RequestRefresh()
            {
                EditorApplication.delayCall -= RefreshView;
                if (!EditorGUIUtility.editingTextField && !view.HasPendingFocusRelease)
                {
                    if (refreshAfterTextEdit)
                    {
                        EditorApplication.update -= RefreshWhenTextEditEnds;
                        refreshAfterTextEdit = false;
                    }
                    EditorApplication.delayCall += RefreshView;
                    return;
                }
                if (refreshAfterTextEdit) return;
                refreshAfterTextEdit = true;
                EditorApplication.update += RefreshWhenTextEditEnds;
            }

            private void RefreshWhenTextEditEnds()
            {
                if (!disposed && asset != null &&
                    (EditorGUIUtility.editingTextField || view.HasPendingFocusRelease)) return;
                EditorApplication.update -= RefreshWhenTextEditEnds;
                refreshAfterTextEdit = false;
                RefreshView();
            }

            public void DrawBackground(Rect canvas) { }

            public SerializedProperty GetNodeBodyRoot(int index)
            {
                if (asset == null || index < 0 || index >= asset.NodeCount) return null;
                serializedGraph.UpdateIfRequiredOrScript();
                string path = "nodes.Array.data[" + index + "].model";
                SerializedProperty property = serializedGraph.FindProperty(path);
                if (property != null) return property;

                SerializedProperty iterator = serializedGraph.GetIterator();
                bool enterChildren = true;
                while (iterator.Next(enterChildren))
                {
                    enterChildren = false;
                    if (iterator.propertyPath == path) return iterator.Copy();
                }
                return null;
            }

            public void DrawNodeProperty(Rect row, SerializedProperty property, IGraphNodeData node, int index) =>
                SerializableGraphWindow.DrawNodeProperty(row, property, node.model, asset, index);

            public void CommitNodeBody(int index)
            {
                serializedGraph.ApplyModifiedProperties();
                GraphPortResolver.RememberCurrentPorts(asset.GetNode(index));
                EditorUtility.SetDirty(asset);
                // Keep other drawers and RTs stable until the focused text field
                // releases its IMGUI control ID, then update ports and previews.
                RequestRefresh();
            }

            public float GetNodeBodyHeight(IGraphNodeData node, int index)
            {
                SerializedProperty element = GetNodeBodyRoot(index);
                if (element == null) return 18f;
                SerializedProperty field = element.Copy();
                SerializedProperty end = element.GetEndProperty();
                bool enter = true;
                float height = 0f;
                while (field.Next(enter))
                {
                    if (SerializedProperty.EqualContents(field, end) || field.depth <= element.depth) break;
                    enter = false;
                    if (!IsCalculatedField(node.model, field) && !IsHiddenField(node.model, field))
                        height += EditorGUI.GetPropertyHeight(field, true) + 4f;
                }
                return Mathf.Max(18f, height - 4f);
            }

            public bool TryGetPortRow(IGraphNodeData node, int index, Port port, out float offsetY)
            {
                SerializedProperty element = GetNodeBodyRoot(index);
                if (element == null) { offsetY = 0f; return false; }
                SerializedProperty field = element.Copy();
                SerializedProperty end = element.GetEndProperty();
                bool enter = true;
                offsetY = 0f;
                while (field.Next(enter))
                {
                    if (SerializedProperty.EqualContents(field, end) || field.depth <= element.depth) break;
                    enter = false;
                    if (IsCalculatedField(node.model, field) || IsHiddenField(node.model, field)) continue;
                    FieldInfo member = node.model.GetType().GetField(field.name);
                    PortAttribute attribute = member?.GetCustomAttribute<PortAttribute>();
                    if (attribute != null && attribute.Direction == port.direction &&
                        (attribute.Name ?? member.Name) == port.name) return true;
                    offsetY += EditorGUI.GetPropertyHeight(field, true) + 4f;
                }
                return false;
            }

            public void DrawNodeBody(IGraphNodeData node, int index, Rect bodyRect)
            {
                SerializedProperty element = GetNodeBodyRoot(index);
                if (element == null) return;
                SerializedProperty field = element.Copy();
                SerializedProperty end = element.GetEndProperty();
                bool enter = true;
                float y = bodyRect.y;
                EditorGUI.BeginChangeCheck();
                while (field.Next(enter))
                {
                    if (SerializedProperty.EqualContents(field, end) || field.depth <= element.depth) break;
                    enter = false;
                    if (IsCalculatedField(node.model, field) || IsHiddenField(node.model, field)) continue;
                    float width = bodyRect.width;
                    Rect row = new Rect(bodyRect.x, y, width, EditorGUI.GetPropertyHeight(field, true));
                    float oldWidth = EditorGUIUtility.labelWidth;
                    EditorGUIUtility.labelWidth = EditorStyles.label.CalcSize(new GUIContent(
                        ObjectNames.NicifyVariableName(field.name))).x + 8f;
                    SerializableGraphWindow.DrawNodeProperty(row, field, node.model, asset, index);
                    EditorGUIUtility.labelWidth = oldWidth;
                    y += row.height + 4f;
                }
                if (EditorGUI.EndChangeCheck())
                {
                    serializedGraph.ApplyModifiedProperties();
                    GraphPortResolver.RememberCurrentPorts(asset.GetNode(index));
                    EditorUtility.SetDirty(asset);
                    RequestRefresh();
                }
            }

            public Color GetConnectionColor(GraphConnection connection, bool unresolved) =>
                unresolved ? Color.red : EditorStyles.label.normal.textColor;
        }
    }
}
