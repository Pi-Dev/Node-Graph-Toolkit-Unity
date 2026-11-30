using PiDev.NodeGraph.Views;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace PiDev.NodeGraph
{
    public enum PortDirection { Input, Output }

    public interface INodePort
    {
        string Name { get; }
        string Label { get; }
        string TypeName { get; }
        PortDirection Direction { get; }
    }

    [Serializable]
    public class Port : INodePort
    {
        public string name;
        public string label;
        public string typeName;
        public PortDirection direction;
        public bool isResult;
        public bool defaultConnection;
        // Zero means unlimited; inputs default to one, outputs to unlimited.
        public int maxConnections;
        public string Name => name;
        public string Label => label;
        public string TypeName => typeName;
        public PortDirection Direction => direction;

        public Port(string name, PortDirection direction, string typeName = null, string label = null,
            bool isResult = false, int maxConnections = -1, bool defaultConnection = false)
        {
            this.name = name;
            this.label = label ?? name;
            this.typeName = typeName;
            this.isResult = isResult;
            this.defaultConnection = defaultConnection;
            this.direction = direction;
            this.maxConnections = maxConnections < 0 ? (direction == PortDirection.Input ? 1 : 0) : maxConnections;
        }

        public Port Copy() => new Port(name, direction, typeName, label, isResult,
            maxConnections, defaultConnection);
    }

    [Serializable]
    public class GraphConnection : IGraphConnection, IEquatable<GraphConnection>
    {
        public int sourceNode;
        public string outputName;
        public int targetNode;
        public string inputName;
        public string appearanceJson;
        public int SourceNode => sourceNode;
        public string OutputName => outputName;
        public int TargetNode => targetNode;
        public string InputName => inputName;

        public GraphConnection(int sourceNode, string outputName, int targetNode, string inputName)
        {
            this.sourceNode = sourceNode;
            this.outputName = outputName;
            this.targetNode = targetNode;
            this.inputName = inputName;
            appearanceJson = null;
        }

        public GraphConnection Copy()
        {
            var copy = new GraphConnection(sourceNode, outputName, targetNode, inputName);
            copy.appearanceJson = appearanceJson;
            return copy;
        }

        // Presentation data is not part of a link's identity.
        public bool Equals(GraphConnection other) => other != null && sourceNode == other.sourceNode &&
            outputName == other.outputName && targetNode == other.targetNode && inputName == other.inputName;
        public override bool Equals(object other) => other is GraphConnection link && Equals(link);
        public override int GetHashCode()
        {
            unchecked
            {
                int hash = sourceNode;
                hash = hash * 397 ^ (outputName?.GetHashCode() ?? 0);
                hash = hash * 397 ^ targetNode;
                return hash * 397 ^ (inputName?.GetHashCode() ?? 0);
            }
        }
    }

    public interface IGraphConnection
    {
        int SourceNode { get; }
        string OutputName { get; }
        int TargetNode { get; }
        string InputName { get; }
    }

    public class PortState
    {
        public Port port;
        public bool missing;
        public string error;
    }

    // A graph decides how these records and its node data are stored.
    public interface INodeGraph
    {
        int NodeCount { get; }
        IGraphNodeData GetNode(int index);
        IList<GraphConnection> Connections { get; }
    }

    // Optional, graph-owned persistence for editor appearance. Other graph types
    // remain free to store these strings however they choose.
    public interface IGraphAppearanceStore
    {
        string GetNodeAppearance(int index);
        void SetNodeAppearance(int index, string json);
        string GetConnectionAppearance(GraphConnection connection);
        void SetConnectionAppearance(GraphConnection connection, string json);
    }

    public interface INodePortSource
    {
        void GetPorts(List<Port> ports);
    }

    /// <summary>A typed, editable node value that is not backed by a declared model field.</summary>
    public sealed class NodeCustomProperty
    {
        public string name;
        public string label;
        public Type valueType;
        public object value;
        public Action<object> setValue;
        public string portName;
        public PortDirection? portDirection;

        public NodeCustomProperty(string name, Type valueType, object value,
            Action<object> setValue, string label = null, string portName = null,
            PortDirection? portDirection = null)
        {
            this.name = name;
            this.label = label ?? name;
            this.valueType = valueType;
            this.value = value;
            this.setValue = setValue;
            this.portName = portName;
            this.portDirection = portDirection;
        }
    }

    public interface INodeCustomPropertySource
    {
        void GetCustomProperties(List<NodeCustomProperty> properties);
    }

    // Marker for node models; storage and view metadata belong to the graph adapter.
    public interface IGraphNode { }

    // The host owns editor Undo and decides whether edits need live graph updates.
    public interface IGraphViewActions
    {
        void MoveNode(int nodeIndex, Vector2 position);
        void Connect(GraphConnection connection);
        void Disconnect(GraphConnection connection);
        void CreateNode(string typeName, Vector2 position);
    }

    public interface IGraphNodeEditActions
    {
        void DeleteNodes(IReadOnlyCollection<int> nodeIndices);
        void DuplicateNodes(IReadOnlyCollection<int> nodeIndices, Vector2 offset);
    }

    // Optional graph-owned title editing. Views never mutate transient node descriptors.
    public interface IGraphNodeTitleActions
    {
        void SetNodeTitle(int nodeIndex, string title);
    }

    public interface IGraphNodeMoveTransaction
    {
        void BeginNodeMove(int nodeIndex);
        void EndNodeMove(int nodeIndex);
    }

    // Graphs that persist node dimensions implement this independently of movement.
    public interface IGraphNodeSizingActions
    {
        void InitializeNodeSize(int nodeIndex, Vector2 size);
        void ResizeNode(int nodeIndex, Vector2 position, Vector2 size,
            bool horizontal, bool vertical);
    }

    public interface IGraphNodeResizeTransaction
    {
        void BeginNodeResize(int nodeIndex);
        void EndNodeResize(int nodeIndex);
    }

    // Optional model method for a drawer whose sizing mode is Fixed.
    public interface INodeFixedSize
    {
        Vector2 GetNodeSize();
    }

    public enum GraphChangeKind { NodeCreated, NodeMoved, Connected, Disconnected, NodeData }

    // Optional for graphs that regenerate live results. Passive assets need not implement it.
    public interface IGraphChangeSink
    {
        void GraphChanged(GraphChangeKind kind, int nodeIndex);
    }

    public class GraphNodeType
    {
        public string typeName;
        public string label;
        public string category;
    }

    public interface INodeCatalog
    {
        void GetNodeTypes(List<GraphNodeType> types);
    }

    // Optional metadata for filtering the add-node menu before a node exists.
    public interface INodeTypePortCatalog
    {
        void GetPortsForType(string typeName, List<Port> ports);
    }

    /// <summary>Optional graph-owned compatibility and value conversion for connected ports.</summary>
    public interface IGraphPortTypeConverter
    {
        bool CanConvertPortType(string outputType, string inputType);
        bool TryConvertPortValue(object value, Type inputType, out object convertedValue);
    }

    public static class GraphPortResolver
    {
        public static bool ArePortTypesCompatible(INodeGraph graph, string outputType, string inputType)
        {
            if (string.IsNullOrEmpty(outputType) || string.IsNullOrEmpty(inputType) || outputType == inputType)
                return true;
            return graph is IGraphPortTypeConverter converter &&
                converter.CanConvertPortType(outputType, inputType);
        }

        public static bool TryConvertPortValue(INodeGraph graph, object value, Type inputType,
            out object convertedValue)
        {
            if (inputType == null)
            {
                convertedValue = null;
                return false;
            }
            if (value == null)
            {
                convertedValue = null;
                return !inputType.IsValueType || Nullable.GetUnderlyingType(inputType) != null;
            }
            if (inputType.IsInstanceOfType(value))
            {
                convertedValue = value;
                return true;
            }
            if (graph is IGraphPortTypeConverter converter &&
                converter.TryConvertPortValue(value, inputType, out convertedValue) &&
                (convertedValue == null
                    ? !inputType.IsValueType || Nullable.GetUnderlyingType(inputType) != null
                    : inputType.IsInstanceOfType(convertedValue))) return true;
            convertedValue = null;
            return false;
        }

        public static int GetInputCapacity(INodeGraph graph, int nodeIndex, string inputName)
        {
            if (graph == null || nodeIndex < 0 || nodeIndex >= graph.NodeCount) return 1;
            IGraphNodeData node = graph.GetNode(nodeIndex);
            if (node == null) return 1;
            var ports = new List<Port>();
            GetCurrentPorts(node.model, ports, node.portSource);
            foreach (Port port in ports)
                if (port != null && port.direction == PortDirection.Input && port.name == inputName)
                    return port.maxConnections;
            return 1;
        }

        public static void GetCurrentPorts(object model, List<Port> ports, INodePortSource source = null)
        {
            source = source ?? model as INodePortSource;
            AttributePortSource.GetPorts(model, ports);
            var dynamicPorts = new List<Port>();
            if (model != null) NodeBehavior.GetPorts(model, dynamicPorts);
            source?.GetPorts(dynamicPorts);
            foreach (Port port in dynamicPorts)
            {
                if (port == null) continue;
                int existing = ports.FindIndex(current => SamePort(current, port));
                if (existing >= 0) ports[existing] = port.Copy();
                else ports.Add(port.Copy());
            }
        }
        // Evaluation can consume this filtered list; the view keeps the original connections.
        public static void GetResolvedConnections(INodeGraph graph, List<GraphConnection> result,
            List<Port> scratch)
        {
            result.Clear();
            IList<GraphConnection> connections = graph.Connections;
            for (int i = 0; i < connections.Count; i++)
                if (connections[i] != null && TryResolve(graph, connections[i], scratch, out _))
                    result.Add(connections[i]);
        }

        public static bool TryResolve(INodeGraph graph, GraphConnection connection, out string error)
        {
            return TryResolve(graph, connection, new List<Port>(), out error);
        }

        public static bool TryResolve(INodeGraph graph, GraphConnection connection,
            List<Port> scratch, out string error)
        {
            error = null;
            if (graph == null || connection == null)
            {
                error = "The graph connection is missing.";
                return false;
            }
            if (connection.sourceNode < 0 || connection.sourceNode >= graph.NodeCount ||
                connection.targetNode < 0 || connection.targetNode >= graph.NodeCount)
            {
                error = "A connected node no longer exists.";
                return false;
            }
            var source = graph.GetNode(connection.sourceNode);
            var target = graph.GetNode(connection.targetNode);
            if (source == null || target == null || source.model == null || target.model == null)
            {
                error = "A connected node implementation is unavailable.";
                return false;
            }
            scratch.Clear();
            GetCurrentPorts(source.model, scratch, source.portSource);
            bool output = HasPort(scratch, connection.outputName, PortDirection.Output);
            scratch.Clear();
            GetCurrentPorts(target.model, scratch, target.portSource);
            bool input = HasPort(scratch, connection.inputName, PortDirection.Input);
            if (!output || !input)
            {
                error = !output ? "The source output is no longer available." : "The target input is no longer available.";
                return false;
            }
            return true;
        }

        private static bool HasPort(List<Port> ports, string name, PortDirection direction)
        {
            for (int i = 0; i < ports.Count; i++)
                if (ports[i] != null && ports[i].direction == direction && ports[i].name == name) return true;
            return false;
        }

        public static void GetPorts(INodeGraph graph, int nodeIndex, List<PortState> result)
        {
            result.Clear();
            IGraphNodeData node = graph.GetNode(nodeIndex);
            if (node == null) return;

            var current = new List<Port>();
            INodePortSource source = node.portSource ?? node.model as INodePortSource;
            GetCurrentPorts(node.model, current, source);
            for (int i = 0; i < current.Count; i++)
                if (current[i] != null) result.Add(new PortState { port = current[i] });

            // Old data may contain a connection without a saved port snapshot.
            IList<GraphConnection> connections = graph.Connections;
            for (int i = 0; i < connections.Count; i++)
            {
                GraphConnection connection = connections[i];
                if (connection == null) continue;
                if (connection.sourceNode == nodeIndex)
                    AddMissing(result, new Port(connection.outputName, PortDirection.Output),
                        "This node no longer has output '" + connection.outputName + "'; the connection has no effect.");
                if (connection.targetNode == nodeIndex)
                    AddMissing(result, new Port(connection.inputName, PortDirection.Input),
                        "This node no longer has input '" + connection.inputName + "'; the connection has no effect.");
            }
        }

        public static void RememberCurrentPorts(IGraphNodeData node)
        {
            if (node?.savedPorts == null) return;
            INodePortSource source = node.portSource ?? node.model as INodePortSource;
            var current = new List<Port>();
            GetCurrentPorts(node.model, current, source);
            for (int i = 0; i < current.Count; i++)
            {
                bool found = false;
                for (int j = 0; j < node.savedPorts.Count; j++)
                    if (SamePort(node.savedPorts[j], current[i]))
                    {
                        node.savedPorts[j] = current[i];
                        found = true;
                        break;
                    }
                if (!found) node.savedPorts.Add(current[i]);
            }
        }

        private static void AddMissing(List<PortState> result, Port port, string error)
        {
            if (port == null || string.IsNullOrEmpty(port.name)) return;
            for (int i = 0; i < result.Count; i++)
                if (SamePort(result[i].port, port)) return;
            result.Add(new PortState { port = port, missing = true, error = error });
        }

        private static bool SamePort(Port a, Port b) =>
            a != null && b != null && a.direction == b.direction &&
            string.Equals(a.name, b.name, StringComparison.Ordinal);
    }
}
