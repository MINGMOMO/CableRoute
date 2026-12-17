using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.UI;
using CableRoute.Core;

namespace CableRoute.Revit
{
    /// <summary>
    /// Lightweight visualization: temporary view graphic overrides for route / break highlighting,
    /// plus optional ExtensibleStorage-tagged DirectShape centerline curves with one-click cleanup.
    /// </summary>
    public static class RouteVisualizer
    {
        private static readonly Guid SchemaGuid = new Guid("7f3c8e12-4b91-4d8a-a1c5-91cab1e00001");
        private const string SchemaName = "CableRouteSchematicV1";
        private const string KeyPrefix = "cableroute:";

        private static Schema GetOrCreateSchema()
        {
            Schema s = Schema.Lookup(SchemaGuid);
            if (s != null) return s;

            var sb = new SchemaBuilder(SchemaGuid);
            sb.SetSchemaName(SchemaName);
            sb.SetReadAccessLevel(AccessLevel.Public);
            sb.SetWriteAccessLevel(AccessLevel.Public);
            sb.AddSimpleField("RunKey", typeof(string));
            sb.AddSimpleField("CableCode", typeof(string));
            sb.AddSimpleField("Spec", typeof(string));
            sb.AddSimpleField("LengthM", typeof(string));
            return sb.Finish();
        }

        private static bool IsOwnedSchematic(Element elem, string runKeyExact = null)
        {
            if (elem == null) return false;
            Schema s = Schema.Lookup(SchemaGuid);
            if (s == null) return false;
            Entity ent = elem.GetEntity(s);
            if (!ent.IsValid()) return false;
            string key = ent.Get<string>(s.GetField("RunKey")) ?? "";
            if (string.IsNullOrEmpty(runKeyExact))
                return key.StartsWith(KeyPrefix, StringComparison.Ordinal);
            return string.Equals(key, runKeyExact, StringComparison.Ordinal);
        }

        public static void ClearHighlights(Document doc, View view)
        {
            if (doc == null || view == null || !view.AreGraphicsOverridesAllowed()) return;
            RouteHighlightState.Replace(doc, view, new Dictionary<ElementId, Color>(), 0, "清除电缆路径高亮");
        }

        public static void HighlightRoute(UIDocument uidoc, CableRouteItem item, bool zoomToRoute)
        {
            if (uidoc == null || item == null) return;
            var doc = uidoc.Document;
            var view = doc.ActiveView;
            if (view == null || !view.AreGraphicsOverridesAllowed()) return;
            if (item.Status == RouteStatus.Disconnected)
            {
                HighlightDisconnectedIslands(uidoc, item, zoomToRoute);
                return;
            }

            var validIds = (item.PathElementIds ?? new List<int>()).Distinct()
                .Select(id => new ElementId(id)).Where(id => doc.GetElement(id) != null).ToList();
            var color = new Color(0, 153, 204);
            RouteHighlightState.Replace(doc, view, validIds.ToDictionary(id => id, id => color), 6, "高亮电缆路径");
            if (validIds.Count == 0) return;

            try
            {
                uidoc.Selection.SetElementIds(validIds);
                if (zoomToRoute) uidoc.ShowElements(validIds);
            }
            catch { }
        }

        private static void HighlightDisconnectedIslands(UIDocument uidoc, CableRouteItem item, bool zoomToGap)
        {
            Document doc = uidoc.Document;
            View view = doc.ActiveView;
            if (view == null || !view.AreGraphicsOverridesAllowed()) return;

            var colors = new Dictionary<ElementId, Color>();
            var startColor = new Color(30, 120, 225);
            var endColor = new Color(235, 105, 20);
            foreach (int id in item.StartIslandElementIds ?? new List<int>())
                colors[new ElementId(id)] = startColor;
            foreach (int id in item.EndIslandElementIds ?? new List<int>())
                colors[new ElementId(id)] = endColor;
            RouteHighlightState.Replace(doc, view, colors, 5, "高亮桥架断口双侧");

            if (zoomToGap)
            {
                var focusIds = new List<ElementId>();
                if (item.GapNearStartElementId > 0 && doc.GetElement(new ElementId(item.GapNearStartElementId)) != null)
                    focusIds.Add(new ElementId(item.GapNearStartElementId));
                if (item.GapNearEndElementId > 0 && doc.GetElement(new ElementId(item.GapNearEndElementId)) != null)
                    focusIds.Add(new ElementId(item.GapNearEndElementId));

                if (focusIds.Count > 0)
                {
                    try
                    {
                        uidoc.Selection.SetElementIds(focusIds);
                        uidoc.ShowElements(focusIds);
                    }
                    catch { }
                }
            }
        }

