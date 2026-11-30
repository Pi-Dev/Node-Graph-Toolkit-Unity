using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace PiDev.NodeGraph
{
    /// <summary>Restricts discovery to a scope, with optional assembly and namespace filters.</summary>
    public class NodeDiscoveryOptions
    {
        public string Scope;
        public string NamespacePrefix;
        public IEnumerable<Assembly> Assemblies;
    }

    /// <summary>Discovers annotated nodes once, then serves registration, menu metadata and factories.</summary>
    public class NodeCatalog : INodeCatalog, INodeTypePortCatalog
    {
        private readonly Dictionary<string, Type> types = new Dictionary<string, Type>();
        private readonly Dictionary<string, Func<object>> factories = new Dictionary<string, Func<object>>();
        private readonly Dictionary<string, GraphNodeType> entries = new Dictionary<string, GraphNodeType>();
        private static readonly Dictionary<Assembly, Type[]> discovered = new Dictionary<Assembly, Type[]>();

        public NodeCatalog(NodeDiscoveryOptions options)
        {
            foreach (Assembly assembly in options.Assemblies ?? AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.IsDynamic) continue;
                Type[] candidates;
                lock (discovered)
                {
                    if (!discovered.TryGetValue(assembly, out candidates))
                    {
                        var annotated = new List<Type>();
                        Type[] all;
                        try { all = assembly.GetTypes(); }
                        catch (ReflectionTypeLoadException exception)
                        {
                            Debug.LogException(exception);
                            all = exception.Types;
                        }
                        foreach (Type type in all)
                            if (type != null && type.IsClass && !type.IsAbstract && !type.ContainsGenericParameters &&
                                type.IsDefined(typeof(GraphNodeAttribute), true)) annotated.Add(type);
                        candidates = annotated.ToArray();
                        discovered.Add(assembly, candidates);
                    }
                }
                foreach (Type type in candidates)
                {
                    var metadata = type.GetCustomAttribute<GraphNodeAttribute>(true);
                    if (!metadata.Discover || (GetScope(type, metadata) ?? "") != (options.Scope ?? "")) continue;
                    if (!string.IsNullOrEmpty(options.NamespacePrefix) &&
                        !(type.Namespace ?? "").StartsWith(options.NamespacePrefix, StringComparison.Ordinal)) continue;
                    Register(type);
                }
            }
        }

        private static string GetScope(Type nodeType, GraphNodeAttribute metadata)
        {
            if (!string.IsNullOrEmpty(metadata.Scope)) return metadata.Scope;
            for (Type parent = nodeType.DeclaringType; parent != null; parent = parent.DeclaringType)
            {
                GraphScopeAttribute scope = parent.GetCustomAttribute<GraphScopeAttribute>(true);
                if (scope != null) return scope.Scope;
            }
            return null;
        }

        /// <summary>Add a node explicitly, optionally supplying its DI factory.</summary>
        public virtual void Register<T>(Func<T> factory = null) where T : class =>
            Register(typeof(T), factory == null ? (Func<object>)null : () => factory());

        public virtual void Register<T>(string name, string category, Func<T> factory = null) where T : class =>
            Register(typeof(T), name, category, factory == null ? (Func<object>)null : () => factory());

        public virtual void Register(Type type, Func<object> factory = null)
        {
            var metadata = type.GetCustomAttribute<GraphNodeAttribute>(true);
            string name = metadata?.Name ?? type.FullName;
            Register(type, name, metadata?.Category ?? "", factory);
            if (metadata?.Name == null)
                entries[name] = new GraphNodeType { typeName = name, label = type.Name,
                    category = metadata?.Category ?? "" };
        }

        public virtual void Register(Type type, string name, string category, Func<object> factory = null)
        {
            if (!AttributePortSource.IsNodeType(type))
                throw new ArgumentException("Node types require [GraphNode] or IGraphNode: " + type.FullName);
            string key = name;
            if (types.TryGetValue(key, out Type previous) && previous != type)
                throw new InvalidOperationException("Duplicate node name '" + key + "': " + previous.FullName + " and " + type.FullName);
            types[key] = type;
            factories[key] = factory ?? (() => Activator.CreateInstance(type));
            entries[key] = new GraphNodeType { typeName = key, label = name, category = category };
        }

        public virtual object Create(string typeName) => factories.TryGetValue(typeName, out Func<object> factory)
            ? factory() : throw new ArgumentException("Node type is not registered: " + typeName);

        public virtual void GetNodeTypes(List<GraphNodeType> result)
        {
            foreach (KeyValuePair<string, Type> entry in types)
            {
                var metadata = entry.Value.GetCustomAttribute<GraphNodeAttribute>(true);
                if (metadata?.ShowInPicker == false) continue;
                GraphNodeType entryData = entries[entry.Key];
                result.Add(new GraphNodeType
                {
                    typeName = entryData.typeName,
                    label = entryData.label,
                    category = entryData.category
                });
            }
        }

        public virtual void GetPortsForType(string typeName, List<Port> ports) =>
            GraphPortResolver.GetCurrentPorts(Create(typeName), ports);
    }
}
