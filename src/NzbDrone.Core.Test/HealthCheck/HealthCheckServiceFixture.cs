using System.Collections.Generic;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Messaging;
using NzbDrone.Core.HealthCheck;
using NzbDrone.Core.Messaging.Commands;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.HealthCheck
{
    public class HealthCheckServiceFixture : CoreTest<HealthCheckService>
    {
        private FakeHealthCheck _healthCheck;

        [SetUp]
        public void SetUp()
        {
            _healthCheck = new FakeHealthCheck();

            Mocker.SetConstant<IEnumerable<IProvideHealthCheck>>(new[] { _healthCheck });
            Mocker.SetConstant<ICacheManager>(Mocker.Resolve<CacheManager>());
        }

        [Test]
        public void should_not_execute_conditional()
        {
            Subject.HandleAsync(new FakeEvent());

            _healthCheck.Executed.Should().BeFalse();
        }

        [Test]
        public void should_execute_conditional()
        {
            Subject.HandleAsync(new FakeEvent() { ShouldExecute = true });

            _healthCheck.Executed.Should().BeTrue();
        }

        [Test]
        public void should_execute_unconditional()
        {
            Subject.HandleAsync(new FakeEvent2());

            _healthCheck.Executed.Should().BeTrue();
        }

        // A check on a frequent event that has nothing to do must not send every open page a health update.
        [TestCase(false, 0)]
        [TestCase(true, 1)]
        public void an_event_that_runs_no_check_announces_nothing(bool shouldExecute, int announced)
        {
            // The first event after startup also runs the startup checks.
            Subject.HandleAsync(new FakeEvent());
            Mocker.GetMock<IEventAggregator>().Invocations.Clear();

            Subject.HandleAsync(new FakeEvent { ShouldExecute = shouldExecute });

            Mocker.GetMock<IEventAggregator>().Verify(e => e.PublishEvent(It.IsAny<HealthCheckCompleteEvent>()), Times.Exactly(announced));
        }

        [Test]
        public void dismissing_a_notice_removes_it_at_once()
        {
            var notice = new FakeNotice();
            Mocker.SetConstant<IEnumerable<IProvideHealthCheck>>(new IProvideHealthCheck[] { _healthCheck, notice });
            Subject.Execute(new CheckHealthCommand { Trigger = CommandTrigger.Manual });
            Subject.Results().Should().ContainSingle();

            Subject.Dismiss(nameof(FakeNotice)).Should().BeTrue();

            Subject.Results().Should().BeEmpty();
        }

        [TestCase(nameof(FakeHealthCheck))]
        [TestCase("Unknown")]
        public void nothing_else_can_be_dismissed(string source)
        {
            Subject.Dismiss(source).Should().BeFalse();
        }
    }

    public class FakeNotice : IProvideHealthCheck, IDismissableHealthCheck
    {
        private bool _dismissed;

        public bool CheckOnStartup => false;
        public bool CheckOnSchedule => false;

        public NzbDrone.Core.HealthCheck.HealthCheck Check()
        {
            return _dismissed
                ? new NzbDrone.Core.HealthCheck.HealthCheck(GetType())
                : new NzbDrone.Core.HealthCheck.HealthCheck(GetType(), HealthCheckResult.Notice, "notice");
        }

        public void Dismiss()
        {
            _dismissed = true;
        }
    }

    public class FakeEvent : IEvent
    {
        public bool ShouldExecute { get; set; }
    }

    public class FakeEvent2 : IEvent
    {
        public bool ShouldExecute { get; set; }
    }

    [CheckOn(typeof(FakeEvent))]
    [CheckOn(typeof(FakeEvent2))]
    public class FakeHealthCheck : IProvideHealthCheck, ICheckOnCondition<FakeEvent>
    {
        public bool CheckOnStartup => false;
        public bool CheckOnSchedule => false;

        public bool Executed { get; set; }
        public bool Checked { get; set; }

        public Core.HealthCheck.HealthCheck Check()
        {
            Executed = true;

            return new Core.HealthCheck.HealthCheck(GetType());
        }

        public bool ShouldCheckOnEvent(FakeEvent message)
        {
            return message.ShouldExecute;
        }
    }
}
