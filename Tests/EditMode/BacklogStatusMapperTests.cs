using CodecksBacklog.Core;
using NUnit.Framework;

namespace CodecksBacklog.Tests
{
    public sealed class BacklogStatusMapperTests
    {
        [TestCase("Done", BacklogStatus.Done)]
        [TestCase("In Progress", BacklogStatus.InProgress)]
        [TestCase("Standby", BacklogStatus.Standby)]
        [TestCase("Not started", BacklogStatus.NotStarted)]
        [TestCase("Backlog", BacklogStatus.NotStarted)]
        [TestCase("Unknown value", BacklogStatus.Unknown)]
        public void FromText_MapsExpectedStatus(string input, BacklogStatus expected)
        {
            var actual = BacklogStatusMapper.FromText(input);
            Assert.That(actual, Is.EqualTo(expected));
        }

        [TestCase(BacklogStatus.NotStarted, "not_started")]
        [TestCase(BacklogStatus.InProgress, "started")]
        [TestCase(BacklogStatus.Standby, "started")]
        [TestCase(BacklogStatus.Done, "done")]
        public void ToCodecksStatus_MapsExpectedStatus(BacklogStatus input, string expected)
        {
            Assert.That(BacklogStatusMapper.ToCodecksStatus(input), Is.EqualTo(expected));
        }

        [TestCase("not_started", BacklogStatus.NotStarted)]
        [TestCase("started", BacklogStatus.InProgress)]
        [TestCase("done", BacklogStatus.Done)]
        [TestCase("other", BacklogStatus.Unknown)]
        public void FromCodecksStatus_MapsExpectedStatus(string input, BacklogStatus expected)
        {
            Assert.That(BacklogStatusMapper.FromCodecksStatus(input), Is.EqualTo(expected));
        }
    }
}
