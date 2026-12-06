using System;
using System.Collections.Generic;
using System.Linq;

namespace AIIA.Core.Scenes
{
    /// <summary>
    /// Identity of an entity in a scene history. Incarnation-local ids are only valid inside
    /// the containing device/scene/incarnation namespace; IsPersistent never makes a revision
    /// or incarnation-local id durable by itself.
    /// </summary>
    public sealed class EntityIdentity
    {
        public string DeviceId { get; set; } = "local";
        public string SceneId { get; set; } = string.Empty;
        public string SceneIncarnationId { get; set; } = string.Empty;
        public string EntityId { get; set; } = string.Empty;
        public bool IsPersistent { get; set; }
    }

    /// <summary>A resume cursor scoped to one logical scene history.</summary>
    public sealed class SceneRevisionCursor
    {
        public string DeviceId { get; set; } = "local";
        public string SceneId { get; set; } = string.Empty;
        public string SceneIncarnationId { get; set; } = string.Empty;
        public long Revision { get; set; }
    }

    /// <summary>
    /// One ordered mutation in a scene incarnation. DataJson is the full entity state for an
    /// upsert and is normally empty for a removal; consumers must not coalesce across deletes.
    /// </summary>
    public sealed class SceneChange
    {
        public long Revision { get; set; }
        public string EntityId { get; set; }
        public string Operation { get; set; }
        public string DataJson { get; set; } = "{}";
    }

    /// <summary>
    /// Transport-independent snapshot identity. DataJson can hold an adapter-specific snapshot
    /// payload; the join helper only needs the scoped revision and does not deserialize it.
    /// </summary>
    public sealed class SceneSnapshot
    {
        public string DeviceId { get; set; } = "local";
        public string SceneId { get; set; } = string.Empty;
        public string SceneIncarnationId { get; set; } = string.Empty;
        public long Revision { get; set; }
        public string DataJson { get; set; } = "{}";
    }

    /// <summary>
    /// A contiguous revision range from StartRevision (exclusive) to EndRevision (inclusive).
    /// Revision remains as the compatibility alias for EndRevision.
    /// </summary>
    public sealed class SceneDelta
    {
        public string DeviceId { get; set; } = "local";
        public string SceneId { get; set; } = string.Empty;
        public string SceneIncarnationId { get; set; } = string.Empty;
        public long StartRevision { get; set; }
        public long EndRevision { get; set; }
        public long Revision { get; set; }
        public bool SnapshotRequired { get; set; }
        public IReadOnlyList<SceneChange> Changes { get; set; } = Array.Empty<SceneChange>();
    }

    public enum SceneRecoveryIssue
    {
        None = 0,
        InvalidSnapshot = 1,
        InvalidDelta = 2,
        IncarnationMismatch = 3,
        SnapshotRequired = 4,
        Gap = 5,
        ConflictingDuplicate = 6
    }

    /// <summary>
    /// Result of joining an authoritative snapshot with deltas. On SnapshotRequired, Changes is
    /// empty and Revision stays at the snapshot revision so a partial recovery cannot escape.
    /// </summary>
    public sealed class SceneRecoveryResult
    {
        public string DeviceId { get; set; } = "local";
        public string SceneId { get; set; } = string.Empty;
        public string SceneIncarnationId { get; set; } = string.Empty;
        public long StartRevision { get; set; }
        public long EndRevision { get; set; }
        public long Revision { get; set; }
        public bool SnapshotRequired { get; set; }
        public SceneRecoveryIssue Issue { get; set; }
        public IReadOnlyList<SceneChange> Changes { get; set; } = Array.Empty<SceneChange>();
    }

