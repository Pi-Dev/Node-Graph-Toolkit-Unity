using System;
using System.Collections.Generic;
using System.Reflection;

namespace PiDev.NodeGraph
{
    [AttributeUsage(AttributeTargets.Class, Inherited = true)]
    public class GraphNodeAttribute : Attribute
    {
        public string Name { get; }
        public string Category { get; set; }
        public string Scope { get; set; }
        public bool Discover { get; set; } = true;
        public bool ShowInPicker { get; set; } = true;
        public GraphNodeAttribute(string name = null) { Name = name; }
    }

    // Computed data remains mutable in code but is never authored through the UI.
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, Inherited = true)]
    public class ResultAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Class, Inherited = true)]
    public class GraphScopeAttribute : Attribute
    {
        public string Scope { get; }
        public string NamespacePrefix { get; set; }
        public GraphScopeAttribute(string scope) { Scope = scope; }
    }

    [AttributeUsage(AttributeTargets.Method)]
    public class EvaluateAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Method)]
    public class NodePortsAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
    public class NodeTitleAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, Inherited = true)]
    public class NodeHideLabelAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Class, Inherited = true)]
    public class NodeSizeAttribute : Attribute
    {
        public float Width { get; }
        public float Height { get; }
        public NodeSizeAttribute(float width, float height) { Width = width; Height = height; }
    }

    /// <summary>Optional method annotations provide the same behaviors as the DI interfaces.</summary>
    public static class NodeBehavior
    {
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        public static void Evaluate(object model)
        {
            bool annotated = false;
            foreach (MethodInfo method in model.GetType().GetMethods(Flags))
                if (method.IsDefined(typeof(EvaluateAttribute), true))
                {
                    if (method.GetParameters().Length != 0)
                        throw new InvalidOperationException("[Evaluate] requires a method with no parameters: " + method.Name);
                    method.Invoke(model, null);
                    annotated = true;
                }
            if (!annotated) (model as INodeEvaluation)?.Evaluate();
        }

        public static void GetPorts(object model, List<Port> ports)
        {
            foreach (MethodInfo method in model.GetType().GetMethods(Flags))
                if (method.IsDefined(typeof(NodePortsAttribute), true))
                {
                    ParameterInfo[] parameters = method.GetParameters();
                    if (parameters.Length != 1 || parameters[0].ParameterType != typeof(List<Port>))
                        throw new InvalidOperationException("[NodePorts] requires one List<Port> parameter: " + method.Name);
                    method.Invoke(model, new object[] { ports });
                }
        }

        public static string GetTitle(object model, string fallback)
        {
            if (model == null) return fallback;
            foreach (MemberInfo member in model.GetType().GetMembers(Flags))
                if (member.IsDefined(typeof(NodeTitleAttribute), true))
                {
                    object value = member is FieldInfo field ? field.GetValue(model) :
                        member is PropertyInfo property ? property.GetValue(model) : null;
                    return Convert.ToString(value) ?? fallback;
                }
            return fallback;
        }
    }

    // Optional evaluation hook. Hosts resolve incoming values before calling this.
    public interface INodeEvaluation
    {
        void Evaluate();
    }

    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, Inherited = true)]
    public abstract class PortAttribute : Attribute
    {
        public string Name { get; }
        public string Label { get; set; }
        public bool DefaultConnection { get; set; }
        public abstract PortDirection Direction { get; }
        protected PortAttribute(string name = null) { Name = name; }
    }

    public class InputAttribute : PortAttribute
    {
        public override PortDirection Direction => PortDirection.Input;
        public InputAttribute(string name = null) : base(name) { }
        public InputAttribute(string name, bool defaultConnection) : base(name)
        {
            DefaultConnection = defaultConnection;
        }
    }

    public class OutputAttribute : PortAttribute
    {
        public override PortDirection Direction => PortDirection.Output;
        public OutputAttribute(string name = null) : base(name) { }
    }

    // Inspect only the requested model type. No assembly-wide node discovery.
    public static class AttributePortSource
    {
        public static bool IsNodeType(Type type) => type != null &&
            (type.IsDefined(typeof(GraphNodeAttribute), true) || typeof(IGraphNode).IsAssignableFrom(type));

        public static bool IsResult(MemberInfo member) => member != null &&
            (member.IsDefined(typeof(ResultAttribute), true) ||
            member is PropertyInfo property && property.GetSetMethod(true) == null);

        public static MemberInfo GetMember(Type type, string portName, PortDirection direction)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            for (Type current = type; current != null; current = current.BaseType)
                foreach (MemberInfo member in current.GetMembers(flags | BindingFlags.DeclaredOnly))
                {
                    var attribute = member.GetCustomAttribute<PortAttribute>(true);
                    if (attribute != null && attribute.Direction == direction &&
                        (attribute.Name ?? member.Name) == portName) return member;
                }
            return null;
        }
        private static readonly Dictionary<Type, Port[]> cache = new Dictionary<Type, Port[]>();
        private static readonly object cacheLock = new object();

        public static void GetPorts(object model, List<Port> ports)
        {
            if (model == null) return;
            Port[] definitions;
            Type type = model.GetType();
            lock (cacheLock)
            {
                if (!cache.TryGetValue(type, out definitions))
                {
                    var result = new List<Port>();
                    var hierarchy = new Stack<Type>();
                    for (Type current = type; current != null; current = current.BaseType) hierarchy.Push(current);
                    while (hierarchy.Count > 0)
                    {
                        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public |
                            BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                        foreach (MemberInfo member in hierarchy.Pop().GetMembers(flags))
                        {
                            Type valueType = member is FieldInfo field ? field.FieldType :
                                member is PropertyInfo property && property.GetIndexParameters().Length == 0 ? property.PropertyType : null;
                            if (valueType == null) continue;
                            var attribute = member.GetCustomAttribute<PortAttribute>(true);
                            if (attribute == null) continue;
                            string typeName = valueType == typeof(float) ? "float" : valueType == typeof(int) ? "int" :
                                valueType == typeof(bool) ? "bool" : valueType == typeof(string) ? "string" :
                                valueType.Namespace == "UnityEngine" ? valueType.Name : valueType.FullName;
                            result.Add(new Port(attribute.Name ?? member.Name, attribute.Direction,
                                typeName, attribute.Label ?? attribute.Name ?? member.Name,
                                IsResult(member), defaultConnection: attribute.DefaultConnection));
                        }
                    }
                    definitions = result.ToArray();
                    cache.Add(type, definitions);
                }
            }
            foreach (Port definition in definitions)
                ports.Add(definition.Copy());
        }
    }
}
