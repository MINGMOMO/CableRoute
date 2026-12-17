using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using CableRoute.Core;
using CableRoute.Revit;
using CableRoute.UI;

namespace CableRoute
{
    internal static class WorkbenchHost
    {
        private sealed class Session
        {
            internal Document Document;
            internal DocumentIdentityStamp OriginStamp;
            internal RevitActionBridge Bridge;
            internal CableRouteWindow Window;
        }

        private static readonly List<Session> Sessions = new List<Session>();

        public static CableRouteWindow ShowOrActivate(UIApplication uiapp)
        {
            var uidoc = uiapp.ActiveUIDocument;
            var currentStamp = TrayGraphExtractor.CaptureIdentity(uidoc.Document);
            var existingForDoc = Sessions.Where(s => s.Document.Equals(uidoc.Document)).ToList();
            Session matching = null;
            foreach (var candidate in existingForDoc)
            {
                if (!candidate.Bridge.IsInvalidated &&
                    CableRouteDocumentIdentity.IsSameSession(candidate.OriginStamp, currentStamp, allowFirstSave: false, out _))
                {
                    matching = candidate;
                }
                else
                {
                    candidate.Bridge.InvalidateForDocumentDrift("当前模型文档已完成首次保存、另存为新路径或已失效，正在按新文档重新打开电缆算量工作台。");
                    candidate.Window.Close();
                }
            }

            if (matching == null)
            {
                var bridge = new RevitActionBridge();
                bridge.Initialize(uidoc.Document);
                var window = new CableRouteWindow(bridge);
                new System.Windows.Interop.WindowInteropHelper(window).Owner = uiapp.MainWindowHandle;
                matching = new Session
                {
                    Document = uidoc.Document,
                    OriginStamp = bridge.OriginStamp,
                    Bridge = bridge,
                    Window = window
                };
                var created = matching;
                window.Closed += (s, e) => { Sessions.Remove(created); bridge.Dispose(); };
                Sessions.Add(matching);
                window.Show();
            }
            else
            {
                if (matching.Window.WindowState == System.Windows.WindowState.Minimized)
                    matching.Window.WindowState = System.Windows.WindowState.Normal;
                matching.Window.Activate();
            }
            matching.Window.LoadSnapshotFromRevit(uidoc);
            return matching.Window;
        }

        public static void AppendQuickPickedItemIfOpen(UIDocument uidoc, CableRouteItem item)
        {
            if (uidoc == null || uidoc.Document == null) return;
            var currentStamp = TrayGraphExtractor.CaptureIdentity(uidoc.Document);
            var match = Sessions.FirstOrDefault(s =>
                s.Document.Equals(uidoc.Document) &&
                !s.Bridge.IsInvalidated &&
                CableRouteDocumentIdentity.IsSameSession(s.OriginStamp, currentStamp, allowFirstSave: false, out _));
            match?.Window.AddOrUpdateRouteFromExternal(item);
        }

        public static void OnDocumentSaved(object sender, Autodesk.Revit.DB.Events.DocumentSavedEventArgs e)
        {
            HandleDocumentPathOrIdentityEvent(e?.Document);
        }

        public static void OnDocumentSavedAs(object sender, Autodesk.Revit.DB.Events.DocumentSavedAsEventArgs e)
        {
            HandleDocumentPathOrIdentityEvent(e?.Document);
        }

        private static void HandleDocumentPathOrIdentityEvent(Document doc)
        {
            if (doc == null || !doc.IsValidObject) return;
            var liveStamp = TrayGraphExtractor.CaptureIdentity(doc);
            foreach (var session in Sessions.Where(s => s.Document.Equals(doc)).ToList())
            {
                if (!CableRouteDocumentIdentity.IsSameSession(session.OriginStamp, liveStamp, allowFirstSave: false, out string reason))
                {
                    session.Bridge.InvalidateForDocumentDrift(reason);
                }
            }
        }

        public static void OnDocumentClosed(object sender, Autodesk.Revit.DB.Events.DocumentClosedEventArgs e)
        {
            foreach (var session in Sessions.Where(s => !s.Document.IsValidObject).ToList())
            {
                session.Bridge.InvalidateForDocumentDrift("活动模型已关闭，电缆算量工作台已停用。");
                session.Window.Close();
            }
        }

        public static void CloseIfOpen()
        {
            foreach (var session in Sessions.ToList()) session.Window.Close();
        }

