using UnityEngine;

namespace PiDev.NodeGraph.Demos
{
    public enum DialogueGraphStorage { Embedded, External }

    /// <summary>Uses a scene-owned graph or an external graph asset.</summary>
    [AddComponentMenu("Pi-Dev/NodeGraph/Dialogue Demo")]
    public class DialogueDemoHost : MonoBehaviour
    {
        [SerializeField] private DialogueGraphStorage storage;
        [SerializeField, HideInInspector] private DialogueDemoGraph graph;
        [SerializeField, HideInInspector] private DialogueDemoGraph externalGraph;

        public DialogueGraphStorage Storage => storage;
        public DialogueDemoGraph Graph => storage == DialogueGraphStorage.External ? externalGraph : graph;

        private void Reset() => EnsureGraph();

        public DialogueDemoGraph EnsureGraph()
        {
            if (storage == DialogueGraphStorage.External) return externalGraph;
            if (graph != null) return graph;
            graph = ScriptableObject.CreateInstance<DialogueDemoGraph>();
            graph.name = name + " Dialogue";
            graph.SeedBegin();
            return graph;
        }
    }
}
