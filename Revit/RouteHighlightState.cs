using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace CableRoute.Revit
{
    // Store both values on the view so undo, save/reopen and multiple documents follow Revit's lifecycle.
    internal static class RouteHighlightState
    {
        private static readonly Guid SchemaId = new Guid("fc1d065e-88af-49af-9c8e-49f43545bc68");
        private static Schema CreateSchema()
        {
            var b = new SchemaBuilder(SchemaId);
            b.SetSchemaName("CableRouteViewHighlightsV1");
            b.SetReadAccessLevel(AccessLevel.Public);
            b.SetWriteAccessLevel(AccessLevel.Public);
            b.AddMapField("Marks", typeof(string), typeof(string));
            return b.Finish();
        }

        private sealed class Style
        {
            public int Projection { get; set; }
            public int Cut { get; set; }
            public int Weight { get; set; }
            public int Surface { get; set; }
            public int Pattern { get; set; }

            private static int Pack(Color c) => c.IsValid ? (c.Red << 16) | (c.Green << 8) | c.Blue : -1;
            private static Color Unpack(int n) => n < 0 ? Color.InvalidColorValue : new Color((byte)(n >> 16), (byte)(n >> 8), (byte)n);

            internal static Style Read(OverrideGraphicSettings g) => new Style
            {
                Projection = Pack(g.ProjectionLineColor), Cut = Pack(g.CutLineColor), Weight = g.ProjectionLineWeight,
                Pattern = g.SurfaceForegroundPatternId.IntegerValue, Surface = Pack(g.SurfaceForegroundPatternColor)
            };

            internal void Restore(Document doc, OverrideGraphicSettings g, Style applied)
            {
                // Preserve any manual edits made after highlighting.
                var current = Read(g);
                if (current.Projection == applied.Projection) g.SetProjectionLineColor(Unpack(Projection));
                if (current.Cut == applied.Cut) g.SetCutLineColor(Unpack(Cut));
                if (current.Weight == applied.Weight) g.SetProjectionLineWeight(Weight);
                if (current.Surface == applied.Surface) g.SetSurfaceForegroundPatternColor(Unpack(Surface));
                if (current.Pattern == applied.Pattern)
                {
                    var id = new ElementId(Pattern);
                    g.SetSurfaceForegroundPatternId(doc.GetElement(id) == null ? ElementId.InvalidElementId : id);
                }
            }
        }

        internal static void Replace(Document doc, View view, IDictionary<ElementId, Color> colors, int weight, string name)
        {
            Schema schema = Schema.Lookup(SchemaId);
            Entity previous = schema == null ? null : view.GetEntity(schema);
            bool hasPrevious = previous != null && previous.IsValid();
            if (!hasPrevious && colors.Count == 0) return;
            schema = schema ?? CreateSchema();
            var field = schema.GetField("Marks");
            var serializer = new JavaScriptSerializer();
            using (var tx = new Transaction(doc, name))
            {
                tx.Start();
                if (hasPrevious)
                {
                    foreach (var pair in previous.Get<IDictionary<string, string>>(field))
                    {
                        var element = doc.GetElement(pair.Key);
                        if (element == null) continue;
                        var styles = serializer.Deserialize<Style[]>(pair.Value);
                        var g = view.GetElementOverrides(element.Id);
                        styles[0].Restore(doc, g, styles[1]);
                        view.SetElementOverrides(element.Id, g);
                    }
                    view.DeleteEntity(schema);
                }
                if (colors.Count > 0)
                {
                    var solid = new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement))
                        .Cast<FillPatternElement>().FirstOrDefault(p => p.GetFillPattern().IsSolidFill);
                    var marks = new Dictionary<string, string>();
                    foreach (var pair in colors)
                    {
                        var element = doc.GetElement(pair.Key);
                        if (element == null) continue;
                        var g = view.GetElementOverrides(element.Id);
                        var original = Style.Read(g);
                        g.SetProjectionLineColor(pair.Value);
                        g.SetProjectionLineWeight(weight);
                        g.SetCutLineColor(pair.Value);
                        if (solid != null)
                        {
                            g.SetSurfaceForegroundPatternId(solid.Id);
                            g.SetSurfaceForegroundPatternColor(pair.Value);
                        }
                        view.SetElementOverrides(element.Id, g);
                        marks.Add(element.UniqueId, serializer.Serialize(new[] { original, Style.Read(g) }));
                    }
                    if (marks.Count > 0)
                    {
                        var entity = new Entity(schema);
                        entity.Set<IDictionary<string, string>>(field, marks);
                        view.SetEntity(entity);
                    }
                }
                if (tx.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("视图图形未提交，请检查项目是否可编辑。");
            }
        }
    }
}
