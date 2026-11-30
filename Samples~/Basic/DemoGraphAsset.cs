using System;
using System.Collections.Generic;
using UnityEngine;

namespace PiDev.NodeGraph.Demos
{
    [CreateAssetMenu(fileName = "NodeGraphDemo", menuName = "Pi-Dev/NodeGraph Demo")]
    [GraphScope("NodeGraph.Demo")]
    public class DemoGraphAsset : SerializableGraphAsset
    {
        [Serializable, GraphNode("Number", Category = "Values", Scope = "NodeGraph.Demo")]
        public class NumberNode
        {
            [Output("Value")] public float value;
        }

        [Serializable, GraphNode("Add", Category = "Math", Scope = "NodeGraph.Demo")]
        public class AddNode
        {
            [Input("A")] public float a;
            [Input("B")] public float b;
            [Output("Result"), Result] public float result;
            [Evaluate]
            public void Evaluate() => result = a + b;
        }

        [Serializable, GraphNode("Formula", Category = "Math", Discover = false)]
        public class FormulaNode
        {
            public const string ResultPortName = "result";
            public string expression = "Force = Speed * Velocity";
            [NodeTitle]
            public string FormulaOutputName
            {
                get
                {
                    string formula = expression ?? "";
                    int equals = formula.IndexOf('=');
                    string output = equals >= 0 ? formula.Substring(0, equals).Trim() : "Result";
                    return output.Length == 0 ? "Result" : output;
                }
            }

            [NodePorts]
            public void GetPorts(List<Port> ports)
            {
                string formula = expression ?? "";
                int equals = formula.IndexOf('=');
                string inputs = equals >= 0 ? formula.Substring(equals + 1) : formula;
                for (int i = 0; i < inputs.Length;)
                {
                    if (!char.IsLetter(inputs[i]) && inputs[i] != '_') { i++; continue; }
                    int start = i++;
                    while (i < inputs.Length && (char.IsLetterOrDigit(inputs[i]) || inputs[i] == '_')) i++;
                    string name = inputs.Substring(start, i - start);
                    bool exists = false;
                    for (int n = 0; n < ports.Count; n++)
                        if (ports[n].name == name && ports[n].direction == PortDirection.Input)
                        { exists = true; break; }
                    if (!exists) ports.Add(new Port(name, PortDirection.Input, "float"));
                }
                ports.Add(new Port(ResultPortName, PortDirection.Output, "float",
                    FormulaOutputName, isResult: true));
            }
        }

        private void OnEnable() => NormalizeFormulaResultLinks();
        private void OnValidate() => NormalizeFormulaResultLinks();

        // Older demo assets stored the display label as the output endpoint.
        // Only names recorded as Formula result ports are safe to remap.
        private void NormalizeFormulaResultLinks()
        {
            for (int nodeIndex = 0; nodeIndex < NodeCount; nodeIndex++)
            {
                var node = GetNode(nodeIndex);
                if (!(node.model is FormulaNode) || node.savedPorts == null) continue;
                foreach (Port saved in node.savedPorts)
                {
                    if (saved == null) continue;
                    if (saved.direction != PortDirection.Output || !saved.isResult ||
                        saved.name == FormulaNode.ResultPortName) continue;
                    for (int linkIndex = 0; linkIndex < Connections.Count; linkIndex++)
                    {
                        GraphConnection link = Connections[linkIndex];
                        if (link == null || link.sourceNode != nodeIndex || link.outputName != saved.name) continue;
                        link.outputName = FormulaNode.ResultPortName;
                        Connections[linkIndex] = link;
                    }
                }
            }
        }

        // Number and Add are discovered from their scope; Formula is explicitly registered.
        protected override void ConfigureCatalog(NodeCatalog catalog) => catalog.Register<FormulaNode>();

        public void SeedDemo()
        {
            if (NodeCount != 0) return;
            CreateNode("Number", new Vector2(40, 90));
            CreateNode("Add", new Vector2(290, 70));
            CreateNode("Formula", new Vector2(560, 90));
            Connections.Add(new GraphConnection(0, "Value", 1, "A"));
            Connections.Add(new GraphConnection(1, "Result", 2, "Speed"));
        }

    }
}
