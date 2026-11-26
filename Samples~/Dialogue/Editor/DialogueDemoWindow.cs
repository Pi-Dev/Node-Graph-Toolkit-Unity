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
    public class DialogueDemoWindow : SerializableGraphWindow
    {
        private const float ListRowHeight = 19f;
        private const float MultilineRowHeight = 56f;
        private const float ListGap = 4f;

        private DialogueDemoGraph dialogueGraph;

        protected override Type GraphAssetType => typeof(DialogueDemoGraph);
        protected override string WindowTitle => "Dialogue Graph Demo";
        protected override bool ShowAssetControls => false;

        protected override IGraphViewVisuals CreateVisuals(INodeGraph graph, NodeGraphView view)
        {
            dialogueGraph = (DialogueDemoGraph)graph;
            return base.CreateVisuals(graph, view);
        }

        protected override GraphEditorWidget CreateWidget()
        {
            var drawers = new InspectorNodeDrawerFactory();
            drawers.Settings.MinimumFieldWidth = 110f;
            drawers.ConfigureDrawer = drawer =>
            {
                object model = drawer.NodeData.model;
                if (model is DialogueDemoGraph.BeginNode)
                    drawer.Settings.MinimumFieldWidth = 210f;
                else if (model is DialogueDemoGraph.TextsNode)
                {
                    drawer.Settings.MinimumFieldWidth = 220f;
                    drawer.SetPropertyDrawer("character", (rect, property) => DrawNamePopup(rect, property, true));
                    SetListDrawer(drawer, "lines", true);
                }
                else if (model is DialogueDemoGraph.GetVariableNode)
                {
                    drawer.SetPropertyDrawer("variableName", (rect, property) => DrawNamePopup(rect, property, false));
                    SetListDrawer(drawer, "possibleValues");
                }
                else if (model is DialogueDemoGraph.SetVariableNode)
                    drawer.SetPropertyDrawer("variableName", (rect, property) => DrawNamePopup(rect, property, false));
                else if (model is DialogueDemoGraph.AskQuestionNode)
                {
                    drawer.Settings.MinimumFieldWidth = 210f;
                    drawer.SetPropertyDrawer("character", (rect, property) => DrawNamePopup(rect, property, true));
                    SetListDrawer(drawer, "answers");
                }
                else if (model is DialogueDemoGraph.FreeQuestionNode)
                {
                    drawer.Settings.MinimumFieldWidth = 200f;
                    drawer.SetPropertyDrawer("character", (rect, property) => DrawNamePopup(rect, property, true));
                }
            };
            return new GraphEditorWidget(nodeDrawers: drawers);
        }

        protected override NodeInspectorBinding GetNodeInspectorBinding(INodeGraph graph, int index)
        {
            NodeInspectorBinding binding = base.GetNodeInspectorBinding(graph, index);
            object model = graph.GetNode(index).model;
            Action<SerializedProperty> defaultDraw = binding.DrawProperty;
            binding.DrawProperty = property =>
            {
                bool character = (model is DialogueDemoGraph.TextsNode ||
                    model is DialogueDemoGraph.AskQuestionNode ||
                    model is DialogueDemoGraph.FreeQuestionNode) && property.name == "character";
                bool variable = (model is DialogueDemoGraph.GetVariableNode ||
                    model is DialogueDemoGraph.SetVariableNode) && property.name == "variableName";
                bool multiline = model is DialogueDemoGraph.TextsNode && property.name == "lines";
                bool list = !(model is DialogueDemoGraph.BeginNode) && property.isArray &&
                    property.propertyType != SerializedPropertyType.String;
                if (character || variable)
                {
                    Rect row = EditorGUILayout.GetControlRect();
                    DrawNamePopup(row, property, character);
                }
                else if (list)
                {
                    Rect row = EditorGUILayout.GetControlRect(true, StringListHeight(property, multiline));
                    DrawStringList(row, property, multiline);
                }
                else defaultDraw(property);
            };
            return binding;
        }

        protected override ScriptableObject CreateDefaultGraph()
        {
            var graph = ScriptableObject.CreateInstance<DialogueDemoGraph>();
            graph.hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSave;
            graph.SeedBegin();
            return graph;
        }

        [MenuItem("Window/Pi-Dev NodeGraph/Dialogue Demo")]
        public static void OpenWindow() => GetWindow<DialogueDemoWindow>(typeof(SceneView)).Show();

        public static void Open(DialogueDemoGraph asset) =>
            GetWindow<DialogueDemoWindow>(typeof(SceneView)).OpenGraph(asset);

        private static void SetListDrawer(InspectorNodeDrawer drawer, string name, bool multiline = false) =>
            drawer.SetPropertyDrawer(name, (rect, property) => DrawStringList(rect, property, multiline),
                property => StringListHeight(property, multiline));

        private static float StringListHeight(SerializedProperty property, bool multiline) =>
            ListRowHeight + ListGap + property.arraySize *
            ((multiline ? MultilineRowHeight : ListRowHeight) + ListGap);

        private static void DrawStringList(Rect rect, SerializedProperty property, bool multiline)
        {
            Rect heading = new Rect(rect.x, rect.y, rect.width - 44f, ListRowHeight);
            EditorGUI.LabelField(heading, property.displayName);
            Rect add = new Rect(rect.xMax - 42f, rect.y, 20f, ListRowHeight);
            if (GUI.Button(add, "+", EditorStyles.miniButton))
            {
                int index = property.arraySize++;
                property.GetArrayElementAtIndex(index).stringValue = "";
            }
            float y = rect.y + ListRowHeight + ListGap;
            float height = multiline ? MultilineRowHeight : ListRowHeight;
            for (int i = 0; i < property.arraySize; i++)
            {
                SerializedProperty item = property.GetArrayElementAtIndex(i);
                Rect field = new Rect(rect.x + 6f, y, rect.width - 28f, height);
                string edited = multiline ? EditorGUI.TextArea(field, item.stringValue) :
                    EditorGUI.TextField(field, item.stringValue);
                if (edited != item.stringValue) item.stringValue = edited;
                Rect remove = new Rect(rect.xMax - 20f, y, 20f, ListRowHeight);
                if (GUI.Button(remove, "×", EditorStyles.miniButton))
                {
                    property.DeleteArrayElementAtIndex(i);
                    break;
                }
                y += height + ListGap;
            }
        }

        private void DrawNamePopup(Rect rect, SerializedProperty property, bool characters)
        {
            var names = new List<string>();
            if (dialogueGraph != null)
            {
                if (characters) dialogueGraph.GetCharacterNames(names);
                else dialogueGraph.GetVariableNames(names);
            }
            string current = property.stringValue;
            bool missing = !string.IsNullOrEmpty(current) && !names.Contains(current);
            var choices = new string[names.Count + (missing ? 2 : 1)];
            choices[0] = "<None>";
            int offset = 1;
            if (missing) { choices[1] = "<Missing: " + current + ">"; offset = 2; }
            for (int i = 0; i < names.Count; i++) choices[i + offset] = names[i];
            int selected = missing ? 1 : Math.Max(0, names.IndexOf(current) + 1);
            int edited = EditorGUI.Popup(rect, property.displayName, selected, choices);
            if (edited == selected) return;
            property.stringValue = edited < offset ? "" : names[edited - offset];
        }
    }

    public static class DialogueDemoAssetOpen
    {
        [OnOpenAsset]
        public static bool OpenAsset(int instanceID, int line)
        {
            var asset = EditorUtility.InstanceIDToObject(instanceID) as DialogueDemoGraph;
            if (asset == null) return false;
            DialogueDemoWindow.Open(asset);
            return true;
        }
    }

    [CustomEditor(typeof(DialogueDemoHost))]
    public class DialogueDemoHostEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var host = (DialogueDemoHost)target;
            serializedObject.Update();
            SerializedProperty storage = serializedObject.FindProperty("storage");
            EditorGUILayout.PropertyField(storage, new GUIContent("Storage"));
            bool embedded = storage.enumValueIndex == (int)DialogueGraphStorage.Embedded;
            if (embedded)
            {
                SerializedProperty graph = serializedObject.FindProperty("graph");
                using (new EditorGUI.DisabledScope(true))
                    EditorGUILayout.PropertyField(graph, new GUIContent("Graph"));
            }
            else
            {
                SerializedProperty graph = serializedObject.FindProperty("externalGraph");
                EditorGUI.BeginChangeCheck();
                var selected = EditorGUILayout.ObjectField("Graph", graph.objectReferenceValue,
                    typeof(DialogueDemoGraph), false);
                if (EditorGUI.EndChangeCheck() && (selected == null || EditorUtility.IsPersistent(selected)))
                    graph.objectReferenceValue = selected;
            }
            serializedObject.ApplyModifiedProperties();

            using (new EditorGUI.DisabledScope(!embedded && host.Graph == null))
                if (!GUILayout.Button("Open Dialogue Graph")) return;
            bool created = embedded && host.Graph == null;
            if (created) Undo.RecordObject(host, "Create dialogue graph");
            DialogueDemoGraph dialogueGraph = host.EnsureGraph();
            if (created) EditorUtility.SetDirty(host);
            if (dialogueGraph != null) DialogueDemoWindow.Open(dialogueGraph);
        }
    }
}
