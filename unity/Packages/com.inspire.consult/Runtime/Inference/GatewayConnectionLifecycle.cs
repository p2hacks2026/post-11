using System;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

namespace Inspire.Consult.Inference
{
    /// <summary>
    /// Thread-safe tracker for active gateway connection identity and connected state.
    /// Ensures stale connections cannot overwrite or clear a newer connection's state.
    /// </summary>
    public sealed class GatewayConnectionTracker<TConnection> where TConnection : class
    {
        private readonly object _gate = new object();
        private TConnection _activeConnection;
        private int _activeConnectionId;
        private bool _isConnected;

        public bool IsConnected
        {
            get
            {
                lock (_gate)
                {
                    return _isConnected;
                }
            }
        }

        public int ActiveConnectionId
        {
            get
            {
                lock (_gate)
                {
                    return _activeConnectionId;
                }
            }
        }

        public TConnection ActivateNew(Func<int, TConnection> connectionFactory, out TConnection previous)
        {
            if (connectionFactory == null)
            {
                throw new ArgumentNullException(nameof(connectionFactory));
            }

            lock (_gate)
            {
                previous = _activeConnection;
                _activeConnectionId++;
                var next = connectionFactory(_activeConnectionId);
                _activeConnection = next;
                _isConnected = false;
                return next;
            }
        }

        public TConnection DetachActive()
        {
            lock (_gate)
            {
                _activeConnectionId++;
                var previous = _activeConnection;
                _activeConnection = null;
                _isConnected = false;
                return previous;
            }
        }

        public TConnection GetActive()
        {
            lock (_gate)
            {
                return _activeConnection;
            }
        }

        public bool IsActive(TConnection connection)
        {
            if (connection == null)
            {
                return false;
            }

            lock (_gate)
            {
                return ReferenceEquals(_activeConnection, connection);
            }
        }

        public bool IsActiveConnectionId(int connectionId)
        {
            lock (_gate)
            {
                return connectionId == _activeConnectionId;
            }
        }

        public bool TrySetConnected(TConnection connection, bool isConnected)
        {
            if (connection == null)
            {
                return false;
            }

            lock (_gate)
            {
                if (!ReferenceEquals(_activeConnection, connection))
                {
                    return false;
                }

                _isConnected = isConnected;
                return true;
            }
        }

        public bool TryClearIfActive(TConnection connection)
        {
            if (connection == null)
            {
                return false;
            }

            lock (_gate)
            {
                if (!ReferenceEquals(_activeConnection, connection))
                {
                    return false;
                }

                _activeConnection = null;
                _isConnected = false;
                return true;
            }
        }
    }

    public enum GatewayShutdownOutcome
    {
        CancelledImmediately = 0,
        ServerCloseReceived = 1,
        ServerCloseTimedOut = 2
    }

    /// <summary>
    /// Coordinates WebSocket send/receive loop shutdown so a graceful CloseOutputAsync
    /// waits for the server Close frame (up to a bounded timeout) before cancelling.
    /// </summary>
    public static class GatewayCloseCoordinator
    {
        public static bool CanReceiveInState(WebSocketState state)
        {
            return state == WebSocketState.Open || state == WebSocketState.CloseSent;
        }

        public static bool ShouldWaitForServerClose(
            bool sendCompletedFirst,
            bool gracefulCloseOutputSent,
            bool receiveAlreadyCompleted,
            bool isAborted)
        {
            return sendCompletedFirst &&
                   gracefulCloseOutputSent &&
                   !receiveAlreadyCompleted &&
                   !isAborted;
        }

        public static async Task<GatewayShutdownOutcome> CoordinateShutdownAsync(
            Task<bool> sendTask,
            Task receiveTask,
            Func<CancellationToken, Task> timeoutTaskFactory,
            Action cancelConnection,
            Func<bool> isAbortedProvider = null)
        {
            if (sendTask == null)
            {
                throw new ArgumentNullException(nameof(sendTask));
            }

            if (receiveTask == null)
            {
                throw new ArgumentNullException(nameof(receiveTask));
            }

            if (timeoutTaskFactory == null)
            {
                throw new ArgumentNullException(nameof(timeoutTaskFactory));
            }

            var firstCompleted = await Task.WhenAny(sendTask, receiveTask).ConfigureAwait(false);
            var sendCompletedFirst = ReferenceEquals(firstCompleted, sendTask);
            var gracefulCloseOutputSent =
                sendCompletedFirst &&
                sendTask.Status == TaskStatus.RanToCompletion &&
                sendTask.Result;
            var isAborted = isAbortedProvider != null && isAbortedProvider();
            var isReceiveAlreadyCompleted = receiveTask.IsCompleted;

            GatewayShutdownOutcome outcome;
            if (ShouldWaitForServerClose(sendCompletedFirst, gracefulCloseOutputSent, isReceiveAlreadyCompleted, isAborted))
            {
                using (var waitCts = new CancellationTokenSource())
                {
                    var timeoutTask = timeoutTaskFactory(waitCts.Token);
                    var closeWinner = await Task.WhenAny(receiveTask, timeoutTask).ConfigureAwait(false);
                    if (ReferenceEquals(closeWinner, receiveTask))
                    {
                        waitCts.Cancel();
                        outcome = GatewayShutdownOutcome.ServerCloseReceived;
                    }
                    else
                    {
                        cancelConnection?.Invoke();
                        outcome = GatewayShutdownOutcome.ServerCloseTimedOut;
                    }
                }
            }
            else if (sendCompletedFirst && gracefulCloseOutputSent && isReceiveAlreadyCompleted && !isAborted)
            {
                outcome = GatewayShutdownOutcome.ServerCloseReceived;
            }
            else
            {
                cancelConnection?.Invoke();
                outcome = GatewayShutdownOutcome.CancelledImmediately;
            }

            try
            {
                await Task.WhenAll(sendTask, receiveTask).ConfigureAwait(false);
            }
            catch
            {
                // Individual loops handle and report errors when appropriate.
            }

            return outcome;
        }
    }
}
