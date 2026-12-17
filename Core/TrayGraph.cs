using System;
using System.Collections.Generic;
using System.Linq;

namespace CableRoute.Core
{
    public enum GraphEdgeKind
    {
        StraightTray,
        Fitting,
        ConnectorLink,
        ToleranceBridge
    }

    public sealed class GraphNode
    {
        public int NodeId { get; set; }
        public Point3D Position { get; set; }
        public int OwnerElementId { get; set; }
        public string PortId { get; set; } = "";
        public bool IsFittingPort { get; set; }
    }

    public sealed class GraphEdge
    {
        public int FromNodeId { get; set; }
        public int ToNodeId { get; set; }
        public double LengthM { get; set; }
        public double Cost { get; set; }
        public GraphEdgeKind Kind { get; set; }
        public int OwnerElementId { get; set; }
        public List<Point3D> Polyline { get; set; } = new List<Point3D>();
    }

    public sealed class SegmentStop
    {
        public double T { get; set; }
        public int NodeId { get; set; }
        public Point3D Position { get; set; }
    }

    /// <summary>
    /// Reusable, read-only topological graph of cable trays and fittings built from a TrayNetworkSnapshot.
    /// </summary>
    public sealed class TrayGraph
    {
        public TrayNetworkSnapshot Snapshot { get; }
        public RouteOptions Options { get; }

        public List<GraphNode> Nodes { get; } = new List<GraphNode>();
        public List<List<GraphEdge>> Adjacency { get; } = new List<List<GraphEdge>>();

        public Dictionary<int, TraySegmentData> SegmentsById { get; } = new Dictionary<int, TraySegmentData>();
        public Dictionary<int, TrayFittingData> FittingsById { get; } = new Dictionary<int, TrayFittingData>();
        public Dictionary<int, EquipmentAnchorData> EquipmentsById { get; } = new Dictionary<int, EquipmentAnchorData>();

        /// <summary>Ordered parameter stops along each TraySegment (including start t=0, interior taps, end t=1).</summary>
        public Dictionary<int, List<SegmentStop>> SegmentStops { get; } = new Dictionary<int, List<SegmentStop>>();

        /// <summary>Port node IDs belonging to each TrayFitting.</summary>
        public Dictionary<int, List<int>> FittingPortNodes { get; } = new Dictionary<int, List<int>>();

        public int ToleranceBridgeEdgeCount { get; private set; }

        private readonly Dictionary<string, int> _portToNode = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly HashSet<long> _linkedNodePairs = new HashSet<long>();

        private TrayGraph(TrayNetworkSnapshot snapshot, RouteOptions options)
        {
            Snapshot = snapshot ?? new TrayNetworkSnapshot();
            Options = options ?? new RouteOptions();
        }

        public static TrayGraph Build(TrayNetworkSnapshot snapshot, RouteOptions options = null)
        {
            var graph = new TrayGraph(snapshot, options ?? new RouteOptions());
            graph.BuildInternal();
            return graph;
        }

        private int AddNode(Point3D pos, int ownerElementId, string portId, bool isFittingPort)
        {
            int id = Nodes.Count;
            Nodes.Add(new GraphNode
            {
                NodeId = id,
                Position = pos,
                OwnerElementId = ownerElementId,
                PortId = portId ?? "",
                IsFittingPort = isFittingPort
            });
            Adjacency.Add(new List<GraphEdge>());
            if (!string.IsNullOrEmpty(portId) && !_portToNode.ContainsKey(portId))
                _portToNode[portId] = id;
            return id;
        }

        private void AddUndirectedEdge(int a, int b, double lengthM, double cost, GraphEdgeKind kind, int ownerElementId, List<Point3D> forwardPoly)
        {
            if (a == b) return;
            var polyForward = forwardPoly ?? new List<Point3D> { Nodes[a].Position, Nodes[b].Position };
            var polyBackward = new List<Point3D>(polyForward);
            polyBackward.Reverse();

            Adjacency[a].Add(new GraphEdge
            {
                FromNodeId = a,
                ToNodeId = b,
                LengthM = lengthM,
                Cost = cost,
                Kind = kind,
                OwnerElementId = ownerElementId,
                Polyline = polyForward
            });
            Adjacency[b].Add(new GraphEdge
            {
                FromNodeId = b,
                ToNodeId = a,
                LengthM = lengthM,
                Cost = cost,
                Kind = kind,
                OwnerElementId = ownerElementId,
                Polyline = polyBackward
            });
        }

