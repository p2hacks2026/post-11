using System;

namespace Inspire.Consult.Core
{
    public interface IDisplayFrameTracker
    {
        void WaitForDisplayComplete(Action onDisplayed);
    }

    public sealed class ImmediateDisplayFrameTracker : IDisplayFrameTracker
    {
        public void WaitForDisplayComplete(Action onDisplayed)
        {
            onDisplayed?.Invoke();
        }
    }
}
