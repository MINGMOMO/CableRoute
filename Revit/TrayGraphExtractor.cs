using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using CableRoute.Core;

namespace CableRoute.Revit
{
    /// <summary>Extracts cable tray segments, fittings, connectors, and electrical equipment anchors from Revit 2020.</summary>
    public static class TrayGraphExtractor
    {
        public const double FeetToMeters = 0.3048;
        public const double MetersToFeet = 1.0 / 0.3048;

        private static readonly BuiltInCategory[] EquipmentCategories =
        {
            BuiltInCategory.OST_ElectricalEquipment,
            BuiltInCategory.OST_ElectricalFixtures,
            BuiltInCategory.OST_LightingFixtures,
            BuiltInCategory.OST_MechanicalEquipment,
            BuiltInCategory.OST_FireAlarmDevices,
            BuiltInCategory.OST_SecurityDevices,
            BuiltInCategory.OST_CommunicationDevices,
            BuiltInCategory.OST_DataDevices,
            BuiltInCategory.OST_TelephoneDevices,
            BuiltInCategory.OST_NurseCallDevices,
            BuiltInCategory.OST_SpecialityEquipment
        };

        private static readonly string[] ExtraTagParamNames =
        {
            "编号", "设备编号", "配电箱编号", "箱体编号", "回路编号", "位号", "设备名称", "名称", "Tag", "EquipmentTag"
        };

        public static Point3D ToPoint3D(XYZ pt)
        {
            if (pt == null) return Point3D.Zero;
            return new Point3D(pt.X * FeetToMeters, pt.Y * FeetToMeters, pt.Z * FeetToMeters);
        }

        public static XYZ ToXyz(Point3D pt)
        {
            return new XYZ(pt.X * MetersToFeet, pt.Y * MetersToFeet, pt.Z * MetersToFeet);
        }

        public static string BuildElementLabel(Document doc, Element elem)
        {
            if (elem == null) return "";
            if (elem is CableTray)
                return $"桥架 #{elem.Id.IntegerValue}";

            if (elem.Category != null && elem.Category.Id.IntegerValue == (int)BuiltInCategory.OST_CableTrayFitting)
                return $"桥架配件 #{elem.Id.IntegerValue}";

            string panel = ReadStringParam(elem, BuiltInParameter.RBS_ELEC_PANEL_NAME);
            if (!string.IsNullOrWhiteSpace(panel)) return panel.Trim();

            string mark = ReadStringParam(elem, BuiltInParameter.ALL_MODEL_MARK);
            if (!string.IsNullOrWhiteSpace(mark)) return mark.Trim();

            foreach (string name in ExtraTagParamNames)
            {
                string v = ReadCustomStringParam(elem, name);
                if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
            }

            return !string.IsNullOrWhiteSpace(elem.Name)
                ? $"{elem.Name} (#{elem.Id.IntegerValue})"
                : $"#{elem.Id.IntegerValue}";
        }

        private static string ModelLocation(Document doc)
        {
            if (doc.IsWorkshared)
            {
                var central = doc.GetWorksharingCentralModelPath();
                if (central != null) return ModelPathUtils.ConvertModelPathToUserVisiblePath(central);
            }
            return doc.PathName ?? "";
        }

        public static DocumentIdentityStamp CaptureIdentity(Document doc)
        {
            if (doc == null || !doc.IsValidObject)
                return new DocumentIdentityStamp { IsValid = false };
            string central = "";
            if (doc.IsWorkshared && !doc.IsDetached)
            {
                var centralMp = doc.GetWorksharingCentralModelPath();
                if (centralMp != null) central = ModelPathUtils.ConvertModelPathToUserVisiblePath(centralMp) ?? "";
            }
            return new DocumentIdentityStamp
            {
                IsValid = true,
                IsFamilyDocument = doc.IsFamilyDocument,
                DocumentTitle = doc.Title ?? "",
                ProjectId = doc.ProjectInformation?.UniqueId ?? "",
                DocumentPath = doc.PathName ?? "",
                IsWorkshared = doc.IsWorkshared,
                IsDetached = doc.IsDetached,
                CentralModelPath = central
            };
        }