        private static long PairKey(int a, int b)
        {
            int lo = a < b ? a : b;
            int hi = a < b ? b : a;
            return ((long)lo << 32) | (uint)hi;
        }

        private void BuildInternal()
        {
            foreach (var eq in Snapshot.Equipments)
            {
                if (eq != null && !EquipmentsById.ContainsKey(eq.ElementId))
                    EquipmentsById[eq.ElementId] = eq;
            }

            var allPorts = new List<ConnectorInfo>();
            var segInteriorPorts = new Dictionary<int, List<Tuple<double, ConnectorInfo>>>();

            // 1. Create nodes for straight/riser cable tray segments
            foreach (var seg in Snapshot.Segments)
            {
                if (seg == null || SegmentsById.ContainsKey(seg.ElementId)) continue;
                SegmentsById[seg.ElementId] = seg;

                double segLen = seg.LengthM > 1e-6 ? seg.LengthM : seg.StartPoint.DistanceTo(seg.EndPoint);
                seg.LengthM = segLen;

                int startNode = AddNode(seg.StartPoint, seg.ElementId, "", false);
                int endNode = AddNode(seg.EndPoint, seg.ElementId, "", false);

                var stops = new List<SegmentStop>
                {
                    new SegmentStop { T = 0.0, NodeId = startNode, Position = seg.StartPoint },
                    new SegmentStop { T = 1.0, NodeId = endNode, Position = seg.EndPoint }
                };

                if (seg.Ports != null)
                {
                    foreach (var port in seg.Ports)
                    {
                        if (port == null || string.IsNullOrEmpty(port.PortId)) continue;
                        allPorts.Add(port);

                        double dStart = port.Origin.DistanceTo(seg.StartPoint);
                        double dEnd = port.Origin.DistanceTo(seg.EndPoint);
                        if (dStart <= 0.025 && dStart <= dEnd)
                        {
                            _portToNode[port.PortId] = startNode;
                            if (string.IsNullOrEmpty(Nodes[startNode].PortId))
                                Nodes[startNode].PortId = port.PortId;
                        }
                        else if (dEnd <= 0.025)
                        {
                            _portToNode[port.PortId] = endNode;
                            if (string.IsNullOrEmpty(Nodes[endNode].PortId))
                                Nodes[endNode].PortId = port.PortId;
                        }
                        else
                        {
                            // Interior tap/branch connector along the tray segment
                            Point3D proj = port.Origin.ProjectOntoSegment(seg.StartPoint, seg.EndPoint, out double t, out _);
                            int tapNode = AddNode(proj, seg.ElementId, port.PortId, false);
                            stops.Add(new SegmentStop { T = t, NodeId = tapNode, Position = proj });
                        }
                    }
                }

                SegmentStops[seg.ElementId] = stops;
            }

            // 2. Create nodes and internal centerline edges for fittings (elbows, risers, tees, crosses, reducers)
            int arcSamples = Math.Max(2, Options.ArcSampleCount);
            foreach (var fit in Snapshot.Fittings)
            {
                if (fit == null || FittingsById.ContainsKey(fit.ElementId)) continue;
                FittingsById[fit.ElementId] = fit;

                var portNodes = new List<int>();
                var ports = fit.Ports ?? new List<ConnectorInfo>();
                for (int i = 0; i < ports.Count; i++)
                {
                    var p = ports[i];
                    if (p == null) continue;
                    allPorts.Add(p);
                    int nodeId = AddNode(p.Origin, fit.ElementId, p.PortId, true);
                    portNodes.Add(nodeId);
                }
                FittingPortNodes[fit.ElementId] = portNodes;

                for (int i = 0; i < portNodes.Count; i++)
                {
                    for (int j = i + 1; j < portNodes.Count; j++)
                    {
                        var p1 = ports[i];
                        var p2 = ports[j];
                        var segPath = FittingLengthCalculator.Compute(
                            p1.Origin, p1.OutwardDirection,
                            p2.Origin, p2.OutwardDirection,
                            fit.CenterPoint, arcSamples);

                        AddUndirectedEdge(
                            portNodes[i], portNodes[j],
                            segPath.LengthM, segPath.LengthM,
                            GraphEdgeKind.Fitting, fit.ElementId,
                            segPath.Polyline);
                    }
                }
            }

            // 3. Connect explicit Revit Connector links
            var physicallyLinkedNodes = new HashSet<int>();
            foreach (var p in allPorts)
            {
                if (string.IsNullOrEmpty(p.PortId) || !_portToNode.TryGetValue(p.PortId, out int nodeA))
                    continue;
                if (p.ConnectedPortIds == null) continue;

                foreach (var peerId in p.ConnectedPortIds)
                {
                    if (string.IsNullOrEmpty(peerId) || !_portToNode.TryGetValue(peerId, out int nodeB))
                        continue;
                    if (nodeA == nodeB) continue;

                    double dist = Nodes[nodeA].Position.DistanceTo(Nodes[nodeB].Position);
                    if (dist > 0.05) continue;

                    long key = PairKey(nodeA, nodeB);
                    if (_linkedNodePairs.Add(key))
                    {
                        AddUndirectedEdge(nodeA, nodeB, dist, dist, GraphEdgeKind.ConnectorLink, 0, null);
                    }
                    physicallyLinkedNodes.Add(nodeA);
                    physicallyLinkedNodes.Add(nodeB);
                }
            }

            // 4. Connect coincident endpoints/ports from different elements within 2mm using O(N) spatial hash
            const double exactTouchM = 0.002;
            int baseNodeCount = Nodes.Count;
            var exactGrid = BuildSpatialGrid(Enumerable.Range(0, baseNodeCount), exactTouchM);
            foreach (var pair in EnumerateNearbyPairs(exactGrid, exactTouchM))
            {
                int i = pair.Item1;
                int j = pair.Item2;
                if (Nodes[i].OwnerElementId == Nodes[j].OwnerElementId) continue;
                double dist = Nodes[i].Position.DistanceTo(Nodes[j].Position);
                if (dist <= exactTouchM)
                {
                    long key = PairKey(i, j);
                    if (_linkedNodePairs.Add(key))
                    {
                        AddUndirectedEdge(i, j, dist, dist, GraphEdgeKind.ConnectorLink, 0, null);
                    }
                    physicallyLinkedNodes.Add(i);
                    physicallyLinkedNodes.Add(j);
                }
            }

            // 5. Optional tolerance bridging for small gaps (open ends within ToleranceBridgeMm)
            if (Options.EnableToleranceBridge && Options.ToleranceBridgeMm > 2.0)
            {
                double tolM = Options.ToleranceBridgeMm / 1000.0;
                const double bridgePenalty = 0.001; // prefer exact paths over tolerance bridges when lengths match

                var openNodes = new List<int>();
                for (int i = 0; i < baseNodeCount; i++)
                {
                    if (!physicallyLinkedNodes.Contains(i))
                        openNodes.Add(i);
                }

                // 5a. Open port to open port via O(N) spatial hash
                var tolGrid = BuildSpatialGrid(openNodes, tolM);
                foreach (var pair in EnumerateNearbyPairs(tolGrid, tolM))
                {
                    int ni = pair.Item1;
                    int nj = pair.Item2;
                    if (Nodes[ni].OwnerElementId == Nodes[nj].OwnerElementId) continue;
                    double dist = Nodes[ni].Position.DistanceTo(Nodes[nj].Position);
                    if (dist > exactTouchM && dist <= tolM)
                    {
                        long key = PairKey(ni, nj);
                        if (_linkedNodePairs.Add(key))
                        {
                            AddUndirectedEdge(ni, nj, dist, dist + bridgePenalty, GraphEdgeKind.ToleranceBridge, 0, null);
                            ToleranceBridgeEdgeCount++;
                        }
                    }
                }

                // 5b. Open port touching the interior of another tray segment (e.g. unattached T-branch)
                foreach (int openNodeId in openNodes)
                {
                    var openNode = Nodes[openNodeId];
                    int bestSegId = 0;
                    double bestT = 0;
                    double bestDist = tolM + 1.0;
                    Point3D bestProj = Point3D.Zero;

                    foreach (var seg in SegmentsById.Values)
                    {
                        if (seg.ElementId == openNode.OwnerElementId) continue;
                        Point3D proj = openNode.Position.ProjectOntoSegment(seg.StartPoint, seg.EndPoint, out double t, out double dist);
                        if (t > 0.01 && t < 0.99 && dist <= tolM && dist < bestDist)
                        {
                            bestDist = dist;
                            bestSegId = seg.ElementId;
                            bestT = t;
                            bestProj = proj;
                        }
                    }

                    if (bestSegId > 0)
                    {
                        int bridgeTargetNode = AddNode(bestProj, bestSegId, "", false);
                        SegmentStops[bestSegId].Add(new SegmentStop
                        {
                            T = bestT,
                            NodeId = bridgeTargetNode,
                            Position = bestProj
                        });
                        AddUndirectedEdge(
                            openNodeId, bridgeTargetNode,
                            bestDist, bestDist + bridgePenalty,
                            GraphEdgeKind.ToleranceBridge, 0, null);
                        ToleranceBridgeEdgeCount++;
                    }
                }
            }

            // 6. Finalize tray segment sub-edges sorted by parameter t
            foreach (var kv in SegmentStops)
            {
                var seg = SegmentsById[kv.Key];
                var stops = kv.Value;
                stops.Sort((x, y) => x.T.CompareTo(y.T));

                for (int i = 0; i < stops.Count - 1; i++)
                {
                    var s0 = stops[i];
                    var s1 = stops[i + 1];
                    if (s0.NodeId == s1.NodeId) continue;

                    double subLen = Math.Max(0.0, (s1.T - s0.T) * seg.LengthM);
                    AddUndirectedEdge(
                        s0.NodeId, s1.NodeId,
                        subLen, subLen,
                        GraphEdgeKind.StraightTray, seg.ElementId,
                        new List<Point3D> { s0.Position, s1.Position });
                }
            }
        }

