using System;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEngine;
using PiDev.NodeGraph.Editor;
using PiDev.NodeGraph.Editor.Views;

namespace PiDev.NodeGraph.Demos
{
    public class DemoGraphWindow : SerializableGraphWindow
    {
        protected override Type GraphAssetType => typeof(DemoGraphAsset);
        protected override string WindowTitle => "NodeGraph Demo";
        protected override bool ShowAssetControls => false;

        protected override GraphEditorWidget CreateWidget()
        {
            var drawers = new InspectorNodeDrawerFactory
            {
                ConfigureDrawer = drawer =>
                {
                    if (drawer.NodeData.model is DemoGraphAsset.FormulaNode)
                        drawer.SetPropertyDrawer("expression", (rect, property) =>
                        {
                            string controlName = "FormulaExpression-" + drawer.Index;
                            GUI.SetNextControlName(controlName);
                            string edited = EditorGUI.TextField(rect, property.stringValue);
                            if (edited != property.stringValue) property.stringValue = edited;
                            if (string.IsNullOrEmpty(property.stringValue) &&
                                GUI.GetNameOfFocusedControl() != controlName &&
                                Event.current.type == EventType.Repaint)
                            {
                                var placeholder = new GUIStyle(EditorStyles.label);
                                Color color = placeholder.normal.textColor;
                                color.a *= 0.55f;
                                placeholder.normal.textColor = color;
                                placeholder.padding.left = 4;
                                GUI.Label(rect, "Expr, e.g. A+3*B", placeholder);
                            }
                        });
                }
            };
            return new GraphEditorWidget(nodeDrawers: drawers);
        }

        protected override ScriptableObject CreateDefaultGraph()
        {
            var graph = ScriptableObject.CreateInstance<DemoGraphAsset>();
            graph.hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSave;
            graph.SeedDemo();
            return graph;
        }

        [MenuItem("Window/Pi-Dev NodeGraph/Demo")]
        public static void OpenWindow() => GetWindow<DemoGraphWindow>(typeof(SceneView)).Show();

        public static void Open(DemoGraphAsset asset) =>
            GetWindow<DemoGraphWindow>(typeof(SceneView)).OpenGraph(asset);

    }

    public static class DemoGraphAssetOpen
    {
        [OnOpenAsset]
        public static bool OpenAsset(int instanceID, int line)
        {
            var asset = EditorUtility.InstanceIDToObject(instanceID) as DemoGraphAsset;
            if (asset == null) return false;
            DemoGraphWindow.Open(asset);
            return true;
        }
    }
}
