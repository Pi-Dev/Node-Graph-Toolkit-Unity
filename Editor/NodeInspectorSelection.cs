using System;
using UnityEditor;
using UnityEngine;

namespace PiDev.NodeGraph.Editor
{
    // The host provides the serialized owner and resolves the path from model identity.
    // A path resolver avoids inspecting a different node after the array is reordered.
    public class NodeInspectorBinding
    {
        public UnityEngine.Object Owner;
        public string Title;
        public Func<string> PropertyPath;
        public Action Changed;
        public Action<SerializedProperty> DrawProperty;
        public Action DrawAdditional;
        public Action DrawAppearance;
    }

    public class NodeInspectorSelection : ScriptableObject
    {
        [NonSerialized] public NodeInspectorBinding Binding;
    }

    [CustomEditor(typeof(NodeInspectorSelection))]
    public class NodeInspectorSelectionEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var selection = (NodeInspectorSelection)target;
            NodeInspectorBinding binding = selection.Binding;
            if (binding?.Owner == null)
            {
                EditorGUILayout.HelpBox("This node is no longer available.", MessageType.Info);
                return;
            }
            string path = binding.PropertyPath?.Invoke();
            if (string.IsNullOrEmpty(path))
            {
                EditorGUILayout.HelpBox("This node is no longer available.", MessageType.Info);
                return;
            }
            using (var owner = new SerializedObject(binding.Owner))
            {
                owner.Update();
                SerializedProperty property = owner.FindProperty(path);
                if (property == null)
                    throw new InvalidOperationException("Node Inspector property does not exist: " + path);
                SerializedProperty field = property.Copy();
                SerializedProperty end = property.GetEndProperty();
                bool enter = true;
                while (field.NextVisible(enter) && !SerializedProperty.EqualContents(field, end))
                {
                    enter = false;
                    if (binding.DrawProperty != null) binding.DrawProperty(field);
                    else EditorGUILayout.PropertyField(field, true);
                }
                binding.DrawAdditional?.Invoke();
                if (owner.ApplyModifiedProperties()) binding.Changed?.Invoke();
            }
            binding.DrawAppearance?.Invoke();
        }
    }
}
