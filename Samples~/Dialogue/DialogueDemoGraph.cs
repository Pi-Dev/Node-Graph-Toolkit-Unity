using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace PiDev.NodeGraph.Demos
{
    // Editor-only authoring example. These records describe dialogue; they do not execute it.
    [CreateAssetMenu(fileName = "DialogueGraph", menuName = "Pi-Dev/Dialogue Graph Demo")]
    [GraphScope("NodeGraph.DialogueDemo")]
    public class DialogueDemoGraph : SerializableGraphAsset
    {
        public const string FlowType = "dialogue-flow";

        [Serializable, GraphNode("Begin", Category = "Dialogue", Scope = "NodeGraph.DialogueDemo",
            ShowInPicker = false)]
        public class BeginNode
        {
            public string[] characterNames = { "Guide" };
            public string[] variableNames = { "Mood" };

            [NodePorts]
            public void GetPorts(List<Port> ports) =>
                ports.Add(new Port("Next", PortDirection.Output, FlowType));
        }

        [Serializable, GraphNode("Texts", Category = "Dialogue", Scope = "NodeGraph.DialogueDemo")]
        public class TextsNode
        {
            public string character;
            public string[] lines = { "Hello." };

            [NodePorts]
            public void GetPorts(List<Port> ports)
            {
                ports.Add(new Port("In", PortDirection.Input, FlowType, maxConnections: 0));
                ports.Add(new Port("Next", PortDirection.Output, FlowType));
            }
        }

        [Serializable, GraphNode("Event Trigger", Category = "Events", Scope = "NodeGraph.DialogueDemo")]
        public class EventTriggerNode
        {
            public UnityEvent onTriggered = new UnityEvent();

            [NodePorts]
            public void GetPorts(List<Port> ports)
            {
                ports.Add(new Port("In", PortDirection.Input, FlowType, maxConnections: 0));
                ports.Add(new Port("Next", PortDirection.Output, FlowType));
            }
        }

        [Serializable, GraphNode("Get Variable", Category = "Variables", Scope = "NodeGraph.DialogueDemo")]
        public class GetVariableNode
        {
            public string variableName;
            public string[] possibleValues = { "Yes", "No" };

            [NodePorts]
            public void GetPorts(List<Port> ports)
            {
                ports.Add(new Port("In", PortDirection.Input, FlowType, maxConnections: 0));
                // The stable endpoint is the array index; editing its visible text
                // does not orphan a connection to that answer.
                for (int i = 0; i < (possibleValues?.Length ?? 0); i++)
                    ports.Add(new Port("Value " + i, PortDirection.Output, FlowType,
                        string.IsNullOrWhiteSpace(possibleValues[i]) ? "Value " + (i + 1) : possibleValues[i]));
            }
        }

        [Serializable, GraphNode("Set Variable", Category = "Variables", Scope = "NodeGraph.DialogueDemo")]
        public class SetVariableNode
        {
            public string variableName;
            [Input("Value")] public string value;

            [NodePorts]
            public void GetPorts(List<Port> ports)
            {
                ports.Add(new Port("In", PortDirection.Input, FlowType, maxConnections: 0));
                // A value link also enters this node, so several dialogue paths may set it.
                ports.Add(new Port("Value", PortDirection.Input, "string", maxConnections: 0));
                ports.Add(new Port("Next", PortDirection.Output, FlowType));
            }
        }

        [Serializable, GraphNode("Ask Question", Category = "Questions", Scope = "NodeGraph.DialogueDemo")]
        public class AskQuestionNode
        {
            public string character;
            [TextArea(2, 5)] public string text;
            public string[] answers = { "Yes", "No" };
            [Output("Answer"), Result] public string answer;

            [NodePorts]
            public void GetPorts(List<Port> ports)
            {
                ports.Add(new Port("In", PortDirection.Input, FlowType, maxConnections: 0));
                for (int i = 0; i < (answers?.Length ?? 0); i++)
                    ports.Add(new Port("Answer " + i, PortDirection.Output, FlowType,
                        string.IsNullOrWhiteSpace(answers[i]) ? "Answer " + (i + 1) : answers[i]));
            }
        }

        [Serializable, GraphNode("Free Question", Category = "Questions", Scope = "NodeGraph.DialogueDemo")]
        public class FreeQuestionNode
        {
            public string character;
            [TextArea(2, 5)] public string text;
            [Output("Answer"), Result] public string answer;

            [NodePorts]
            public void GetPorts(List<Port> ports) =>
                ports.Add(new Port("In", PortDirection.Input, FlowType, maxConnections: 0));
        }

        private void OnEnable() => SeedBegin();

        public void SeedBegin()
        {
            int first = -1;
            var extras = new List<int>();
            for (int i = 0; i < NodeCount; i++)
            {
                var node = GetNode(i);
                if (node.typeName != "Begin" && !(node.model is BeginNode)) continue;
                if (first < 0 && node.model is BeginNode) first = i;
                else extras.Add(i);
            }
            if (extras.Count > 0) base.DeleteNodes(extras);
            if (first < 0) CreateNode("Begin", new Vector2(40f, 80f));
        }

        public override void CreateNode(string typeName, Vector2 position)
        {
            if (typeName == "Begin")
                for (int i = 0; i < NodeCount; i++)
                    if (GetNode(i).model is BeginNode) return;
            base.CreateNode(typeName, position);
        }

        public override void Connect(GraphConnection connection)
        {
            if (connection.sourceNode < 0 || connection.sourceNode >= NodeCount ||
                connection.targetNode < 0 || connection.targetNode >= NodeCount ||
                string.IsNullOrEmpty(connection.outputName) || string.IsNullOrEmpty(connection.inputName))
                return;

            var ports = new List<Port>();
            GraphPortResolver.GetCurrentPorts(GetNode(connection.sourceNode).model, ports);
            Port? output = null;
            foreach (Port port in ports)
                if (port.direction == PortDirection.Output && port.name == connection.outputName)
                { output = port; break; }
            ports.Clear();
            GraphPortResolver.GetCurrentPorts(GetNode(connection.targetNode).model, ports);
            foreach (Port port in ports)
                if (output.HasValue && port.direction == PortDirection.Input &&
                    port.name == connection.inputName && output.Value.typeName == port.typeName)
                {
                    base.Connect(connection);
                    return;
                }
        }

        public override void DeleteNodes(IReadOnlyCollection<int> nodeIndices)
        {
            var removable = new List<int>();
            foreach (int index in nodeIndices)
                if (index >= 0 && index < NodeCount && !(GetNode(index).model is BeginNode))
                    removable.Add(index);
            if (removable.Count > 0) base.DeleteNodes(removable);
        }

        public override void DuplicateNodes(IReadOnlyCollection<int> nodeIndices, Vector2 offset)
        {
            var duplicable = new List<int>();
            foreach (int index in nodeIndices)
                if (index >= 0 && index < NodeCount && !(GetNode(index).model is BeginNode))
                    duplicable.Add(index);
            if (duplicable.Count > 0) base.DuplicateNodes(duplicable, offset);
        }

        public void GetCharacterNames(List<string> names) => CollectNames(names, true);
        public void GetVariableNames(List<string> names) => CollectNames(names, false);

        private void CollectNames(List<string> names, bool characters)
        {
            names.Clear();
            for (int i = 0; i < NodeCount; i++)
            {
                if (!(GetNode(i).model is BeginNode begin)) continue;
                string[] source = characters ? begin.characterNames : begin.variableNames;
                if (source == null) continue;
                foreach (string name in source)
                    if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name)) names.Add(name);
            }
        }
    }
}
