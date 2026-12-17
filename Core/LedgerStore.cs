using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace CableRoute.Core
{
    /// <summary>Saves and loads project cable takeoff ledgers as JSON.</summary>
    public static class LedgerStore
    {
        private static JavaScriptSerializer CreateSerializer()
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            serializer.RegisterConverters(new[] { new PointConverter() });
            return serializer;
        }

        private sealed class PointConverter : JavaScriptConverter
        {
            public override IEnumerable<Type> SupportedTypes => new[] { typeof(Point3D), typeof(Point3D?) };

            public override IDictionary<string, object> Serialize(object obj, JavaScriptSerializer serializer)
            {
                var p = (Point3D)obj;
                return new Dictionary<string, object> { { "X", p.X }, { "Y", p.Y }, { "Z", p.Z } };
            }

            public override object Deserialize(IDictionary<string, object> fields, Type type, JavaScriptSerializer serializer)
            {
                return new Point3D(Convert.ToDouble(fields["X"], CultureInfo.InvariantCulture),
                    Convert.ToDouble(fields["Y"], CultureInfo.InvariantCulture),
                    Convert.ToDouble(fields["Z"], CultureInfo.InvariantCulture));
            }
        }

        public static void Save(string filePath, ProjectLedger ledger)
        {
            if (ledger == null) throw new ArgumentNullException(nameof(ledger));
            ledger.SavedAt = DateTime.Now;
            string dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string json = CreateSerializer().Serialize(ledger);
            string staged = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(staged, json, new UTF8Encoding(false));
                if (File.Exists(filePath)) File.Replace(staged, filePath, null);
                else File.Move(staged, filePath);
            }
            finally { if (File.Exists(staged)) File.Delete(staged); }
        }

        public static bool MatchesProject(ProjectLedger ledger, TrayNetworkSnapshot model)
        {
            if (ledger == null || model == null) return false;
            if (string.IsNullOrEmpty(ledger.ProjectId))
                return string.Equals(ledger.DocumentTitle, model.DocumentTitle, StringComparison.OrdinalIgnoreCase);
            if (!string.Equals(ledger.ProjectId, model.ProjectId, StringComparison.OrdinalIgnoreCase)) return false;
            string ledgerPath = CableRouteDocumentIdentity.NormalizePath(ledger.ModelPath);
            string modelPath = CableRouteDocumentIdentity.NormalizePath(model.ModelPath);
            if (!string.IsNullOrEmpty(ledgerPath))
            {
                // Saved ledger must match an explicitly saved identical model path (rejects SaveAs B and unsaved copies).
                return !string.IsNullOrEmpty(modelPath) && string.Equals(ledgerPath, modelPath, StringComparison.OrdinalIgnoreCase);
            }
            return string.IsNullOrEmpty(modelPath)
                || string.Equals(ledger.DocumentTitle ?? "", model.DocumentTitle ?? "", StringComparison.OrdinalIgnoreCase);
        }

        public static ProjectLedger Load(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                throw new FileNotFoundException("找不到台账文件。", filePath);
            string json = File.ReadAllText(filePath, Encoding.UTF8);
            var ledger = CreateSerializer().Deserialize<ProjectLedger>(json);
            if (ledger == null) throw new InvalidDataException("台账文件内容无效。");
            if (ledger.Options == null) ledger.Options = new RouteOptions();
            if (ledger.Items == null) ledger.Items = new System.Collections.Generic.List<CableRouteItem>();
            return ledger;
        }
    }
}
