using System;
using System.Collections.Generic;
using System.Linq;

namespace CableRoute.Core
{
    public sealed class ResolvedAnchor
    {
        public EndpointKind Kind { get; set; } = EndpointKind.Unresolved;
        public int ResolvedElementId { get; set; }
        public string DisplayLabel { get; set; } = "";
        public List<int> AmbiguousElementIds { get; set; } = new List<int>();

        // Attachment on the cable tray graph
        public bool Attached { get; set; }
        public bool IsOnSegment { get; set; }
        public int AttachedTrayElementId { get; set; }
        public double SegmentT { get; set; }
        public Point3D AttachPoint { get; set; }
        public double OffTrayDistanceM { get; set; }
        public double NearestTrayDistanceM { get; set; }
    }

    /// <summary>
    /// Shortest-path router and quantity takeoff calculator over a TrayGraph.
    /// </summary>
    public sealed class PathRouter
    {
        private readonly TrayGraph _graph;

        public PathRouter(TrayGraph graph)
        {
            _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        }

        public static string NormalizeToken(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            var chars = new List<char>(raw.Length);
            bool prevSpace = false;
            foreach (char ch in raw.Trim())
            {
                if (char.IsWhiteSpace(ch))
                {
                    if (!prevSpace) chars.Add(' ');
                    prevSpace = true;
                }
                else
                {
                    chars.Add(char.ToUpperInvariant(ch));
                    prevSpace = false;
                }
            }
            return new string(chars.ToArray());
        }

        public ResolvedAnchor ResolveEndpoint(string rawLabel, int explicitElementId, Point3D? pickPoint)
        {
            var anchor = new ResolvedAnchor();

            // 1. Explicit ElementId wins
            if (explicitElementId > 0)
            {
                if (TryResolveById(explicitElementId, anchor))
                {
                    AttachToGraph(anchor, pickPoint);
                    return anchor;
                }
            }

            // 2. Try parsing ElementId from label (e.g. "123456" or "#123456" or "ID:123456")
            string trimmed = (rawLabel ?? "").Trim();
            if (!string.IsNullOrEmpty(trimmed))
            {
                string idCandidate = trimmed;
                if (idCandidate.StartsWith("#")) idCandidate = idCandidate.Substring(1).Trim();
                else if (idCandidate.StartsWith("ID:", StringComparison.OrdinalIgnoreCase)) idCandidate = idCandidate.Substring(3).Trim();

                if (int.TryParse(idCandidate, out int parsedId) && parsedId > 0)
                {
                    if (TryResolveById(parsedId, anchor))
                    {
                        AttachToGraph(anchor, pickPoint);
                        return anchor;
                    }
                }
            }

            // 3. Match equipment / trays by label tokens
            string norm = NormalizeToken(rawLabel);
            if (string.IsNullOrEmpty(norm))
                return anchor;

            // Tiered matching: Mark / PanelName exact first, then Name / Comments / Tokens
            var exactMarkMatches = new List<int>();
            var exactOtherMatches = new List<int>();

            foreach (var eq in _graph.EquipmentsById.Values)
            {
                if (NormalizeToken(eq.Mark) == norm || NormalizeToken(eq.PanelName) == norm)
                {
                    exactMarkMatches.Add(eq.ElementId);
                }
                else if (NormalizeToken(eq.Name) == norm
                    || NormalizeToken(eq.Comments) == norm
                    || (eq.MatchTokens != null && eq.MatchTokens.Any(t => NormalizeToken(t) == norm)))
                {
                    exactOtherMatches.Add(eq.ElementId);
                }
            }

            List<int> winners = exactMarkMatches.Count > 0 ? exactMarkMatches : exactOtherMatches;
            if (winners.Count == 1)
            {
                TryResolveById(winners[0], anchor);
                AttachToGraph(anchor, pickPoint);
                return anchor;
            }
            if (winners.Count > 1)
            {
                anchor.Kind = EndpointKind.Ambiguous;
                anchor.AmbiguousElementIds = winners;
                return anchor;
            }

            // Also try matching tray segment or fitting by name
            var trayMatches = _graph.SegmentsById.Values
                .Where(s => NormalizeToken(s.Name) == norm)
                .Select(s => s.ElementId)
                .Concat(_graph.FittingsById.Values
                    .Where(f => NormalizeToken(f.Name) == norm)
                    .Select(f => f.ElementId))
                .ToList();

            if (trayMatches.Count == 1)
            {
                TryResolveById(trayMatches[0], anchor);
                AttachToGraph(anchor, pickPoint);
                return anchor;
            }
            if (trayMatches.Count > 1)
            {
                anchor.Kind = EndpointKind.Ambiguous;
                anchor.AmbiguousElementIds = trayMatches;
                return anchor;
            }

            return anchor;
        }

