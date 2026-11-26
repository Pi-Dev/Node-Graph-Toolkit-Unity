using PiDev.NodeGraph.Views;
using System.Collections.Generic;
using UnityEngine;

namespace PiDev.NodeGraph
{
    // Optional Unity asset adapter. A derived asset owns its node representation and serialization.
    public abstract class NodeGraphAsset : ScriptableObject, INodeGraph
    {
        public abstract int NodeCount { get; }
        public abstract IGraphNodeData GetNode(int index);
        public abstract IList<GraphConnection> Connections { get; }
    }
}