        /// <summary>
        /// Draws lightweight DirectShape centerline polylines for all given routed items (replacing existing schematic for same RunId).
        /// </summary>
        public static int DrawSchematicLines(Document doc, IEnumerable<CableRouteItem> items)
        {
            if (doc == null || items == null) return 0;

            var validItems = items
                .Where(x => x != null
                    && (x.Status == RouteStatus.Success || x.Status == RouteStatus.SuccessWithTolerance)
                    && x.PathPolyline != null && x.PathPolyline.Count >= 2)
                .ToList();

            if (validItems.Count == 0) return 0;

            double minLenFt = Math.Max(doc.Application.ShortCurveTolerance * 1.5, 0.005);
            int createdCount = 0;

            using (var tx = new Transaction(doc, "生成电缆路径示意线"))
            {
                tx.Start();
                Schema schema = GetOrCreateSchema();

                // Remove existing schematic shapes for these runs first
                var targetKeys = new HashSet<string>(
                    validItems.Select(x => KeyPrefix + (x.RunId ?? "")),
                    StringComparer.Ordinal);

                var existingToDelete = new FilteredElementCollector(doc)
                    .OfClass(typeof(DirectShape))
                    .WhereElementIsNotElementType()
                    .Where(e =>
                    {
                        Entity ent = e.GetEntity(schema);
                        return ent.IsValid() && targetKeys.Contains(ent.Get<string>(schema.GetField("RunKey")) ?? "");
                    })
                    .Select(e => e.Id)
                    .ToList();

                if (existingToDelete.Count > 0)
                    doc.Delete(existingToDelete);

                foreach (var item in validItems)
                {
                    var curves = new List<GeometryObject>();
                    for (int i = 0; i < item.PathPolyline.Count - 1; i++)
                    {
                        XYZ a = TrayGraphExtractor.ToXyz(item.PathPolyline[i]);
                        XYZ b = TrayGraphExtractor.ToXyz(item.PathPolyline[i + 1]);
                        if (a.DistanceTo(b) >= minLenFt)
                        {
                            curves.Add(Line.CreateBound(a, b));
                        }
                    }
                    if (curves.Count == 0) continue;

                    DirectShape ds = DirectShape.CreateElement(doc, new ElementId(BuiltInCategory.OST_GenericModel));
                    ds.ApplicationId = "RevitHarness.CableRoute";
                    ds.ApplicationDataId = item.RunId ?? Guid.NewGuid().ToString("N");
                    ds.Name = $"CableRoute_{item.CableCode}";
                    ds.SetShape(curves);

                    var ent = new Entity(schema);
                    ent.Set(schema.GetField("RunKey"), KeyPrefix + (item.RunId ?? ""));
                    ent.Set(schema.GetField("CableCode"), item.CableCode ?? "");
                    ent.Set(schema.GetField("Spec"), item.Spec ?? "");
                    ent.Set(schema.GetField("LengthM"), item.SingleLengthM.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture));
                    ds.SetEntity(ent);

                    try
                    {
                        Parameter p = ds.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                        if (p != null && !p.IsReadOnly)
                            p.Set($"CableRoute | {item.CableCode} | {item.Spec} | {item.SingleLengthM:0.###} m x{item.Count}");
                    }
                    catch { }

                    createdCount++;
                }

                tx.Commit();
            }

            return createdCount;
        }

        public static int ClearAllSchematicLines(Document doc)
        {
            if (doc == null) return 0;
            Schema schema = Schema.Lookup(SchemaGuid);
            if (schema == null) return 0;

            var toDelete = new FilteredElementCollector(doc)
                .OfClass(typeof(DirectShape))
                .WhereElementIsNotElementType()
                .Where(e => IsOwnedSchematic(e))
                .Select(e => e.Id)
                .ToList();

            if (toDelete.Count == 0) return 0;

            using (var tx = new Transaction(doc, "清除电缆路径示意线"))
            {
                tx.Start();
                doc.Delete(toDelete);
                tx.Commit();
            }

            return toDelete.Count;
        }
    }
}
