using WinGestures.Core;
using WinGestures.Native;
using Xunit;

namespace WinGestures.Tests
{
    public class HookFilterTests
    {
        private readonly HookFilter _f = new HookFilter();

        private HookDecision D(MouseEventKind k, GestureButton b = GestureButton.None)
        {
            return _f.Decide(k, b, false, false);
        }

        private HookDecision DragWheel(HookDecision down)
        {
            var tag = new System.IntPtr(InputSender.WheelTag(down.HoldId));
            return _f.Decide(MouseEventKind.Wheel, GestureButton.None, InputSender.IsOwnTag(tag),
                InputSender.IsHeartbeat(tag), InputSender.WheelHoldId(tag));
        }

        [Fact]
        public void PassesEverythingWhenIdle()
        {
            Assert.False(D(MouseEventKind.Move).Swallow);
            Assert.False(D(MouseEventKind.OtherButtonDown).Swallow);
            Assert.False(D(MouseEventKind.Other).Swallow);
            Assert.Equal(HookNotify.None, D(MouseEventKind.Move).Notify);
        }

        [Fact]
        public void ForwardSwallowsButtonButLetsPointerMove()
        {
            var down = D(MouseEventKind.XButtonDown, GestureButton.Forward);
            Assert.True(down.Swallow);
            Assert.Equal(HookNotify.ButtonDown, down.Notify);
            Assert.False(_f.PointerFrozen);

            var move = D(MouseEventKind.Move);
            Assert.False(move.Swallow);                  // the pointer moves freely...
            Assert.Equal(HookNotify.Move, move.Notify);  // ...but the worker still sees it

            Assert.False(D(MouseEventKind.Other).Swallow);

            var up = D(MouseEventKind.XButtonUp, GestureButton.Forward);
            Assert.True(up.Swallow);
            Assert.Equal(HookNotify.ButtonUp, up.Notify);
            Assert.Equal(HookNotify.None, D(MouseEventKind.Move).Notify);
        }

        [Fact]
        public void WheelTakesOverFromForwardWithoutBlockingNormalScrolling()
        {
            Assert.Equal(HookDecision.PassThrough, D(MouseEventKind.Wheel));
            var down = D(MouseEventKind.XButtonDown, GestureButton.Forward);
            Assert.Equal(HookDecision.PassThrough, DragWheel(down));
            Assert.Equal(HookNotify.Move, D(MouseEventKind.Move).Notify);

            // The Forward release may have been lost. Don't mix more drag deltas into the wheel.
            var wheel = D(MouseEventKind.Wheel);
            Assert.False(wheel.Swallow);
            Assert.Equal(HookNotify.Cancel, wheel.Notify);
            Assert.Equal(HookDecision.PassThrough, D(MouseEventKind.Move));
            Assert.Equal(HookDecision.PassThrough, D(MouseEventKind.Wheel));
            Assert.True(D(MouseEventKind.XButtonUp, GestureButton.Forward).Swallow);
            Assert.Equal(HookNotify.ButtonDown, D(MouseEventKind.XButtonDown, GestureButton.Forward).Notify);
            Assert.Equal(HookNotify.Move, D(MouseEventKind.Move).Notify);
        }

        [Fact]
        public void WheelDoesNotInterruptBack()
        {
            D(MouseEventKind.XButtonDown, GestureButton.Back);
            Assert.Equal(HookDecision.PassThrough, D(MouseEventKind.Wheel));
            Assert.True(_f.PointerFrozen);
            Assert.Equal(GestureButton.Back, _f.Active);
        }

        [Fact]
        public void RapidForwardRepressRejectsWheelFromCancelledHold()
        {
            var first = D(MouseEventKind.XButtonDown, GestureButton.Forward);
            Assert.Equal(HookDecision.PassThrough, DragWheel(first));
            Assert.Equal(HookNotify.Cancel, D(MouseEventKind.Wheel).Notify);
            var second = D(MouseEventKind.XButtonDown, GestureButton.Forward);

            Assert.True(DragWheel(first).Swallow);
            Assert.Equal(HookDecision.PassThrough, DragWheel(second));
            Assert.False(D(MouseEventKind.Wheel).Swallow);
        }

        [Fact]
        public void LateDragWheelCannotLeakPastReleaseOrCancellation()
        {
            var first = D(MouseEventKind.XButtonDown, GestureButton.Forward);
            D(MouseEventKind.XButtonUp, GestureButton.Forward);
            Assert.True(DragWheel(first).Swallow);
            var second = D(MouseEventKind.XButtonDown, GestureButton.Forward);
            Assert.True(DragWheel(first).Swallow);
            D(MouseEventKind.Wheel);
            Assert.True(DragWheel(second).Swallow);
            D(MouseEventKind.XButtonDown, GestureButton.Back);
            Assert.True(DragWheel(second).Swallow);
        }