        private struct CellKey : IEquatable<CellKey>
        {
            public readonly int X, Y, Z;
            public CellKey(int x, int y, int z) { X = x; Y = y; Z = z; }
            public bool Equals(CellKey other) => X == other.X && Y == other.Y && Z == other.Z;
            public override bool Equals(object obj) => obj is CellKey k && Equals(k);
            public override int GetHashCode()
            {
                unchecked
                {
                    int h = X * 73856093;
                    h ^= Y * 19349663;
                    h ^= Z * 83492791;
                    return h;
                }
            }
        }

        private Dictionary<CellKey, List<int>> BuildSpatialGrid(IEnumerable<int> nodeIds, double cellSize)
        {
            double inv = 1.0 / Math.Max(cellSize, 1e-4);
            var grid = new Dictionary<CellKey, List<int>>();
            foreach (int nid in nodeIds)
            {
                Point3D p = Nodes[nid].Position;
                var key = new CellKey(
                    (int)Math.Floor(p.X * inv),
                    (int)Math.Floor(p.Y * inv),
                    (int)Math.Floor(p.Z * inv));
                if (!grid.TryGetValue(key, out var bucket))
                {
                    bucket = new List<int>(4);
                    grid[key] = bucket;
                }
                bucket.Add(nid);
            }
            return grid;
        }

