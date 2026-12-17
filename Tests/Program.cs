using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using CableRoute.Core;

namespace CableRoute.Tests
{
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static int Main()
        {
            Console.OutputEncoding = Encoding.UTF8;
            Run("Test01_Elbow90And45TangentArcAccuracy", Test01_Elbow90And45TangentArcAccuracy);
            Run("Test02_VerticalRiser3DPathAndRise", Test02_VerticalRiser3DPathAndRise);
            Run("Test03_TeeLoopShortestPathAndWaypointDetour", Test03_TeeLoopShortestPathAndWaypointDetour);
            Run("Test04_PartialSegmentSplitSameAndCrossTray", Test04_PartialSegmentSplitSameAndCrossTray);
            Run("Test05_EquipmentAutoMatchAndAttachRadius", Test05_EquipmentAutoMatchAndAttachRadius);
            Run("Test06_DisconnectedDiagnosticsAndToleranceBridge", Test06_DisconnectedDiagnosticsAndToleranceBridge);
            Run("Test07_InteriorTapConnectorOnTraySegment", Test07_InteriorTapConnectorOnTraySegment);
            Run("Test08_XlsxCsvImportExportAndLedgerRoundTrip", Test08_XlsxCsvImportExportAndLedgerRoundTrip);
            Run("Test09_LargeGrid2000TraysPerformance", Test09_LargeGrid2000TraysPerformance);
            Run("Test10_Issue07_ToleranceToggleAddNewConsistentWithReopen", Test10_Issue07_ToleranceToggleAddNewConsistentWithReopen);
            Run("Test11_Issue07_ReverseToggleAndThresholdShrinkInvalidate", Test11_Issue07_ReverseToggleAndThresholdShrinkInvalidate);
            Run("Test12_Issue07_AttachRadiusChangeAndExportSaveConsistency", Test12_Issue07_AttachRadiusChangeAndExportSaveConsistency);
            Run("Test13_Issue07_ExternalQuickPickAndOptionValidation", Test13_Issue07_ExternalQuickPickAndOptionValidation);
            Run("Test14_Stage2_DocumentIdentity_FirstSaveAndSaveAsRejected", Test14_Stage2_DocumentIdentity_FirstSaveAndSaveAsRejected);
            Run("Test15_Stage2_WorksharedAndDetachedConflictRejected", Test15_Stage2_WorksharedAndDetachedConflictRejected);
            Run("Test16_Stage2_QueueGuard_LateAndCancelledCallbacksRejected", Test16_Stage2_QueueGuard_LateAndCancelledCallbacksRejected);
            Run("Test17_Stage2_LedgerMatchesProject_RejectsSaveAsAndUnsavedCopy", Test17_Stage2_LedgerMatchesProject_RejectsSaveAsAndUnsavedCopy);

            Console.WriteLine();
            Console.WriteLine($"RESULT: {_passed} passed, {_failed} failed.");
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                Console.WriteLine($"[PASS] {name}");
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine($"[FAIL] {name}: {ex.Message}");
            }
        }

        private static void AssertTrue(bool cond, string msg)
        {
            if (!cond) throw new Exception(msg);
        }

        private static void AssertNear(double actual, double expected, double tol, string label)
        {
            if (Math.Abs(actual - expected) > tol)
                throw new Exception($"{label}: expected {expected:0.#####}, got {actual:0.#####} (diff {Math.Abs(actual - expected):0.#####} > {tol})");
        }

        private static void Test01_Elbow90And45TangentArcAccuracy()
        {
            // 90-degree horizontal elbow: radius R = 0.30 m
            // Port 1 at (0, 0, 3) with outward (-1, 0, 0) -> inward (+1, 0, 0)
            // Port 2 at (0.3, 0.3, 3) with outward (0, +1, 0) -> inward (0, -1, 0)
            var seg90 = FittingLengthCalculator.Compute(
                new Point3D(0.0, 0.0, 3.0), new Point3D(-1, 0, 0),
                new Point3D(0.3, 0.3, 3.0), new Point3D(0, 1, 0),
                new Point3D(0.3, 0.0, 3.0), 12);

            double expected90 = 0.3 * Math.PI / 2.0; // 0.4712389 m
            AssertTrue(seg90.Method == "TangentArc", "Expected TangentArc for 90 deg elbow, got " + seg90.Method);
            AssertNear(seg90.LengthM, expected90, 0.0005, "90-deg elbow arc length");
            AssertNear(seg90.Polyline.First().DistanceTo(new Point3D(0, 0, 3)), 0, 1e-6, "arc start");
            AssertNear(seg90.Polyline.Last().DistanceTo(new Point3D(0.3, 0.3, 3)), 0, 1e-6, "arc end");

            // 45-degree elbow with radius R = 0.40 m -> tangent length lt = R * tan(22.5 deg)
            double r = 0.40;
            double theta = Math.PI / 4.0;
            double lt = r * Math.Tan(theta / 2.0);
            var corner = new Point3D(lt, 0, 0);
            var u1 = new Point3D(1, 0, 0);
            var exitDir = new Point3D(Math.Cos(theta), Math.Sin(theta), 0);
            var p2 = corner + exitDir * lt;
            var seg45 = FittingLengthCalculator.Compute(
                new Point3D(0, 0, 0), -u1,
                p2, exitDir,
                corner, 10);

            AssertTrue(seg45.Method == "TangentArc", "Expected TangentArc for 45 deg elbow");
            AssertNear(seg45.LengthM, r * theta, 0.0005, "45-deg elbow arc length");

            // Asymmetric 90-deg elbow with 0.2m straight stub on side 1
            var segStub = FittingLengthCalculator.Compute(
                new Point3D(-0.2, 0.0, 0.0), new Point3D(-1, 0, 0),
                new Point3D(0.3, 0.3, 0.0), new Point3D(0, 1, 0),
                new Point3D(0.3, 0.0, 0.0), 10);
            AssertNear(segStub.LengthM, 0.2 + expected90, 0.0005, "asymmetric stub + 90-deg arc");
        }

        private static void Test02_VerticalRiser3DPathAndRise()
        {
            // Horizontal tray 10m -> vertical riser 90-deg elbow (R=0.3m) -> vertical shaft tray 4m
            var snap = new TrayNetworkSnapshot();

            snap.Segments.Add(new TraySegmentData
            {
                ElementId = 101,
                StartPoint = new Point3D(0, 0, 3),
                EndPoint = new Point3D(10, 0, 3),
                LengthM = 10.0,
                Ports = new List<ConnectorInfo>
                {
                    new ConnectorInfo { PortId = "101:0", OwnerElementId = 101, Origin = new Point3D(0, 0, 3), OutwardDirection = new Point3D(-1, 0, 0) },
                    new ConnectorInfo { PortId = "101:1", OwnerElementId = 101, Origin = new Point3D(10, 0, 3), OutwardDirection = new Point3D(1, 0, 0), ConnectedPortIds = new List<string>{ "201:0" } }
                }
            });

            snap.Fittings.Add(new TrayFittingData
            {
                ElementId = 201,
                CenterPoint = new Point3D(10.3, 0, 3),
                Ports = new List<ConnectorInfo>
                {
                    new ConnectorInfo { PortId = "201:0", OwnerElementId = 201, Origin = new Point3D(10, 0, 3), OutwardDirection = new Point3D(-1, 0, 0), ConnectedPortIds = new List<string>{ "101:1" } },
                    new ConnectorInfo { PortId = "201:1", OwnerElementId = 201, Origin = new Point3D(10.3, 0, 3.3), OutwardDirection = new Point3D(0, 0, 1), ConnectedPortIds = new List<string>{ "102:0" } }
                }
            });

            snap.Segments.Add(new TraySegmentData
            {
                ElementId = 102,
                StartPoint = new Point3D(10.3, 0, 3.3),
                EndPoint = new Point3D(10.3, 0, 7.3),
                LengthM = 4.0,
                Ports = new List<ConnectorInfo>
                {
                    new ConnectorInfo { PortId = "102:0", OwnerElementId = 102, Origin = new Point3D(10.3, 0, 3.3), OutwardDirection = new Point3D(0, 0, -1), ConnectedPortIds = new List<string>{ "201:1" } },
                    new ConnectorInfo { PortId = "102:1", OwnerElementId = 102, Origin = new Point3D(10.3, 0, 7.3), OutwardDirection = new Point3D(0, 0, 1) }
                }
            });

            var graph = TrayGraph.Build(snap);
            var router = new PathRouter(graph);
            var item = new CableRouteItem
            {
                CableCode = "WL-RISER",
                Spec = "YJV-4x95+1x50",
                Count = 2,
                StartElementId = 101,
                StartPickPoint = new Point3D(0, 0, 3),
                EndElementId = 102,
                EndPickPoint = new Point3D(10.3, 0, 7.3)
            };

            router.RouteItem(item);
            double expectedElbow = 0.3 * Math.PI / 2.0;
            AssertTrue(item.Status == RouteStatus.Success, "Expected Success, got " + item.StatusMessage);
            AssertNear(item.StraightLengthM, 14.0, 0.001, "straight + vertical shaft length");
            AssertNear(item.FittingLengthM, expectedElbow, 0.001, "vertical elbow arc length");
            AssertNear(item.SingleLengthM, 14.0 + expectedElbow, 0.001, "single total length");
            AssertNear(item.TotalLengthM, (14.0 + expectedElbow) * 2.0, 0.002, "x2 count total length");
            AssertNear(item.VerticalRiseM, 4.3, 0.01, "vertical rise");
        }

        private static void Test03_TeeLoopShortestPathAndWaypointDetour()
        {
            // Two parallel paths between Node A(0,0,0) and Node B(10,0,0):
            // Short branch: straight tray 101 (10m)
            // Long branch: tray 102 (0,0)->(0,5) [5m] + tray 103 (0,5)->(10,5) [10m] + tray 104 (10,5)->(10,0) [5m] = 20m
            var snap = new TrayNetworkSnapshot();
            snap.Segments.Add(MakeSimpleTray(101, new Point3D(0, 0, 0), new Point3D(10, 0, 0)));
            snap.Segments.Add(MakeSimpleTray(102, new Point3D(0, 0, 0), new Point3D(0, 5, 0)));
            snap.Segments.Add(MakeSimpleTray(103, new Point3D(0, 5, 0), new Point3D(10, 5, 0)));
            snap.Segments.Add(MakeSimpleTray(104, new Point3D(10, 5, 0), new Point3D(10, 0, 0)));

            var graph = TrayGraph.Build(snap);
            var router = new PathRouter(graph);

            // Without waypoint -> takes short 10m path
            var itemShort = new CableRouteItem
            {
                StartElementId = 101,
                StartPickPoint = new Point3D(0, 0, 0),
                EndElementId = 101,
                EndPickPoint = new Point3D(10, 0, 0)
            };
            router.RouteItem(itemShort);
            AssertTrue(itemShort.Status == RouteStatus.Success, "Short path failed");
            AssertNear(itemShort.SingleLengthM, 10.0, 0.001, "shortest path");

            // With waypoint on tray 103 -> forced to take 20m upper loop!
            var itemDetour = new CableRouteItem
            {
                StartElementId = 101,
                StartPickPoint = new Point3D(0, 0, 0),
                EndElementId = 101,
                EndPickPoint = new Point3D(10, 0, 0),
                WaypointElementIds = new List<int> { 103 }
            };
            router.RouteItem(itemDetour);
            AssertTrue(itemDetour.Status == RouteStatus.Success, "Detour path failed");
            AssertNear(itemDetour.SingleLengthM, 20.0, 0.001, "waypoint forced loop length");
            AssertTrue(itemDetour.PathElementIds.Contains(103), "Path should include waypoint tray 103");
        }

        private static void Test04_PartialSegmentSplitSameAndCrossTray()
        {
            var snap = new TrayNetworkSnapshot();
            snap.Segments.Add(MakeSimpleTray(101, new Point3D(0, 0, 0), new Point3D(20, 0, 0)));
            snap.Segments.Add(MakeSimpleTray(102, new Point3D(20, 0, 0), new Point3D(20, 15, 0)));

            var graph = TrayGraph.Build(snap);
            var router = new PathRouter(graph);

            // Same tray segment: x=4 to x=13 -> must be exactly 9m (not 20m!)
            var same = new CableRouteItem
            {
                StartElementId = 101,
                StartPickPoint = new Point3D(4, 0, 0),
                EndElementId = 101,
                EndPickPoint = new Point3D(13, 0, 0)
            };
            router.RouteItem(same);
            AssertTrue(same.Status == RouteStatus.Success, "Same tray route failed");
            AssertNear(same.SingleLengthM, 9.0, 0.001, "same tray partial length");

            // Cross tray: from (12, 0, 0) on tray 101 to (20, 6, 0) on tray 102 -> 8m + 6m = 14m
            var cross = new CableRouteItem
            {
                StartElementId = 101,
                StartPickPoint = new Point3D(12, 0, 0),
                EndElementId = 102,
                EndPickPoint = new Point3D(20, 6, 0)
            };
            router.RouteItem(cross);
            AssertTrue(cross.Status == RouteStatus.Success, "Cross tray route failed");
            AssertNear(cross.SingleLengthM, 14.0, 0.001, "cross tray partial length");
        }

        private static void Test05_EquipmentAutoMatchAndAttachRadius()
        {
            var snap = new TrayNetworkSnapshot();
            snap.Segments.Add(MakeSimpleTray(101, new Point3D(0, 0, 3), new Point3D(12, 0, 3)));
            snap.Equipments.Add(new EquipmentAnchorData { ElementId = 501, PanelName = "AL1", Position = new Point3D(2, 1.5, 1.5) });
            snap.Equipments.Add(new EquipmentAnchorData { ElementId = 502, Mark = "AP-01", Position = new Point3D(10, -1.0, 1.5) });
            snap.Equipments.Add(new EquipmentAnchorData { ElementId = 503, Mark = "FAR-BOX", Position = new Point3D(10, 20.0, 1.5) });
            // Ambiguous duplicate mark
            snap.Equipments.Add(new EquipmentAnchorData { ElementId = 504, Mark = "DUP", Position = new Point3D(1, 0, 3) });
            snap.Equipments.Add(new EquipmentAnchorData { ElementId = 505, Mark = "DUP", Position = new Point3D(5, 0, 3) });

            var graph = TrayGraph.Build(snap, new RouteOptions { MaxEquipmentAttachDistanceM = 5.0 });
            var router = new PathRouter(graph);

            // AL1 projects to (2,0,3), AP-01 projects to (10,0,3) -> exact tray length = 8.0 m (off-tray dist NOT added)
            var ok = new CableRouteItem { StartLabel = "al1", EndLabel = "AP-01" };
            router.RouteItem(ok);
            AssertTrue(ok.Status == RouteStatus.Success, "Equipment match failed: " + ok.StatusMessage);
            AssertNear(ok.SingleLengthM, 8.0, 0.001, "tray-only length between equipment projections");
            AssertTrue(ok.StartOffTrayDistM > 2.0 && ok.EndOffTrayDistM > 1.5, "off-tray hint distances should be recorded");

            // Far equipment beyond 5m -> EndNoNearbyTray
            var far = new CableRouteItem { StartLabel = "AL1", EndLabel = "FAR-BOX" };
            router.RouteItem(far);
            AssertTrue(far.Status == RouteStatus.EndNoNearbyTray, "Expected EndNoNearbyTray, got " + far.Status);

            // Ambiguous label -> AmbiguousStart
            var amb = new CableRouteItem { StartLabel = "DUP", EndLabel = "AP-01" };
            router.RouteItem(amb);
            AssertTrue(amb.Status == RouteStatus.AmbiguousStart, "Expected AmbiguousStart, got " + amb.Status);

            // Explicit #ElementId resolves unambiguously
            var byId = new CableRouteItem { StartLabel = "#504", EndLabel = "505" };
            router.RouteItem(byId);
            AssertTrue(byId.Status == RouteStatus.Success, "Explicit ID failed");
            AssertNear(byId.SingleLengthM, 4.0, 0.001, "explicit ID length");
        }

        private static void Test06_DisconnectedDiagnosticsAndToleranceBridge()
        {
            // Two trays separated by a 40 mm gap at x=5.00 .. x=5.04
            var snap = new TrayNetworkSnapshot();
            snap.Segments.Add(MakeSimpleTray(101, new Point3D(0, 0, 0), new Point3D(5.00, 0, 0)));
            snap.Segments.Add(MakeSimpleTray(102, new Point3D(5.04, 0, 0), new Point3D(10.04, 0, 0)));

            // Default (tolerance bridge OFF) -> Disconnected with exact gap diagnostics!
            var strictGraph = TrayGraph.Build(snap, new RouteOptions { EnableToleranceBridge = false });
            var strictRouter = new PathRouter(strictGraph);
            var item = new CableRouteItem
            {
                StartElementId = 101,
                StartPickPoint = new Point3D(0, 0, 0),
                EndElementId = 102,
                EndPickPoint = new Point3D(10.04, 0, 0)
            };
            strictRouter.RouteItem(item);
            AssertTrue(item.Status == RouteStatus.Disconnected, "Expected Disconnected when tolerance bridge is off");
            AssertTrue(item.StartIslandElementIds.Contains(101) && item.EndIslandElementIds.Contains(102), "Islands mismatch");
            AssertNear(item.GapDistanceM, 0.04, 0.001, "diagnostic gap distance");

            // Tolerance bridge ON (50 mm) -> bridges 40 mm gap cleanly and flags SuccessWithTolerance
            var bridgedGraph = TrayGraph.Build(snap, new RouteOptions { EnableToleranceBridge = true, ToleranceBridgeMm = 50.0 });
            var bridgedRouter = new PathRouter(bridgedGraph);
            bridgedRouter.RouteItem(item);
            AssertTrue(item.Status == RouteStatus.SuccessWithTolerance, "Expected SuccessWithTolerance, got " + item.Status);
            AssertTrue(item.ToleranceBridgeCount == 1, "Expected 1 tolerance bridge");
            AssertNear(item.SingleLengthM, 10.04, 0.001, "bridged total length");
        }

        private static void Test07_InteriorTapConnectorOnTraySegment()
        {
            // Main tray 101 from (0,0,0) to (10,0,0) with an interior tap connector at (6,0,0) connected to branch tray 102 (6,0,0)->(6,4,0)
            var snap = new TrayNetworkSnapshot();
            snap.Segments.Add(new TraySegmentData
            {
                ElementId = 101,
                StartPoint = new Point3D(0, 0, 0),
                EndPoint = new Point3D(10, 0, 0),
                LengthM = 10.0,
                Ports = new List<ConnectorInfo>
                {
                    new ConnectorInfo { PortId = "101:0", OwnerElementId = 101, Origin = new Point3D(0, 0, 0) },
                    new ConnectorInfo { PortId = "101:1", OwnerElementId = 101, Origin = new Point3D(10, 0, 0) },
                    new ConnectorInfo { PortId = "101:2", OwnerElementId = 101, Origin = new Point3D(6, 0, 0), ConnectedPortIds = new List<string>{ "102:0" } }
                }
            });
            snap.Segments.Add(new TraySegmentData
            {
                ElementId = 102,
                StartPoint = new Point3D(6, 0, 0),
                EndPoint = new Point3D(6, 4, 0),
                LengthM = 4.0,
                Ports = new List<ConnectorInfo>
                {
                    new ConnectorInfo { PortId = "102:0", OwnerElementId = 102, Origin = new Point3D(6, 0, 0), ConnectedPortIds = new List<string>{ "101:2" } },
                    new ConnectorInfo { PortId = "102:1", OwnerElementId = 102, Origin = new Point3D(6, 4, 0) }
                }
            });

            var router = new PathRouter(TrayGraph.Build(snap));
            var item = new CableRouteItem
            {
                StartElementId = 101,
                StartPickPoint = new Point3D(1, 0, 0),
                EndElementId = 102,
                EndPickPoint = new Point3D(6, 4, 0)
            };
            router.RouteItem(item);
            AssertTrue(item.Status == RouteStatus.Success, "Interior tap route failed");
            AssertNear(item.SingleLengthM, 5.0 + 4.0, 0.001, "interior tap path length");
        }

        private static void Test08_XlsxCsvImportExportAndLedgerRoundTrip()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "CableRouteTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                // 1. Template XLSX -> Import round-trip
                string tplPath = Path.Combine(tempDir, "template.xlsx");
                TabularIo.WriteImportTemplateXlsx(tplPath);
                var importedXlsx = TabularIo.ImportSchedule(tplPath);
                AssertTrue(importedXlsx.Items.Count == 2, "Expected 2 rows from template XLSX, got " + importedXlsx.Items.Count);
                AssertTrue(importedXlsx.Items[0].CableCode == "WL1" && importedXlsx.Items[0].StartLabel == "AL1", "Row 1 mismatch");
                AssertTrue(importedXlsx.Items[1].Count == 2 && importedXlsx.Items[1].Spec == "WDZN-YJV-5x16", "Row 2 mismatch");

                // 2. CSV (GBK encoding) import test
                string csvPath = Path.Combine(tempDir, "gbk_schedule.csv");
                string csvContent = "回路编号,起点设备,终点设备,规格型号,根数,必经桥架,备注\r\n" +
                                    "W1,AL1,AP1,YJV-4x35+1x16,3,\"101;102\",测试回路\r\n";
                File.WriteAllBytes(csvPath, Encoding.GetEncoding(936).GetBytes(csvContent));
                var importedCsv = TabularIo.ImportSchedule(csvPath);
                AssertTrue(importedCsv.Items.Count == 1, "Expected 1 CSV row");
                AssertTrue(importedCsv.Items[0].Count == 3 && importedCsv.Items[0].WaypointElementIds.SequenceEqual(new[] { 101, 102 }), "CSV parse mismatch");

                // 3. Report XLSX (2 sheets) & CSV export
                var reportItems = new List<CableRouteItem>
                {
                    new CableRouteItem { CableCode = "W1", Spec = "YJV-4x50+1x25", Count = 2, StartLabel = "AL1", EndLabel = "AP1", Status = RouteStatus.Success, SingleLengthM = 12.5, TotalLengthM = 25.0, StraightLengthM = 12.0, FittingLengthM = 0.5 },
                    new CableRouteItem { CableCode = "W2", Spec = "YJV-4x50+1x25", Count = 1, StartLabel = "AL1", EndLabel = "AP2", Status = RouteStatus.Success, SingleLengthM = 10.0, TotalLengthM = 10.0, StraightLengthM = 10.0, FittingLengthM = 0.0 }
                };
                var summaries = PathRouter.SummarizeBySpec(reportItems);
                AssertTrue(summaries.Count == 1 && Math.Abs(summaries[0].TotalLengthM - 35.0) < 0.001, "Summary total should be 35.0m");

                string reportXlsx = Path.Combine(tempDir, "report.xlsx");
                TabularIo.ExportReportXlsx(reportXlsx, reportItems, summaries);
                var readBack = TabularIo.ReadXlsxFirstSheet(reportXlsx);
                AssertTrue(readBack.Count == 3 && readBack[1][0] == "W1" && readBack[1][7] == "25", "Exported XLSX verification failed");

                string reportCsv = Path.Combine(tempDir, "report.csv");
                TabularIo.ExportReportCsv(reportCsv, reportItems);
                AssertTrue(File.Exists(reportCsv) && File.ReadAllText(reportCsv, Encoding.UTF8).Contains("YJV-4x50+1x25"), "Exported CSV verification failed");

                // 4. JSON ledger round-trip
                string ledgerPath = Path.Combine(tempDir, "ledger.json");
                reportItems[0].StartPickPoint = new Point3D(1.25, 2, 3);
                reportItems[0].EndPickPoint = new Point3D(4, 5, 6);
                LedgerStore.Save(ledgerPath, new ProjectLedger { DocumentTitle = "Demo.rvt", Items = reportItems });
                var loaded = LedgerStore.Load(ledgerPath);
                AssertTrue(loaded.Items[0].StartPickPoint.Value.X == 1.25 && loaded.Items[0].EndPickPoint.Value.Z == 6 && !loaded.Items[1].StartPickPoint.HasValue, "Picked and empty ledger coordinates must round-trip");
                AssertTrue(loaded.DocumentTitle == "Demo.rvt" && loaded.Items.Count == 2 && Math.Abs(loaded.Items[0].TotalLengthM - 25.0) < 0.001, "Ledger round-trip failed");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void Test09_LargeGrid2000TraysPerformance()
        {
            // 32 x 32 mesh = 2 * 32 * 31 = 1984 connected 2m cable tray segments
            var snap = new TrayNetworkSnapshot();
            int id = 1000;
            const int n = 32;
            const double step = 2.0;

            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n - 1; x++)
                    snap.Segments.Add(MakeSimpleTray(id++, new Point3D(x * step, y * step, 3), new Point3D((x + 1) * step, y * step, 3)));
            }
            for (int x = 0; x < n; x++)
            {
                for (int y = 0; y < n - 1; y++)
                    snap.Segments.Add(MakeSimpleTray(id++, new Point3D(x * step, y * step, 3), new Point3D(x * step, (y + 1) * step, 3)));
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var graph = TrayGraph.Build(snap);
            long buildMs = sw.ElapsedMilliseconds;

            var router = new PathRouter(graph);
            var batch = new List<CableRouteItem>();
            for (int i = 0; i < 100; i++)
            {
                batch.Add(new CableRouteItem
                {
                    CableCode = $"B-{i:000}",
                    Spec = "YJV-4x50+1x25",
                    StartElementId = 1000,
                    StartPickPoint = new Point3D(0, 0, 3),
                    EndElementId = id - 1,
                    EndPickPoint = new Point3D((n - 1) * step, (n - 1) * step, 3)
                });
            }
            sw.Restart();
            router.RouteAll(batch);
            long routeMs = sw.ElapsedMilliseconds;

            double expectedManhattan = 2.0 * (n - 1) * step; // 124.0 m
            AssertTrue(batch.All(x => x.Status == RouteStatus.Success), "All 100 batch routes must succeed");
            AssertNear(batch[0].SingleLengthM, expectedManhattan, 0.001, "32x32 grid shortest Manhattan distance");
            AssertTrue(buildMs < 1500 && routeMs < 2000, $"Performance regression: build={buildMs}ms, route100={routeMs}ms");
            Console.WriteLine($"       (1984 trays: graph build {buildMs} ms, 100 batch routes {routeMs} ms)");
        }

        private static TrayNetworkSnapshot BuildGap40MmSnapshot()
        {
            var snap = new TrayNetworkSnapshot
            {
                DocumentTitle = "Gap40Demo.rvt",
                ProjectId = "p-gap40"
            };
            snap.Segments.Add(MakeSimpleTray(101, new Point3D(0, 0, 0), new Point3D(5.00, 0, 0)));
            snap.Segments.Add(MakeSimpleTray(102, new Point3D(5.04, 0, 0), new Point3D(10.04, 0, 0)));
            snap.Equipments.Add(new EquipmentAnchorData { ElementId = 501, Mark = "EQ-A", Position = new Point3D(0, 2.0, 0) });
            snap.Equipments.Add(new EquipmentAnchorData { ElementId = 502, Mark = "EQ-B", Position = new Point3D(10.04, 2.0, 0) });
            return snap;
        }

        private static CableRouteItem MakeGapRoute(string code, string spec)
        {
            return new CableRouteItem
            {
                CableCode = code,
                Spec = spec,
                Count = 1,
                StartElementId = 101,
                StartPickPoint = new Point3D(0, 0, 0),
                EndElementId = 102,
                EndPickPoint = new Point3D(10.04, 0, 0)
            };
        }

        private static void Test10_Issue07_ToleranceToggleAddNewConsistentWithReopen()
        {
            // Exact #07 repro: 40mm gap -> first route computed with tolerance OFF (Disconnected),
            // then enable tolerance 50mm AND add second route -> BOTH must immediately become SuccessWithTolerance (total 20.080m),
            // matching LedgerSave + Reopen + Recalc (no 10.040m vs 20.080m drift).
            var snap = BuildGap40MmSnapshot();
            var session = new CableRouteSession();
            var strictOpts = new RouteOptions { MaxEquipmentAttachDistanceM = 5.0, EnableToleranceBridge = false, ToleranceBridgeMm = 50.0 };
            session.LoadSnapshot(snap, strictOpts, recalculateExisting: true);

            var r1 = MakeGapRoute("C-001", "YJV-4x50");
            session.AddNewAndRecalculate(r1, strictOpts);
            AssertTrue(r1.Status == RouteStatus.Disconnected, "Initial route should be Disconnected when bridge is OFF");
            AssertNear(r1.TotalLengthM, 0.0, 1e-6, "Disconnected route length must be 0");

            // User enables 50mm bridge without clicking Recalc first; first simulate UI edit invalidation, then AddNew:
            var bridge50Opts = new RouteOptions { MaxEquipmentAttachDistanceM = 5.0, EnableToleranceBridge = true, ToleranceBridgeMm = 50.0 };
            session.OnOptionsEdited(bridge50Opts, recalculateImmediately: false);
            AssertTrue(r1.Status == RouteStatus.Pending, "Old Disconnected item must immediately invalidate when options change");

            var r2 = MakeGapRoute("C-002", "YJV-4x50");
            session.AddNewAndRecalculate(r2, bridge50Opts);

            AssertTrue(r1.Status == RouteStatus.SuccessWithTolerance, "Existing route 1 must recalculate to SuccessWithTolerance");
            AssertTrue(r2.Status == RouteStatus.SuccessWithTolerance, "New route 2 must calculate to SuccessWithTolerance");
            AssertNear(r1.TotalLengthM, 10.04, 0.001, "r1 total");
            AssertNear(r2.TotalLengthM, 10.04, 0.001, "r2 total");

            var liveSummaries = session.BuildConsistentSummaries(bridge50Opts);
            AssertTrue(liveSummaries.Count == 1 && liveSummaries[0].RouteCount == 2, "Live summary must count 2 connected routes");
            AssertNear(liveSummaries[0].TotalLengthM, 20.080, 0.001, "Live total must be 20.080 m (no 10.040 m drift)");

            // Compare directly with save + reopen + recalc
            string tempLedger = Path.Combine(Path.GetTempPath(), "cr_test10_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var saved = session.BuildConsistentLedger(bridge50Opts);
                LedgerStore.Save(tempLedger, saved);
                var reopened = LedgerStore.Load(tempLedger);
                var reopenSession = new CableRouteSession();
                reopenSession.LoadSnapshot(snap, reopened.Options, recalculateExisting: false);
                reopenSession.LoadLedger(reopened, reopened.Options);
                var reopenSummaries = reopenSession.BuildConsistentSummaries(reopened.Options);
                AssertNear(reopenSummaries[0].TotalLengthM, liveSummaries[0].TotalLengthM, 1e-6, "Saved & reopened total must equal live total");
            }
            finally
            {
                if (File.Exists(tempLedger)) File.Delete(tempLedger);
            }
        }

        private static void Test11_Issue07_ReverseToggleAndThresholdShrinkInvalidate()
        {
            var snap = BuildGap40MmSnapshot();
            var session = new CableRouteSession();
            var opts50 = new RouteOptions { EnableToleranceBridge = true, ToleranceBridgeMm = 50.0, MaxEquipmentAttachDistanceM = 5.0 };
            session.LoadSnapshot(snap, opts50, recalculateExisting: false);
            session.AddNewAndRecalculate(MakeGapRoute("C-001", "YJV-4x25"), opts50);
            session.AddNewAndRecalculate(MakeGapRoute("C-002", "YJV-4x25"), opts50);
            AssertNear(session.BuildConsistentSummaries(opts50).Sum(s => s.TotalLengthM), 20.080, 0.001, "Initial 50mm bridged sum");

            // Reverse toggle OFF with immediate recalculation
            var optsOff = new RouteOptions { EnableToleranceBridge = false, ToleranceBridgeMm = 50.0, MaxEquipmentAttachDistanceM = 5.0 };
            session.OnOptionsEdited(optsOff, recalculateImmediately: true);
            AssertTrue(session.Items.All(x => x.Status == RouteStatus.Disconnected && x.ToleranceBridgeCount == 0 && Math.Abs(x.TotalLengthM) < 1e-9),
                "Turning tolerance OFF must revert all items to Disconnected and 0m");
            AssertTrue(session.BuildConsistentSummaries(optsOff).Count == 0, "Summary must be empty when all disconnected");

            // Turn back ON at 50mm, then shrink threshold to 30mm (< 40mm gap) -> must become Disconnected on consistency check
            session.OnOptionsEdited(opts50, recalculateImmediately: true);
            AssertNear(session.BuildConsistentSummaries(opts50).Sum(s => s.TotalLengthM), 20.080, 0.001, "Re-enabled 50mm sum");

            var opts30 = new RouteOptions { EnableToleranceBridge = true, ToleranceBridgeMm = 30.0, MaxEquipmentAttachDistanceM = 5.0 };
            session.OnOptionsEdited(opts30, recalculateImmediately: false);
            AssertTrue(session.Items.All(x => x.Status == RouteStatus.Pending && Math.Abs(x.TotalLengthM) < 1e-9),
                "Changing threshold from 50mm to 30mm must invalidate previous values immediately");
            var shrunkSummaries = session.BuildConsistentSummaries(opts30);
            AssertTrue(shrunkSummaries.Count == 0 && session.Items.All(x => x.Status == RouteStatus.Disconnected),
                "30mm tolerance must fail 40mm gap on consistent check");
        }

        private static void Test12_Issue07_AttachRadiusChangeAndExportSaveConsistency()
        {
            var snap = BuildGap40MmSnapshot();
            var session = new CableRouteSession();
            var optsWide = new RouteOptions { MaxEquipmentAttachDistanceM = 5.0, EnableToleranceBridge = true, ToleranceBridgeMm = 50.0 };
            session.LoadSnapshot(snap, optsWide, recalculateExisting: false);

            // Equipment EQ-A / EQ-B are 2.0m away from tray
            var eqRoute = new CableRouteItem { CableCode = "EQ-1", Spec = "YJV-5x16", Count = 1, StartLabel = "EQ-A", EndLabel = "EQ-B" };
            session.AddNewAndRecalculate(eqRoute, optsWide);
            AssertTrue(eqRoute.Status == RouteStatus.SuccessWithTolerance, "EQ-A -> EQ-B should bridge within 5m radius & 50mm tol");
            AssertNear(eqRoute.TotalLengthM, 10.040, 0.001, "Equipment bridged length");

            // Shrink attach radius to 1.0m (< 2.0m distance) without calling Recalc explicitly, then export & save ledger directly!
            var optsTight = new RouteOptions { MaxEquipmentAttachDistanceM = 1.0, EnableToleranceBridge = true, ToleranceBridgeMm = 50.0 };
            string tempDir = Path.Combine(Path.GetTempPath(), "cr_test12_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var summaries = session.BuildConsistentSummaries(optsTight);
                AssertTrue(eqRoute.Status == RouteStatus.StartNoNearbyTray && Math.Abs(eqRoute.TotalLengthM) < 1e-9,
                    "Export summary sync must recalculate tightened attach radius to StartNoNearbyTray");
                AssertTrue(summaries.Count == 0, "Summary must reflect 0 connected after radius shrink");

                string csvPath = Path.Combine(tempDir, "out.csv");
                string xlsxPath = Path.Combine(tempDir, "out.xlsx");
                TabularIo.ExportReportCsv(csvPath, session.Items);
                TabularIo.ExportReportXlsx(xlsxPath, session.Items, summaries);
                string csvText = File.ReadAllText(csvPath, Encoding.UTF8);
                AssertTrue(csvText.Contains("起点无近桥架"), "Exported CSV must show updated StartNoNearbyTray status");

                string ledgerPath = Path.Combine(tempDir, "ledger.json");
                var ledger = session.BuildConsistentLedger(optsTight);
                AssertNear(ledger.Options.MaxEquipmentAttachDistanceM, 1.0, 1e-6, "Ledger saved options");
                LedgerStore.Save(ledgerPath, ledger);
                var loaded = LedgerStore.Load(ledgerPath);
                AssertTrue(loaded.Items[0].Status == RouteStatus.StartNoNearbyTray, "Saved ledger item status must match saved options");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void Test13_Issue07_ExternalQuickPickAndOptionValidation()
        {
            AssertTrue(!CableRouteSession.TryParseOptionsText("-1", true, "50", out _, out _), "Negative attach radius must fail");
            AssertTrue(!CableRouteSession.TryParseOptionsText("5.0", true, "-5", out _, out _), "Negative tolerance must fail");
            AssertTrue(!CableRouteSession.TryParseOptionsText("abc", false, "50", out _, out _), "Non-numeric attach radius must fail");
            AssertTrue(CableRouteSession.TryParseOptionsText(" 5.0 ", true, " 50 ", out var parsed, out _) && parsed.EnableToleranceBridge && Math.Abs(parsed.ToleranceBridgeMm - 50.0) < 1e-6,
                "Valid option strings must parse cleanly");

            var snap = BuildGap40MmSnapshot();
            var session = new CableRouteSession();
            var strictOpts = new RouteOptions { EnableToleranceBridge = false, ToleranceBridgeMm = 50.0, MaxEquipmentAttachDistanceM = 5.0 };
            session.LoadSnapshot(snap, strictOpts, recalculateExisting: false);
            var existing = MakeGapRoute("C-OLD", "YJV-3x10");
            session.AddNewAndRecalculate(existing, strictOpts);
            AssertTrue(existing.Status == RouteStatus.Disconnected, "Old item starts Disconnected");

            // External quick-pick comes in while user switched tolerance ON to 50mm
            var optsOn = new RouteOptions { EnableToleranceBridge = true, ToleranceBridgeMm = 50.0, MaxEquipmentAttachDistanceM = 5.0 };
            var quickPicked = MakeGapRoute("Q-NEW", "YJV-3x10");
            session.AddOrUpdateExternalAndSync(quickPicked, optsOn);
            AssertTrue(existing.Status == RouteStatus.SuccessWithTolerance && quickPicked.Status == RouteStatus.SuccessWithTolerance,
                "External sync with changed options must also resync all existing routes");

            // Snapshot missing + edited options must refuse stale export
            var noSnapSession = new CableRouteSession();
            noSnapSession.LoadLedger(new ProjectLedger { Items = new List<CableRouteItem> { MakeGapRoute("X1", "S1") } }, strictOpts);
            noSnapSession.OnOptionsEdited(optsOn, false);
            bool threw = false;
            try { noSnapSession.BuildConsistentSummaries(optsOn); }
            catch (InvalidOperationException) { threw = true; }
            AssertTrue(threw, "Building summary without snapshot after option edit must throw instead of silently exporting stale data");
        }

        private static void Test14_Stage2_DocumentIdentity_FirstSaveAndSaveAsRejected()
        {
            var unsaved = new DocumentIdentityStamp { DocumentTitle = "未命名1", ProjectId = "uid-1", DocumentPath = "" };
            var firstSaved = new DocumentIdentityStamp { DocumentTitle = "首存", ProjectId = "uid-1", DocumentPath = @"C:\Temp\FirstSave.rvt" };
            AssertTrue(CableRouteDocumentIdentity.ClassifyDrift(unsaved, firstSaved) == DocumentDriftKind.FirstSaved, "Unsaved -> FirstSaved must classify as FirstSaved");
            AssertTrue(!CableRouteDocumentIdentity.IsSameSession(unsaved, firstSaved, allowFirstSave: false, out string r1) && r1.Contains("首次保存"), "FirstSaved must invalidate when allowFirstSave=false");
            AssertTrue(CableRouteDocumentIdentity.IsSameSession(unsaved, firstSaved, allowFirstSave: true, out _), "allowFirstSave=true should permit when explicitly allowed");

            var docA = new DocumentIdentityStamp { DocumentTitle = "A", ProjectId = "uid-1", DocumentPath = @"E:\Proj\A.rvt" };
            var docACase = new DocumentIdentityStamp { DocumentTitle = "A", ProjectId = "uid-1", DocumentPath = @"e:/proj/a.rvt/" };
            var docB = new DocumentIdentityStamp { DocumentTitle = "B", ProjectId = "uid-1", DocumentPath = @"E:\Proj\B.rvt" };
            AssertTrue(CableRouteDocumentIdentity.IsSameSession(docA, docACase, false, out _), "Normalized identical path + ProjectId must remain same session");
            AssertTrue(CableRouteDocumentIdentity.ClassifyDrift(docA, docB) == DocumentDriftKind.SavedAsNewPath, "SaveAs A->B must classify as SavedAsNewPath");
            AssertTrue(!CableRouteDocumentIdentity.IsSameSession(docA, docB, allowFirstSave: true, out string r2) && r2.Contains("A → B"), "SaveAs A->B must be rejected even if ProjectId matches");
        }

        private static void Test15_Stage2_WorksharedAndDetachedConflictRejected()
        {
            var central = new DocumentIdentityStamp { ProjectId = "uid-ws", IsWorkshared = true, IsDetached = false, CentralModelPath = @"\\srv\proj\central.rvt", DocumentPath = @"C:\Local\user1.rvt" };
            var sameCentral = new DocumentIdentityStamp { ProjectId = "uid-ws", IsWorkshared = true, IsDetached = false, CentralModelPath = @"\\srv\proj\central.rvt", DocumentPath = @"C:\Local\user1.rvt" };
            var detached = new DocumentIdentityStamp { ProjectId = "uid-ws", IsWorkshared = true, IsDetached = true, DocumentPath = @"C:\Temp\detached.rvt" };
            var swappedCentral = new DocumentIdentityStamp { ProjectId = "uid-ws", IsWorkshared = true, IsDetached = false, CentralModelPath = @"\\srv\proj\central2.rvt", DocumentPath = @"C:\Local\user1.rvt" };

            AssertTrue(CableRouteDocumentIdentity.IsSameSession(central, sameCentral, false, out _), "Same workshared model must stay valid");
            AssertTrue(CableRouteDocumentIdentity.ClassifyDrift(central, detached) == DocumentDriftKind.WorksharedDetachedConflict, "Detached copy must fail closed");
            AssertTrue(!CableRouteDocumentIdentity.IsSameSession(central, detached, true, out _), "Detached copy must reject");
            AssertTrue(CableRouteDocumentIdentity.ClassifyDrift(central, swappedCentral) == DocumentDriftKind.WorksharedCentralChanged, "Swapped central must fail closed");
        }

        private static void Test16_Stage2_QueueGuard_LateAndCancelledCallbacksRejected()
        {
            var guard = new RevitWorkQueueGuard();
            int executed = 0;
            long gen1 = guard.Generation;
            AssertTrue(guard.TrySchedule(gen1, () => executed++, out _), "Initial schedule at gen1 must succeed");
            guard.CancelPending("cancel");
            AssertTrue(guard.Generation > gen1 && !guard.HasPending, "CancelPending must advance generation and clear pending");
            AssertTrue(!guard.TryDequeue(out _, out _), "Cancelled work must never dequeue");
            AssertTrue(!guard.TrySchedule(gen1, () => executed++, out string msg) && msg.Contains("过期"), "Stale gen1 dispatch must reject");

            long gen2 = guard.Generation;
            AssertTrue(guard.TrySchedule(gen2, () => executed++, out _), "Current gen2 dispatch must succeed");
            guard.Invalidate("SaveAs A->B");
            AssertTrue(guard.IsInvalidated && !guard.TryDequeue(out _, out _), "Invalidated queue must discard pending work");
            AssertTrue(!guard.TrySchedule(guard.Generation, () => executed++, out _), "Invalidated queue must reject new dispatches");
            AssertTrue(executed == 0 && guard.StaleRejectedCount >= 3, "No rejected/stale callback should execute");
        }

        private static void Test17_Stage2_LedgerMatchesProject_RejectsSaveAsAndUnsavedCopy()
        {
            var savedLedger = new ProjectLedger { ProjectId = "uid-match", DocumentTitle = "A", ModelPath = @"E:\Temp\A.rvt" };
            var sameModel = new TrayNetworkSnapshot { ProjectId = "uid-match", DocumentTitle = "A", ModelPath = @"e:\temp\a.rvt" };
            var savedAsModel = new TrayNetworkSnapshot { ProjectId = "uid-match", DocumentTitle = "B", ModelPath = @"E:\Temp\B.rvt" };
            var unsavedClone = new TrayNetworkSnapshot { ProjectId = "uid-match", DocumentTitle = "Copy", ModelPath = "" };

            AssertTrue(LedgerStore.MatchesProject(savedLedger, sameModel), "Saved ledger must match identical saved model path");
            AssertTrue(!LedgerStore.MatchesProject(savedLedger, savedAsModel), "Saved ledger from A must reject SaveAs B even with identical ProjectId");
            AssertTrue(!LedgerStore.MatchesProject(savedLedger, unsavedClone), "Saved ledger from A must reject unsaved clone with empty ModelPath");
        }

        private static TraySegmentData MakeSimpleTray(int id, Point3D a, Point3D b)
        {
            Point3D dir = (b - a).Normalize();
            return new TraySegmentData
            {
                ElementId = id,
                StartPoint = a,
                EndPoint = b,
                LengthM = a.DistanceTo(b),
                Ports = new List<ConnectorInfo>
                {
                    new ConnectorInfo { PortId = $"{id}:0", OwnerElementId = id, Origin = a, OutwardDirection = -dir },
                    new ConnectorInfo { PortId = $"{id}:1", OwnerElementId = id, Origin = b, OutwardDirection = dir }
                }
            };
        }
    }
}