        private bool TryResolveById(int id, ResolvedAnchor anchor)
        {
            if (_graph.SegmentsById.TryGetValue(id, out var seg))
            {
                anchor.Kind = EndpointKind.TraySegment;
                anchor.ResolvedElementId = id;
                anchor.DisplayLabel = string.IsNullOrWhiteSpace(seg.Name) ? $"桥架 #{id}" : $"{seg.Name} (#{id})";
                return true;
            }
            if (_graph.FittingsById.TryGetValue(id, out var fit))
            {
                anchor.Kind = EndpointKind.TrayFitting;
                anchor.ResolvedElementId = id;
                anchor.DisplayLabel = string.IsNullOrWhiteSpace(fit.Name) ? $"桥架配件 #{id}" : $"{fit.Name} (#{id})";
                return true;
            }
            if (_graph.EquipmentsById.TryGetValue(id, out var eq))
            {
                anchor.Kind = EndpointKind.Equipment;
                anchor.ResolvedElementId = id;
                string tag = !string.IsNullOrWhiteSpace(eq.PanelName) ? eq.PanelName
                    : !string.IsNullOrWhiteSpace(eq.Mark) ? eq.Mark
                    : eq.Name;
                anchor.DisplayLabel = string.IsNullOrWhiteSpace(tag) ? $"设备 #{id}" : $"{tag} (#{id})";
                return true;
            }
            return false;
        }

        private void AttachToGraph(ResolvedAnchor anchor, Point3D? pickPoint)
        {
            if (anchor.Kind == EndpointKind.TraySegment)
            {
                var seg = _graph.SegmentsById[anchor.ResolvedElementId];
                if (pickPoint.HasValue)
                {
                    Point3D proj = pickPoint.Value.ProjectOntoSegment(seg.StartPoint, seg.EndPoint, out double t, out double dist);
                    anchor.IsOnSegment = true;
                    anchor.AttachedTrayElementId = seg.ElementId;
                    anchor.SegmentT = t;
                    anchor.AttachPoint = proj;
                    anchor.OffTrayDistanceM = dist;
                    anchor.NearestTrayDistanceM = dist;
                    anchor.Attached = true;
                }
                else
                {
                    anchor.IsOnSegment = true;
                    anchor.AttachedTrayElementId = seg.ElementId;
                    anchor.SegmentT = 0.5;
                    anchor.AttachPoint = Point3D.Lerp(seg.StartPoint, seg.EndPoint, 0.5);
                    anchor.OffTrayDistanceM = 0.0;
                    anchor.NearestTrayDistanceM = 0.0;
                    anchor.Attached = true;
                }
                return;
            }

            if (anchor.Kind == EndpointKind.TrayFitting)
            {
                var fit = _graph.FittingsById[anchor.ResolvedElementId];
                anchor.IsOnSegment = false;
                anchor.AttachedTrayElementId = fit.ElementId;
                anchor.AttachPoint = pickPoint ?? fit.CenterPoint;
                anchor.OffTrayDistanceM = 0.0;
                anchor.NearestTrayDistanceM = 0.0;
                anchor.Attached = true;
                return;
            }

            if (anchor.Kind == EndpointKind.Equipment)
            {
                var eq = _graph.EquipmentsById[anchor.ResolvedElementId];
                Point3D refPt = pickPoint ?? eq.Position;

                double bestDist = double.MaxValue;
                bool bestIsSeg = false;
                int bestId = 0;
                double bestT = 0.5;
                Point3D bestProj = Point3D.Zero;

                foreach (var seg in _graph.SegmentsById.Values)
                {
                    Point3D proj = refPt.ProjectOntoSegment(seg.StartPoint, seg.EndPoint, out double t, out double dist);
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        bestIsSeg = true;
                        bestId = seg.ElementId;
                        bestT = t;
                        bestProj = proj;
                    }
                }

                foreach (var fit in _graph.FittingsById.Values)
                {
                    double dist = refPt.DistanceTo(fit.CenterPoint);
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        bestIsSeg = false;
                        bestId = fit.ElementId;
                        bestProj = fit.CenterPoint;
                    }
                }

