using PiDev.NodeGraph.Views;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace PiDev.NodeGraph
{
    /// <summary>Ready-to-use serializable graph storage and editing. Custom models can still implement INodeGraph directly.</summary>
    public abstract class SerializableGraphAsset : NodeGraphAsset, IGraphViewActions, IGraphAppearanceStore,
        IGraphNodeEditActions, IGraphNodeTitleActions, IGraphNodeSizingActions, INodeCatalog, INodeTypePortCatalog
    {
        // The graph owns layout and persistence; simple model classes own only their data.
        [Serializable]
        public class NodeEntry
        {
            public string typeName;
            public string title;
            public bool titleEdited;
            public Vector2 position;
            public Vector2 size;
            public bool manuallySizedHorizontal;
            public bool manuallySizedVertical;
            public List<Port> savedPorts = new();
            public string appearanceJson;
            [SerializeReference] public object model;
        }

        [NonSerialized] private NodeCatalog catalog;

        /// <summary>Lazily discover scoped node types and apply this graph's explicit registrations.</summary>
        public NodeCatalog Catalog
        {
            get
            {
                if (catalog == null)
                {
                    catalog = new NodeCatalog(CreateDiscoveryOptions());
                    ConfigureCatalog(catalog);
                }
                return catalog;
            }
        }

        /// <summary>Use [GraphScope] by default; override to restrict assemblies or namespaces further.</summary>
        protected virtual NodeDiscoveryOptions CreateDiscoveryOptions()
        {
            var scope = GetType().GetCustomAttribute<GraphScopeAttribute>(true);
            return new NodeDiscoveryOptions { Scope = scope?.Scope, NamespacePrefix = scope?.NamespacePrefix };
        }

        /// <summary>Register advanced nodes or provide constructor dependencies here.</summary>
        protected virtual void ConfigureCatalog(NodeCatalog catalog) { }

        /// <summary>Supply available node definitions to graph hosts.</summary>
        public void GetNodeTypes(List<GraphNodeType> types) => Catalog.GetNodeTypes(types);

        [SerializeField, HideInInspector] private List<NodeEntry> nodes = new();
        [SerializeField, HideInInspector] private List<GraphConnection> connections = new();
        public override int NodeCount => nodes.Count;
        public override IList<GraphConnection> Connections => connections;

        public string GetNodeAppearance(int index) => nodes[index].appearanceJson;
        public void SetNodeAppearance(int index, string json) => nodes[index].appearanceJson = json;
        public string GetConnectionAppearance(GraphConnection connection)
        {
            int index = connections.IndexOf(connection);
            return index < 0 ? null : connections[index].appearanceJson;
        }
        public void SetConnectionAppearance(GraphConnection connection, string json)
        {
            int index = connections.IndexOf(connection);
            if (index < 0) return;
            GraphConnection stored = connections[index];
            stored.appearanceJson = json;
            connections[index] = stored;
        }

        /// <summary>Build the view descriptor from graph-owned layout and the independent model.</summary>
        public override IGraphNodeData GetNode(int index)
        {
            NodeEntry record = nodes[index];
            return new NodeViewData
            {
                typeName = record.typeName,
                title = record.titleEdited ? record.title : NodeBehavior.GetTitle(record.model, record.title),
                model = record.model,
                position = record.position,
                size = record.size,
                manuallySizedHorizontal = record.manuallySizedHorizontal,
                manuallySizedVertical = record.manuallySizedVertical,
                savedPorts = record.savedPorts
            };
        }

        /// <summary>Evaluate an output with cycle detection; incoming values are applied to a copy, preserving authored defaults.</summary>
        public virtual bool TryGetOutputValue(int index, string output, out object value) =>
            TryGetOutputValue(index, output, new HashSet<int>(), out value);

        private bool TryGetOutputValue(int index, string output, HashSet<int> visiting, out object value)
        {
            value = null;
            if (index < 0 || index >= nodes.Count || !visiting.Add(index)) return false;
            try
            {
                object model = nodes[index].model;
                if (model == null) return false;
                MemberInfo outputMember = AttributePortSource.GetMember(model.GetType(), output, PortDirection.Output);
                if (outputMember == null) return false; // Dynamic outputs can be supplied by an evaluator override.
                if (AttributePortSource.IsResult(outputMember))
                {
                    // Evaluate on a copy: connected input previews must not overwrite authored defaults.
                    model = JsonUtility.FromJson(JsonUtility.ToJson(model), model.GetType());
                    foreach (GraphConnection link in connections)
                    {
                        if (link.targetNode != index) continue;
                        MemberInfo input = AttributePortSource.GetMember(model.GetType(), link.inputName, PortDirection.Input);
                        if (input == null) continue;
                        if (!TryGetOutputValue(link.sourceNode, link.outputName, visiting, out object incoming)) return false;
                        if (input is FieldInfo field) field.SetValue(model, incoming);
                        else if (input is PropertyInfo property && property.CanWrite) property.SetValue(model, incoming);
                    }
                    NodeBehavior.Evaluate(model);
                }
                value = outputMember is FieldInfo outputField ? outputField.GetValue(model) :
                    ((PropertyInfo)outputMember).GetValue(model);
                return true;
            }
            finally { visiting.Remove(index); }
        }

        /// <summary>Find a model by identity after structural edits have changed array indices.</summary>
        public int FindNodeIndex(object model)
        {
            for (int i = 0; i < nodes.Count; i++)
                if (ReferenceEquals(nodes[i].model, model)) return i;
            return -1;
        }

        /// <summary>Describe a registered type for connection-compatible creation menus.</summary>
        public void GetPortsForType(string typeName, List<Port> ports) =>
            GraphPortResolver.GetCurrentPorts(Catalog.Create(typeName), ports);

        /// <summary>Create and store a model through the catalog factory.</summary>
        public virtual void CreateNode(string typeName, Vector2 position)
        {
            object model = Catalog.Create(typeName);
            if (model == null) return;
            var record = new NodeEntry { typeName = typeName, title = typeName, position = position, model = model };
            nodes.Add(record);
            GraphPortResolver.RememberCurrentPorts(GetNode(nodes.Count - 1));
        }

        /// <summary>Change stored layout coordinates; model data is untouched.</summary>
        public virtual void MoveNode(int nodeIndex, Vector2 position) => nodes[nodeIndex].position = position;

        public virtual void InitializeNodeSize(int nodeIndex, Vector2 size) => nodes[nodeIndex].size = size;

        public virtual void ResizeNode(int nodeIndex, Vector2 position, Vector2 size,
            bool horizontal, bool vertical)
        {
            NodeEntry entry = nodes[nodeIndex];
            entry.position = position;
            entry.size = size;
            if (horizontal) entry.manuallySizedHorizontal = true;
            if (vertical) entry.manuallySizedVertical = true;
        }

        public virtual void SetNodeTitle(int nodeIndex, string title)
        {
            nodes[nodeIndex].title = title;
            nodes[nodeIndex].titleEdited = true;
        }

        /// <summary>Add a connection without duplicating an existing link.</summary>
        public virtual void Connect(GraphConnection connection)
        {
            if (connection.sourceNode < 0 || connection.sourceNode >= nodes.Count ||
                connection.targetNode < 0 || connection.targetNode >= nodes.Count) return;
            int capacity = GraphPortResolver.GetInputCapacity(this, connection.targetNode,
                connection.inputName);
            if (capacity > 0 && !connections.Contains(connection))
            {
                int occupants = 0;
                foreach (GraphConnection old in connections)
                    if (old.targetNode == connection.targetNode && old.inputName == connection.inputName)
                        occupants++;
                for (int i = 0; i < connections.Count && occupants >= capacity;)
                {
                    if (connections[i].targetNode == connection.targetNode &&
                        connections[i].inputName == connection.inputName)
                    { connections.RemoveAt(i); occupants--; }
                    else i++;
                }
            }
            if (!connections.Contains(connection)) connections.Add(connection);
        }

        /// <summary>Remove the specified connection.</summary>
        public virtual void Disconnect(GraphConnection connection) => connections.Remove(connection);

        /// <summary>Remove nodes and their links, then remap surviving endpoint indices.</summary>
        public virtual void DeleteNodes(IReadOnlyCollection<int> nodeIndices)
        {
            var removed = new HashSet<int>(nodeIndices);
            var map = new int[nodes.Count];
            var kept = new List<NodeEntry>(nodes.Count - removed.Count);
            for (int i = 0; i < nodes.Count; i++)
            {
                map[i] = -1;
                if (removed.Contains(i)) continue;
                map[i] = kept.Count;
                kept.Add(nodes[i]);
            }
            nodes = kept;
            for (int i = connections.Count - 1; i >= 0; i--)
            {
                GraphConnection link = connections[i];
                if (map[link.sourceNode] < 0 || map[link.targetNode] < 0)
                    connections.RemoveAt(i);
                else
                {
                    link.sourceNode = map[link.sourceNode];
                    link.targetNode = map[link.targetNode];
                    connections[i] = link;
                }
            }
        }

        /// <summary>Deep-copy selected models and copy only connections internal to that selection.</summary>
        public virtual void DuplicateNodes(IReadOnlyCollection<int> nodeIndices, Vector2 offset)
        {
            var selected = new HashSet<int>(nodeIndices);
            var map = new Dictionary<int, int>();
            int originalCount = nodes.Count;
            for (int i = 0; i < originalCount; i++)
            {
                if (!selected.Contains(i)) continue;
                NodeEntry original = nodes[i];
                var copy = new NodeEntry
                {
                    typeName = original.typeName, title = original.title, position = original.position,
                    size = original.size, manuallySizedHorizontal = original.manuallySizedHorizontal,
                    manuallySizedVertical = original.manuallySizedVertical,
                    savedPorts = new List<Port>(original.savedPorts), appearanceJson = original.appearanceJson,
                    model = original.model == null ? null : JsonUtility.FromJson(JsonUtility.ToJson(original.model), original.model.GetType())
                };
                copy.position += offset;
                map.Add(i, nodes.Count);
                nodes.Add(copy);
            }
            int originalLinks = connections.Count;
            for (int i = 0; i < originalLinks; i++)
            {
                GraphConnection link = connections[i];
                if (map.TryGetValue(link.sourceNode, out int source) &&
                    map.TryGetValue(link.targetNode, out int target))
                {
                    GraphConnection copy = new GraphConnection(source, link.outputName, target, link.inputName);
                    copy.appearanceJson = link.appearanceJson;
                    connections.Add(copy);
                }
            }
        }

    }
}
