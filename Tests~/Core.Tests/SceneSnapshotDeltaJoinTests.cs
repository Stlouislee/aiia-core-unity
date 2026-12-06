using System.Linq;
using AIIA.Core.Scenes;
using Xunit;

namespace AIIA.Core.Tests
{
    public sealed class SceneSnapshotDeltaJoinTests
    {
        [Fact]
        public void Join_SortsPermutationsAndDeduplicatesWithoutLosingDeleteRecreateOrder()
        {
            SceneRevisionLog log = CreateUpdateDeleteRecreateLog();
            SceneDelta all = log.GetDelta(1, "scene-main", "edge-01", "inc-a");
            SceneDelta update = Single(all, 0);
            SceneDelta remove = Single(all, 1);
            SceneDelta recreate = Single(all, 2);
            var deltas = new[] { recreate, update, remove, recreate, update };

            SceneRecoveryResult result = SceneSnapshotDeltaJoin.Join(Snapshot(1), deltas);

            Assert.False(result.SnapshotRequired);
            Assert.Equal(SceneRecoveryIssue.None, result.Issue);
            Assert.Equal(1, result.StartRevision);
            Assert.Equal(4, result.EndRevision);
            Assert.Equal(result.EndRevision, result.Revision);
            Assert.Equal(new long[] { 2, 3, 4 }, result.Changes.Select(change => change.Revision));
            Assert.Equal(new[] { "update", "delete", "recreate" }, result.Changes.Select(change => change.Operation));
        }

        [Fact]
        public void Join_DiscardsChangesAtOrBelowSnapshotRevision()
        {
            SceneRevisionLog log = CreateUpdateDeleteRecreateLog();
            SceneDelta all = log.GetDelta(0, "scene-main", "edge-01", "inc-a");

            SceneRecoveryResult result = SceneSnapshotDeltaJoin.Join(
                Snapshot(3),
                new[] { Single(all, 0), Single(all, 1), Single(all, 2), Single(all, 3) });

            Assert.False(result.SnapshotRequired);
            Assert.Equal(new long[] { 4 }, result.Changes.Select(change => change.Revision));
            Assert.Equal(3, result.StartRevision);
            Assert.Equal(4, result.EndRevision);
        }

        [Fact]
        public void Join_RepeatedOldDeltasAreNoOps()
        {
            SceneRevisionLog log = CreateUpdateDeleteRecreateLog();
            SceneDelta old = log.GetDelta(1, "scene-main", "edge-01", "inc-a");
            SceneDelta duplicate = log.GetDelta(3, "scene-main", "edge-01", "inc-a");

            SceneRecoveryResult result = SceneSnapshotDeltaJoin.Join(Snapshot(4), new[] { old, duplicate, old });

            Assert.False(result.SnapshotRequired);
            Assert.Empty(result.Changes);
            Assert.Equal(4, result.Revision);
        }

        [Fact]
        public void Join_SkippedRevisionRequiresSnapshotInsteadOfPartialApply()
        {
            SceneRevisionLog log = CreateUpdateDeleteRecreateLog();
            SceneDelta all = log.GetDelta(1, "scene-main", "edge-01", "inc-a");

            SceneRecoveryResult result = SceneSnapshotDeltaJoin.Join(
                Snapshot(1), new[] { Single(all, 0), Single(all, 2) });

            Assert.True(result.SnapshotRequired);
            Assert.Equal(SceneRecoveryIssue.Gap, result.Issue);
            Assert.Empty(result.Changes);
            Assert.Equal(1, result.Revision);
        }

        [Fact]
        public void Join_EmptyFutureDeltaDoesNotBridgeMissingHistory()
        {
            SceneRevisionLog log = CreateUpdateDeleteRecreateLog();
            SceneDelta emptyAtFour = log.GetDelta(4, "scene-main", "edge-01", "inc-a");

            SceneRecoveryResult result = SceneSnapshotDeltaJoin.Join(Snapshot(1), new[] { emptyAtFour });

            Assert.True(result.SnapshotRequired);
            Assert.Equal(SceneRecoveryIssue.Gap, result.Issue);
            Assert.Empty(result.Changes);
        }