        public static bool EnsureProjectDocument(UIDocument uidoc, out string error)
        {
            if (uidoc == null || uidoc.Document == null)
            {
                error = "请先打开一个 Revit 项目文档。";
                return false;
            }
            if (uidoc.Document.IsFamilyDocument)
            {
                error = "当前为族文档，请在项目文档中使用电缆沿桥架算量功能。";
                return false;
            }
            error = null;
            return true;
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class OpenWorkbenchCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            if (!WorkbenchHost.EnsureProjectDocument(uidoc, out string err))
            {
                TaskDialog.Show("电缆算量工作台", err);
                return Result.Cancelled;
            }

            WorkbenchHost.ShowOrActivate(commandData.Application);
            return Result.Succeeded;
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class QuickPickRouteCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            if (!WorkbenchHost.EnsureProjectDocument(uidoc, out string err))
            {
                TaskDialog.Show("点选快速算量", err);
                return Result.Cancelled;
            }

            Document doc = uidoc.Document;
            try
            {
                var filter = new EndpointSelectionFilter();
                Reference r1 = uidoc.Selection.PickObject(ObjectType.Element, filter, "请点选起点（配电箱/设备、桥架或桥架配件）");
                Reference r2 = uidoc.Selection.PickObject(ObjectType.Element, filter, "请点选终点（配电箱/设备、桥架或桥架配件）");

                Element e1 = doc.GetElement(r1.ElementId);
                Element e2 = doc.GetElement(r2.ElementId);

                TrayNetworkSnapshot snapshot = TrayGraphExtractor.Extract(doc);
                var options = new RouteOptions();
                TrayGraph graph = TrayGraph.Build(snapshot, options);
                var router = new PathRouter(graph);

                var item = new CableRouteItem
                {
                    CableCode = "Q-" + DateTime.Now.ToString("HHmmss"),
                    Spec = "",
                    Count = 1,
                    StartLabel = TrayGraphExtractor.BuildElementLabel(doc, e1),
                    StartElementId = e1.Id.IntegerValue,
                    StartPickPoint = r1.GlobalPoint != null ? (Point3D?)TrayGraphExtractor.ToPoint3D(r1.GlobalPoint) : null,
                    EndLabel = TrayGraphExtractor.BuildElementLabel(doc, e2),
                    EndElementId = e2.Id.IntegerValue,
                    EndPickPoint = r2.GlobalPoint != null ? (Point3D?)TrayGraphExtractor.ToPoint3D(r2.GlobalPoint) : null
                };

                router.RouteItem(item);
                RouteVisualizer.HighlightRoute(uidoc, item, zoomToRoute: false);
                WorkbenchHost.AppendQuickPickedItemIfOpen(uidoc, item);

                var dlg = new TaskDialog("点选快速算量结果")
                {
                    MainInstruction = item.Status == RouteStatus.Success || item.Status == RouteStatus.SuccessWithTolerance
                        ? $"沿桥架连通全长：{item.SingleLengthM:0.###} m"
                        : $"寻路未连通：{item.StatusDisplay}",
                    MainContent =
                        $"起点：{item.StartLabel}\n" +
                        $"终点：{item.EndLabel}\n" +
                        $"直段/立管：{item.StraightLengthM:0.###} m    配件中心线：{item.FittingLengthM:0.###} m\n" +
                        $"竖向累计爬升：{item.VerticalRiseM:0.###} m    途经构件：{item.PathElementIds.Count} 个\n" +
                        $"说明：{item.StatusMessage}",
                    CommonButtons = TaskDialogCommonButtons.Close
                };
                dlg.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "在电缆算量工作台中查看并保存此回路");
                if (dlg.Show() == TaskDialogResult.CommandLink1)
                {
                    var win = WorkbenchHost.ShowOrActivate(commandData.Application);
                    win.AddOrUpdateRouteFromExternal(item);
                }

                return Result.Succeeded;
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return Result.Cancelled;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class ClearVisualizationCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            if (!WorkbenchHost.EnsureProjectDocument(uidoc, out string err))
            {
                TaskDialog.Show("清除路径示意", err);
                return Result.Cancelled;
            }

            Document doc = uidoc.Document;
            RouteVisualizer.ClearHighlights(doc, doc.ActiveView);
            int removed = RouteVisualizer.ClearAllSchematicLines(doc);

            TaskDialog.Show("清除路径示意",
                $"已还原当前视图路径高亮，并删除 {removed} 条本插件生成的轻量路径示意线（未改动任何桥架构件）。");
            return Result.Succeeded;
        }
    }
}
