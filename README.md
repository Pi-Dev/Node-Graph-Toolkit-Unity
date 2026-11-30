# Pi-Dev Node Graph Toolkit

Pi-Dev Node Graph Toolkit is a Unity framework for creating custom node-graph visual editors around your own data and logic. 

Define nodes as serializable C# classes, describe their ports with attributes, and use the included canvas, drawers, and Inspector integration to build an editor that fits your project. 

> **Status:** This package is **bleeding edge**, constantly evolving, but is already usable. However, the package API and serialized format may change a lot during bleeding-edge; existing graph assets are not guaranteed to migrate between versions.

## Features 

- Define nodes with serializable C# classes, attributes, or interfaces.
- Unlike other solutions, each graph type has its own editor window.
- In fact, the graph view is a IMGUI component, so you have full control on your Editor windows.
- Renderer-independed paradigm, you may even create custom Node Graphs via UGUI or runtime game objects, but the library only provides Editor resources out-of-the-box.
- Store graphs as Unity assets, embed them in a scene, or connect your own graph storage.
- Fully customizable appearance. Override nodes, ports, frames, overlays, and connections.
- Edit node properties and graph appearance in Unity’s Inspector.

## The techy stuff 

- You can build your nodes by either using small annotated classes, subclass or implement interfaces. For the node definitions we prefer annotations, and for custom node drawers, we prefer interface implementations.
- **Small node models:** `[GraphNode]`, `[Input]`, `[Output]`, `[Result]`, `[Evaluate]`, and `[NodePorts]`; `IGraphNode` is available for explicit node implementations.
- **Scoped discovery.** A graph's `[GraphScope]` selects its annotated node types. A `[GraphNode]` can set `Scope` directly or inherit it from an enclosing `[GraphScope]` class; `ConfigureCatalog` can register additional types or factories.
- **Ready-to-use storage.** `SerializableGraphAsset` owns nodes, connections, positions, titles, sizes, and appearance overrides. Implement `INodeGraph` directly when another storage model fits better.
- **An editable canvas.** Pan, zoom, add nodes from a search menu, connect and reconnect ports, select nodes and links, and inspect them in Unity's Inspector. Customize it via `NodeGraphView` for the graph canvas, `GraphEditorWidget` for editor interactions, and `GraphWindowBase` / `SerializableGraphWindow` for window hosting.
- **Custom drawing.** `BaseNodeDrawer` starts with geometry and ports; `NodeDrawer` adds a configurable frame, controls, sockets, and overlay; `InspectorNodeDrawer` draws serialized properties (with efficient RenderTexture based cache). Connection drawing is configurable separately.
- **Inspector and appearance:** `SerializedProperty`-based node editing, per-node and per-connection inspectors via `NodeInspectorSelection` and `ConnectionInspectorSelection`, and JSON-backed appearance overrides.

## Demo Graph Windows 

The **basic demo** shows the standard graph workflow: create nodes from the picker, edit unconnected inputs, and connect values between nodes. Its Number, Add, and Formula nodes demonstrate attribute-based node definitions and the default inspector-backed drawer.

The **dialogue demo** models a basic conversation system as a graph. It includes character and variable setup, dialogue text, questions and answer branches, variable access, and Unity Event triggers. `DialogueDemoHost` demonstrates both embedded graph data and an external graph asset. This is an editor-only graph example; it does not include a dialogue runtime, and is maybe incomplete for a game anyways. 

The **advanced demo** shows how to build powerful custom node visuals and behavior. It includes float and vector constants, a color node drawn directly by a `BaseNodeDrawer`, a texture node with a custom body, a material node with typed property outputs, and a mesh preview node where you can connect things and see the model updated as you edit the graph. 

NodeGraph is mostly an **authoring framework**, not a general runtime graph executor. The dialogue demo, for example, demonstrates editing and serialization; it does not run conversations in a game.

## Install

The Unity package is in `Packages/com.pidev.nodegraph` and declares a dependency on `com.unity.nuget.newtonsoft-json` in its manifest.

- **From this repository:** Keep the package in the project's `Packages` directory; Unity treats it as an embedded package.
- **From a Git repository containing this folder:** In Package Manager, choose **Install package from Git URL** and use `https://github.com/OWNER/REPO.git?path=/Packages/com.pidev.nodegraph`. Replace `OWNER/REPO` with the repository you publish. If the package is the repository root, omit the `?path=...` suffix.
- **From a local copy outside a Unity project:** In Package Manager, choose **Install package from disk** and select this folder's `package.json`.

See Unity's [Git package](https://docs.unity3d.com/Manual/upm-git.html) and [local package](https://docs.unity3d.com/Manual/upm-ui-local.html) instructions for details.

## Try a demo

Open one of these windows from **Window > Pi-Dev NodeGraph**:

| Window | Source | Demonstrates |
| --- | --- | --- |
| **Demo** | [`Demos/Basic`](Demos/Basic/) | Attribute-based Number and Add nodes; a Formula node with dynamic ports and a custom property drawer. |
| **Dialogue Demo** | [`Demos/Dialogue`](Demos/Dialogue/) | Branching dialogue data, dynamic answer ports, and a `DialogueDemoHost` that can use an embedded or external graph. |
| **Advanced Demo** | [`Demos/Advanced`](Demos/Advanced/) | Custom node drawers, a color panel, texture selection, material property inputs, and mesh previews. |

