using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Inspire.Consult.Inference;
using NUnit.Framework;

namespace Inspire.Consult.Tests.Editor
{
    public sealed class GatewayConnectionLifecycleTests
    {
        private sealed class FakeConnectionToken
        {
            public int Id { get; }

            public FakeConnectionToken(int id)
            {
                Id = id;
            }
        }

        [Test]
        public void CanReceiveInState_AllowsOpenAndCloseSentOnly()
        {
            Assert.That(GatewayCloseCoordinator.CanReceiveInState(WebSocketState.Open), Is.True);
            Assert.That(GatewayCloseCoordinator.CanReceiveInState(WebSocketState.CloseSent), Is.True);

            Assert.That(GatewayCloseCoordinator.CanReceiveInState(WebSocketState.None), Is.False);
            Assert.That(GatewayCloseCoordinator.CanReceiveInState(WebSocketState.Connecting), Is.False);
            Assert.That(GatewayCloseCoordinator.CanReceiveInState(WebSocketState.CloseReceived), Is.False);
            Assert.That(GatewayCloseCoordinator.CanReceiveInState(WebSocketState.Closed), Is.False);
            Assert.That(GatewayCloseCoordinator.CanReceiveInState(WebSocketState.Aborted), Is.False);
        }

        [Test]
        public void CoordinateShutdown_GracefulCloseOutput_WaitsForServerCloseBeforeCompleting()
        {
            var sendTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var receiveTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var timeoutTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelCount = 0;
            var timeoutTokenCancelled = false;

            var shutdownTask = GatewayCloseCoordinator.CoordinateShutdownAsync(
                sendTcs.Task,
                receiveTcs.Task,
                ct =>
                {
                    ct.Register(() =>
                    {
                        timeoutTokenCancelled = true;
                        timeoutTcs.TrySetCanceled(ct);
                    });
                    return timeoutTcs.Task;
                },
                () => cancelCount++);

            sendTcs.SetResult(true);

            // Must wait for receiveTask (server Close) rather than cancelling immediately.
            Assert.That(shutdownTask.Wait(30), Is.False);
            Assert.That(cancelCount, Is.EqualTo(0));

            receiveTcs.SetResult(true);

            Assert.That(shutdownTask.Wait(200), Is.True);
            Assert.That(shutdownTask.Result, Is.EqualTo(GatewayShutdownOutcome.ServerCloseReceived));
            Assert.That(cancelCount, Is.EqualTo(0));
            Assert.That(timeoutTokenCancelled, Is.True);
        }

        [Test]
        public void CoordinateShutdown_GracefulCloseOutput_CancelsWhenTimeoutExpires()
        {
            var sendTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var receiveTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var timeoutTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelCount = 0;

            var shutdownTask = GatewayCloseCoordinator.CoordinateShutdownAsync(
                sendTcs.Task,
                receiveTcs.Task,
                _ => timeoutTcs.Task,
                () =>
                {
                    cancelCount++;
                    receiveTcs.TrySetCanceled();
                });

            sendTcs.SetResult(true);
            Assert.That(shutdownTask.Wait(30), Is.False);
            Assert.That(cancelCount, Is.EqualTo(0));

            timeoutTcs.SetResult(true);

            Assert.That(shutdownTask.Wait(200), Is.True);
            Assert.That(shutdownTask.Result, Is.EqualTo(GatewayShutdownOutcome.ServerCloseTimedOut));
            Assert.That(cancelCount, Is.EqualTo(1));
        }

