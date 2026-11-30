using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace PiDev.NodeGraph.Editor.Views
{
    // Appearance records contain only properties that differ from the drawer defaults.
    // No serialized appearance class is required by graph assets or custom hosts.
    public static class AppearanceJson
    {
        public static JObject Parse(string json) => string.IsNullOrEmpty(json) ? new JObject() : JObject.Parse(json);
        public static string Save(JObject values) => values.Count == 0 ? null : values.ToString(Formatting.None);

        public static void ApplyNode(JObject values, NodeDrawerSettings settings)
        {
            ApplyColor(values, "PanelTint", value => settings.PanelTint = value);
            ApplyColor(values, "SelectedTint", value => settings.SelectedTint = value);
            ApplyFloat(values, "CornerRadius", value => settings.CornerRadius = value);
            ApplyFloat(values, "BorderWidth", value =>
            {
                settings.BorderWidth = value;
                settings.SelectedBorderWidth = value;
            });
            ApplyBool(values, "DrawBorder", value => settings.DrawBorder = value);
            ApplyBool(values, "DrawDivider", value => settings.DrawDivider = value);
            ApplyColor(values, "PanelColor", value => settings.BackgroundColor = value);
            ApplyColor(values, "HeaderColor", value => settings.HeaderColor = value);
            ApplyColor(values, "BorderColor", value => settings.BorderColor = value);
            ApplyColor(values, "SelectedBorderColor", value => settings.SelectedBorderColor = value);
            ApplyColor(values, "GlowColor", value => settings.GlowColor = value);
            ApplyColor(values, "DefaultPortColor", value => settings.DefaultPortColor = value);
            ApplyColor(values, "SocketBorderColor", value => settings.SocketBorderColor = value);
        }

        public static void DrawNode(IReadOnlyList<JObject> records, NodeDrawerSettings defaults,
            Color selectionColor)
        {
            if (records.Count == 0) return;
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Appearance", EditorStyles.boldLabel);
            Color panel = defaults.BackgroundColor ?? (EditorGUIUtility.isProSkin
                ? new Color(0.28f, 0.28f, 0.28f, 0.7f) : new Color(0.82f, 0.82f, 0.82f, 0.7f));
            DrawColor(records, "PanelColor", "Panel", panel);
            Color header = defaults.HeaderColor ?? (EditorGUIUtility.isProSkin
                ? new Color(0.23f, 0.23f, 0.23f, 0.7f) : new Color(0.73f, 0.73f, 0.73f, 0.7f));
            DrawColor(records, "HeaderColor", "Header", header);
            DrawColor(records, "PanelTint", "Panel Tint", defaults.PanelTint ?? Color.clear);
            DrawColor(records, "SelectedTint", "Selected Tint", defaults.SelectedTint ??
                new Color(selectionColor.r, selectionColor.g, selectionColor.b, 0.18f));
            DrawFloat(records, "CornerRadius", "Corner Radius", defaults.CornerRadius);
            DrawFloat(records, "BorderWidth", "Border Width", defaults.BorderWidth);
            DrawColor(records, "BorderColor", "Border", defaults.BorderColor ??
                new Color(EditorStyles.label.normal.textColor.r,
                    EditorStyles.label.normal.textColor.g, EditorStyles.label.normal.textColor.b, 0.45f));
            DrawColor(records, "SelectedBorderColor", "Selected Border",
                defaults.SelectedBorderColor ?? selectionColor);
            DrawColor(records, "GlowColor", "Glow", defaults.GlowColor ??
                defaults.SelectionColor ?? selectionColor);
            DrawBool(records, "DrawBorder", "Draw Border", defaults.DrawBorder);
            DrawBool(records, "DrawDivider", "Draw Divider", defaults.DrawDivider);
            DrawColor(records, "DefaultPortColor", "Default Port", defaults.DefaultPortColor);
            DrawColor(records, "SocketBorderColor", "Socket Border", defaults.SocketBorderColor);
        }

        public static void DrawConnection(JObject values, ConnectionDrawerSettings defaults, Color defaultColor)
        {
            EditorGUILayout.LabelField("Appearance", EditorStyles.boldLabel);
            DrawColor(new[] { values }, "Color", "Color", defaultColor);
            DrawFloat(new[] { values }, "Width", "Thickness", defaults.Width);
        }

        public static Color? ReadColor(JObject values, string name)
        {
            if (!(values[name] is JArray components) || components.Count != 4) return null;
            return new Color(components[0].Value<float>(), components[1].Value<float>(),
                components[2].Value<float>(), components[3].Value<float>());
        }

        private static void ApplyFloat(JObject values, string name, System.Action<float> apply)
        {
            if (values[name] != null) apply(values[name].Value<float>());
        }

        private static void ApplyBool(JObject values, string name, System.Action<bool> apply)
        {
            if (values[name] != null) apply(values[name].Value<bool>());
        }

        private static void ApplyColor(JObject values, string name, System.Action<Color> apply)
        {
            Color? color = ReadColor(values, name);
            if (color.HasValue) apply(color.Value);
        }

        private static void DrawFloat(IReadOnlyList<JObject> records, string name, string label, float fallback)
        {
            float value = records[0][name]?.Value<float>() ?? fallback;
            bool mixed = false;
            for (int i = 1; i < records.Count; i++)
                if (!Mathf.Approximately(value, records[i][name]?.Value<float>() ?? fallback)) mixed = true;
            bool previousMixed = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = mixed;
            EditorGUI.BeginChangeCheck();
            float edited = EditorGUILayout.FloatField(label, value);
            bool changed = EditorGUI.EndChangeCheck();
            EditorGUI.showMixedValue = previousMixed;
            if (!changed) return;
            foreach (JObject record in records)
            {
                if (Mathf.Approximately(edited, fallback)) record.Remove(name);
                else record[name] = edited;
            }
        }

        private static void DrawBool(IReadOnlyList<JObject> records, string name, string label, bool fallback)
        {
            bool value = records[0][name]?.Value<bool>() ?? fallback;
            bool mixed = false;
            for (int i = 1; i < records.Count; i++)
                if (value != (records[i][name]?.Value<bool>() ?? fallback)) mixed = true;
            bool previousMixed = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = mixed;
            EditorGUI.BeginChangeCheck();
            bool edited = EditorGUILayout.Toggle(label, value);
            bool changed = EditorGUI.EndChangeCheck();
            EditorGUI.showMixedValue = previousMixed;
            if (!changed) return;
            foreach (JObject record in records)
            {
                if (edited == fallback) record.Remove(name);
                else record[name] = edited;
            }
        }

        private static void DrawColor(IReadOnlyList<JObject> records, string name, string label, Color fallback)
            => DrawColor(records, name, label, _ => fallback);

        private static void DrawColor(IReadOnlyList<JObject> records, string name, string label,
            System.Func<JObject, Color> fallback)
        {
            Color value = ReadColor(records[0], name) ?? fallback(records[0]);
            bool mixed = false;
            for (int i = 1; i < records.Count; i++)
                if (value != (ReadColor(records[i], name) ?? fallback(records[i]))) mixed = true;
            bool previousMixed = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = mixed;
            EditorGUI.BeginChangeCheck();
            Color edited = EditorGUILayout.ColorField(label, value);
            bool changed = EditorGUI.EndChangeCheck();
            EditorGUI.showMixedValue = previousMixed;
            if (!changed) return;
            foreach (JObject record in records)
            {
                if (edited == fallback(record)) record.Remove(name);
                else record[name] = new JArray(edited.r, edited.g, edited.b, edited.a);
            }
        }
    }
}
