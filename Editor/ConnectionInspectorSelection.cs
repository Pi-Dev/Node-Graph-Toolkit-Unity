using System;
using Newtonsoft.Json.Linq;
using PiDev.NodeGraph.Editor.Views;
using UnityEditor;
using UnityEngine;

namespace PiDev.NodeGraph.Editor
{
    public class ConnectionInspectorBinding
    {
        public UnityEngine.Object Owner;
        public Func<GraphConnection?> Connection;
        public Func<string> GetAppearance;
        public Action<string> SetAppearance;
        public ConnectionDrawerSettings Defaults;
        public Color DefaultColor;
        public Action<JObject, ConnectionDrawerSettings, Color> DrawAppearance;
        public Action Changed;
    }

    public class ConnectionInspectorSelection : ScriptableObject
    {
        [NonSerialized] public ConnectionInspectorBinding Binding;
    }

    [CustomEditor(typeof(ConnectionInspectorSelection))]
    public class ConnectionInspectorSelectionEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            ConnectionInspectorBinding binding = ((ConnectionInspectorSelection)target).Binding;
            GraphConnection? selected = binding?.Connection?.Invoke();
            if (binding?.Owner == null || !selected.HasValue)
            {
                EditorGUILayout.HelpBox("This connection is no longer available.", MessageType.Info);
                return;
            }
            GraphConnection connection = selected.Value;
            EditorGUILayout.LabelField($"{connection.sourceNode}.{connection.outputName} → " +
                $"{connection.targetNode}.{connection.inputName}");
            if (binding.SetAppearance == null || binding.Defaults == null) return;
            var values = AppearanceJson.Parse(binding.GetAppearance?.Invoke());
            EditorGUI.BeginChangeCheck();
            binding.DrawAppearance?.Invoke(values, binding.Defaults, binding.DefaultColor);
            if (!EditorGUI.EndChangeCheck()) return;
            Undo.RecordObject(binding.Owner, "Edit connection appearance");
            binding.SetAppearance(AppearanceJson.Save(values));
            EditorUtility.SetDirty(binding.Owner);
            binding.Changed?.Invoke();
        }
    }
}
