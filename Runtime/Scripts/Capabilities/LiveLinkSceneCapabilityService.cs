using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Capabilities;
using LiveLink.Network;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LiveLink.Capabilities
{
    /// <summary>Protocol-neutral Unity scene queries with snapshot/revision recovery.</summary>
    public sealed class LiveLinkSceneCapabilityService
    {
        public const string ReadId = "scene.read";
        public const string DeltaId = "scene.delta";
        private readonly SceneScanner _scanner;

        public LiveLinkSceneCapabilityService(SceneScanner scanner)
        {
            _scanner = scanner ?? throw new ArgumentNullException(nameof(scanner));
        }

        public IReadOnlyList<CapabilityDescriptor> Describe()
        {
            return new[]
            {
                new CapabilityDescriptor
                {
                    Id = ReadId,
                    Description = "Read the authoritative Unity scene snapshot with device and revision identity.",
                    InputSchema = "{\"type\":\"object\",\"properties\":{\"include_inactive\":{\"type\":\"boolean\"}}}",
                    Affinity = ExecutionAffinity.MainThread,
                    Effect = CapabilityEffect.ReadOnly,
                    ProviderId = "unity-scene"
                },
                new CapabilityDescriptor
                {
                    Id = DeltaId,
                    Description = "Read ordered scene changes in a device/logical-scene/incarnation namespace. Any history gap or namespace mismatch returns snapshot_required.",
                    InputSchema = "{\"type\":\"object\",\"properties\":{\"after_revision\":{\"type\":\"integer\",\"minimum\":0},\"device_id\":{\"type\":\"string\"},\"logical_scene_id\":{\"type\":\"string\"},\"scene_id\":{\"type\":\"string\"},\"scene_incarnation_id\":{\"type\":\"string\"}},\"required\":[\"after_revision\"]}",
                    Affinity = ExecutionAffinity.MainThread,
                    Effect = CapabilityEffect.ReadOnly,
                    ProviderId = "unity-scene"
                }
            };
        }

        /// <summary>
        /// Opt-in mutation-result decorator for scene-capability adapters. After the authoritative
        /// mutation has completed, it observes pending Unity edits and adds a read-your-writes
        /// cursor. Failed results pass through unchanged; successful outputs must be JSON objects.
        /// This revision denotes scene visibility, not mutation retry/idempotency semantics.
        /// </summary>
        public CapabilityResult AttachCommittedRevision(CapabilityResult mutationResult)
        {
            if (mutationResult == null) throw new ArgumentNullException(nameof(mutationResult));
            if (!mutationResult.Success) return mutationResult;

            JObject output = string.IsNullOrWhiteSpace(mutationResult.OutputJson) ||
                string.Equals(mutationResult.OutputJson, "null", StringComparison.Ordinal)
                ? new JObject()
                : JObject.Parse(mutationResult.OutputJson);
            var cursor = _scanner.CaptureCommittedRevision();
            output["device_id"] = cursor.DeviceId;
            output["scene_id"] = cursor.SceneId;
            output["logical_scene_id"] = cursor.SceneId;
            output["scene_incarnation_id"] = cursor.SceneIncarnationId;
            output["committed_revision"] = cursor.Revision;
            return CapabilityResult.Ok(output.ToString(Formatting.None));
        }

        public Task<CapabilityResult> InvokeAsync(
            string id,
            JObject arguments,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (string.Equals(id, ReadId, StringComparison.OrdinalIgnoreCase))
                {
                    bool previous = _scanner.IncludeInactive;
                    try
                    {
                        bool requested = arguments?["include_inactive"]?.Value<bool>() ?? previous;
                        _scanner.IncludeInactive = requested;
                        // ScanFullScene commits pending edits before stamping the snapshot cursor.
                        SceneDumpPacket snapshot = _scanner.ScanFullScene();
                        string json = JsonConvert.SerializeObject(snapshot.Payload, Formatting.None);
                        return Task.FromResult(CapabilityResult.Ok(json));
                    }
                    finally { _scanner.IncludeInactive = previous; }
                }

                long afterRevision;
                JToken token = arguments?["after_revision"];
                if (token == null || !long.TryParse(token.ToString(), out afterRevision) || afterRevision < 0)
                {
                    return Task.FromResult(CapabilityResult.Error(
                        CapabilityErrorCodes.InvalidRequest,
                        "scene.delta requires a non-negative integer after_revision."));
                }

                // Observe current Unity state before reading the journal, including scene reloads
                // and edits that are not driven by LiveLink command handlers.
                _scanner.ScanDelta();
                string expectedDeviceId = arguments?["device_id"]?.Value<string>();
                string expectedLogicalSceneId = arguments?["logical_scene_id"]?.Value<string>() ??
                    arguments?["scene_id"]?.Value<string>();
                string expectedIncarnationId = arguments?["scene_incarnation_id"]?.Value<string>();
                SyncPacket delta = _scanner.GetChangesSince(
                    afterRevision, expectedDeviceId, expectedLogicalSceneId, expectedIncarnationId);
                return Task.FromResult(CapabilityResult.Ok(
                    JsonConvert.SerializeObject(delta, Formatting.None)));
            }
            catch (Exception ex)
            {
                return Task.FromResult(CapabilityResult.Error(
                    CapabilityErrorCodes.ExecutionFailed,
                    ex.GetType().Name + ": " + ex.Message));
            }
        }
    }
}
