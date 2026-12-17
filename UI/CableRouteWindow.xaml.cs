using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using CableRoute.Core;
using CableRoute.Revit;
using Microsoft.Win32;

namespace CableRoute.UI
{
    public partial class CableRouteWindow : Window
    {
        private readonly RevitActionBridge _bridge;
        private readonly CableRouteSession _session = new CableRouteSession();
        private bool _suppressOptionEvents;
        private volatile bool _isClosed;

        public CableRouteWindow(RevitActionBridge bridge)
        {
            InitializeComponent();
            _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
            _bridge.Status += message =>
            {
                if (_isClosed) return;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!_isClosed) TxtStatusBar.Text = message;
                }));
            };
            _bridge.SessionInvalidated += NotifySessionInvalidated;
            Closed += (s, e) => { _isClosed = true; };
        }

        internal void NotifySessionInvalidated(string reason)
        {
            if (_isClosed) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_isClosed) return;
                TxtStatusBar.Text = reason;
                Title = "电缆沿桥架自动敷设与算量（会话已失效，请重新打开）";
            }));
        }

        private bool EnsureBridgeSessionActive(string dialogTitle)
        {
            if (_isClosed) return false;
            if (_bridge.IsInvalidated)
            {
                string msg = string.IsNullOrEmpty(_bridge.InvalidationReason)
                    ? "当前项目文档已首次保存、另存为或切换，请关闭并在当前模型中重新打开工作台。"
                    : _bridge.InvalidationReason;
                TxtStatusBar.Text = msg;
                MessageBox.Show(this, msg, dialogTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            return true;
        }

        public void LoadSnapshotFromRevit(UIDocument uidoc)
        {
            if (_isClosed || uidoc == null || uidoc.Document == null || uidoc.Document.IsFamilyDocument) return;
            if (!_bridge.Matches(uidoc.Document)) return;
            var snapshot = TrayGraphExtractor.Extract(uidoc.Document);
            Title = "电缆沿桥架自动敷设与算量 — " + snapshot.DocumentTitle;

            if (!TryReadOptionsFromUi(out RouteOptions opts, out string err))
            {
                _session.LoadSnapshot(snapshot, new RouteOptions(), recalculateExisting: false);
                if (_session.Items.Count > 0) _session.InvalidateGraphAndResults(err);
                RefreshViews(err);
                return;
            }

            _session.LoadSnapshot(snapshot, opts, recalculateExisting: _session.Items.Count > 0);
            RefreshViews();
        }

        public void AddOrUpdateRouteFromExternal(CableRouteItem item)
        {
            if (item == null || _isClosed || _bridge.IsInvalidated) return;
            long capturedGen = _bridge.CurrentGeneration;
            Dispatcher.Invoke(() =>
            {
                if (_isClosed || _bridge.IsInvalidated || !_bridge.IsGenerationCurrent(capturedGen)) return;
                if (!TryReadOptionsFromUi(out RouteOptions opts, out string err))
                {
                    if (!_session.Items.Any(x => x.RunId == item.RunId))
                        _session.Items.Add(item);
                    _session.InvalidateGraphAndResults(err);
                    RefreshViews(err);
                    MessageBox.Show(this, err, "算量参数无效", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                _session.AddOrUpdateExternalAndSync(item, opts);
                RefreshViews();
                GridRoutes.SelectedItem = item;
                GridRoutes.ScrollIntoView(item);
            });
        }

        private bool TryReadOptionsFromUi(out RouteOptions options, out string error)
        {
            return CableRouteSession.TryParseOptionsText(
                TxtAttachRadius?.Text ?? "5.0",
                ChkToleranceBridge?.IsChecked == true,
                TxtToleranceMm?.Text ?? "50",
                out options,
                out error);
        }

        private RouteOptions RequireValidOptionsOrWarn(string dialogTitle)
        {
            if (TryReadOptionsFromUi(out RouteOptions opts, out string err))
                return opts;

            _session.InvalidateGraphAndResults(err);
            RefreshViews(err);
            MessageBox.Show(this, err, dialogTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }

        private bool EnsureSynchronizedForAction(string dialogTitle, bool routeBlankPlaceholders = true)
        {
            var opts = RequireValidOptionsOrWarn(dialogTitle);
            if (opts == null) return false;

            try
            {
                _session.EnsureConsistentWithOptions(opts, routeBlankPlaceholders);
                RefreshViews();
                return true;
            }
            catch (Exception ex)
            {
                RefreshViews(ex.Message);
                MessageBox.Show(this, ex.Message, dialogTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        }

        private void OptionsControl_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded || _suppressOptionEvents) return;
            if (!TryReadOptionsFromUi(out RouteOptions opts, out string err))
            {
                _session.OnOptionsEdited(null, recalculateImmediately: false);
                RefreshViews(err);
                return;
            }

            _session.OnOptionsEdited(opts, recalculateImmediately: _session.Snapshot != null);
            RefreshViews(_session.Snapshot == null
                ? "容差开关已变更，旧结果已失效；请刷新模型桥架后计算。"
                : null);
        }

        private void OptionsControl_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!IsLoaded || _suppressOptionEvents) return;
            if (!TryReadOptionsFromUi(out RouteOptions opts, out string err))
            {
                _session.OnOptionsEdited(null, recalculateImmediately: false);
                RefreshViews(err);
                return;
            }

            if (_session.OnOptionsEdited(opts, recalculateImmediately: false))
            {
                RefreshViews("参数或容差已调整，旧结果已标记过期，将在失焦/计算/导出/保存时统一重算。");
            }
        }

        private void OptionsControl_LostFocus(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded || _suppressOptionEvents) return;
            if (!TryReadOptionsFromUi(out RouteOptions opts, out string err))
            {
                _session.OnOptionsEdited(null, recalculateImmediately: false);
                RefreshViews(err);
                return;
            }

            if (_session.Snapshot != null && (_session.HasStaleResults || _session.AppliedOptions == null || !opts.ValueEquals(_session.AppliedOptions)))
            {
                _session.RecalculateAll(opts);
                RefreshViews();
            }
        }

        private void UpdateModelStats()
        {
            var snap = _session.Snapshot;
            if (snap == null)
            {
                TxtModelStats.Text = "未读取模型";
                return;
            }
            var graph = _session.Graph;
            string tolInfo = graph != null && graph.ToleranceBridgeEdgeCount > 0
                ? $" | 容差桥接 {graph.ToleranceBridgeEdgeCount} 处"
                : "";
            string staleHint = _session.HasStaleResults ? " | 结果待按新参数重算" : "";
            TxtModelStats.Text = $"桥架 {snap.Segments.Count} 段 | 配件 {snap.Fittings.Count} 个 | 设备 {snap.Equipments.Count} 台{tolInfo}{staleHint}";
        }

        private void RefreshViews(string overrideStatus = null)
        {
            int filterIdx = CmbFilter != null ? CmbFilter.SelectedIndex : 0;
            string keyword = (TxtSearch?.Text ?? "").Trim();
            var allItems = _session.Items;

            IEnumerable<CableRouteItem> view = allItems;
            if (filterIdx == 1)
            {
                view = view.Where(x => x.Status == RouteStatus.Success || x.Status == RouteStatus.SuccessWithTolerance);
            }
            else if (filterIdx == 2)
            {
                view = view.Where(x => x.Status != RouteStatus.Success && x.Status != RouteStatus.SuccessWithTolerance);
            }

            if (!string.IsNullOrEmpty(keyword))
            {
                view = view.Where(x =>
                    ContainsIgnoreCase(x.CableCode, keyword)
                    || ContainsIgnoreCase(x.Spec, keyword)
                    || ContainsIgnoreCase(x.StartLabel, keyword)
                    || ContainsIgnoreCase(x.EndLabel, keyword)
                    || ContainsIgnoreCase(x.StatusMessage, keyword)
                    || ContainsIgnoreCase(x.Notes, keyword));
            }

            var filteredList = view.ToList();
            var selected = GridRoutes.SelectedItem as CableRouteItem;
            GridRoutes.ItemsSource = null;
            GridRoutes.ItemsSource = filteredList;
            if (selected != null && filteredList.Contains(selected))
                GridRoutes.SelectedItem = selected;

            var summaries = PathRouter.SummarizeBySpec(allItems);
            GridSummary.ItemsSource = null;
            GridSummary.ItemsSource = summaries;

            int okCount = allItems.Count(x => x.Status == RouteStatus.Success || x.Status == RouteStatus.SuccessWithTolerance);
            int failCount = allItems.Count - okCount;
            double totalLen = summaries.Sum(s => s.TotalLengthM);

            TxtSummaryTotals.Text = $"汇总总计：{summaries.Count} 种规格，{okCount} 条已连通回路，合计 {totalLen:0.###} m";
            if (!string.IsNullOrWhiteSpace(overrideStatus))
                TxtStatusBar.Text = overrideStatus;
            else
                TxtStatusBar.Text = $"共 {allItems.Count} 条回路 | 已连通 {okCount} 条 | 待处理/断口 {failCount} 条 | 合计电缆长度 {totalLen:0.###} m";
            UpdateModelStats();
        }

        private static bool ContainsIgnoreCase(string source, string needle)
        {
            if (string.IsNullOrEmpty(source)) return false;
            return source.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // ---------------- Toolbar Handlers ----------------

        private void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureBridgeSessionActive("刷新模型桥架")) return;
            var opts = RequireValidOptionsOrWarn("刷新模型桥架");
            if (opts == null) return;

            long capturedGen = _bridge.CurrentGeneration;
            _bridge.Dispatch(capturedGen, app =>
            {
                UIDocument uidoc = app.ActiveUIDocument;
                if (!WorkbenchHost.EnsureProjectDocument(uidoc, out string err))
                {
                    TaskDialog.Show("刷新模型桥架", err);
                    return;
                }
                if (!_bridge.Matches(uidoc.Document) || !_bridge.IsGenerationCurrent(capturedGen)) return;
                var snap = TrayGraphExtractor.Extract(uidoc.Document);
                Dispatcher.Invoke(() =>
                {
                    if (_isClosed || !_bridge.IsGenerationCurrent(capturedGen)) return;
                    var latestOpts = RequireValidOptionsOrWarn("刷新模型桥架") ?? opts;
                    _session.LoadSnapshot(snap, latestOpts, recalculateExisting: true);
                    RefreshViews($"已从当前模型刷新桥架拓扑（{snap.Segments.Count} 段桥架，{snap.Fittings.Count} 个配件）。");
                });
            });
        }

        private void BtnImport_Click(object sender, RoutedEventArgs e)
        {
            var opts = RequireValidOptionsOrWarn("导入清册");
            if (opts == null) return;

            var dlg = new OpenFileDialog
            {
                Title = "选择电缆清册文件（Excel / CSV）",
                Filter = "电缆清册 (*.xlsx;*.csv)|*.xlsx;*.csv|Excel 文件 (*.xlsx)|*.xlsx|CSV 文件 (*.csv)|*.csv"
            };
            if (dlg.ShowDialog(this) != true) return;

            try
            {
                var imported = TabularIo.ImportSchedule(dlg.FileName);
                if (imported.Items.Count == 0)
                {
                    MessageBox.Show(this, "未从文件中读取到有效电缆回路数据。", "导入清册", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                bool replace = false;
                if (_session.Items.Count > 0)
                {
                    var ans = MessageBox.Show(
                        this,
                        $"共解析到 {imported.Items.Count} 条回路。\n选“是”替换当前列表，选“否”追加到当前列表，选“取消”放弃导入。",
                        "导入清册",
                        MessageBoxButton.YesNoCancel,
                        MessageBoxImage.Question);
                    if (ans == MessageBoxResult.Cancel) return;
                    replace = (ans == MessageBoxResult.Yes);
                }

                _session.ReplaceOrAppendImported(imported.Items, replace, opts);
                RefreshViews();

                if (imported.Warnings.Count > 0)
                {
                    MessageBox.Show(this,
                        $"已导入 {imported.Items.Count} 条回路。\n提示：\n- " + string.Join("\n- ", imported.Warnings.Take(8)),
                        "导入完成", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "导入失败：" + ex.Message, "导入清册", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnTemplate_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog
            {
                Title = "保存电缆清册模板",
                Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
                FileName = "电缆清册模板.xlsx"
            };
            if (dlg.ShowDialog(this) != true) return;

            try
            {
                TabularIo.WriteImportTemplateXlsx(dlg.FileName);
                TxtStatusBar.Text = "已导出清册模板：" + dlg.FileName;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "导出模板失败：" + ex.Message, "导出模板", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void RunInteractivePick(string title, Action<UIApplication, long> pickAction)
        {
            if (!EnsureBridgeSessionActive(title)) return;
            long capturedGen = _bridge.CurrentGeneration;
            _bridge.Dispatch(capturedGen, app =>
            {
                if (_isClosed || !_bridge.IsGenerationCurrent(capturedGen)) return;
                Dispatcher.Invoke(() => { if (!_isClosed) Hide(); });
                try
                {
                    pickAction(app, capturedGen);
                }
                finally
                {
                    Dispatcher.Invoke(() =>
                    {
                        if (_isClosed) return;
                        Show();
                        Activate();
                    });
                }
            });
        }

        private void BtnPickNew_Click(object sender, RoutedEventArgs e)
        {
            var preOpts = RequireValidOptionsOrWarn("图面点选新增");
            if (preOpts == null) return;

            TxtStatusBar.Text = "请在 Revit 视图中依次点选起点和终点（按 ESC 取消）...";
            RunInteractivePick("图面点选新增", (app, capturedGen) =>
            {
                UIDocument uidoc = app.ActiveUIDocument;
                if (!WorkbenchHost.EnsureProjectDocument(uidoc, out string err)) return;
                if (!_bridge.Matches(uidoc.Document) || !_bridge.IsGenerationCurrent(capturedGen)) return;

                Document doc = uidoc.Document;
                var filter = new EndpointSelectionFilter();
                Reference r1 = uidoc.Selection.PickObject(ObjectType.Element, filter, "请点选电缆起点（配电箱/设备、桥架或桥架配件）");
                Reference r2 = uidoc.Selection.PickObject(ObjectType.Element, filter, "请点选电缆终点（配电箱/设备、桥架或桥架配件）");
                if (_isClosed || !_bridge.Matches(doc) || !_bridge.IsGenerationCurrent(capturedGen)) return;

                Element e1 = doc.GetElement(r1.ElementId);
                Element e2 = doc.GetElement(r2.ElementId);

                TrayNetworkSnapshot loadedSnap = _session.Snapshot ?? TrayGraphExtractor.Extract(doc);
                CableRouteItem created = null;
                Dispatcher.Invoke(() =>
                {
                    if (_isClosed || !_bridge.IsGenerationCurrent(capturedGen)) return;
                    var latestOpts = RequireValidOptionsOrWarn("图面点选新增") ?? preOpts;
                    if (_session.Snapshot == null)
                    {
                        _session.LoadSnapshot(loadedSnap, latestOpts, recalculateExisting: false);
                    }
                    created = new CableRouteItem
                    {
                        CableCode = $"C-{_session.Items.Count + 1:000}",
                        Spec = "",
                        Count = 1,
                        StartLabel = TrayGraphExtractor.BuildElementLabel(doc, e1),
                        StartElementId = e1.Id.IntegerValue,
                        StartPickPoint = r1.GlobalPoint != null ? (Point3D?)TrayGraphExtractor.ToPoint3D(r1.GlobalPoint) : null,
                        EndLabel = TrayGraphExtractor.BuildElementLabel(doc, e2),
                        EndElementId = e2.Id.IntegerValue,
                        EndPickPoint = r2.GlobalPoint != null ? (Point3D?)TrayGraphExtractor.ToPoint3D(r2.GlobalPoint) : null
                    };
                    _session.AddNewAndRecalculate(created, latestOpts);
                    RefreshViews();
                    GridRoutes.SelectedItem = created;
                    GridRoutes.ScrollIntoView(created);
                });

                if (created != null)
                    RouteVisualizer.HighlightRoute(uidoc, created, zoomToRoute: false);
            });
        }

        private void BtnRecalc_Click(object sender, RoutedEventArgs e)
        {
            if (_session.Snapshot == null)
            {
                BtnRefresh_Click(sender, e);
                return;
            }
            var opts = RequireValidOptionsOrWarn("全部计算");
            if (opts == null) return;

            _session.RecalculateAll(opts);
            RefreshViews();
        }

        private void BtnExport_Click(object sender, RoutedEventArgs e)
        {
            if (_session.Items.Count == 0)
            {
                MessageBox.Show(this, "当前没有可导出的电缆数据。", "导出报表", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (!EnsureSynchronizedForAction("导出报表", routeBlankPlaceholders: true))
                return;

            var dlg = new SaveFileDialog
            {
                Title = "导出电缆算量报表",
                Filter = "Excel 报表（含明细与汇总双表）(*.xlsx)|*.xlsx|CSV 明细与汇总（压缩包）(*.zip)|*.zip|CSV 明细表 (*.csv)|*.csv",
                FileName = $"电缆算量报表_{DateTime.Now:yyyyMMdd_HHmm}.xlsx"
            };
            if (dlg.ShowDialog(this) != true) return;

            try
            {
                var opts = RequireValidOptionsOrWarn("导出报表");
                if (opts == null) return;
                var summaries = _session.BuildConsistentSummaries(opts);
                var items = _session.Items.ToList();
                RefreshViews();

                string ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
                if (ext == ".csv")
                    TabularIo.ExportReportCsv(dlg.FileName, items);
                else if (ext == ".zip")
                    TabularIo.ExportReportCsvPackage(dlg.FileName, items, summaries);
                else
                    TabularIo.ExportReportXlsx(dlg.FileName, items, summaries);

                TxtStatusBar.Text = "报表已导出：" + dlg.FileName;
                MessageBox.Show(this, "导出成功：\n" + dlg.FileName, "导出报表", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "导出失败：" + ex.Message, "导出报表", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnSaveLedger_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureBridgeSessionActive("保存台账")) return;
            if (_session.Items.Count > 0 && !EnsureSynchronizedForAction("保存台账", routeBlankPlaceholders: true))
                return;

            var opts = RequireValidOptionsOrWarn("保存台账");
            if (opts == null) return;

            var dlg = new SaveFileDialog
            {
                Title = "保存电缆算量台账",
                Filter = "CableRoute 台账 (*.json)|*.json",
                FileName = $"CableRoute台账_{DateTime.Now:yyyyMMdd}.json"
            };
            if (dlg.ShowDialog(this) != true) return;

            try
            {
                var ledger = _session.BuildConsistentLedger(opts);
                RefreshViews();
                LedgerStore.Save(dlg.FileName, ledger);
                TxtStatusBar.Text = "台账已保存：" + dlg.FileName;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "保存台账失败：" + ex.Message, "保存台账", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnLoadLedger_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "加载电缆算量台账",
                Filter = "CableRoute 台账 (*.json)|*.json"
            };
            if (dlg.ShowDialog(this) != true) return;

            try
            {
                var ledger = LedgerStore.Load(dlg.FileName);
                if (!LedgerStore.MatchesProject(ledger, _session.Snapshot))
                    throw new InvalidDataException("这份台账属于另一个项目，请在原模型中加载。");
                if (string.IsNullOrEmpty(ledger.ProjectId) && MessageBox.Show(this,
                    "这份旧台账只记录了项目名称。请确认它属于当前模型，再使用其中的构件编号。",
                    "确认旧台账来源", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                    return;

                _suppressOptionEvents = true;
                try
                {
                    TxtAttachRadius.Text = ledger.Options.MaxEquipmentAttachDistanceM.ToString("0.##", CultureInfo.InvariantCulture);
                    ChkToleranceBridge.IsChecked = ledger.Options.EnableToleranceBridge;
                    TxtToleranceMm.Text = ledger.Options.ToleranceBridgeMm.ToString("0.#", CultureInfo.InvariantCulture);
                }
                finally
                {
                    _suppressOptionEvents = false;
                }

                _session.LoadLedger(ledger, ledger.Options);
                RefreshViews($"已加载台账（{_session.Items.Count} 条回路）：{dlg.FileName}");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "加载台账失败：" + ex.Message, "加载台账", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ---------------- Per-Row & Visualization Handlers ----------------

        private CableRouteItem SelectedItem => GridRoutes.SelectedItem as CableRouteItem;

        private void BtnHighlight_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureBridgeSessionActive("高亮并定位路径")) return;
            var item = SelectedItem;
            if (item == null) return;
            if (!EnsureSynchronizedForAction("高亮并定位路径", routeBlankPlaceholders: false)) return;

            long capturedGen = _bridge.CurrentGeneration;
            _bridge.Dispatch(capturedGen, app =>
            {
                UIDocument uidoc = app.ActiveUIDocument;
                if (uidoc == null || !_bridge.Matches(uidoc.Document) || !_bridge.IsGenerationCurrent(capturedGen)) return;
                RouteVisualizer.HighlightRoute(uidoc, item, zoomToRoute: true);
            });
        }

        private void GridRoutes_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (SelectedItem != null) BtnHighlight_Click(sender, e);
        }

        private void BtnDrawSelected_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureBridgeSessionActive("仅画当前示意线")) return;
            var selected = GridRoutes.SelectedItems.Cast<CableRouteItem>().ToList();
            if (selected.Count == 0) return;
            if (!EnsureSynchronizedForAction("仅画当前示意线", routeBlankPlaceholders: false)) return;

            long capturedGen = _bridge.CurrentGeneration;
            _bridge.Dispatch(capturedGen, app =>
            {
                UIDocument uidoc = app.ActiveUIDocument;
                if (uidoc == null || !_bridge.Matches(uidoc.Document) || !_bridge.IsGenerationCurrent(capturedGen)) return;
                int count = RouteVisualizer.DrawSchematicLines(uidoc.Document, selected);
                Dispatcher.Invoke(() => { if (!_isClosed && _bridge.IsGenerationCurrent(capturedGen)) TxtStatusBar.Text = $"已生成 {count} 条选中回路的轻量路径示意线。"; });
            });
        }

        private void BtnDrawSchematic_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureBridgeSessionActive("生成全部示意线")) return;
            if (!EnsureSynchronizedForAction("生成全部示意线", routeBlankPlaceholders: true)) return;
            var itemsCopy = _session.Items.ToList();
            long capturedGen = _bridge.CurrentGeneration;
            _bridge.Dispatch(capturedGen, app =>
            {
                UIDocument uidoc = app.ActiveUIDocument;
                if (uidoc == null || !_bridge.Matches(uidoc.Document) || !_bridge.IsGenerationCurrent(capturedGen)) return;
                int count = RouteVisualizer.DrawSchematicLines(uidoc.Document, itemsCopy);
                Dispatcher.Invoke(() => { if (!_isClosed && _bridge.IsGenerationCurrent(capturedGen)) TxtStatusBar.Text = $"已生成 {count} 条已连通回路的轻量路径示意线。"; });
            });
        }

        private void BtnClearVisuals_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureBridgeSessionActive("清除路径示意")) return;
            long capturedGen = _bridge.CurrentGeneration;
            _bridge.Dispatch(capturedGen, app =>
            {
                UIDocument uidoc = app.ActiveUIDocument;
                if (uidoc == null || !_bridge.Matches(uidoc.Document) || !_bridge.IsGenerationCurrent(capturedGen)) return;
                RouteVisualizer.ClearHighlights(uidoc.Document, uidoc.Document.ActiveView);
                int removed = RouteVisualizer.ClearAllSchematicLines(uidoc.Document);
                Dispatcher.Invoke(() => { if (!_isClosed && _bridge.IsGenerationCurrent(capturedGen)) TxtStatusBar.Text = $"已还原视图高亮，并清理 {removed} 条路径示意线。"; });
            });
        }

        private void BtnRepickStart_Click(object sender, RoutedEventArgs e)
        {
            var item = SelectedItem;
            if (item == null) return;
            var preOpts = RequireValidOptionsOrWarn("重选起点");
            if (preOpts == null) return;

            TxtStatusBar.Text = $"请在 Revit 中点选 [{item.CableCode}] 的新起点...";
            RunInteractivePick("重选起点", (app, capturedGen) =>
            {
                UIDocument uidoc = app.ActiveUIDocument;
                if (uidoc == null || !_bridge.Matches(uidoc.Document) || !_bridge.IsGenerationCurrent(capturedGen)) return;
                Document doc = uidoc.Document;
                Reference r = uidoc.Selection.PickObject(ObjectType.Element, new EndpointSelectionFilter(), $"点选 [{item.CableCode}] 的起点");
                if (_isClosed || !_bridge.Matches(doc) || !_bridge.IsGenerationCurrent(capturedGen)) return;
                Element el = doc.GetElement(r.ElementId);
                TrayNetworkSnapshot snap = _session.Snapshot ?? TrayGraphExtractor.Extract(doc);

                Dispatcher.Invoke(() =>
                {
                    if (_isClosed || !_bridge.IsGenerationCurrent(capturedGen)) return;
                    var latestOpts = RequireValidOptionsOrWarn("重选起点") ?? preOpts;
                    if (_session.Snapshot == null) _session.LoadSnapshot(snap, latestOpts, recalculateExisting: false);
                    item.StartElementId = el.Id.IntegerValue;
                    item.StartLabel = TrayGraphExtractor.BuildElementLabel(doc, el);
                    item.StartPickPoint = r.GlobalPoint != null ? (Point3D?)TrayGraphExtractor.ToPoint3D(r.GlobalPoint) : null;
                    _session.RecalculateSingleAndSyncAll(item, latestOpts);
                    RefreshViews();
                });
                RouteVisualizer.HighlightRoute(uidoc, item, zoomToRoute: false);
            });
        }

        private void BtnRepickEnd_Click(object sender, RoutedEventArgs e)
        {
            var item = SelectedItem;
            if (item == null) return;
            var preOpts = RequireValidOptionsOrWarn("重选终点");
            if (preOpts == null) return;

            TxtStatusBar.Text = $"请在 Revit 中点选 [{item.CableCode}] 的新终点...";
            RunInteractivePick("重选终点", (app, capturedGen) =>
            {
                UIDocument uidoc = app.ActiveUIDocument;
                if (uidoc == null || !_bridge.Matches(uidoc.Document) || !_bridge.IsGenerationCurrent(capturedGen)) return;
                Document doc = uidoc.Document;
                Reference r = uidoc.Selection.PickObject(ObjectType.Element, new EndpointSelectionFilter(), $"点选 [{item.CableCode}] 的终点");
                if (_isClosed || !_bridge.Matches(doc) || !_bridge.IsGenerationCurrent(capturedGen)) return;
                Element el = doc.GetElement(r.ElementId);
                TrayNetworkSnapshot snap = _session.Snapshot ?? TrayGraphExtractor.Extract(doc);

                Dispatcher.Invoke(() =>
                {
                    if (_isClosed || !_bridge.IsGenerationCurrent(capturedGen)) return;
                    var latestOpts = RequireValidOptionsOrWarn("重选终点") ?? preOpts;
                    if (_session.Snapshot == null) _session.LoadSnapshot(snap, latestOpts, recalculateExisting: false);
                    item.EndElementId = el.Id.IntegerValue;
                    item.EndLabel = TrayGraphExtractor.BuildElementLabel(doc, el);
                    item.EndPickPoint = r.GlobalPoint != null ? (Point3D?)TrayGraphExtractor.ToPoint3D(r.GlobalPoint) : null;
                    _session.RecalculateSingleAndSyncAll(item, latestOpts);
                    RefreshViews();
                });
                RouteVisualizer.HighlightRoute(uidoc, item, zoomToRoute: false);
            });
        }

        private void BtnAddWaypoint_Click(object sender, RoutedEventArgs e)
        {
            var item = SelectedItem;
            if (item == null) return;
            var preOpts = RequireValidOptionsOrWarn("添加必经桥架");
            if (preOpts == null) return;

            TxtStatusBar.Text = $"请在 Revit 中点选 [{item.CableCode}] 的必经桥架或配件...";
            RunInteractivePick("添加必经桥架", (app, capturedGen) =>
            {
                UIDocument uidoc = app.ActiveUIDocument;
                if (uidoc == null || !_bridge.Matches(uidoc.Document) || !_bridge.IsGenerationCurrent(capturedGen)) return;
                Reference r = uidoc.Selection.PickObject(ObjectType.Element, new TrayOnlySelectionFilter(), $"点选 [{item.CableCode}] 的必经桥架或配件");
                if (_isClosed || !_bridge.Matches(uidoc.Document) || !_bridge.IsGenerationCurrent(capturedGen)) return;
                int wpId = r.ElementId.IntegerValue;
                TrayNetworkSnapshot snap = _session.Snapshot ?? TrayGraphExtractor.Extract(uidoc.Document);

                Dispatcher.Invoke(() =>
                {
                    if (_isClosed || !_bridge.IsGenerationCurrent(capturedGen)) return;
                    var latestOpts = RequireValidOptionsOrWarn("添加必经桥架") ?? preOpts;
                    if (_session.Snapshot == null) _session.LoadSnapshot(snap, latestOpts, recalculateExisting: false);
                    if (item.WaypointElementIds == null) item.WaypointElementIds = new List<int>();
                    if (!item.WaypointElementIds.Contains(wpId))
                        item.WaypointElementIds.Add(wpId);
                    _session.RecalculateSingleAndSyncAll(item, latestOpts);
                    RefreshViews();
                });
                RouteVisualizer.HighlightRoute(uidoc, item, zoomToRoute: false);
            });
        }

        private void BtnClearWaypoints_Click(object sender, RoutedEventArgs e)
        {
            var item = SelectedItem;
            if (item == null) return;
            var opts = RequireValidOptionsOrWarn("清空必经点");
            if (opts == null) return;

            item.WaypointElementIds = new List<int>();
            _session.RecalculateSingleAndSyncAll(item, opts);
            RefreshViews();
        }

        private void BtnAddEmpty_Click(object sender, RoutedEventArgs e)
        {
            var item = new CableRouteItem
            {
                CableCode = $"C-{_session.Items.Count + 1:000}",
                Count = 1
            };
            _session.Items.Add(item);
            RefreshViews();
            GridRoutes.SelectedItem = item;
            GridRoutes.ScrollIntoView(item);
        }

        private void BtnDeleteRow_Click(object sender, RoutedEventArgs e)
        {
            var selected = GridRoutes.SelectedItems.Cast<CableRouteItem>().ToList();
            if (selected.Count == 0) return;
            foreach (var it in selected) _session.Items.Remove(it);
            RefreshViews();
        }

        private void GridRoutes_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
        {
            if (e.EditAction != DataGridEditAction.Commit) return;
            var item = e.Row?.Item as CableRouteItem;
            if (item == null) return;

            string header = e.Column?.Header?.ToString() ?? "";
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (header == "起点")
                {
                    item.StartElementId = 0;
                    item.StartPickPoint = null;
                    if (TryReadOptionsFromUi(out RouteOptions opts, out string err))
                    {
                        _session.RecalculateSingleAndSyncAll(item, opts);
                        RefreshViews();
                    }
                    else
                    {
                        _session.InvalidateGraphAndResults(err);
                        RefreshViews(err);
                    }
                }
                else if (header == "终点")
                {
                    item.EndElementId = 0;
                    item.EndPickPoint = null;
                    if (TryReadOptionsFromUi(out RouteOptions opts, out string err))
                    {
                        _session.RecalculateSingleAndSyncAll(item, opts);
                        RefreshViews();
                    }
                    else
                    {
                        _session.InvalidateGraphAndResults(err);
                        RefreshViews(err);
                    }
                }
                else if (header == "根数" || header == "规格型号")
                {
                    if (item.Count < 1) item.Count = 1;
                    item.TotalLengthM = Math.Round(item.SingleLengthM * item.Count, 4);
                    RefreshViews();
                }
            }));
        }

        private void FilterChanged(object sender, EventArgs e)
        {
            if (!IsLoaded) return;
            RefreshViews();
        }
    }
}
