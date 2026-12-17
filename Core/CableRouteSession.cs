using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CableRoute.Core
{
    /// <summary>
    /// Host-free stateful workspace session for CableRoute (zero Revit/WPF dependencies).
    /// Enforces invalidation and unified recalculation whenever routing options, tolerance,
    /// attach radius, or model snapshot change, eliminating stale mixed-option outputs (#07).
    /// </summary>
    public sealed class CableRouteSession
    {
        private readonly List<CableRouteItem> _items = new List<CableRouteItem>();
        private TrayNetworkSnapshot _snapshot;
        private TrayGraph _graph;
        private RouteOptions _appliedOptions;
        private bool _staleBecauseOptionsChanged;

        public IList<CableRouteItem> Items => _items;
        public TrayNetworkSnapshot Snapshot => _snapshot;
        public TrayGraph Graph => _graph;
        public RouteOptions AppliedOptions => _appliedOptions;
        public bool HasStaleResults => _staleBecauseOptionsChanged;

        public static bool TryParseOptionsText(
            string attachRadiusText,
            bool enableToleranceBridge,
            string toleranceMmText,
            out RouteOptions options,
            out string error)
        {
            options = null;
            error = null;

            if (!double.TryParse((attachRadiusText ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double attachRadius)
                || double.IsNaN(attachRadius) || double.IsInfinity(attachRadius) || attachRadius <= 0.0)
            {
                error = "设备入桥搜索半径(m) 必须为大于 0 的有效数字。";
                return false;
            }

            if (!double.TryParse((toleranceMmText ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double tolMm)
                || double.IsNaN(tolMm) || double.IsInfinity(tolMm) || tolMm < 0.0)
            {
                error = "端头容差桥接距离(mm) 必须为大于等于 0 的有效数字。";
                return false;
            }

            options = new RouteOptions
            {
                MaxEquipmentAttachDistanceM = attachRadius,
                EnableToleranceBridge = enableToleranceBridge,
                ToleranceBridgeMm = tolMm
            };
            return true;
        }

        public static void ResetItemOutputsAsPending(CableRouteItem item, string reason)
        {
            if (item == null) return;
            item.Status = RouteStatus.Pending;
            item.StatusMessage = string.IsNullOrWhiteSpace(reason) ? "待计算" : reason;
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
        }

        public void LoadSnapshot(TrayNetworkSnapshot snapshot, RouteOptions currentOptions, bool recalculateExisting = true)
        {
            _snapshot = snapshot;
            if (_snapshot == null)
            {
                _graph = null;
                _appliedOptions = null;
                if (_items.Count > 0) MarkStale("模型桥架快照尚未读取，请刷新并重算。");
                return;
            }

            var opts = (currentOptions ?? new RouteOptions()).Clone();
            _graph = TrayGraph.Build(_snapshot, opts);
            _appliedOptions = opts;
            _staleBecauseOptionsChanged = false;

            if (recalculateExisting && _items.Count > 0)
            {
                new PathRouter(_graph).RouteAll(_items);
            }
        }

        /// <summary>
        /// Called immediately when tolerance toggle/value or search radius changes in UI.
        /// Invalidates stale graph and previous results right away so mixed/expired data is never surfaced.
        /// </summary>
        public bool OnOptionsEdited(RouteOptions newOptions, bool recalculateImmediately = false)
        {
            if (newOptions == null)
            {
                InvalidateGraphAndResults("参数输入待确认，旧算量结果已失效。");
                return false;
            }

            if (_appliedOptions != null && newOptions.ValueEquals(_appliedOptions) && _graph != null && !_staleBecauseOptionsChanged)
            {
                return false;
            }

            InvalidateGraphAndResults("容差或参数已变更，旧结果已失效；重算中或请点击“全部计算”。");
            if (recalculateImmediately && _snapshot != null)
            {
                RecalculateAll(newOptions);
            }
            return true;
        }

        public void InvalidateGraphAndResults(string reason)
        {
            _graph = null;
            _appliedOptions = null;
            if (_items.Count > 0)
            {
                _staleBecauseOptionsChanged = true;
                foreach (var item in _items)
                {
                    if (item == null) continue;
                    bool isBlankPlaceholder = item.Status == RouteStatus.Pending
                        && string.IsNullOrWhiteSpace(item.StartLabel)
                        && item.StartElementId <= 0
                        && string.IsNullOrWhiteSpace(item.EndLabel)
                        && item.EndElementId <= 0;
                    ResetItemOutputsAsPending(item, isBlankPlaceholder ? "待计算" : reason);
                }
            }
        }

        public void RecalculateAll(RouteOptions currentOptions)
        {
            if (_snapshot == null)
                throw new InvalidOperationException("尚未读取模型桥架拓扑，请先刷新模型桥架。");

            var opts = (currentOptions ?? new RouteOptions()).Clone();
            _graph = TrayGraph.Build(_snapshot, opts);
            _appliedOptions = opts;
            _staleBecauseOptionsChanged = false;

            if (_items.Count > 0)
            {
                new PathRouter(_graph).RouteAll(_items);
            }
        }

        /// <summary>
        /// Guarantees that cached graph and EVERY route item reflect currentOptions.
        /// Any option drift, missing graph, or stale item triggers a full graph rebuild + RouteAll.
        /// </summary>
        public bool EnsureConsistentWithOptions(RouteOptions currentOptions, bool routeUnpopulatedPlaceholders = true)
        {
            var opts = (currentOptions ?? new RouteOptions()).Clone();
            if (_snapshot == null)
            {
                if (_staleBecauseOptionsChanged)
                {
                    throw new InvalidOperationException("参数或容差已修改，但当前尚未读取模型桥架，请先刷新模型桥架后再导出或保存。");
                }
                return false;
            }

            bool optionsChanged = _graph == null || _appliedOptions == null || !opts.ValueEquals(_appliedOptions);
            bool hasPendingRoutableItems = _items.Any(it => it != null && it.Status == RouteStatus.Pending
                && (routeUnpopulatedPlaceholders || !IsBlankPlaceholder(it)));

            if (optionsChanged || _staleBecauseOptionsChanged || hasPendingRoutableItems)
            {
                _graph = TrayGraph.Build(_snapshot, opts);
                _appliedOptions = opts;
                _staleBecauseOptionsChanged = false;
                if (_items.Count > 0)
                {
                    if (routeUnpopulatedPlaceholders)
                    {
                        new PathRouter(_graph).RouteAll(_items);
                    }
                    else
                    {
                        var router = new PathRouter(_graph);
                        foreach (var item in _items)
                        {
                            if (item != null && !IsBlankPlaceholder(item))
                                router.RouteItem(item);
                        }
                    }
                }
                return true;
            }
            return false;
        }

        public void AddNewAndRecalculate(CableRouteItem newItem, RouteOptions currentOptions)
        {
            if (newItem == null) throw new ArgumentNullException(nameof(newItem));
            _items.Add(newItem);
            if (_snapshot == null)
            {
                ResetItemOutputsAsPending(newItem, "尚未读取模型桥架");
                return;
            }

            // Force consistency across ALL items (not just the new row!) so mixed old/new tolerance states cannot exist.
            bool rebuilt = EnsureConsistentWithOptions(currentOptions, routeUnpopulatedPlaceholders: false);
            if (!rebuilt && newItem.Status == RouteStatus.Pending)
            {
                new PathRouter(_graph).RouteItem(newItem);
            }
            else if (rebuilt && newItem.Status == RouteStatus.Pending)
            {
                new PathRouter(_graph).RouteItem(newItem);
            }
        }

        public void AddOrUpdateExternalAndSync(CableRouteItem item, RouteOptions currentOptions)
        {
            if (item == null) return;
            var existing = _items.FirstOrDefault(x => x.RunId == item.RunId);
            if (existing == null)
                _items.Add(item);

            if (_snapshot != null)
            {
                var opts = (currentOptions ?? new RouteOptions()).Clone();
                bool fullRun = EnsureConsistentWithOptions(opts, routeUnpopulatedPlaceholders: false);
                if (!fullRun)
                    new PathRouter(_graph).RouteItem(item);
            }
        }

        public void RecalculateSingleAndSyncAll(CableRouteItem item, RouteOptions currentOptions)
        {
            if (item == null || _snapshot == null) return;
            bool fullRun = EnsureConsistentWithOptions(currentOptions, routeUnpopulatedPlaceholders: false);
            if (!fullRun || !IsBlankPlaceholder(item))
            {
                new PathRouter(_graph).RouteItem(item);
            }
        }

        public void ReplaceOrAppendImported(IEnumerable<CableRouteItem> imported, bool replace, RouteOptions currentOptions)
        {
            if (replace) _items.Clear();
            if (imported != null) _items.AddRange(imported.Where(x => x != null));
            if (_snapshot != null) RecalculateAll(currentOptions);
        }

        public void LoadLedger(ProjectLedger ledger, RouteOptions ledgerOptions)
        {
            _items.Clear();
            if (ledger?.Items != null) _items.AddRange(ledger.Items.Where(x => x != null));
            if (_snapshot != null)
            {
                RecalculateAll(ledgerOptions);
            }
            else
            {
                InvalidateGraphAndResults("已加载台账，请读取模型后重算核对。");
            }
        }

        public ProjectLedger BuildConsistentLedger(RouteOptions currentOptions)
        {
            EnsureConsistentWithOptions(currentOptions, routeUnpopulatedPlaceholders: true);
            return new ProjectLedger
            {
                DocumentTitle = _snapshot?.DocumentTitle ?? "",
                ProjectId = _snapshot?.ProjectId ?? "",
                ModelPath = _snapshot?.ModelPath ?? "",
                Options = (currentOptions ?? new RouteOptions()).Clone(),
                Items = _items.ToList()
            };
        }

        public List<CableSpecSummary> BuildConsistentSummaries(RouteOptions currentOptions)
        {
            EnsureConsistentWithOptions(currentOptions, routeUnpopulatedPlaceholders: true);
            return PathRouter.SummarizeBySpec(_items);
        }

        public static bool IsBlankPlaceholder(CableRouteItem item)
        {
            if (item == null) return true;
            return string.IsNullOrWhiteSpace(item.StartLabel)
                && item.StartElementId <= 0
                && string.IsNullOrWhiteSpace(item.EndLabel)
                && item.EndElementId <= 0
                && (item.WaypointElementIds == null || item.WaypointElementIds.Count == 0);
        }

        private void MarkStale(string reason)
        {
            _staleBecauseOptionsChanged = true;
            foreach (var item in _items)
                ResetItemOutputsAsPending(item, reason);
        }
    }
}