        [Fact]
        public void ForwardHoldIdWrapsWithoutReusingReservedTags()
        {
            var last = D(MouseEventKind.XButtonDown, GestureButton.Forward);
            for (int id = last.HoldId; id < ushort.MaxValue; id++)
                last = D(MouseEventKind.XButtonDown, GestureButton.Forward);
            Assert.Equal(ushort.MaxValue, last.HoldId);

            var next = D(MouseEventKind.XButtonDown, GestureButton.Forward);
            Assert.Equal((ushort)3, next.HoldId); // 0 = ordinary input, 1 = heartbeat, 2 = zero move
            Assert.True(DragWheel(last).Swallow);
            Assert.Equal(HookDecision.PassThrough, DragWheel(next));
        }

        [Fact]
        public void BackSwallowsButtonAndHoldsPointer()
        {
            Assert.True(D(MouseEventKind.XButtonDown, GestureButton.Back).Swallow);
            var move = D(MouseEventKind.Move);
            Assert.True(move.Swallow);
            Assert.Equal(HookNotify.Move, move.Notify);
        }

        [Fact]
        public void OwnInjectedInputIsIgnored()
        {
            Assert.False(_f.Decide(MouseEventKind.XButtonDown, GestureButton.Back, true, false).Swallow);
            Assert.Equal(GestureButton.None, _f.Active);
            Assert.False(_f.Decide(MouseEventKind.XButtonUp, GestureButton.Back, true, false).Swallow);
        }

        [Fact]
        public void HeartbeatIsSwallowedAndReported()
        {
            var d = _f.Decide(MouseEventKind.Move, GestureButton.None, true, true);
            Assert.True(d.Swallow);
            Assert.Equal(HookNotify.Heartbeat, d.Notify);
        }

        [Fact]
        public void DisabledPassesThumbButtons()
        {
            _f.Enabled = false;
            Assert.False(D(MouseEventKind.XButtonDown, GestureButton.Back).Swallow);
            Assert.False(D(MouseEventKind.XButtonUp, GestureButton.Back).Swallow);
        }

        [Fact]
        public void BackHoldsPointerForTheWholePress()
        {
            D(MouseEventKind.XButtonDown, GestureButton.Back);
            for (int i = 0; i < 50; i++) Assert.True(D(MouseEventKind.Move).Swallow);
            Assert.True(_f.PointerFrozen);
            Assert.True(D(MouseEventKind.XButtonUp, GestureButton.Back).Swallow);
            Assert.False(_f.PointerFrozen);
            Assert.False(D(MouseEventKind.Move).Swallow);
        }

        [Fact]
        public void OtherButtonCancelsGestureAndPasses()
        {
            D(MouseEventKind.XButtonDown, GestureButton.Forward);
            var d = D(MouseEventKind.OtherButtonDown);
            Assert.False(d.Swallow);
            Assert.Equal(HookNotify.Cancel, d.Notify);
            Assert.False(D(MouseEventKind.Move).Swallow);
            // The pending release is still eaten, so the app never sees a lone release.
            Assert.True(D(MouseEventKind.XButtonUp, GestureButton.Forward).Swallow);
        }

        [Fact]
        public void CancelKeepsPendingReleaseSwallowed()
        {
            D(MouseEventKind.XButtonDown, GestureButton.Back);
            _f.Cancel();
            Assert.False(D(MouseEventKind.Move).Swallow);
            Assert.True(D(MouseEventKind.XButtonUp, GestureButton.Back).Swallow);
            Assert.False(D(MouseEventKind.XButtonUp, GestureButton.Back).Swallow);
        }

        [Fact]
        public void SecondThumbButtonDuringGesturePassesUntouched()
        {
            D(MouseEventKind.XButtonDown, GestureButton.Back);
            Assert.False(D(MouseEventKind.XButtonDown, GestureButton.Forward).Swallow);
            Assert.False(D(MouseEventKind.XButtonUp, GestureButton.Forward).Swallow);
            Assert.Equal(GestureButton.Back, _f.Active);
        }

        [Fact]
        public void SamePressAgainAfterMissedReleaseRestarts()
        {
            D(MouseEventKind.XButtonDown, GestureButton.Forward);
            var again = D(MouseEventKind.XButtonDown, GestureButton.Forward);
            Assert.True(again.Swallow);
            Assert.Equal(HookNotify.ButtonDown, again.Notify);
        }

        [Fact]
        public void UnpairedReleaseIsPassed()
        {
            Assert.False(D(MouseEventKind.XButtonUp, GestureButton.Back).Swallow);
        }

        [Fact]
        public void ResetForgetsPendingRelease()
        {
            D(MouseEventKind.XButtonDown, GestureButton.Back);
            _f.Reset();
            Assert.False(D(MouseEventKind.XButtonUp, GestureButton.Back).Swallow);
        }
    }
}
