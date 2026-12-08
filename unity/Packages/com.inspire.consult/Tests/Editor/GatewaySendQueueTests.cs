using System.Collections.Generic;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using Inspire.Consult.Inference;
using NUnit.Framework;

namespace Inspire.Consult.Tests.Editor
{
    public sealed class GatewaySendQueueTests
    {
        [Test]
        public void BeginGracefulClose_DropsQueuedAudioAndRejectsSubsequentAudio()
        {
            using (var queue = new GatewaySendQueue())
            {
                Assert.That(queue.EnqueueAudio(new byte[] { 1, 2, 3, 4 }), Is.True);
                Assert.That(queue.EnqueueAudio(new byte[] { 5, 6, 7, 8 }), Is.True);
                Assert.That(queue.EnqueueControl(Encoding.UTF8.GetBytes("{\"type\":\"transcribe\"}"), GatewayFrameKind.NormalControl), Is.True);

                queue.BeginGracefulClose();

                Assert.That(queue.IsClosing, Is.True);
                Assert.That(queue.EnqueueAudio(new byte[] { 9, 10 }), Is.False);
                Assert.That(queue.EnqueueControl(Encoding.UTF8.GetBytes("{\"type\":\"ping\"}"), GatewayFrameKind.NormalControl), Is.False);
                Assert.That(queue.TryDequeue(out _), Is.False);
                Assert.That(queue.IsDrainedForClose, Is.True);
            }
        }

        [Test]
        public void DisplayedThenBye_PreservesOrderAndDropsPendingAudio()
        {
            using (var queue = new GatewaySendQueue())
            {
                var displayedPayload = Encoding.UTF8.GetBytes("{\"type\":\"displayed\",\"turn_id\":1}");
                var byePayload = Encoding.UTF8.GetBytes("{\"type\":\"bye\",\"reason\":\"user_ended\"}");

                Assert.That(queue.EnqueueAudio(new byte[] { 1, 2 }), Is.True);
                Assert.That(queue.EnqueueControl(Encoding.UTF8.GetBytes("{\"type\":\"ping\"}"), GatewayFrameKind.NormalControl), Is.True);
                Assert.That(queue.EnqueueControl(displayedPayload, GatewayFrameKind.ClosingControl), Is.True);
                Assert.That(queue.EnqueueAudio(new byte[] { 3, 4 }), Is.True);

                Assert.That(queue.EnqueueByeAndBeginClose(byePayload), Is.True);
                queue.BeginGracefulClose();

                // Audio pushed after close must be rejected
                Assert.That(queue.EnqueueAudio(new byte[] { 5, 6 }), Is.False);

                var drained = new List<GatewayOutgoingFrame>();
                while (queue.TryDequeue(out var frame))
                {
                    drained.Add(frame);
                }

                Assert.That(drained.Count, Is.EqualTo(2));
                Assert.That(drained[0].MessageType, Is.EqualTo(WebSocketMessageType.Text));
                Assert.That(Encoding.UTF8.GetString(drained[0].Payload), Does.Contain("\"type\":\"displayed\""));
                Assert.That(drained[1].MessageType, Is.EqualTo(WebSocketMessageType.Text));
                Assert.That(Encoding.UTF8.GetString(drained[1].Payload), Does.Contain("\"type\":\"bye\""));
                Assert.That(queue.IsDrainedForClose, Is.True);
            }
        }

        [Test]
        public void Abort_ClearsAllFramesIncludingClosingControls()
        {
            using (var queue = new GatewaySendQueue())
            {
                queue.EnqueueAudio(new byte[] { 1, 2 });
                queue.EnqueueControl(Encoding.UTF8.GetBytes("{\"type\":\"displayed\"}"), GatewayFrameKind.ClosingControl);
                queue.EnqueueByeAndBeginClose(Encoding.UTF8.GetBytes("{\"type\":\"bye\"}"));

                queue.Abort();

                Assert.That(queue.IsAborted, Is.True);
                Assert.That(queue.IsDrainedForClose, Is.True);
                Assert.That(queue.TryDequeue(out _), Is.False);
            }
        }