    /// <summary>
    /// Joins an authoritative revision=S snapshot with a batch of deltas. Deltas and changes may
    /// arrive in any order. Changes at or below S are duplicates and are discarded; later changes
    /// are sorted and deduplicated. Any mismatch, malformed range, conflict, or uncovered gap
    /// requires another snapshot. This helper does not maintain a permanent event store.
    /// </summary>
    public static class SceneSnapshotDeltaJoin
    {
        public static SceneRecoveryResult Join(SceneSnapshot snapshot, IEnumerable<SceneDelta> deltas)
        {
            if (snapshot == null || snapshot.Revision < 0)
            {
                return Failure(snapshot, SceneRecoveryIssue.InvalidSnapshot);
            }

            var ranges = new List<SceneDelta>();
            long maximumEnd = snapshot.Revision;
            var changesByRevision = new SortedDictionary<long, SceneChange>();
            if (deltas != null)
            {
                foreach (SceneDelta delta in deltas)
                {
                    if (delta == null || delta.StartRevision < 0 || delta.EndRevision < delta.StartRevision ||
                        delta.Revision != delta.EndRevision || delta.Changes == null)
                    {
                        return Failure(snapshot, SceneRecoveryIssue.InvalidDelta);
                    }

                    if (!SameNamespace(snapshot, delta))
                        return Failure(snapshot, SceneRecoveryIssue.IncarnationMismatch);

                    // An older duplicate/recovery response cannot invalidate a newer snapshot.
                    if (delta.EndRevision <= snapshot.Revision) continue;
                    if (delta.SnapshotRequired)
                        return Failure(snapshot, SceneRecoveryIssue.SnapshotRequired);

                    long expected = delta.StartRevision + 1;
                    for (int i = 0; i < delta.Changes.Count; i++, expected++)
                    {
                        SceneChange change = delta.Changes[i];
                        if (change == null || change.Revision != expected)
                            return Failure(snapshot, SceneRecoveryIssue.Gap);
                    }
                    if (expected - 1 != delta.EndRevision)
                        return Failure(snapshot, SceneRecoveryIssue.Gap);

                    ranges.Add(delta);
                    maximumEnd = Math.Max(maximumEnd, delta.EndRevision);
                    for (int i = 0; i < delta.Changes.Count; i++)
                    {
                        SceneChange change = delta.Changes[i];
                        if (change.Revision <= snapshot.Revision) continue;
                        if (changesByRevision.TryGetValue(change.Revision, out SceneChange existing))
                        {
                            if (!SameChange(existing, change))
                                return Failure(snapshot, SceneRecoveryIssue.ConflictingDuplicate);
                        }
                        else
                        {
                            changesByRevision.Add(change.Revision, change);
                        }
                    }
                }
            }

            // Validate interval continuity as well as individual revisions. An empty delta after
            // revision N cannot bridge a stale snapshot to N without the missing N-S history.
            ranges.Sort((left, right) =>
            {
                int start = left.StartRevision.CompareTo(right.StartRevision);
                return start != 0 ? start : right.EndRevision.CompareTo(left.EndRevision);
            });
            long coveredThrough = snapshot.Revision;
            for (int i = 0; i < ranges.Count; i++)
            {
                SceneDelta range = ranges[i];
                if (range.EndRevision <= coveredThrough) continue;
                if (range.StartRevision > coveredThrough)
                    return Failure(snapshot, SceneRecoveryIssue.Gap);
                coveredThrough = range.EndRevision;
            }
            if (coveredThrough != maximumEnd || changesByRevision.Count != coveredThrough - snapshot.Revision)
                return Failure(snapshot, SceneRecoveryIssue.Gap);

            long revision = snapshot.Revision;
            foreach (KeyValuePair<long, SceneChange> pair in changesByRevision)
            {
                if (pair.Key != revision + 1)
                    return Failure(snapshot, SceneRecoveryIssue.Gap);
                revision = pair.Key;
            }

            return new SceneRecoveryResult
            {
                DeviceId = snapshot.DeviceId,
                SceneId = snapshot.SceneId,
                SceneIncarnationId = snapshot.SceneIncarnationId,
                StartRevision = snapshot.Revision,
                EndRevision = revision,
                Revision = revision,
                Changes = changesByRevision.Values.ToList()
            };
        }

