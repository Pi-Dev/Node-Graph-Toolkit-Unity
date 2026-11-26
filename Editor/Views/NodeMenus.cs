using System.Collections.Generic;
using System;
using UnityEditor;
using UnityEngine;

namespace PiDev.NodeGraph.Editor.Views
{
    internal class NodeSearchPopup : PopupWindowContent
    {
        private readonly List<GraphNodeType> entries;
        private readonly List<GraphNodeType> matches = new List<GraphNodeType>();
        private readonly Action<GraphNodeType> choose;
        private readonly Action<bool> closed;
        private string query = "";
        private Vector2 scroll;
        private int selected;
        private bool focusSearch = true;
        private bool chosen;
        private bool escaped;
        public bool WasChosen => chosen;

        public NodeSearchPopup(IEnumerable<GraphNodeType> entries, Action<GraphNodeType> choose, Action<bool> closed)
        {
            this.entries = new List<GraphNodeType>(entries);
            this.choose = choose;
            this.closed = closed;
        }

        public override void OnClose() => closed?.Invoke(!chosen && !escaped);

        public override Vector2 GetWindowSize() => new Vector2(300f, 330f);

        public override void OnGUI(Rect rect)
        {
            Event evt = Event.current;
            if (evt.type == EventType.KeyDown && evt.keyCode == KeyCode.Escape)
            {
                escaped = true;
                evt.Use();
                editorWindow.Close();
                return;
            }
            GUILayout.BeginHorizontal(EditorStyles.toolbar);
            GUI.SetNextControlName("NodeSearch");
            EditorGUI.BeginChangeCheck();
            query = GUILayout.TextField(query, EditorStyles.toolbarSearchField);
            if (EditorGUI.EndChangeCheck()) { selected = 0; scroll = Vector2.zero; }
            GUILayout.EndHorizontal();
            if (focusSearch && Event.current.type == EventType.Repaint)
            {
                GUI.FocusControl("NodeSearch");
                focusSearch = false;
            }
            matches.Clear();
            foreach (GraphNodeType entry in entries)
            {
                string text = entry.category + "/" + (entry.label ?? entry.typeName);
                if (text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) matches.Add(entry);
            }
            if (evt.type == EventType.KeyDown)
            {
                if (evt.keyCode == KeyCode.Escape) { escaped = true; editorWindow.Close(); evt.Use(); }
                else if (matches.Count > 0 && (evt.keyCode == KeyCode.DownArrow || evt.keyCode == KeyCode.UpArrow))
                {
                    selected = (selected + (evt.keyCode == KeyCode.DownArrow ? 1 : matches.Count - 1)) % matches.Count;
                    scroll.y = Mathf.Max(0f, selected * 24f - 240f);
                    evt.Use();
                }
                else if (matches.Count > 0 && evt.keyCode == KeyCode.Return)
                {
                    GraphNodeType entry = matches[selected];
                    chosen = true;
                    choose(entry);
                    editorWindow.Close();
                    evt.Use();
                }
            }
            scroll = GUILayout.BeginScrollView(scroll);
            for (int i = 0; i < matches.Count; i++)
            {
                GraphNodeType entry = matches[i];
                Rect row = GUILayoutUtility.GetRect(0f, 24f, GUILayout.ExpandWidth(true));
                if (i == selected)
                {
                    Color highlight = GUI.skin.settings.selectionColor;
                    EditorGUI.DrawRect(row, highlight);
                }
                string label = string.IsNullOrEmpty(entry.category) ? entry.label : entry.category + "/" + entry.label;
                GUI.Label(new Rect(row.x + 8f, row.y, row.width - 16f, row.height), label ?? entry.typeName);
                if (evt.type == EventType.MouseMove && row.Contains(evt.mousePosition)) selected = i;
                if (evt.type == EventType.MouseDown && evt.button == 0 && row.Contains(evt.mousePosition))
                {
                    chosen = true;
                    choose(entry);
                    editorWindow.Close();
                    evt.Use();
                }
            }
            if (matches.Count == 0) GUILayout.Label("No matching nodes", EditorStyles.centeredGreyMiniLabel);
            GUILayout.EndScrollView();
            if (evt.type == EventType.MouseMove || evt.type == EventType.KeyDown) editorWindow.Repaint();
        }
    }

    // Hosts may replace this service without changing the graph or canvas.
    public interface INodeMenu
    {
        void Open(GraphEditorWidget host, Vector2 viewPosition, IReadOnlyList<GraphNodeType> types);
    }

    public class SearchNodeMenu : INodeMenu
    {
        public virtual void Open(GraphEditorWidget host, Vector2 viewPosition,
            IReadOnlyList<GraphNodeType> types) => host.OpenSearchAt(viewPosition);
    }

    public class NativeNodeMenu : INodeMenu
    {
        public virtual void Open(GraphEditorWidget host, Vector2 viewPosition,
            IReadOnlyList<GraphNodeType> types)
        {
            var menu = new GenericMenu();
            Vector2 graphPosition = viewPosition;
            for (int i = 0; i < types.Count; i++)
            {
                GraphNodeType entry = types[i];
                string path = string.IsNullOrEmpty(entry.category) ? entry.label :
                    entry.category + "/" + entry.label;
                menu.AddItem(new GUIContent(path), false, () => host.CreateNode(entry, graphPosition));
            }
            menu.ShowAsContext();
        }
    }
}
