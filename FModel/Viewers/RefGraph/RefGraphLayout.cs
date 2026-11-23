using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.Msagl.Core;
using Microsoft.Msagl.Core.Geometry;
using Microsoft.Msagl.Core.Geometry.Curves;
using Microsoft.Msagl.Core.Layout;
using Microsoft.Msagl.Layout.Layered;
using Microsoft.Msagl.Miscellaneous;

namespace FModel.Viewers.RefGraph;

/// <summary>
/// Layered (Sugiyama) layout via MSAGL, flowing left → right along import edges: referencers end up left
/// of the root, dependencies right of it. Only node positions are computed; edges are drawn as curves by the scene.
/// </summary>
public static class RefGraphLayout
{
    public const float NodeHeight = 46f;
    public const float NodeSeparation = 16f;
    public const float LayerSeparation = 110f;

    public static void Apply(RefGraphModel graph, Func<RefNode, float> measureWidth, CancellationToken cancellationToken = default)
    {
        foreach (var node in graph.Nodes)
        {
            node.Width = measureWidth(node);
            node.Height = NodeHeight;
        }

        if (graph.Nodes.Count == 1)
        {
            var only = graph.Nodes[0];
            only.X = -only.Width / 2;
            only.Y = -only.Height / 2;
            return;
        }

        var geometry = new GeometryGraph();
        var map = new Dictionary<RefNode, Node>(graph.Nodes.Count);
        foreach (var node in graph.Nodes)
        {
            // Sizes are given in final (rotated) orientation; MSAGL applies Transformation to the layering itself.
            var msaglNode = new Node(CurveFactory.CreateRectangle(node.Width, node.Height, new Point()), node);
            geometry.Nodes.Add(msaglNode);
            map[node] = msaglNode;
        }

        foreach (var edge in graph.Edges)
            geometry.Edges.Add(new Edge(map[edge.From], map[edge.To]));

        var settings = new SugiyamaLayoutSettings
        {
            NodeSeparation = NodeSeparation,
            LayerSeparation = LayerSeparation,
            LayeringOnly = true,
            BrandesThreshold = int.MaxValue,
            Transformation = PlaneTransformation.Rotation(Math.PI / 2),
        };

        var cancelToken = new CancelToken();
        using (cancellationToken.Register(() => cancelToken.Canceled = true))
            LayoutHelpers.CalculateLayout(geometry, settings, cancelToken);
        cancellationToken.ThrowIfCancellationRequested();

        foreach (var (node, msaglNode) in map)
        {
            var center = msaglNode.Center;
            // MSAGL's Y axis points up; the scene's points down.
            node.X = (float) center.X - node.Width / 2;
            node.Y = (float) -center.Y - node.Height / 2;
        }

        // Make sure importers end up left of what they import, whatever the rotation convention.
        double forward = 0;
        foreach (var edge in graph.Edges)
            forward += Math.Sign(edge.To.X - edge.From.X);
        if (forward < 0)
        {
            foreach (var node in graph.Nodes)
                node.X = -node.X - node.Width;
        }
    }
}