        private static bool SameNamespace(SceneSnapshot snapshot, SceneDelta delta)
        {
            return string.Equals(snapshot.DeviceId, delta.DeviceId, StringComparison.Ordinal) &&
                string.Equals(snapshot.SceneId, delta.SceneId, StringComparison.Ordinal) &&
                string.Equals(snapshot.SceneIncarnationId, delta.SceneIncarnationId, StringComparison.Ordinal);
        }

        private static bool SameChange(SceneChange left, SceneChange right)
        {
            return string.Equals(left.EntityId, right.EntityId, StringComparison.Ordinal) &&
                string.Equals(left.Operation, right.Operation, StringComparison.Ordinal) &&
                string.Equals(left.DataJson, right.DataJson, StringComparison.Ordinal);
        }

        private static SceneRecoveryResult Failure(SceneSnapshot snapshot, SceneRecoveryIssue issue)
        {
            long revision = snapshot == null ? 0 : Math.Max(0, snapshot.Revision);
            return new SceneRecoveryResult
            {
                DeviceId = snapshot == null ? "local" : snapshot.DeviceId,
                SceneId = snapshot == null ? string.Empty : snapshot.SceneId,
                SceneIncarnationId = snapshot == null ? string.Empty : snapshot.SceneIncarnationId,
                StartRevision = revision,
                EndRevision = revision,
                Revision = revision,
                SnapshotRequired = true,
                Issue = issue
            };
        }
    }

    /// <summary>
    /// Bounded revision journal. It provides recovery semantics without pretending to be
    /// distributed event sourcing; the device remains authoritative for its scene.
    /// </summary>
    public sealed class SceneRevisionLog
    {
        private readonly object _sync = new object();
        private readonly List<SceneChange> _changes = new List<SceneChange>();
        private readonly int _capacity;
        private long _revision;

        public SceneRevisionLog(int capacity = 1000)
        {
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            _capacity = capacity;
        }

        public long Revision { get { lock (_sync) return _revision; } }

        public SceneChange Append(string entityId, string operation, string dataJson = "{}")
        {
            if (string.IsNullOrWhiteSpace(entityId)) throw new ArgumentException("Entity id is required.", nameof(entityId));
            if (string.IsNullOrWhiteSpace(operation)) throw new ArgumentException("Operation is required.", nameof(operation));

            lock (_sync)
            {
                var change = new SceneChange
                {
                    Revision = ++_revision,
                    EntityId = entityId,
                    Operation = operation,
                    DataJson = string.IsNullOrWhiteSpace(dataJson) ? "{}" : dataJson
                };
                _changes.Add(change);
                if (_changes.Count > _capacity)
                    _changes.RemoveRange(0, _changes.Count - _capacity);
                return change;
            }
        }

        public SceneDelta GetDelta(
            long afterRevision,
            string sceneId,
            string deviceId = "local",
            string sceneIncarnationId = "")
        {
            if (afterRevision < 0) throw new ArgumentOutOfRangeException(nameof(afterRevision));
            lock (_sync)
            {
                bool snapshotRequired = afterRevision > _revision ||
                    (_changes.Count > 0 && afterRevision < _changes[0].Revision - 1);

                if (snapshotRequired)
                {
                    return new SceneDelta
                    {
                        DeviceId = deviceId,
                        SceneId = sceneId,
                        SceneIncarnationId = sceneIncarnationId,
                        StartRevision = afterRevision,
                        EndRevision = _revision,
                        Revision = _revision,
                        SnapshotRequired = true
                    };
                }

                var changes = new List<SceneChange>();
                for (int i = 0; i < _changes.Count; i++)
                {
                    if (_changes[i].Revision > afterRevision)
                        changes.Add(_changes[i]);
                }

                return new SceneDelta
                {
                    DeviceId = deviceId,
                    SceneId = sceneId,
                    SceneIncarnationId = sceneIncarnationId,
                    StartRevision = afterRevision,
                    EndRevision = _revision,
                    Revision = _revision,
                    Changes = changes
                };
            }
        }
    }
}
