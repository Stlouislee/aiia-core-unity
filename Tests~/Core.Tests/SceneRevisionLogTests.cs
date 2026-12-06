using System;
using System.Linq;
using System.Threading.Tasks;
using AIIA.Core.Scenes;
using Xunit;

namespace AIIA.Core.Tests
{
    public sealed class SceneRevisionLogTests
    {
        [Fact]
        public void Constructor_RejectsNonPositiveCapacity()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new SceneRevisionLog(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new SceneRevisionLog(-1));
        }

        [Fact]
        public void Append_AssignsMonotonicRevisionsAndNormalizesEmptyJson()
        {
            var log = new SceneRevisionLog();

            SceneChange first = log.Append("entity-1", "add", "{\"name\":\"one\"}");
            SceneChange second = log.Append("entity-2", "update", " ");

            Assert.Equal(1, first.Revision);
            Assert.Equal(2, second.Revision);
            Assert.Equal("entity-1", first.EntityId);
            Assert.Equal("add", first.Operation);
            Assert.Equal("{\"name\":\"one\"}", first.DataJson);
            Assert.Equal("{}", second.DataJson);
            Assert.Equal(2, log.Revision);
        }

        [Fact]
        public void Append_ValidatesRequiredFields()
        {
            var log = new SceneRevisionLog();

            Assert.Throws<ArgumentException>(() => log.Append(" ", "add"));
            Assert.Throws<ArgumentException>(() => log.Append("entity", " "));
            Assert.Equal(0, log.Revision);
        }

        [Fact]
        public void GetDelta_ReturnsOnlyNewerChangesAndPreservesIdentity()
        {
            var log = new SceneRevisionLog(capacity: 4);
            SceneChange first = log.Append("entity-1", "add", "{\"v\":1}");
            SceneChange second = log.Append("entity-1", "update", "{\"v\":2}");
            SceneChange third = log.Append("entity-2", "remove", "{\"v\":3}");

            SceneDelta delta = log.GetDelta(first.Revision, "scene-main", "edge-01");

            Assert.False(delta.SnapshotRequired);
            Assert.Equal("scene-main", delta.SceneId);
            Assert.Equal("edge-01", delta.DeviceId);
            Assert.Equal(third.Revision, delta.Revision);
            Assert.Equal(new[] { second.Revision, third.Revision }, delta.Changes.Select(c => c.Revision));
            Assert.Equal(new[] { "update", "remove" }, delta.Changes.Select(c => c.Operation));
        }

        [Fact]
        public void GetDelta_AtCurrentRevisionReturnsEmptyDeltaWithoutSnapshot()
        {
            var log = new SceneRevisionLog();
            SceneChange change = log.Append("entity", "add");

            SceneDelta delta = log.GetDelta(change.Revision, "scene-main");

            Assert.False(delta.SnapshotRequired);
            Assert.Empty(delta.Changes);
            Assert.Equal(change.Revision, delta.Revision);
        }

        [Fact]
        public void GetDelta_TooFarBehindBoundedJournalRequiresSnapshotRecovery()
        {
            var log = new SceneRevisionLog(capacity: 2);
            log.Append("entity-1", "add");
            log.Append("entity-2", "add");
            SceneChange third = log.Append("entity-3", "add");
            SceneChange fourth = log.Append("entity-3", "update");

            SceneDelta delta = log.GetDelta(0, "scene-main");

            Assert.True(delta.SnapshotRequired);
            Assert.Empty(delta.Changes);
            Assert.Equal(fourth.Revision, delta.Revision);
        }

        [Fact]
        public void GetDelta_OldestRetainedPredecessorCanRecoverWithoutSnapshot()
        {
            var log = new SceneRevisionLog(capacity: 2);
            log.Append("entity-1", "add");
            log.Append("entity-2", "add");
            SceneChange third = log.Append("entity-3", "add");
            SceneChange fourth = log.Append("entity-3", "update");

            SceneDelta delta = log.GetDelta(third.Revision - 1, "scene-main");

            Assert.False(delta.SnapshotRequired);
            Assert.Equal(new[] { third.Revision, fourth.Revision }, delta.Changes.Select(c => c.Revision));
        }

        [Fact]
        public void GetDelta_FutureRevisionRequiresAuthoritativeSnapshot()
        {
            var log = new SceneRevisionLog();
            log.Append("entity", "add");

            SceneDelta delta = log.GetDelta(100, "scene-main");

            Assert.True(delta.SnapshotRequired);
            Assert.Empty(delta.Changes);
            Assert.Equal(1, delta.Revision);
        }

        [Fact]
        public void GetDelta_EmptyLogAcceptsZeroAndRejectsNegativeRevision()
        {
            var log = new SceneRevisionLog();

            SceneDelta delta = log.GetDelta(0, "scene-main");

            Assert.False(delta.SnapshotRequired);
            Assert.Empty(delta.Changes);
            Assert.Equal(0, delta.Revision);
            Assert.Throws<ArgumentOutOfRangeException>(() => log.GetDelta(-1, "scene-main"));
        }

        [Fact]
        public async Task Append_AndReadDeltaPreserveEveryRevisionUnderConcurrency()
        {
            var log = new SceneRevisionLog(capacity: 100);
            Task[] writers = Enumerable.Range(0, 5)
                .Select(writer => Task.Run(() =>
                {
                    for (int item = 0; item < 20; item++)
                        log.Append("entity-" + writer + "-" + item, "update");
                }))
                .ToArray();

            await Task.WhenAll(writers);
            SceneDelta delta = log.GetDelta(0, "scene-main");

            Assert.Equal(100, log.Revision);
            Assert.False(delta.SnapshotRequired);
            Assert.Equal(Enumerable.Range(1, 100).Select(value => (long)value), delta.Changes.Select(c => c.Revision));
            Assert.Equal(delta.Changes.Select(c => c.Revision).Distinct().Count(), delta.Changes.Count);
        }
    }
}
