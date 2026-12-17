using System;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.UI;
using CableRoute.UI;

namespace CableRoute
{
    /// <summary>
    /// Independent Revit 2020 add-in entry registering into the shared RevitHarness Ribbon tab.
    /// </summary>
    public sealed class App : IExternalApplication
    {
        public const string TabName = "RevitHarness";
        public const string PanelName = "电缆敷设";

        public Result OnStartup(UIControlledApplication application)
        {
            try
            {
                // Share the RevitHarness tab cleanly regardless of plugin load order.
                try { application.CreateRibbonTab(TabName); }
                catch (Autodesk.Revit.Exceptions.ArgumentException) { /* Tab already exists */ }
                catch (Exception) { /* Already exists */ }

                RibbonPanel panel = application.GetRibbonPanels(TabName)
                    .FirstOrDefault(p => p.Name == PanelName)
                    ?? application.CreateRibbonPanel(TabName, PanelName);

                string asmPath = Assembly.GetExecutingAssembly().Location;
                const string groupId = "RevitHarnessCableRoute";

                PulldownButton group = panel.GetItems()
                    .OfType<PulldownButton>()
                    .FirstOrDefault(b => b.Name == groupId);

                if (group == null)
                {
                    var groupData = new PulldownButtonData(groupId, PanelName)
                    {
                        Image = RibbonIcons.CableIcon(16),
                        LargeImage = RibbonIcons.CableIcon(32),
                        ToolTip = "自动沿连通桥架寻路并计算电缆长度，支持清册批量算量与图面点选。"
                    };
                    group = panel.AddItem(groupData) as PulldownButton;
                }

                if (group == null) return Result.Failed;

                AddEntry(group, new PushButtonData(
                    "CableRoute_Workbench",
                    "电缆算量工作台",
                    asmPath,
                    typeof(OpenWorkbenchCommand).FullName)
                {
                    Image = RibbonIcons.WorkbenchIcon(16),
                    LargeImage = RibbonIcons.WorkbenchIcon(32),
                    ToolTip = "打开电缆沿桥架自动算量工作台（支持 Excel/CSV 批量清册、点选修正、路径高亮与汇总导出）。"
                });

                AddEntry(group, new PushButtonData(
                    "CableRoute_QuickPick",
                    "点选快速算量",
                    asmPath,
                    typeof(QuickPickRouteCommand).FullName)
                {
                    Image = RibbonIcons.PickIcon(16),
                    LargeImage = RibbonIcons.PickIcon(32),
                    ToolTip = "在模型中直接点选起点和终点（设备或桥架），即时沿桥架计算长度并高亮路径。"
                });

                AddEntry(group, new PushButtonData(
                    "CableRoute_ClearVisuals",
                    "清除路径示意",
                    asmPath,
                    typeof(ClearVisualizationCommand).FullName)
                {
                    Image = RibbonIcons.ClearIcon(16),
                    LargeImage = RibbonIcons.ClearIcon(32),
                    ToolTip = "还原当前视图中的路径高亮，并删除本插件生成的轻量路径示意线（不动桥架）。"
                });

                application.ControlledApplication.DocumentClosed += WorkbenchHost.OnDocumentClosed;
                application.ControlledApplication.DocumentSaved += WorkbenchHost.OnDocumentSaved;
                application.ControlledApplication.DocumentSavedAs += WorkbenchHost.OnDocumentSavedAs;
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                TaskDialog.Show("电缆敷设", "插件加载失败：" + ex.Message);
                return Result.Failed;
            }
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            application.ControlledApplication.DocumentClosed -= WorkbenchHost.OnDocumentClosed;
            application.ControlledApplication.DocumentSaved -= WorkbenchHost.OnDocumentSaved;
            application.ControlledApplication.DocumentSavedAs -= WorkbenchHost.OnDocumentSavedAs;
            WorkbenchHost.CloseIfOpen();
            return Result.Succeeded;
        }

        private static void AddEntry(PulldownButton group, PushButtonData data)
        {
            if (group.GetItems().OfType<PushButton>().Any(b => b.Name == data.Name))
                return;
            group.AddPushButton(data);
        }
    }
}
