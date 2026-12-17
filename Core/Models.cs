using System;
using System.Collections.Generic;

namespace CableRoute.Core
{
    public enum RouteStatus
    {
        Pending,
        Success,
        SuccessWithTolerance,
        StartNotFound,
        EndNotFound,
        AmbiguousStart,
        AmbiguousEnd,
        StartNoNearbyTray,
        EndNoNearbyTray,
        Disconnected,
        WaypointInvalid,
        SamePoint
    }

    public enum EndpointKind
    {
        Unresolved,
        TraySegment,
        TrayFitting,
        Equipment,
        Ambiguous
    }

    public sealed class ConnectorInfo
    {
        public string PortId { get; set; }
        public int OwnerElementId { get; set; }
        public Point3D Origin { get; set; }
        /// <summary>Outward direction pointing out of the element toward its neighbor (Revit BasisZ).</summary>
        public Point3D OutwardDirection { get; set; }
        public List<string> ConnectedPortIds { get; set; } = new List<string>();
    }

    public sealed class TraySegmentData
    {
        public int ElementId { get; set; }
        public string Name { get; set; } = "";
        public string ServiceType { get; set; } = "";
        public string LevelName { get; set; } = "";
        public Point3D StartPoint { get; set; }
        public Point3D EndPoint { get; set; }
        public double LengthM { get; set; }
        public double WidthM { get; set; }
        public double HeightM { get; set; }
        public List<ConnectorInfo> Ports { get; set; } = new List<ConnectorInfo>();
    }

    public sealed class TrayFittingData
    {
        public int ElementId { get; set; }
        public string Name { get; set; } = "";
        public string FamilyName { get; set; } = "";
        public string ServiceType { get; set; } = "";
        public string LevelName { get; set; } = "";
        public Point3D CenterPoint { get; set; }
        public List<ConnectorInfo> Ports { get; set; } = new List<ConnectorInfo>();
    }

    public sealed class EquipmentAnchorData
    {
        public int ElementId { get; set; }
        public string CategoryName { get; set; } = "";
        public string Name { get; set; } = "";
        public string Mark { get; set; } = "";
        public string PanelName { get; set; } = "";
        public string Comments { get; set; } = "";
        public string FamilyAndType { get; set; } = "";
        public string LevelName { get; set; } = "";
        public Point3D Position { get; set; }
        public List<string> MatchTokens { get; set; } = new List<string>();
    }

    public sealed class TrayNetworkSnapshot
    {
        public string DocumentTitle { get; set; } = "";
        public string ProjectId { get; set; } = "";
        public string ModelPath { get; set; } = "";
        public DateTime CapturedAt { get; set; } = DateTime.Now;
        public List<TraySegmentData> Segments { get; set; } = new List<TraySegmentData>();
        public List<TrayFittingData> Fittings { get; set; } = new List<TrayFittingData>();
        public List<EquipmentAnchorData> Equipments { get; set; } = new List<EquipmentAnchorData>();
    }

    public sealed class RouteOptions
    {
        /// <summary>Maximum distance (meters) from an electrical equipment to its nearest cable tray attach point.</summary>
        public double MaxEquipmentAttachDistanceM { get; set; } = 5.0;

        /// <summary>Whether to allow bridging unconnected open tray/fitting ports within ToleranceBridgeMm.</summary>
        public bool EnableToleranceBridge { get; set; } = false;

        /// <summary>Maximum gap (millimeters) bridged when EnableToleranceBridge is true.</summary>
        public double ToleranceBridgeMm { get; set; } = 50.0;

        /// <summary>Polyline sampling segments per curved fitting arc.</summary>
        public int ArcSampleCount { get; set; } = 8;

        public RouteOptions Clone()
        {
            return new RouteOptions
            {
                MaxEquipmentAttachDistanceM = MaxEquipmentAttachDistanceM,
                EnableToleranceBridge = EnableToleranceBridge,
                ToleranceBridgeMm = ToleranceBridgeMm,
                ArcSampleCount = ArcSampleCount
            };
        }

