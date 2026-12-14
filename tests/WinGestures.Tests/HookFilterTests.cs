using WinGestures.Core;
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

            Assert.False(D(MouseEventKind.Other).Swallow); // wheel etc. untouched

            var up = D(MouseEventKind.XButtonUp, GestureButton.Forward);
            Assert.True(up.Swallow);
            Assert.Equal(HookNotify.ButtonUp, up.Notify);
            Assert.Equal(HookNotify.None, D(MouseEventKind.Move).Notify);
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