Each window can create a temporary example graph. To keep your changes, create a graph asset from **Assets > Create > Pi-Dev**, then open that asset or assign it in the corresponding window. The demos are examples, not required base classes for your own nodes.

## Define a graph and nodes

The simplest graph can inherit the provided serializable asset. Match the graph's scope with the scope on each node you want discovered:

```csharp
using System;
using PiDev.NodeGraph;
using UnityEngine;

namespace MyGame.Graphs
{
    [CreateAssetMenu(menuName = "Graphs/Math Graph")]
    [GraphScope("MyGame.Math")]
    public class MathGraph : SerializableGraphAsset { }

    [Serializable, GraphNode("Number", Category = "Values", Scope = "MyGame.Math")]
    public class NumberNode
    {
        [Output] public float value;
    }

    [Serializable, GraphNode("Add", Category = "Math", Scope = "MyGame.Math")]
    public class AddNode
    {
        [Input] public float a;
        [Input] public float b;
        [Output, Result] public float result;

        [Evaluate]
        private void Evaluate() => result = a + b;
    }
}
```

Port names default to their member names. `[Input("A")]` or `[Output("Result")]` gives a port a stable explicit name; `Label` can change what is shown without changing that identity. Set `DefaultConnection = true` on a port attribute to make it the automatic target when a newly created node has multiple compatible ports. Unconnected inputs remain editable. `[Result]` marks a computed output rather than an authored value. Evaluation is requested through `TryGetOutputValue`; it is not an automatic per-frame runtime loop.

To display an asset in its own window, put a host like this in an Editor assembly that references `PiDev.NodeGraph` and `PiDev.NodeGraph.Editor`:

```csharp
using System;
using MyGame.Graphs;
using PiDev.NodeGraph.Editor;
using UnityEditor;

public class MathGraphWindow : SerializableGraphWindow
{
    protected override Type GraphAssetType => typeof(MathGraph);
    protected override string WindowTitle => "Math Graph";

    [MenuItem("Window/Math Graph")]
    public static void Open() => GetWindow<MathGraphWindow>().Show();
}
```

Open **Window > Math Graph**, then create an asset with **New** or assign an existing `MathGraph` asset in the window's toolbar. See [`DemoGraphEditor.cs`](Demos/Basic/Editor/DemoGraphEditor.cs) for a host with a customized node drawer.

## Extend it

### Dynamic ports and behavior

Use `[NodePorts]` on a method taking `List<Port>` when ports depend on model data. `INodePortSource` supplies the same capability through an interface. Use `[Evaluate]` or `INodeEvaluation` for computed behavior, and `[NodeTitle]` for a title derived from the model. A graph can explicitly register node types in `ConfigureCatalog`, including types whose construction needs a factory.

Implement `INodeCustomPropertySource` to expose typed values that are not declared model fields. `InspectorNodeDrawer` draws supported types automatically, measures their rows, and aligns a property with a socket when its `NodeCustomProperty` specifies a `portName` and `portDirection`. The host's serialized property source handles committing edits; custom property setters update the model value.

Ports have a **name** for connection identity, a separate display **label**, a type name, and a direction. Input capacity defaults to one connection; outputs may feed multiple connections. `Port.maxConnections` can change an input's capacity.

### Drawers and appearance

The drawing stages run in order: **frame, controls, overlay**. `NodeDrawer` exposes actions for those stages and for the header, body, ports, labels, and sockets. You can replace one action without subclassing, or derive a drawer when it owns interaction state. `InspectorNodeDrawer` supports per-property drawing overrides while retaining Unity's `SerializedProperty` workflow.

`NodeDrawerSettings` controls geometry and colors. `ConnectionDrawer` controls curves, colors, thickness, and glow. Node and connection appearance changes made in the Inspector are stored as JSON overrides on the graph. See [`AdvancedDemoDrawers.cs`](Demos/Advanced/Editor/AdvancedDemoDrawers.cs) for complete custom-drawer examples.

### Host and storage boundaries

`NodeGraphView` draws into the rectangle supplied by its host; it does not assume it owns an entire Editor window. `GraphEditorWidget` provides the usual editor interactions, and `GraphWindowBase` provides a window host with asset selection and view commands. `SerializableGraphWindow` connects that host to `SerializableGraphAsset` and Unity's Inspector.

The core interfaces and model storage are separate from the Editor assembly. A custom graph can implement `INodeGraph`, `IGraphViewActions`, and the optional catalog or editing interfaces when `SerializableGraphAsset` is not suitable.

## Package layout

```text
com.pidev.nodegraph/
├── NodeGraphCore.cs             Graph and port contracts
├── NodePortAttributes.cs        Node and port annotations
├── SerializableGraphAsset.cs    Default serializable storage
├── Editor/                     Canvas, drawers, widgets, Inspector integration
└── Demos/                      Basic, Dialogue, and Advanced examples
```

The package's public C# namespaces are `PiDev.NodeGraph`, `PiDev.NodeGraph.Editor`, `PiDev.NodeGraph.Editor.Views`, and `PiDev.NodeGraph.Demos`.
