using System;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using CableRoute.Core;

namespace CableRoute.Revit
{
    /// <summary>
    /// Thread-safe ExternalEvent dispatcher allowing the modeless WPF workbench to safely execute Revit API calls,
    /// fenced by document identity (detecting SaveAs / FirstSave / document switch) and generation tokens.
    /// </summary>
    public sealed class RevitActionBridge : IExternalEventHandler, IDisposable
    {
        private readonly RevitWorkQueueGuard _guard = new RevitWorkQueueGuard();
        private ExternalEvent _externalEvent;
        private Action<UIApplication> _pendingAction;

        private Document _document;
        private DocumentIdentityStamp _originStamp;

        public event Action<string> Status;
        public event Action<string> SessionInvalidated;

        public long CurrentGeneration => _guard.Generation;
        public bool IsInvalidated => _guard.IsInvalidated;
        public string InvalidationReason => _guard.InvalidationReason;
        public DocumentIdentityStamp OriginStamp => _originStamp;
        public int StaleCallbacksRejected => _guard.StaleRejectedCount;

        public void Initialize(Document document)
        {
            _document = document ?? throw new ArgumentNullException(nameof(document));
            _originStamp = TrayGraphExtractor.CaptureIdentity(document);
            _externalEvent = ExternalEvent.Create(this);
        }

        internal bool Matches(Document doc)
        {
            if (_document == null || !_document.IsValidObject || doc == null || !doc.IsValidObject)
                return false;
            if (!Object.Equals(_document, doc))
                return false;
            if (_guard.IsInvalidated)
                return false;
            var current = TrayGraphExtractor.CaptureIdentity(doc);
            return CableRouteDocumentIdentity.IsSameSession(_originStamp, current, allowFirstSave: false, out _);
        }

        public bool IsGenerationCurrent(long expectedGeneration) => _guard.IsGenerationCurrent(expectedGeneration);

        public void InvalidateForDocumentDrift(string reason)
        {
            string msg = string.IsNullOrWhiteSpace(reason)
                ? "活动模型文档已首次保存、另存为新路径或切换，已冻结旧算量工作台操作；请关闭并重新打开。"
                : reason;
            _pendingAction = null;
            _guard.Invalidate(msg);
            Status?.Invoke(msg);
            SessionInvalidated?.Invoke(msg);
        }

        public void CancelPendingWork(string reason = "已取消排队中的 Revit 操作。")
        {
            _pendingAction = null;
            _guard.CancelPending(reason);
            Status?.Invoke(reason);
        }

        public bool Dispatch(Action<UIApplication> action)
        {
            return Dispatch(_guard.Generation, action);
        }

        public bool Dispatch(long expectedGeneration, Action<UIApplication> action)
        {
            if (action == null || _externalEvent == null) return false;
            Action<UIApplication> wrapped = action;
            if (!_guard.TrySchedule(expectedGeneration, () => { }, out string rejectReason))
            {
                Status?.Invoke(rejectReason);
                return false;
            }
            _pendingAction = wrapped;
            var raiseResult = _externalEvent.Raise();
            if (raiseResult == ExternalEventRequest.Accepted) return true;
            _pendingAction = null;
            _guard.RollbackPendingOnRaiseFailure();
            Status?.Invoke("上一项 Revit 操作尚未完成，或 Revit 暂无法响应请求，请稍后重试。");
            return false;
        }

        public void Dispose()
        {
            _pendingAction = null;
            _guard.Dispose();
            _externalEvent?.Dispose();
            _externalEvent = null;
            Status = null;
            SessionInvalidated = null;
        }

        public void Execute(UIApplication app)
        {
            Action<UIApplication> work = _pendingAction;
            _pendingAction = null;
            if (!_guard.TryDequeue(out _, out long scheduledGen) || work == null)
                return;

            try
            {
                Document liveDoc = app.ActiveUIDocument?.Document;
                if (_document == null || !_document.IsValidObject || liveDoc == null || !liveDoc.IsValidObject || !Object.Equals(_document, liveDoc))
                {
                    Status?.Invoke("请先切换到此工作台所属的项目，再执行图面操作。");
                    return;
                }
                var liveStamp = TrayGraphExtractor.CaptureIdentity(liveDoc);
                if (!CableRouteDocumentIdentity.IsSameSession(_originStamp, liveStamp, allowFirstSave: false, out string driftReason))
                {
                    InvalidateForDocumentDrift(driftReason);
                    return;
                }
                if (!_guard.IsGenerationCurrent(scheduledGen))
                {
                    Status?.Invoke("图面请求已过期或已取消，未执行。");
                    return;
                }
                work(app);
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                // User pressed ESC during PickObject — ignore cleanly
            }
            catch (Exception ex)
            {
                TaskDialog.Show("电缆敷设算量", "执行 Revit 操作失败：" + ex.Message);
            }
        }

        public string GetName() => "CableRoute.RevitActionBridge";
    }
}