        [Test]
        public void NormalOperation_DequeuesControlBeforeAudioInFifoOrder()
        {
            using (var queue = new GatewaySendQueue())
            {
                queue.EnqueueAudio(new byte[] { 10 });
                queue.EnqueueAudio(new byte[] { 20 });
                queue.EnqueueControl(Encoding.UTF8.GetBytes("c1"), GatewayFrameKind.NormalControl);
                queue.EnqueueControl(Encoding.UTF8.GetBytes("c2"), GatewayFrameKind.NormalControl);

                Assert.That(queue.TryDequeue(out var f1), Is.True);
                Assert.That(Encoding.UTF8.GetString(f1.Payload), Is.EqualTo("c1"));
                Assert.That(queue.TryDequeue(out var f2), Is.True);
                Assert.That(Encoding.UTF8.GetString(f2.Payload), Is.EqualTo("c2"));
                Assert.That(queue.TryDequeue(out var f3), Is.True);
                Assert.That(f3.Payload[0], Is.EqualTo(10));
                Assert.That(queue.TryDequeue(out var f4), Is.True);
                Assert.That(f4.Payload[0], Is.EqualTo(20));
                Assert.That(queue.TryDequeue(out _), Is.False);
            }
        }

        [Test]
        public void BeginGracefulCloseWithoutCompleting_DropsAudioImmediatelyThenDrainsDisplayedAndBye()
        {
            using (var queue = new GatewaySendQueue())
            {
                Assert.That(queue.EnqueueAudio(new byte[] { 1, 2, 3, 4 }), Is.True);
                Assert.That(queue.EnqueueControl(Encoding.UTF8.GetBytes("{\"type\":\"ping\"}"), GatewayFrameKind.NormalControl), Is.True);

                // Phase 1 (End intent detected): discard queued audio immediately, keep loop waiting for displayed/bye.
                queue.BeginGracefulClose(completeWhenDrained: false);

                Assert.That(queue.IsClosing, Is.True);
                Assert.That(queue.IsDrainedForClose, Is.False);
                Assert.That(queue.EnqueueAudio(new byte[] { 5, 6 }), Is.False);
                Assert.That(queue.EnqueueControl(Encoding.UTF8.GetBytes("{\"type\":\"cancel\"}"), GatewayFrameKind.NormalControl), Is.False);
                Assert.That(queue.TryDequeue(out _), Is.False);

                // Drain the wakeup signal emitted by BeginGracefulClose and verify WaitForActivityAsync blocks cleanly.
                using (var waitCts = new CancellationTokenSource())
                {
                    var initialWait = queue.WaitForActivityAsync(waitCts.Token);
                    Assert.That(initialWait.IsCompleted, Is.True);

                    var blockedWait = queue.WaitForActivityAsync(waitCts.Token);
                    Assert.That(blockedWait.IsCompleted, Is.False);

                    // Phase 2 (after WaitForEndOfFrame): displayed + bye arrive and drain in FIFO order.
                    var displayedPayload = Encoding.UTF8.GetBytes("{\"type\":\"displayed\",\"turn_id\":1}");
                    var byePayload = Encoding.UTF8.GetBytes("{\"type\":\"bye\",\"reason\":\"user_ended\"}");
                    Assert.That(queue.EnqueueControl(displayedPayload, GatewayFrameKind.ClosingControl), Is.True);
                    Assert.That(blockedWait.Wait(200), Is.True);
                    Assert.That(queue.EnqueueByeAndBeginClose(byePayload), Is.True);
                }

                Assert.That(queue.IsDrainedForClose, Is.False);
                Assert.That(queue.TryDequeue(out var first), Is.True);
                Assert.That(Encoding.UTF8.GetString(first.Payload), Does.Contain("\"type\":\"displayed\""));
                Assert.That(queue.IsDrainedForClose, Is.False);
                Assert.That(queue.TryDequeue(out var second), Is.True);
                Assert.That(Encoding.UTF8.GetString(second.Payload), Does.Contain("\"type\":\"bye\""));
                Assert.That(queue.IsDrainedForClose, Is.True);
            }
        }
    }
}
