using System.Collections.Generic;
using UnityEngine;

namespace PiDev.NodeGraph.Views
{
    public interface IGraphNodeData
    {
        string typeName { get; }
        string title { get; }
        object model { get; }
        Vector2 position { get; }
        IList<Port> savedPorts { get; }
        INodePortSource portSource { get; }
    }

    public interface IGraphNodeSizingData
    {
        Vector2 size { get; }
        bool manuallySizedHorizontal { get; }
        bool manuallySizedVertical { get; }
    }

    // Graph-owned layout and presentation data, separate from the marked node model.
    public class NodeViewData : IGraphNodeData, IGraphNodeSizingData
    {
        public string typeName { get; set; }
        public string title { get; set; }
        public object model { get; set; }
        public Vector2 position { get; set; }
        public Vector2 size { get; set; }
        public bool manuallySizedHorizontal { get; set; }
        public bool manuallySizedVertical { get; set; }
        public IList<Port> savedPorts { get; set; }
        public INodePortSource portSource { get; set; }
    }
}
