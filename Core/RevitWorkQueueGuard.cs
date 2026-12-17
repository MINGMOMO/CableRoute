using System;

namespace CableRoute.Core
{
    /// <summary>
    /// Host-agnostic generation-fenced work queue guard for ExternalEvent actions and async UI callbacks.
    /// Rejects stale/late dispatches after cancellation, SaveAs, FirstSave, document switch, or disposal.
    /// </summary>
    public sealed class RevitWorkQueueGuard
    {
        private readonly object _gate = new object();
        private long _generation = 1;
        private Action _pendingWork;
        private long _pendingGeneration;
        private bool _invalidated;
        private bool _disposed;
        private string _invalidationReason = "";

        public long Generation
        {
            get { lock (_gate) return _generation; }
        }

        public bool HasPending
        {
            get { lock (_gate) return _pendingWork != null; }
        }

        public bool IsInvalidated
        {
            get { lock (_gate) return _invalidated || _disposed; }
        }

        public string InvalidationReason
        {
            get { lock (_gate) return _invalidationReason; }
        }

        public int StaleRejectedCount { get; private set; }

        public bool IsGenerationCurrent(long expectedGeneration)
        {
            lock (_gate)
                return !_disposed && !_invalidated && expectedGeneration == _generation;
        }

        public bool TrySchedule(long expectedGeneration, Action work, out string rejectionReason)
        {
            if (work == null) throw new ArgumentNullException(nameof(work));
            lock (_gate)
            {
                if (_disposed)
                {
                    StaleRejectedCount++;
                    rejectionReason = "电缆算量工作台已关闭。";
                    return false;
                }
                if (_invalidated)
                {
                    StaleRejectedCount++;
                    rejectionReason = string.IsNullOrEmpty(_invalidationReason)
                        ? "当前算量工作台文档会话已失效，请重新打开工作台。"
                        : _invalidationReason;
                    return false;
                }
                if (expectedGeneration != _generation)
                {
                    StaleRejectedCount++;
                    rejectionReason = "请求代次已过期（文档或任务状态已切换），已忽略过时请求。";
                    return false;
                }
                if (_pendingWork != null)
                {
                    rejectionReason = "上一项 Revit 操作尚未完成，请稍后重试。";
                    return false;
                }

                _pendingWork = work;
                _pendingGeneration = expectedGeneration;
                rejectionReason = "";
                return true;
            }
        }

        public void RollbackPendingOnRaiseFailure()
        {
            lock (_gate)
            {
                _pendingWork = null;
                _pendingGeneration = 0;
            }
        }

        public bool TryDequeue(out Action work, out long scheduledGeneration)
        {
            lock (_gate)
            {
                if (_disposed || _invalidated || _pendingWork == null || _pendingGeneration != _generation)
                {
                    if (_pendingWork != null && (_invalidated || _pendingGeneration != _generation))
                        StaleRejectedCount++;
                    work = null;
                    scheduledGeneration = 0;
                    _pendingWork = null;
                    _pendingGeneration = 0;
                    return false;
                }

                work = _pendingWork;
                scheduledGeneration = _pendingGeneration;
                _pendingWork = null;
                _pendingGeneration = 0;
                return true;
            }
        }

        public long CancelPending(string reason = null)
        {
            lock (_gate)
            {
                _generation++;
                if (_pendingWork != null)
                    StaleRejectedCount++;
                _pendingWork = null;
                _pendingGeneration = 0;
                return _generation;
            }
        }

        public void Invalidate(string reason)
        {
            lock (_gate)
            {
                _invalidated = true;
                _invalidationReason = reason ?? "当前工作台会话已失效。";
                _generation++;
                if (_pendingWork != null)
                    StaleRejectedCount++;
                _pendingWork = null;
                _pendingGeneration = 0;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                _generation++;
                _pendingWork = null;
                _pendingGeneration = 0;
            }
        }
    }
}
