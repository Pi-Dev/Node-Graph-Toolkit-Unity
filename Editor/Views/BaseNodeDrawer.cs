using PiDev.NodeGraph.Views;
using System.Collections.Generic;
using System;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace PiDev.NodeGraph.Editor.Views
{
    public enum SizingMode { Fixed, InitFixed, Automatic }

    /// <summary>Per-axis layout policy; dragging a permitted corner fixes that axis manually.</summary>
    public class Sizing
    {
        public SizingMode Horizontal = SizingMode.InitFixed;
        public SizingMode Vertical = SizingMode.Automatic;
        public bool AllowHorizontalResize = true;
        public bool AllowVerticalResize = false;
        public Vector2 FixedSize;
        public bool ManuallySizedHorizontal { get; internal set; }
        public bool ManuallySizedVertical { get; internal set; }
    }

    /// <summary>Node data, interaction bounds and ports only. Supplies no layout, skin or drawing.</summary>
    public abstract class BaseNodeDrawer : INodeDrawer
    {
        protected readonly IGraphNodeData node;
        protected readonly int nodeIndex;
        protected readonly IReadOnlyList<PortState> ports;
        public Rect Rect { get; set; }
        public Sizing Sizing { get; } = new Sizing();
        // Custom drawers may supply their own Inspector controls and JSON reader.
        // The base drawer intentionally supplies no appearance UI or visual defaults.
        public Action<IReadOnlyList<JObject>> AppearanceInspectorAction { get; set; }

        public virtual void DrawVisualInspector(IReadOnlyList<JObject> records) =>
            AppearanceInspectorAction?.Invoke(records);

        protected BaseNodeDrawer(IGraphNodeData node, int nodeIndex, IReadOnlyList<PortState> ports)
        {
            this.node = node;
            this.nodeIndex = nodeIndex;
            this.ports = ports;
            if (node is IGraphNodeSizingData sizing)
            {
                Rect = new Rect(node.position, sizing.size);
                Sizing.ManuallySizedHorizontal = sizing.manuallySizedHorizontal;
                Sizing.ManuallySizedVertical = sizing.manuallySizedVertical;
            }
            else Rect = new Rect(node.position, Vector2.zero);
        }

        public virtual void Resize(Rect rect, bool horizontal, bool vertical)
        {
            Rect = rect;
            if (horizontal) Sizing.ManuallySizedHorizontal = true;
            if (vertical) Sizing.ManuallySizedVertical = true;
        }

        /// <summary>Return a newly available port when a link is dropped on the node body; null cancels.</summary>
        public virtual bool CanAcceptConnectionDrop(PortDirection draggingDirection, string typeName) => false;
        public virtual string AcceptConnectionDrop(PortDirection draggingDirection, string typeName) => null;
        /// <summary>Complete a body drop after an optional property picker has made its choice.</summary>
        public virtual void AcceptConnectionDrop(PortDirection draggingDirection, string typeName,
            Action<string> complete) => complete(AcceptConnectionDrop(draggingDirection, typeName));

        public abstract void Draw(NodeGraphView graph, IGraphViewVisuals visuals);
        public virtual void ApplyAppearance(JObject values) { }
    }
}