        [Test]
        public void CoordinateShutdown_NonGracefulSendOrReceiveFirst_CancelsImmediately()
        {
            // Case 1: send loop exits without graceful CloseOutput (e.g. error or abort)
            var sendTcs1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var receiveTcs1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var timeoutCalled1 = false;
            var cancelCount1 = 0;

            var shutdownTask1 = GatewayCloseCoordinator.CoordinateShutdownAsync(
                sendTcs1.Task,
                receiveTcs1.Task,
                _ =>
                {
                    timeoutCalled1 = true;
                    return Task.CompletedTask;
                },
                () =>
                {
                    cancelCount1++;
                    receiveTcs1.TrySetCanceled();
                });

            sendTcs1.SetResult(false);
            Assert.That(shutdownTask1.Wait(200), Is.True);
            Assert.That(shutdownTask1.Result, Is.EqualTo(GatewayShutdownOutcome.CancelledImmediately));
            Assert.That(cancelCount1, Is.EqualTo(1));
            Assert.That(timeoutCalled1, Is.False);

            // Case 2: receive loop completes first (server closed or dropped)
            var sendTcs2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var receiveTcs2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var timeoutCalled2 = false;
            var cancelCount2 = 0;

            var shutdownTask2 = GatewayCloseCoordinator.CoordinateShutdownAsync(
                sendTcs2.Task,
                receiveTcs2.Task,
                _ =>
                {
                    timeoutCalled2 = true;
                    return Task.CompletedTask;
                },
                () =>
                {
                    cancelCount2++;
                    sendTcs2.TrySetCanceled();
                });

            receiveTcs2.SetResult(true);
            Assert.That(shutdownTask2.Wait(200), Is.True);
            Assert.That(shutdownTask2.Result, Is.EqualTo(GatewayShutdownOutcome.CancelledImmediately));
            Assert.That(cancelCount2, Is.EqualTo(1));
            Assert.That(timeoutCalled2, Is.False);
        }

        [Test]
        public void ConnectionTracker_StaleConnectionEnding_DoesNotClearCurrentConnectionIsConnected()
        {
            var tracker = new GatewayConnectionTracker<FakeConnectionToken>();

            var conn1 = tracker.ActivateNew(id => new FakeConnectionToken(id), out var prev1);
            Assert.That(prev1, Is.Null);
            Assert.That(tracker.TrySetConnected(conn1, true), Is.True);
            Assert.That(tracker.IsConnected, Is.True);

            var conn2 = tracker.ActivateNew(id => new FakeConnectionToken(id), out var prev2);
            Assert.That(prev2, Is.SameAs(conn1));
            Assert.That(conn2.Id, Is.Not.EqualTo(conn1.Id));
            Assert.That(tracker.IsConnected, Is.False);
            Assert.That(tracker.TrySetConnected(conn2, true), Is.True);
            Assert.That(tracker.IsConnected, Is.True);

            // Stale connection #1 cleans up after connection #2 is active and connected.
            Assert.That(tracker.TryClearIfActive(conn1), Is.False);
            Assert.That(tracker.TrySetConnected(conn1, false), Is.False);
            Assert.That(tracker.IsConnected, Is.True);
            Assert.That(tracker.GetActive(), Is.SameAs(conn2));
            Assert.That(tracker.IsActive(conn1), Is.False);
            Assert.That(tracker.IsActive(conn2), Is.True);
            Assert.That(tracker.IsActiveConnectionId(conn1.Id), Is.False);
            Assert.That(tracker.IsActiveConnectionId(conn2.Id), Is.True);
        }

        [Test]
        public void ConnectionTracker_StaleConnectionLateConnect_DoesNotMarkNewConnectionConnected()
        {
            var tracker = new GatewayConnectionTracker<FakeConnectionToken>();

            var conn1 = tracker.ActivateNew(id => new FakeConnectionToken(id), out _);
            var conn2 = tracker.ActivateNew(id => new FakeConnectionToken(id), out _);

            // Stale connection #1 finishes ConnectAsync late after #2 replaced it.
            Assert.That(tracker.TrySetConnected(conn1, true), Is.False);
            Assert.That(tracker.IsConnected, Is.False);

            // Active connection #2 connects and later cleans up normally.
            Assert.That(tracker.TrySetConnected(conn2, true), Is.True);
            Assert.That(tracker.IsConnected, Is.True);
            Assert.That(tracker.TryClearIfActive(conn2), Is.True);
            Assert.That(tracker.IsConnected, Is.False);
            Assert.That(tracker.GetActive(), Is.Null);
        }
    }
}