                anchor.NearestTrayDistanceM = bestDist < double.MaxValue ? bestDist : -1.0;
                if (bestId > 0 && bestDist <= _graph.Options.MaxEquipmentAttachDistanceM)
                {
                    anchor.Attached = true;
                    anchor.IsOnSegment = bestIsSeg;
                    anchor.AttachedTrayElementId = bestId;
                    anchor.SegmentT = bestT;
                    anchor.AttachPoint = bestProj;
                    anchor.OffTrayDistanceM = bestDist;
                }
            }
        }

        public void RouteAll(IEnumerable<CableRouteItem> items)
        {
            if (items == null) return;
            foreach (var item in items)
            {
                if (item != null) RouteItem(item);
            }
        }

        public void RouteItem(CableRouteItem item)
        {
            if (item == null) return;
            if (item.Count < 1) item.Count = 1;

            // Reset output fields
            item.SingleLengthM = 0.0;
            item.TotalLengthM = 0.0;
            item.StraightLengthM = 0.0;
            item.FittingLengthM = 0.0;
            item.VerticalRiseM = 0.0;
            item.StartOffTrayDistM = 0.0;
            item.EndOffTrayDistM = 0.0;
            item.ToleranceBridgeCount = 0;
            item.PathElementIds = new List<int>();
            item.PathPolyline = new List<Point3D>();
            item.StartIslandElementIds = new List<int>();
            item.EndIslandElementIds = new List<int>();
            item.GapNearStartElementId = 0;
            item.GapNearEndElementId = 0;
            item.GapDistanceM = 0.0;

            var startAnchor = ResolveEndpoint(item.StartLabel, item.StartElementId, item.StartPickPoint);
            if (startAnchor.Kind == EndpointKind.Unresolved)
            {
                item.Status = RouteStatus.StartNotFound;
                item.StatusMessage = $"未找到起点“{item.StartLabel}”，请在模型中点选指定。";
                return;
            }
            if (startAnchor.Kind == EndpointKind.Ambiguous)
            {
                item.Status = RouteStatus.AmbiguousStart;
                item.StatusMessage = $"起点“{item.StartLabel}”匹配到多个构件 ({string.Join(", ", startAnchor.AmbiguousElementIds)})，请点选指定。";
                return;
            }
            if (!startAnchor.Attached)
            {
                item.Status = RouteStatus.StartNoNearbyTray;
                string distHint = startAnchor.NearestTrayDistanceM >= 0
                    ? $"最近桥架距离 {startAnchor.NearestTrayDistanceM:0.##} m"
                    : "模型中无桥架";
                item.StatusMessage = $"起点 {startAnchor.DisplayLabel} 在 {_graph.Options.MaxEquipmentAttachDistanceM:0.##} m 内无桥架（{distHint}）。";
                return;
            }
            item.StartElementId = startAnchor.ResolvedElementId;
            item.StartOffTrayDistM = startAnchor.OffTrayDistanceM;

            var endAnchor = ResolveEndpoint(item.EndLabel, item.EndElementId, item.EndPickPoint);
            if (endAnchor.Kind == EndpointKind.Unresolved)
            {
                item.Status = RouteStatus.EndNotFound;
                item.StatusMessage = $"未找到终点“{item.EndLabel}”，请在模型中点选指定。";
                return;
            }
            if (endAnchor.Kind == EndpointKind.Ambiguous)
            {
                item.Status = RouteStatus.AmbiguousEnd;
                item.StatusMessage = $"终点“{item.EndLabel}”匹配到多个构件 ({string.Join(", ", endAnchor.AmbiguousElementIds)})，请点选指定。";
                return;
            }
            if (!endAnchor.Attached)
            {
                item.Status = RouteStatus.EndNoNearbyTray;
                string distHint = endAnchor.NearestTrayDistanceM >= 0
                    ? $"最近桥架距离 {endAnchor.NearestTrayDistanceM:0.##} m"
                    : "模型中无桥架";
                item.StatusMessage = $"终点 {endAnchor.DisplayLabel} 在 {_graph.Options.MaxEquipmentAttachDistanceM:0.##} m 内无桥架（{distHint}）。";
                return;
            }
            item.EndElementId = endAnchor.ResolvedElementId;
            item.EndOffTrayDistM = endAnchor.OffTrayDistanceM;

            // Resolve waypoints
            var chain = new List<ResolvedAnchor> { startAnchor };
            if (item.WaypointElementIds != null)
            {
                foreach (int wpId in item.WaypointElementIds)
                {
                    if (wpId <= 0) continue;
                    var wp = ResolveEndpoint("", wpId, null);
                    if (wp.Kind == EndpointKind.Unresolved || !wp.Attached)
                    {
                        item.Status = RouteStatus.WaypointInvalid;
                        item.StatusMessage = $"必经桥架/构件 #{wpId} 无效或未附着到桥架。";
                        return;
                    }
                    chain.Add(wp);
                }
            }
            chain.Add(endAnchor);

            // Check same point shortcut when no waypoints
            if (chain.Count == 2 && startAnchor.AttachPoint.DistanceTo(endAnchor.AttachPoint) < 1e-4)
            {
                item.Status = RouteStatus.SamePoint;
                item.StatusMessage = "起点与终点的入桥点重合（0 m）。";
                item.PathElementIds.Add(startAnchor.AttachedTrayElementId);
                item.PathPolyline.Add(startAnchor.AttachPoint);
                return;
            }

            // Route leg by leg
            double straightM = 0.0;
            double fittingM = 0.0;
            double bridgeM = 0.0;
            int bridgeCount = 0;
            var allElements = new List<int>();
            var allPoly = new List<Point3D>();

            for (int legIdx = 0; legIdx < chain.Count - 1; legIdx++)
            {
                var legA = chain[legIdx];
                var legB = chain[legIdx + 1];

                var legResult = RouteLeg(legA, legB);
                if (!legResult.Found)
                {
                    item.Status = RouteStatus.Disconnected;
                    item.StartIslandElementIds = legResult.StartIslandElementIds;
                    item.EndIslandElementIds = legResult.EndIslandElementIds;
                    item.GapNearStartElementId = legResult.GapStartElementId;
                    item.GapNearEndElementId = legResult.GapEndElementId;
                    item.GapDistanceM = legResult.GapDistanceM;

                    string gapText = legResult.GapStartElementId > 0 && legResult.GapEndElementId > 0
                        ? $"最近断口：#{legResult.GapStartElementId} 与 #{legResult.GapEndElementId} 间距 {legResult.GapDistanceM * 1000.0:0.#} mm"
                        : "请检查桥架连接关系";
                    item.StatusMessage = $"桥架不连通（{gapText}）。";
                    return;
                }

                straightM += legResult.StraightLengthM;
                fittingM += legResult.FittingLengthM;
                bridgeM += legResult.BridgeLengthM;
                bridgeCount += legResult.ToleranceBridgeCount;

                foreach (int eid in legResult.ElementIds)
                {
                    if (eid > 0 && (allElements.Count == 0 || allElements[allElements.Count - 1] != eid))
                        allElements.Add(eid);
                }
                AppendPolyline(allPoly, legResult.Polyline);
            }

            double singleM = straightM + fittingM + bridgeM;
            double verticalRise = 0.0;
            for (int i = 0; i < allPoly.Count - 1; i++)
            {
                verticalRise += Math.Abs(allPoly[i + 1].Z - allPoly[i].Z);
            }

            item.StraightLengthM = Math.Round(straightM, 4);
            item.FittingLengthM = Math.Round(fittingM, 4);
            item.SingleLengthM = Math.Round(singleM, 4);
            item.TotalLengthM = Math.Round(singleM * item.Count, 4);
            item.VerticalRiseM = Math.Round(verticalRise, 4);
            item.ToleranceBridgeCount = bridgeCount;
            item.PathElementIds = allElements;
            item.PathPolyline = allPoly;

            if (bridgeCount > 0)
            {
                item.Status = RouteStatus.SuccessWithTolerance;
                item.StatusMessage = $"已连通（含 {bridgeCount} 处容差桥接），途经 {allElements.Count} 个桥架/配件。";
            }
            else
            {
                item.Status = RouteStatus.Success;
                item.StatusMessage = $"已连通，途经 {allElements.Count} 个桥架/配件。";
            }
        }

        private sealed class LegResult
        {
            public bool Found { get; set; }
            public double StraightLengthM { get; set; }
            public double FittingLengthM { get; set; }
            public double BridgeLengthM { get; set; }
            public int ToleranceBridgeCount { get; set; }
            public List<int> ElementIds { get; set; } = new List<int>();
            public List<Point3D> Polyline { get; set; } = new List<Point3D>();

            public List<int> StartIslandElementIds { get; set; } = new List<int>();
            public List<int> EndIslandElementIds { get; set; } = new List<int>();
            public int GapStartElementId { get; set; }
            public int GapEndElementId { get; set; }
            public double GapDistanceM { get; set; }
        }

        private LegResult RouteLeg(ResolvedAnchor a, ResolvedAnchor b)
        {
            int baseCount = _graph.Nodes.Count;
            int vStart = baseCount;
            int vEnd = baseCount + 1;
            int totalNodes = baseCount + 2;

            var extraAdj = new Dictionary<int, List<GraphEdge>>();
            Action<int, int, double, GraphEdgeKind, int, List<Point3D>> addVirtual =
                (u, v, len, kind, ownerId, poly) =>
                {
                    if (u == v) return;
                    if (!extraAdj.TryGetValue(u, out var lu)) { lu = new List<GraphEdge>(); extraAdj[u] = lu; }
                    if (!extraAdj.TryGetValue(v, out var lv)) { lv = new List<GraphEdge>(); extraAdj[v] = lv; }

                    var rev = new List<Point3D>(poly);
                    rev.Reverse();

                    lu.Add(new GraphEdge { FromNodeId = u, ToNodeId = v, LengthM = len, Cost = len, Kind = kind, OwnerElementId = ownerId, Polyline = poly });
                    lv.Add(new GraphEdge { FromNodeId = v, ToNodeId = u, LengthM = len, Cost = len, Kind = kind, OwnerElementId = ownerId, Polyline = rev });
                };

            AttachVirtualNode(vStart, a, addVirtual);
            AttachVirtualNode(vEnd, b, addVirtual);

            // Direct edge if both anchors lie on the exact same straight tray segment
            if (a.IsOnSegment && b.IsOnSegment && a.AttachedTrayElementId == b.AttachedTrayElementId)
            {
                var seg = _graph.SegmentsById[a.AttachedTrayElementId];
                double directLen = Math.Abs(b.SegmentT - a.SegmentT) * seg.LengthM;
                addVirtual(vStart, vEnd, directLen, GraphEdgeKind.StraightTray, seg.ElementId,
                    new List<Point3D> { a.AttachPoint, b.AttachPoint });
            }

            // Dijkstra with binary min-heap
            var dist = new double[totalNodes];
            var prevNode = new int[totalNodes];
            var prevEdge = new GraphEdge[totalNodes];
            var visited = new bool[totalNodes];
            for (int i = 0; i < totalNodes; i++)
            {
                dist[i] = double.PositiveInfinity;
                prevNode[i] = -1;
            }
            dist[vStart] = 0.0;

            var heap = new MinHeap();
            heap.Push(vStart, 0.0);

            while (heap.Count > 0)
            {
                int u = heap.Pop(out double curCost);
                if (visited[u]) continue;
                visited[u] = true;
                if (u == vEnd) break;

                if (u < baseCount)
                {
                    var baseEdges = _graph.Adjacency[u];
                    for (int i = 0; i < baseEdges.Count; i++)
                    {
                        Relax(baseEdges[i], curCost, dist, prevNode, prevEdge, visited, heap);
                    }
                }
                if (extraAdj.TryGetValue(u, out var vEdges))
                {
                    for (int i = 0; i < vEdges.Count; i++)
                    {
                        Relax(vEdges[i], curCost, dist, prevNode, prevEdge, visited, heap);
                    }
                }
            }

            if (!visited[vEnd])
            {
                return BuildDisconnectDiagnostics(vStart, vEnd, baseCount, extraAdj);
            }

            // Reconstruct edge sequence
            var edges = new List<GraphEdge>();
            int cur = vEnd;
            while (cur != vStart && cur >= 0)
            {
                var e = prevEdge[cur];
                if (e == null) break;
                edges.Add(e);
                cur = prevNode[cur];
            }
            edges.Reverse();

            var res = new LegResult { Found = true };
            foreach (var e in edges)
            {
                switch (e.Kind)
                {
                    case GraphEdgeKind.StraightTray:
                        res.StraightLengthM += e.LengthM;
                        break;
                    case GraphEdgeKind.Fitting:
                        res.FittingLengthM += e.LengthM;
                        break;
                    case GraphEdgeKind.ConnectorLink:
                        res.BridgeLengthM += e.LengthM;
                        break;
                    case GraphEdgeKind.ToleranceBridge:
                        res.BridgeLengthM += e.LengthM;
                        res.ToleranceBridgeCount++;
                        break;
                }

                if (e.OwnerElementId > 0 && (res.ElementIds.Count == 0 || res.ElementIds[res.ElementIds.Count - 1] != e.OwnerElementId))
                    res.ElementIds.Add(e.OwnerElementId);

                AppendPolyline(res.Polyline, e.Polyline);
            }

            return res;
        }

        private void AttachVirtualNode(
            int virtualNodeId,
            ResolvedAnchor anchor,
            Action<int, int, double, GraphEdgeKind, int, List<Point3D>> addVirtual)
        {
            if (anchor.IsOnSegment)
            {
                var seg = _graph.SegmentsById[anchor.AttachedTrayElementId];
                var stops = _graph.SegmentStops[seg.ElementId];
                double t = anchor.SegmentT;

                // Find bounding stops [lower, upper] around t
                SegmentStop lower = stops[0];
                SegmentStop upper = stops[stops.Count - 1];
                for (int i = 0; i < stops.Count - 1; i++)
                {
                    if (t >= stops[i].T - 1e-9 && t <= stops[i + 1].T + 1e-9)
                    {
                        lower = stops[i];
                        upper = stops[i + 1];
                        break;
                    }
                }

                double lenLow = Math.Max(0.0, (t - lower.T) * seg.LengthM);
                double lenHigh = Math.Max(0.0, (upper.T - t) * seg.LengthM);

                addVirtual(virtualNodeId, lower.NodeId, lenLow, GraphEdgeKind.StraightTray, seg.ElementId,
                    new List<Point3D> { anchor.AttachPoint, lower.Position });
                addVirtual(virtualNodeId, upper.NodeId, lenHigh, GraphEdgeKind.StraightTray, seg.ElementId,
                    new List<Point3D> { anchor.AttachPoint, upper.Position });
            }
            else
            {
                if (_graph.FittingPortNodes.TryGetValue(anchor.AttachedTrayElementId, out var portNodes))
                {
                    foreach (int pNode in portNodes)
                    {
                        Point3D portPos = _graph.Nodes[pNode].Position;
                        double d = anchor.AttachPoint.DistanceTo(portPos);
                        addVirtual(virtualNodeId, pNode, d, GraphEdgeKind.Fitting, anchor.AttachedTrayElementId,
                            new List<Point3D> { anchor.AttachPoint, portPos });
                    }
                }
            }
        }

        private static void Relax(
            GraphEdge edge, double curCost,
            double[] dist, int[] prevNode, GraphEdge[] prevEdge,
            bool[] visited, MinHeap heap)
        {
            int v = edge.ToNodeId;
            if (visited[v]) return;
            double nextCost = curCost + edge.Cost;
            if (nextCost < dist[v])
            {
                dist[v] = nextCost;
                prevNode[v] = edge.FromNodeId;
                prevEdge[v] = edge;
                heap.Push(v, nextCost);
            }
        }

        private LegResult BuildDisconnectDiagnostics(
            int vStart, int vEnd, int baseCount,
            Dictionary<int, List<GraphEdge>> extraAdj)
        {
            var startNodes = CollectReachableBaseNodes(vStart, baseCount, extraAdj);
            var endNodes = CollectReachableBaseNodes(vEnd, baseCount, extraAdj);

            var startElemSet = new HashSet<int>();
            var endElemSet = new HashSet<int>();
            foreach (int n in startNodes)
            {
                if (_graph.Nodes[n].OwnerElementId > 0) startElemSet.Add(_graph.Nodes[n].OwnerElementId);
            }
            foreach (int n in endNodes)
            {
                if (_graph.Nodes[n].OwnerElementId > 0) endElemSet.Add(_graph.Nodes[n].OwnerElementId);
            }

            double minGap = double.MaxValue;
            int gapStartEl = 0;
            int gapEndEl = 0;

            // Limit O(N*M) scan if huge islands
            int maxScan = 1200;
            var sList = startNodes.Count > maxScan ? startNodes.Take(maxScan).ToList() : startNodes;
            var eList = endNodes.Count > maxScan ? endNodes.Take(maxScan).ToList() : endNodes;

            foreach (int sn in sList)
            {
                Point3D sp = _graph.Nodes[sn].Position;
                foreach (int en in eList)
                {
                    double d = sp.DistanceTo(_graph.Nodes[en].Position);
                    if (d < minGap)
                    {
                        minGap = d;
                        gapStartEl = _graph.Nodes[sn].OwnerElementId;
                        gapEndEl = _graph.Nodes[en].OwnerElementId;
                    }
                }
            }

            return new LegResult
            {
                Found = false,
                StartIslandElementIds = startElemSet.ToList(),
                EndIslandElementIds = endElemSet.ToList(),
                GapStartElementId = gapStartEl,
                GapEndElementId = gapEndEl,
                GapDistanceM = minGap < double.MaxValue ? minGap : 0.0
            };
        }

        private List<int> CollectReachableBaseNodes(
            int startNode, int baseCount, Dictionary<int, List<GraphEdge>> extraAdj)
        {
            var visited = new HashSet<int> { startNode };
            var queue = new Queue<int>();
            queue.Enqueue(startNode);
            var result = new List<int>();

            while (queue.Count > 0)
            {
                int u = queue.Dequeue();
                if (u < baseCount) result.Add(u);

                if (u < baseCount)
                {
                    foreach (var e in _graph.Adjacency[u])
                    {
                        if (visited.Add(e.ToNodeId)) queue.Enqueue(e.ToNodeId);
                    }
                }
                if (extraAdj.TryGetValue(u, out var vEdges))
                {
                    foreach (var e in vEdges)
                    {
                        if (visited.Add(e.ToNodeId)) queue.Enqueue(e.ToNodeId);
                    }
                }
            }
            return result;
        }

        private static void AppendPolyline(List<Point3D> target, List<Point3D> segment)
        {
            if (segment == null || segment.Count == 0) return;
            for (int i = 0; i < segment.Count; i++)
            {
                Point3D pt = segment[i];
                if (target.Count == 0 || target[target.Count - 1].DistanceTo(pt) > 1e-4)
                    target.Add(pt);
            }
        }

        public static List<CableSpecSummary> SummarizeBySpec(IEnumerable<CableRouteItem> items)
        {
            if (items == null) return new List<CableSpecSummary>();
            return items
                .Where(x => x != null && (x.Status == RouteStatus.Success || x.Status == RouteStatus.SuccessWithTolerance))
                .GroupBy(x => string.IsNullOrWhiteSpace(x.Spec) ? "(未填规格)" : x.Spec.Trim(), StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => new CableSpecSummary
                {
                    Spec = g.Key,
                    RouteCount = g.Count(),
                    CablePieceCount = g.Sum(x => Math.Max(1, x.Count)),
                    TotalLengthM = Math.Round(g.Sum(x => x.TotalLengthM), 3, MidpointRounding.AwayFromZero)
                })
                .ToList();
        }

        private sealed class MinHeap
        {
            private readonly List<int> _nodes = new List<int>();
            private readonly List<double> _keys = new List<double>();

            public int Count => _nodes.Count;

            public void Push(int node, double key)
            {
                _nodes.Add(node);
                _keys.Add(key);
                int i = _nodes.Count - 1;
                while (i > 0)
                {
                    int parent = (i - 1) >> 1;
                    if (_keys[parent] <= _keys[i]) break;
                    Swap(i, parent);
                    i = parent;
                }
            }

            public int Pop(out double key)
            {
                int topNode = _nodes[0];
                key = _keys[0];
                int last = _nodes.Count - 1;
                _nodes[0] = _nodes[last];
                _keys[0] = _keys[last];
                _nodes.RemoveAt(last);
                _keys.RemoveAt(last);

                int i = 0;
                int count = _nodes.Count;
                while (true)
                {
                    int left = (i << 1) + 1;
                    int right = left + 1;
                    int smallest = i;
                    if (left < count && _keys[left] < _keys[smallest]) smallest = left;
                    if (right < count && _keys[right] < _keys[smallest]) smallest = right;
                    if (smallest == i) break;
                    Swap(i, smallest);
                    i = smallest;
                }
                return topNode;
            }

            private void Swap(int a, int b)
            {
                int tn = _nodes[a]; _nodes[a] = _nodes[b]; _nodes[b] = tn;
                double tk = _keys[a]; _keys[a] = _keys[b]; _keys[b] = tk;
            }
        }
    }
}
