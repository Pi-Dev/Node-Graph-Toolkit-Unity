using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace PiDev.NodeGraph.Editor.Views
{
    /// <summary>Path coordinates use graph units under the canvas transform. Null endpoint colors inherit the caller's theme color.</summary>
    public class ConnectionDrawerSettings
    {
        // Main stroke and output-to-input color gradient. Null colors preserve host-provided colors.
        public float Width = 2f;
        public Color? BeginColor;
        public Color? EndColor;
        // Path sampling and handle limits. Increase Segments for longer custom curves.
        public int Segments = 40;
        public float TangentLength = 60f;
        public float TangentDistanceRatio = 0.45f;
        public float StraightDistance = 18f;
        // Glow is painted behind the main stroke and may use a separate endpoint gradient.
        public bool GlowEnabled;
        public float GlowWidth = 10f;
        public int GlowLayers = 6;
        public float GlowOpacity = 0.06f;
        public Color? GlowBeginColor;
        public Color? GlowEndColor;
    }

    /// <summary>One request, in graph coordinates. Preview colors still run from output toward input.</summary>
    public class ConnectionDrawContext
    {
        public Vector2 Start, End;
        public Color BeginColor, EndColor;
        public float TangentLimit;
        public bool IsPreview, FromInput, Selected;
        public NodeGraphView Graph;
        public GraphConnection Connection;
        public bool Unresolved;
        public float? WidthOverride;

        public ConnectionDrawContext Copy() => new ConnectionDrawContext
        {
            Start = Start, End = End, BeginColor = BeginColor, EndColor = EndColor,
            TangentLimit = TangentLimit, IsPreview = IsPreview, FromInput = FromInput,
            Selected = Selected, Graph = Graph, Connection = Connection,
            Unresolved = Unresolved, WidthOverride = WidthOverride
        };
    }

    /// <summary>
    /// Configurable noodle renderer. Replace DrawAction for complete control, PathAction for geometry,
    /// or StrokeAction for painting. Defaults are assigned in the constructor; no subclass is needed.
    /// Callbacks run during Repaint in graph coordinates under the canvas's GUI.matrix.
    /// A custom callback owns any GUI/Handles state it changes and must restore that state.
    /// </summary>
    public class ConnectionDrawer
    {
        public ConnectionDrawerSettings Settings { get; }
        public Action<ConnectionDrawContext> DrawAction { get; set; }
        public Action<JObject, ConnectionDrawerSettings, Color> AppearanceInspectorAction { get; set; }
        // Hosts may replace the default immediate disconnect with their own action.
        public Action<NodeGraphView, GraphConnection> RightClickAction { get; set; }
        public Func<ConnectionDrawContext, Vector3[]> PathAction { get; set; }
        public Action<ConnectionDrawContext, Vector3[]> StrokeAction { get; set; }
        public float Width { get => Settings.Width; set => Settings.Width = value; }
        private Vector3[] points;
        private Vector3[] canvasPoints;
        private Color[] colors, glowColors;
        private readonly Dictionary<(int sourceNode, string outputName, int targetNode, string inputName),
            (string json, JObject values)> appearanceCache =
            new Dictionary<(int, string, int, string), (string, JObject)>();

        public ConnectionDrawer(ConnectionDrawerSettings settings = null)
        {
            Settings = settings ?? new ConnectionDrawerSettings();
            DrawAction = DrawDefault;
            PathAction = BuildDefaultPath;
            StrokeAction = StrokeDefault;
            AppearanceInspectorAction = AppearanceJson.DrawConnection;
            RightClickAction = (graph, connection) => graph.RemoveConnection(connection);
        }

        public void ClearAppearanceCache() => appearanceCache.Clear();

        public virtual void Draw(Vector2 start, Vector2 end, Color color, float tangentLength = float.PositiveInfinity) =>
            Draw(start, end, Settings.BeginColor ?? color, Settings.EndColor ?? color, tangentLength);

        /// <summary>Supply individual endpoint colors; settings can override them for a shared style.</summary>
        public virtual void Draw(Vector2 start, Vector2 end, Color beginColor, Color endColor, float tangentLength = float.PositiveInfinity)
        {
            Draw(new ConnectionDrawContext { Start = start, End = end,
                BeginColor = beginColor, EndColor = endColor,
                TangentLimit = tangentLength });
        }

        /// <summary>Hosts can include link identity so injected callbacks can style individual connections.</summary>
        public virtual void Draw(ConnectionDrawContext context)
        {
            if (context == null) return;
            context = context.Copy();
            if (Event.current.type != EventType.Repaint) return;
            if (!context.Selected)
            {
                context.BeginColor = Settings.BeginColor ?? context.BeginColor;
                context.EndColor = Settings.EndColor ?? context.EndColor;
            }
            if (context.Connection != null)
            {
                // SerializableGraphAsset carries the appearance on the connection
                // record; other graphs can provide it through the optional store.
                string json = context.Connection.appearanceJson;
                if ((context.Selected || string.IsNullOrEmpty(json)) &&
                    context.Graph?.Graph is IGraphAppearanceStore store)
                    json = store.GetConnectionAppearance(context.Connection);
                if (!string.IsNullOrEmpty(json))
                {
                    GraphConnection link = context.Connection;
                    var key = (link.sourceNode, link.outputName, link.targetNode, link.inputName);
                    if (!appearanceCache.TryGetValue(key, out var cached) || cached.json != json)
                        appearanceCache[key] = cached = (json, AppearanceJson.Parse(json));
                    JObject values = cached.values;
                    Color? color = AppearanceJson.ReadColor(values, "Color");
                    if (color.HasValue) context.BeginColor = context.EndColor = color.Value;
                    if (values["Width"] != null) context.WidthOverride = values["Width"].Value<float>();
                }
            }
            DrawAction?.Invoke(context);
        }

        public virtual void DrawPreview(Vector2 origin, Vector2 pointer, bool fromInput, Color color,
            float tangentLength, NodeGraphView graph = null)
        {
            Draw(new ConnectionDrawContext { Start = origin, End = pointer,
                BeginColor = color, EndColor = color,
                TangentLimit = tangentLength, IsPreview = true, FromInput = fromInput, Graph = graph });
        }

        /// <summary>Public defaults can be invoked by a replacement callback to decorate existing drawing.</summary>
        public void DrawDefault(ConnectionDrawContext context)
        {
            Vector3[] path = PathAction?.Invoke(context);
            if (path != null && path.Length > 1) StrokeAction?.Invoke(context, path);
        }

        public Vector3[] BuildDefaultPath(ConnectionDrawContext context)
        {
            int count = Mathf.Max(2, Settings.Segments) + 1;
            if (points == null || points.Length != count) points = new Vector3[count];
            Vector2 delta = context.End - context.Start;
            float direction = context.FromInput ? -1f : 1f;
            Vector2 tangent;
            // Keep short links straight to avoid loops. For backward links use opposing horizontal
            // handles: the curve leaves the source in its normal direction, then bends back toward
            // the destination, producing a readable S instead of the previous diagonal shortcut.
            if (delta.magnitude <= Settings.StraightDistance)
                tangent = delta / 3f;
            else if (delta.x * direction <= 0f)
            {
                float limit = Mathf.Min(Mathf.Max(0f, context.TangentLimit), Mathf.Max(0f, Settings.TangentLength));
                float length = Mathf.Min(limit, delta.magnitude *
                    Mathf.Clamp(Settings.TangentDistanceRatio, 0f, 0.5f));
                tangent = Vector2.right * (direction * length);
            }
            else
            {
                float limit = Mathf.Min(Mathf.Max(0f, context.TangentLimit), Mathf.Max(0f, Settings.TangentLength));
                float length = Mathf.Min(limit, Mathf.Min(delta.magnitude, Mathf.Abs(delta.x)) *
                    Mathf.Clamp(Settings.TangentDistanceRatio, 0f, 0.5f));
                tangent = Vector2.right * (direction * length);
            }
            Vector2 a = context.Start + tangent, b = context.End - tangent;
            for (int i = 0; i < count; i++)
            {
                float t = i / (float)(count - 1), u = 1f - t;
                points[i] = u * u * u * context.Start + 3f * u * u * t * a +
                    3f * u * t * t * b + t * t * t * context.End;
            }
            return points;
        }

        public void StrokeDefault(ConnectionDrawContext context, Vector3[] path)
        {
            float width = context.WidthOverride ?? Settings.Width;
            if (colors == null || colors.Length != path.Length)
            {
                colors = new Color[path.Length];
                glowColors = new Color[path.Length];
            }
            // Color interpolation follows arc length, avoiding uneven bands on curved sections.
            float total = 0f;
            for (int i = 1; i < path.Length; i++) total += Vector3.Distance(path[i - 1], path[i]);
            float distance = 0f;
            for (int i = 0; i < path.Length; i++)
            {
                if (i > 0) distance += Vector3.Distance(path[i - 1], path[i]);
                float t = total > 0f ? distance / total : 0f;
                if (context.FromInput) t = 1f - t;
                colors[i] = Color.Lerp(context.BeginColor, context.EndColor, t);
                glowColors[i] = context.Selected
                    ? Color.Lerp(context.BeginColor, context.EndColor, t)
                    : Color.Lerp(Settings.GlowBeginColor ?? context.BeginColor,
                        Settings.GlowEndColor ?? context.EndColor, t);
                glowColors[i].a *= Mathf.Clamp01(Settings.GlowOpacity);
            }
            // XNode's drawing plan: connections are painted in unzoomed canvas space.
            // Convert once here; node controls keep their separate zoomed IMGUI scope.
            Vector3[] drawPath = path;
            if (context.Graph != null)
            {
                if (canvasPoints == null || canvasPoints.Length != path.Length)
                    canvasPoints = new Vector3[path.Length];
                for (int i = 0; i < path.Length; i++)
                {
                    Vector2 point = context.Graph.GraphToCanvas(new Vector2(path[i].x, path[i].y));
                    canvasPoints[i] = new Vector3(point.x, point.y, path[i].z);
                }
                drawPath = canvasPoints;
            }
            Color previous = Handles.color;
            using var canvas = context.Graph == null ? default : context.Graph.BeginCanvasDrawing();
            try
            {
                Handles.color = Color.white;
                if (Settings.GlowEnabled || context.Selected)
                    for (int layer = Mathf.Max(1, Settings.GlowLayers); layer >= 1; layer--)
                        Handles.DrawAAPolyLine(Mathf.Max(0f, width) + Mathf.Max(0f, Settings.GlowWidth) *
                            layer / Mathf.Max(1, Settings.GlowLayers), glowColors, drawPath);
                Handles.DrawAAPolyLine(Mathf.Max(0.1f, width), colors, drawPath);
            }
            finally { Handles.color = previous; }
        }
    }
}
