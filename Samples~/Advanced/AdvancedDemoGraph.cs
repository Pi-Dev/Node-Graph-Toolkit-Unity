using System;
using System.Collections.Generic;
using UnityEngine;

namespace PiDev.NodeGraph.Demos
{
    [CreateAssetMenu(fileName = "AdvancedGraph", menuName = "Pi-Dev/Advanced NodeGraph Demo")]
    [GraphScope("NodeGraph.Advanced")]
    public class AdvancedDemoGraph : SerializableGraphAsset
    {
        [Serializable, GraphNode("Float", Category = "Constants", Scope = "NodeGraph.Advanced")]
        public class FloatNode { [Output] public float value; }

        [Serializable, GraphNode("Vector2", Category = "Constants", Scope = "NodeGraph.Advanced")]
        public class Vector2Node { [Output] public Vector2 value; }

        [Serializable, GraphNode("Vector3", Category = "Constants", Scope = "NodeGraph.Advanced")]
        public class Vector3Node { [Output] public Vector3 value; }

        [Serializable, GraphNode("Vector4", Category = "Constants", Scope = "NodeGraph.Advanced")]
        public class Vector4Node { [Output] public Vector4 value; }

        [Serializable, GraphNode("Color", Category = "Constants", Scope = "NodeGraph.Advanced")]
        public class ColorNode : INodePortSource
        {
            public Color value = Color.white;
            public void GetPorts(List<Port> ports) =>
                ports.Add(new Port("Color", PortDirection.Output, "Color"));
        }

        [Serializable, GraphNode("Texture", Category = "Constants", Scope = "NodeGraph.Advanced")]
        public class TextureNode { [Output] public Texture texture; }

        [Serializable]
        public class MaterialNode : IGraphNode, INodePortSource
        {
            [Serializable]
            public class Input
            {
                public string name;
                public string label;
                public string type;
            }

            public Material material;
            public List<Input> inputs = new List<Input>();
            [NonSerialized] private Material instance;
            [NonSerialized] private Material instanceSource;

            public void GetPorts(List<Port> ports)
            {
                foreach (Input input in inputs)
                    ports.Add(new Port(input.name, PortDirection.Input, input.type, input.label));
                ports.Add(new Port("Material", PortDirection.Output, "Material"));
            }

            public string AddInput(string propertyName, string label, string type)
            {
                if (material == null || !material.HasProperty(propertyName)) return null;
                Input existing = inputs.Find(input => input.name == propertyName);
                if (existing != null)
                {
                    existing.type = type;
                    existing.label = label;
                    return propertyName;
                }
                inputs.Add(new Input { name = propertyName, label = label, type = type });
                return propertyName;
            }

            public Material GetInstance()
            {
                if (material == null) { ReleaseInstance(); return null; }
                if (instance == null || instanceSource != material || instance.shader != material.shader)
                {
                    ReleaseInstance();
                    instance = new Material(material) { hideFlags = HideFlags.HideAndDontSave };
                    instanceSource = material;
                }
                else instance.CopyPropertiesFromMaterial(material);
                return instance;
            }

            public void ReleaseInstance()
            {
                if (instance != null)
                {
                    if (Application.isPlaying) UnityEngine.Object.Destroy(instance);
                    else UnityEngine.Object.DestroyImmediate(instance);
                }
                instance = null;
                instanceSource = null;
            }
        }

        [Serializable, GraphNode("Mesh Renderer", Category = "Output", Scope = "NodeGraph.Advanced")]
        public class MeshRendererNode : INodePortSource
        {
            public Mesh mesh;
            public void GetPorts(List<Port> ports) =>
                ports.Add(new Port("Material", PortDirection.Input, "Material"));
        }

        public override bool TryGetOutputValue(int index, string output, out object value)
        {
            object model = GetNode(index).model;
            if (model is ColorNode color && output == "Color")
            { value = color.value; return true; }
            if (model is MaterialNode material && output == "Material")
            {
                Material instance = material.GetInstance();
                if (instance != null)
                    foreach (GraphConnection link in Connections)
                    {
                        if (link == null || link.targetNode != index || !instance.HasProperty(link.inputName) ||
                            !TryGetOutputValue(link.sourceNode, link.outputName, out object incoming)) continue;
                        if (incoming is float number) instance.SetFloat(link.inputName, number);
                        else if (incoming is Color colorValue) instance.SetColor(link.inputName, colorValue);
                        else if (incoming is Vector2 vector2)
                            instance.SetVector(link.inputName, new Vector4(vector2.x, vector2.y, 0f, 0f));
                        else if (incoming is Vector3 vector3)
                            instance.SetVector(link.inputName, new Vector4(vector3.x, vector3.y, vector3.z, 0f));
                        else if (incoming is Vector4 vector4) instance.SetVector(link.inputName, vector4);
                        else if (incoming is Texture texture) instance.SetTexture(link.inputName, texture);
                        else if (incoming == null) instance.SetTexture(link.inputName, null);
                    }
                value = instance;
                return true;
            }
            return base.TryGetOutputValue(index, output, out value);
        }

        private void OnDisable()
        {
            for (int i = 0; i < NodeCount; i++)
                if (GetNode(i).model is MaterialNode material) material.ReleaseInstance();
        }

        public override void DeleteNodes(IReadOnlyCollection<int> nodeIndices)
        {
            foreach (int index in nodeIndices)
                if (index >= 0 && index < NodeCount && GetNode(index).model is MaterialNode material)
                    material.ReleaseInstance();
            base.DeleteNodes(nodeIndices);
        }

        protected override void ConfigureCatalog(NodeCatalog catalog) =>
            catalog.Register<MaterialNode>("Material", "Constants");

        public void SeedDemo()
        {
            if (NodeCount != 0) return;
            CreateNode("Float", new Vector2(30f, 40f));
            CreateNode("Vector2", new Vector2(30f, 150f));
            CreateNode("Vector3", new Vector2(30f, 270f));
            CreateNode("Vector4", new Vector2(30f, 390f));
            CreateNode("Color", new Vector2(290f, 40f));
            CreateNode("Texture", new Vector2(290f, 180f));
            CreateNode("Material", new Vector2(550f, 80f));
            CreateNode("Mesh Renderer", new Vector2(800f, 80f));
            Connect(new GraphConnection(6, "Material", 7, "Material"));
        }
    }
}