        [Fact]
        public void Join_EvictedBoundedHistoryRequestsNewSnapshot()
        {
            var log = new SceneRevisionLog(capacity: 2);
            log.Append("entity", "update");
            log.Append("entity", "delete");
            log.Append("entity", "recreate");
            SceneDelta evicted = log.GetDelta(0, "scene-main", "edge-01", "inc-a");

            SceneRecoveryResult result = SceneSnapshotDeltaJoin.Join(Snapshot(0), new[] { evicted });

            Assert.True(evicted.SnapshotRequired);
            Assert.True(result.SnapshotRequired);
            Assert.Equal(SceneRecoveryIssue.SnapshotRequired, result.Issue);
            Assert.Empty(result.Changes);
        }

        [Fact]
        public void Join_IncarnationOrLogicalSceneMismatchRequiresSnapshot()
        {
            SceneRevisionLog log = CreateUpdateDeleteRecreateLog();
            SceneDelta otherIncarnation = log.GetDelta(1, "scene-main", "edge-01", "inc-b");
            SceneDelta otherScene = log.GetDelta(1, "scene-other", "edge-01", "inc-a");

            SceneRecoveryResult incarnation = SceneSnapshotDeltaJoin.Join(Snapshot(1), new[] { otherIncarnation });
            SceneRecoveryResult scene = SceneSnapshotDeltaJoin.Join(Snapshot(1), new[] { otherScene });

            Assert.True(incarnation.SnapshotRequired);
            Assert.Equal(SceneRecoveryIssue.IncarnationMismatch, incarnation.Issue);
            Assert.Empty(incarnation.Changes);
            Assert.True(scene.SnapshotRequired);
            Assert.Equal(SceneRecoveryIssue.IncarnationMismatch, scene.Issue);
        }

        [Fact]
        public void Join_SameRevisionWithDifferentContentIsAConflictNotAduplicate()
        {
            SceneRevisionLog log = CreateUpdateDeleteRecreateLog();
            SceneDelta all = log.GetDelta(1, "scene-main", "edge-01", "inc-a");
            SceneDelta update = Single(all, 0);
            SceneDelta conflicting = Single(all, 0);
            conflicting.Changes[0].Operation = "different-operation";

            SceneRecoveryResult result = SceneSnapshotDeltaJoin.Join(Snapshot(1), new[] { update, conflicting });

            Assert.True(result.SnapshotRequired);
            Assert.Equal(SceneRecoveryIssue.ConflictingDuplicate, result.Issue);
            Assert.Empty(result.Changes);
        }

        [Fact]
        public void GetDelta_ExposesContiguousRangeAndSceneNamespace()
        {
            SceneRevisionLog log = CreateUpdateDeleteRecreateLog();

            SceneDelta delta = log.GetDelta(1, "scene-main", "edge-01", "inc-a");

            Assert.Equal("edge-01", delta.DeviceId);
            Assert.Equal("scene-main", delta.SceneId);
            Assert.Equal("inc-a", delta.SceneIncarnationId);
            Assert.Equal(1, delta.StartRevision);
            Assert.Equal(4, delta.EndRevision);
            Assert.Equal(delta.EndRevision, delta.Revision);
            Assert.Equal(new long[] { 2, 3, 4 }, delta.Changes.Select(change => change.Revision));
        }

        private static SceneDelta Single(SceneDelta source, int index)
        {
            SceneChange change = source.Changes[index];
            return new SceneDelta
            {
                DeviceId = source.DeviceId,
                SceneId = source.SceneId,
                SceneIncarnationId = source.SceneIncarnationId,
                StartRevision = change.Revision - 1,
                EndRevision = change.Revision,
                Revision = change.Revision,
                Changes = new[]
                {
                    new SceneChange
                    {
                        Revision = change.Revision,
                        EntityId = change.EntityId,
                        Operation = change.Operation,
                        DataJson = change.DataJson
                    }
                }
            };
        }

        private static SceneSnapshot Snapshot(long revision)
        {
            return new SceneSnapshot
            {
                DeviceId = "edge-01",
                SceneId = "scene-main",
                SceneIncarnationId = "inc-a",
                Revision = revision,
                DataJson = "{\"objects\":[]}"
            };
        }

        private static SceneRevisionLog CreateUpdateDeleteRecreateLog()
        {
            var log = new SceneRevisionLog();
            log.Append("entity", "create", "{\"version\":0}");
            log.Append("entity", "update", "{\"version\":1}");
            log.Append("entity", "delete");
            log.Append("entity", "recreate", "{\"version\":2}");
            return log;
        }
    }
}