        public static TrayNetworkSnapshot Extract(Document doc)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));

            var snapshot = new TrayNetworkSnapshot
            {
                DocumentTitle = doc.Title ?? "",
                ProjectId = doc.ProjectInformation?.UniqueId ?? "",
                ModelPath = ModelLocation(doc),
                CapturedAt = DateTime.Now
            };

            // 1. CableTray segments
            var trays = new FilteredElementCollector(doc)
                .OfClass(typeof(CableTray))
                .WhereElementIsNotElementType()
                .Cast<CableTray>()
                .ToList();

            foreach (var tray in trays)
            {
                var loc = tray.Location as LocationCurve;
                if (loc == null || loc.Curve == null) continue;

                Curve curve = loc.Curve;
                XYZ p0 = curve.GetEndPoint(0);
                XYZ p1 = curve.GetEndPoint(1);

                double widthM = 0.0;
                double heightM = 0.0;
                try { widthM = tray.Width * FeetToMeters; } catch { }
                try { heightM = tray.Height * FeetToMeters; } catch { }

                var seg = new TraySegmentData
                {
                    ElementId = tray.Id.IntegerValue,
                    Name = tray.Name ?? "",
                    ServiceType = ReadStringParam(tray, BuiltInParameter.RBS_CTC_SERVICE_TYPE),
                    LevelName = ReadLevelName(doc, tray),
                    StartPoint = ToPoint3D(p0),
                    EndPoint = ToPoint3D(p1),
                    LengthM = curve.Length * FeetToMeters,
                    WidthM = widthM,
                    HeightM = heightM,
                    Ports = ExtractConnectors(tray.ConnectorManager, tray.Id.IntegerValue)
                };

                snapshot.Segments.Add(seg);
            }

            // 2. CableTray fittings
            var fittings = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_CableTrayFitting)
                .WhereElementIsNotElementType()
                .OfType<FamilyInstance>()
                .ToList();

            foreach (var fit in fittings)
            {
                var ports = ExtractConnectors(fit.MEPModel?.ConnectorManager, fit.Id.IntegerValue);
                Point3D center = ExtractElementCenter(fit, ports);

                var data = new TrayFittingData
                {
                    ElementId = fit.Id.IntegerValue,
                    Name = fit.Name ?? "",
                    FamilyName = fit.Symbol?.FamilyName ?? "",
                    ServiceType = ReadStringParam(fit, BuiltInParameter.RBS_CTC_SERVICE_TYPE),
                    LevelName = ReadLevelName(doc, fit),
                    CenterPoint = center,
                    Ports = ports
                };

                snapshot.Fittings.Add(data);
            }

            // 3. Electrical & MEP equipment anchors
            var catFilter = new ElementMulticategoryFilter(EquipmentCategories);
            var equipments = new FilteredElementCollector(doc)
                .WherePasses(catFilter)
                .WhereElementIsNotElementType()
                .ToList();

            foreach (var eq in equipments)
            {
                Point3D pos = ExtractElementCenter(eq, null);
                if (pos.IsZero && eq.Location == null && eq.get_BoundingBox(null) == null)
                    continue;

                string mark = ReadStringParam(eq, BuiltInParameter.ALL_MODEL_MARK);
                string panel = ReadStringParam(eq, BuiltInParameter.RBS_ELEC_PANEL_NAME);
                string comments = ReadStringParam(eq, BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                string familyAndType = eq is FamilyInstance fi && fi.Symbol != null
                    ? $"{fi.Symbol.FamilyName} : {fi.Name}"
                    : eq.Name ?? "";

                var tokens = new List<string>();
                AddTokenIfNotEmpty(tokens, mark);
                AddTokenIfNotEmpty(tokens, panel);
                AddTokenIfNotEmpty(tokens, comments);
                AddTokenIfNotEmpty(tokens, eq.Name);
                AddTokenIfNotEmpty(tokens, familyAndType);
                foreach (string pName in ExtraTagParamNames)
                {
                    AddTokenIfNotEmpty(tokens, ReadCustomStringParam(eq, pName));
                }

                snapshot.Equipments.Add(new EquipmentAnchorData
                {
                    ElementId = eq.Id.IntegerValue,
                    CategoryName = eq.Category?.Name ?? "",
                    Name = eq.Name ?? "",
                    Mark = mark,
                    PanelName = panel,
                    Comments = comments,
                    FamilyAndType = familyAndType,
                    LevelName = ReadLevelName(doc, eq),
                    Position = pos,
                    MatchTokens = tokens
                });
            }

            return snapshot;
        }

        private static List<ConnectorInfo> ExtractConnectors(ConnectorManager cm, int ownerId)
        {
            var result = new List<ConnectorInfo>();
            if (cm == null) return result;

            foreach (Connector c in cm.Connectors)
            {
                if (c == null) continue;
                if (c.ConnectorType != ConnectorType.End && c.ConnectorType != ConnectorType.Curve)
                    continue;

                Point3D origin;
                try { origin = ToPoint3D(c.Origin); }
                catch { continue; }

                Point3D outward = Point3D.Zero;
                try
                {
                    XYZ z = c.CoordinateSystem?.BasisZ;
                    if (z != null) outward = new Point3D(z.X, z.Y, z.Z).Normalize();
                }
                catch { }

                var info = new ConnectorInfo
                {
                    PortId = $"{ownerId}:{c.Id}",
                    OwnerElementId = ownerId,
                    Origin = origin,
                    OutwardDirection = outward
                };

                try
                {
                    foreach (Connector peer in c.AllRefs)
                    {
                        if (peer == null || peer.Owner == null) continue;
                        if (peer.ConnectorType != ConnectorType.End && peer.ConnectorType != ConnectorType.Curve)
                            continue;
                        if (peer.Owner.Id.IntegerValue == ownerId && peer.Id == c.Id)
                            continue;
                        if (!c.IsConnectedTo(peer))
                            continue;

                        // Guard against Revit logical/non-coincident refs across a cable tray run
                        double portGapM = c.Origin.DistanceTo(peer.Origin) * FeetToMeters;
                        if (portGapM > 0.05)
                            continue;

                        string peerPortId = $"{peer.Owner.Id.IntegerValue}:{peer.Id}";
                        if (!info.ConnectedPortIds.Contains(peerPortId))
                            info.ConnectedPortIds.Add(peerPortId);
                    }
                }
                catch { }

                result.Add(info);
            }

            return result;
        }

        private static Point3D ExtractElementCenter(Element elem, List<ConnectorInfo> ports)
        {
            if (elem.Location is LocationPoint lp && lp.Point != null)
                return ToPoint3D(lp.Point);

            if (elem.Location is LocationCurve lc && lc.Curve != null)
            {
                XYZ mid = lc.Curve.Evaluate(0.5, true);
                return ToPoint3D(mid);
            }

            BoundingBoxXYZ bb = elem.get_BoundingBox(null);
            if (bb != null)
            {
                XYZ mid = (bb.Min + bb.Max) * 0.5;
                return ToPoint3D(mid);
            }

            if (ports != null && ports.Count > 0)
            {
                double x = 0, y = 0, z = 0;
                foreach (var p in ports) { x += p.Origin.X; y += p.Origin.Y; z += p.Origin.Z; }
                return new Point3D(x / ports.Count, y / ports.Count, z / ports.Count);
            }

            return Point3D.Zero;
        }

        private static string ReadStringParam(Element elem, BuiltInParameter bip)
        {
            try
            {
                Parameter p = elem.get_Parameter(bip);
                if (p == null || !p.HasValue) return "";
                string s = p.AsString();
                if (!string.IsNullOrEmpty(s)) return s;
                return p.AsValueString() ?? "";
            }
            catch
            {
                return "";
            }
        }

        private static string ReadCustomStringParam(Element elem, string name)
        {
            try
            {
                Parameter p = elem.LookupParameter(name);
                if (p == null || !p.HasValue) return "";
                string s = p.AsString();
                if (!string.IsNullOrEmpty(s)) return s;
                return p.AsValueString() ?? "";
            }
            catch
            {
                return "";
            }
        }

        private static string ReadLevelName(Document doc, Element elem)
        {
            try
            {
                if (elem.LevelId != null && elem.LevelId != ElementId.InvalidElementId)
                {
                    Element lv = doc.GetElement(elem.LevelId);
                    if (lv != null) return lv.Name ?? "";
                }
                Parameter p = elem.get_Parameter(BuiltInParameter.RBS_START_LEVEL_PARAM);
                if (p != null && p.HasValue)
                {
                    Element lv = doc.GetElement(p.AsElementId());
                    if (lv != null) return lv.Name ?? "";
                }
            }
            catch { }
            return "";
        }

        private static void AddTokenIfNotEmpty(List<string> list, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            string trimmed = value.Trim();
            if (!list.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                list.Add(trimmed);
        }
    }
}