        public bool ValueEquals(RouteOptions other)
        {
            if (other == null) return false;
            return Math.Abs(MaxEquipmentAttachDistanceM - other.MaxEquipmentAttachDistanceM) < 1e-9
                && EnableToleranceBridge == other.EnableToleranceBridge
                && Math.Abs(ToleranceBridgeMm - other.ToleranceBridgeMm) < 1e-6
                && ArcSampleCount == other.ArcSampleCount;
        }
    }

    public sealed class CableRouteItem
    {
        public string RunId { get; set; } = Guid.NewGuid().ToString("N").Substring(0, 10);
        public string CableCode { get; set; } = "";
        public string Spec { get; set; } = "";
        public int Count { get; set; } = 1;

        public string StartLabel { get; set; } = "";
        public int StartElementId { get; set; }
        public Point3D? StartPickPoint { get; set; }

        public string EndLabel { get; set; } = "";
        public int EndElementId { get; set; }
        public Point3D? EndPickPoint { get; set; }

        public List<int> WaypointElementIds { get; set; } = new List<int>();
        public string Notes { get; set; } = "";

        // Computed routing outputs
        public RouteStatus Status { get; set; } = RouteStatus.Pending;
        public string StatusMessage { get; set; } = "待计算";
        public double SingleLengthM { get; set; }
        public double TotalLengthM { get; set; }
        public double StraightLengthM { get; set; }
        public double FittingLengthM { get; set; }
        public double VerticalRiseM { get; set; }
        public double StartOffTrayDistM { get; set; }
        public double EndOffTrayDistM { get; set; }
        public int ToleranceBridgeCount { get; set; }

        public List<int> PathElementIds { get; set; } = new List<int>();
        public List<Point3D> PathPolyline { get; set; } = new List<Point3D>();

        // Disconnected diagnostics
        public List<int> StartIslandElementIds { get; set; } = new List<int>();
        public List<int> EndIslandElementIds { get; set; } = new List<int>();
        public int GapNearStartElementId { get; set; }
        public int GapNearEndElementId { get; set; }
        public double GapDistanceM { get; set; }

        public string WaypointsDisplay =>
            WaypointElementIds == null || WaypointElementIds.Count == 0
                ? ""
                : string.Join(" -> ", WaypointElementIds);

        public string StatusDisplay
        {
            get
            {
                switch (Status)
                {
                    case RouteStatus.Success: return "已连通";
                    case RouteStatus.SuccessWithTolerance: return $"容差连通({ToleranceBridgeCount})";
                    case RouteStatus.Disconnected: return "桥架断口";
                    case RouteStatus.StartNotFound: return "起点未匹配";
                    case RouteStatus.EndNotFound: return "终点未匹配";
                    case RouteStatus.AmbiguousStart: return "起点重名";
                    case RouteStatus.AmbiguousEnd: return "终点重名";
                    case RouteStatus.StartNoNearbyTray: return "起点无近桥架";
                    case RouteStatus.EndNoNearbyTray: return "终点无近桥架";
                    case RouteStatus.WaypointInvalid: return "必经点无效";
                    case RouteStatus.SamePoint: return "起终点重合";
                    default: return "待计算";
                }
            }
        }
    }

    public sealed class CableSpecSummary
    {
        public string Spec { get; set; } = "";
        public int RouteCount { get; set; }
        public int CablePieceCount { get; set; }
        public double TotalLengthM { get; set; }
    }

    public sealed class ProjectLedger
    {
        public string Schema { get; set; } = "cableroute.ledger/1";
        public string DocumentTitle { get; set; } = "";
        public string ProjectId { get; set; } = "";
        public string ModelPath { get; set; } = "";
        public DateTime SavedAt { get; set; } = DateTime.Now;
        public RouteOptions Options { get; set; } = new RouteOptions();
        public List<CableRouteItem> Items { get; set; } = new List<CableRouteItem>();
    }
}