        private IEnumerable<Tuple<int, int>> EnumerateNearbyPairs(Dictionary<CellKey, List<int>> grid, double radius)
        {
            double rSq = radius * radius;
            foreach (var kv in grid)
            {
                CellKey c = kv.Key;
                List<int> listA = kv.Value;

                // Same cell pairs
                for (int i = 0; i < listA.Count; i++)
                {
                    int a = listA[i];
                    Point3D pa = Nodes[a].Position;
                    for (int j = i + 1; j < listA.Count; j++)
                    {
                        int b = listA[j];
                        if ((pa - Nodes[b].Position).LengthSquared <= rSq)
                            yield return Tuple.Create(a, b);
                    }
                }

                // Positive-half neighbor cells (13 neighbors) to visit every cell pair once
                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        for (int dz = -1; dz <= 1; dz++)
                        {
                            if (dx < 0 || (dx == 0 && dy < 0) || (dx == 0 && dy == 0 && dz <= 0))
                                continue;
                            var nbKey = new CellKey(c.X + dx, c.Y + dy, c.Z + dz);
                            if (!grid.TryGetValue(nbKey, out var listB)) continue;

                            for (int i = 0; i < listA.Count; i++)
                            {
                                int a = listA[i];
                                Point3D pa = Nodes[a].Position;
                                for (int j = 0; j < listB.Count; j++)
                                {
                                    int b = listB[j];
                                    if ((pa - Nodes[b].Position).LengthSquared <= rSq)
                                        yield return Tuple.Create(a, b);
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}
