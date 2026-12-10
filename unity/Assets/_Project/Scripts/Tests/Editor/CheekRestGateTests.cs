using NUnit.Framework;

namespace KomariAR.Tests.Editor
{
    public sealed class CheekRestGateTests
    {
        private CheekRestSettings _settings;
        private CheekRestGate _gate;

        [SetUp]
        public void SetUp()
        {
            _settings = new CheekRestSettings();
            _gate = new CheekRestGate(_settings);
        }

        [Test]
        public void OpensWhenIdleWithConsent()
        {
            Assert.That(_gate.CanOpen(0, isIdle: true, hasConsent: true), Is.True);
        }

        [Test]
        public void DoesNotOpenWithoutConsent()
        {
            Assert.That(_gate.CanOpen(0, isIdle: true, hasConsent: false), Is.False);
        }

        [Test]
        public void DoesNotOpenWhileConsultIsOpen()
        {
            Assert.That(_gate.CanOpen(0, isIdle: false, hasConsent: true), Is.False);
        }

        [Test]
        public void WaitsSixtySecondsAfterConsultCloses()
        {
            _gate.Observe(10, isIdle: false);
            _gate.Observe(20, isIdle: true);

            Assert.That(_gate.CooldownRemaining(50), Is.EqualTo(30).Within(1e-9));
            Assert.That(_gate.CanOpen(79.9, isIdle: true, hasConsent: true), Is.False);
            Assert.That(_gate.CanOpen(80, isIdle: true, hasConsent: true), Is.True);
        }

        [Test]
        public void CloseIsNoticedThroughCanOpen()
        {
            Assert.That(_gate.CanOpen(10, isIdle: false, hasConsent: true), Is.False);
            Assert.That(_gate.CanOpen(20, isIdle: true, hasConsent: true), Is.False);
            Assert.That(_gate.CooldownRemaining(20), Is.EqualTo(60).Within(1e-9));
        }

        [Test]
        public void CooldownFollowsSettings()
        {
            _settings.cooldownSeconds = 5f;
            _gate.Observe(10, isIdle: false);
            _gate.Observe(20, isIdle: true);
            Assert.That(_gate.CanOpen(25, isIdle: true, hasConsent: true), Is.True);
        }
    }
}
