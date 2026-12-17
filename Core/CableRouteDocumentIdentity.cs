using System;
using System.IO;

namespace CableRoute.Core
{
    public enum DocumentDriftKind
    {
        SameSession = 0,
        InvalidDocument = 1,
        DifferentDocument = 2,
        FirstSaved = 3,
        SavedAsNewPath = 4,
        WorksharedDetachedConflict = 5,
        WorksharedCentralChanged = 6
    }

    /// <summary>
    /// Host-agnostic document session fingerprint for detecting Unsaved->FirstSave, SaveAs(A->B),
    /// detached copies, and project switches without calling Revit API off-thread.
    /// </summary>
    public sealed class DocumentIdentityStamp
    {
        public bool IsValid { get; set; } = true;
        public bool IsFamilyDocument { get; set; }
        public string DocumentTitle { get; set; } = "";
        public string ProjectId { get; set; } = "";
        public string DocumentPath { get; set; } = "";
        public bool IsWorkshared { get; set; }
        public bool IsDetached { get; set; }
        public string CentralModelPath { get; set; } = "";

        public string NormalizedPath => CableRouteDocumentIdentity.NormalizePath(DocumentPath);
        public string NormalizedCentralPath => CableRouteDocumentIdentity.NormalizePath(CentralModelPath);
        public string SessionKey => CableRouteDocumentIdentity.ComputeSessionKey(this);
    }

    public static class CableRouteDocumentIdentity
    {
        public static string NormalizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try { return Path.GetFullPath(path.Trim().Trim('"')).TrimEnd('\\', '/').ToLowerInvariant(); }
            catch { return path.Trim().Replace('/', '\\').ToLowerInvariant(); }
        }

        public static string ComputeSessionKey(DocumentIdentityStamp stamp)
        {
            if (stamp == null || !stamp.IsValid || stamp.IsFamilyDocument) return "";
            string uid = stamp.ProjectId ?? "";
            string path = NormalizePath(stamp.DocumentPath);
            if (stamp.IsWorkshared)
            {
                if (stamp.IsDetached)
                {
                    string anchor = string.IsNullOrEmpty(path) ? ("detached-unsaved:" + (stamp.DocumentTitle ?? "")) : ("detached:" + path);
                    return anchor + "|" + uid;
                }
                return "central:" + NormalizePath(stamp.CentralModelPath) + "|local:" + path + "|" + uid;
            }
            return string.IsNullOrEmpty(path) ? ("unsaved:" + (stamp.DocumentTitle ?? "") + "|" + uid) : ("file:" + path + "|" + uid);
        }

        public static DocumentDriftKind ClassifyDrift(DocumentIdentityStamp origin, DocumentIdentityStamp current)
        {
            if (origin == null || !origin.IsValid || origin.IsFamilyDocument) return DocumentDriftKind.InvalidDocument;
            if (current == null || !current.IsValid || current.IsFamilyDocument) return DocumentDriftKind.InvalidDocument;

            if (!string.Equals(origin.ProjectId ?? "", current.ProjectId ?? "", StringComparison.Ordinal))
                return DocumentDriftKind.DifferentDocument;

            if (current.IsDetached && !origin.IsDetached)
                return DocumentDriftKind.WorksharedDetachedConflict;

            if (origin.IsWorkshared || current.IsWorkshared)
            {
                string origCentral = NormalizePath(origin.CentralModelPath);
                string curCentral = NormalizePath(current.CentralModelPath);
                if (!string.IsNullOrEmpty(origCentral) && !string.Equals(origCentral, curCentral, StringComparison.Ordinal))
                    return DocumentDriftKind.WorksharedCentralChanged;
            }

            string origPath = NormalizePath(origin.DocumentPath);
            string curPath = NormalizePath(current.DocumentPath);

            if (string.IsNullOrEmpty(origPath) && !string.IsNullOrEmpty(curPath))
                return DocumentDriftKind.FirstSaved;

            if (!string.IsNullOrEmpty(origPath) && !string.Equals(origPath, curPath, StringComparison.Ordinal))
                return DocumentDriftKind.SavedAsNewPath;

            return DocumentDriftKind.SameSession;
        }

        public static bool IsSameSession(
            DocumentIdentityStamp origin,
            DocumentIdentityStamp current,
            bool allowFirstSave,
            out string reason)
        {
            var drift = ClassifyDrift(origin, current);
            switch (drift)
            {
                case DocumentDriftKind.SameSession:
                    reason = "";
                    return true;
                case DocumentDriftKind.FirstSaved:
                    if (allowFirstSave) { reason = ""; return true; }
                    reason = "未保存模型已完成首次保存，原电缆算量会话路径已变化；请重新打开工作台以按新路径绑定。";
                    return false;
                case DocumentDriftKind.SavedAsNewPath:
                    reason = "模型已另存为新路径（A → B），原电缆算量工作台已停止执行图面或保存操作；请关闭后在新模型中重新打开。";
                    return false;
                case DocumentDriftKind.DifferentDocument:
                    reason = "活动 Revit 项目已切换为另一文档，请切换到原项目或重新打开工作台。";
                    return false;
                case DocumentDriftKind.WorksharedDetachedConflict:
                    reason = "当前模型为脱离中心副本，禁止沿用原中心模型的工作台会话。";
                    return false;
                case DocumentDriftKind.WorksharedCentralChanged:
                    reason = "工作共享中心模型路径已变化，原算量会话已失效。";
                    return false;
                default:
                    reason = "当前 Revit 文档无效或已关闭，原电缆算量会话已失效。";
                    return false;
            }
        }
    }
}
