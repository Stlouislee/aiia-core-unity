using System;
using System.Threading.Tasks;
using AIIA.Core.Agent;
using LiveLink.Agent;
using UnityEngine;

namespace LiveLink.Samples
{
    public sealed class TutorLiteController : MonoBehaviour
    {
        [SerializeField]
        private EmbeddedAgentRuntime _runtime;

        private readonly InMemoryApplicationEventBus _bus = new InMemoryApplicationEventBus();
        private readonly AgentRunCoordinator _coordinator = new AgentRunCoordinator();
        private AgentTrigger _trigger;
        private AgentTriggerBinding _binding;

        private void Awake()
        {
            _trigger = new AgentTrigger
            {
                TriggerId = "wrong-step",
                EventType = "learner.wrong_step",
                Cooldown = TimeSpan.FromSeconds(2),
                MaxPerWindow = 4,
                ReadOnly = true
            };
            if (_runtime != null)
            {
                _runtime.SetAgentIdentity("tutor", "instructor");
                _runtime.AddContextProvider(new LessonContextProvider());
                _binding = new AgentTriggerBinding(
                    _bus,
                    _coordinator,
                    _trigger,
                    (activation, token) => _runtime.ActivateAsync(activation, token),
                    () => _runtime.IsBusy || _runtime.IsStreaming);
            }
        }

        private void OnDestroy()
        {
            if (_binding != null) _binding.Dispose();
        }

        public void PublishWrongStep()
        {
            _bus.Publish(new ApplicationEvent
            {
                Type = "learner.wrong_step",
                Source = "lesson",
                EntityId = "beaker-03",
                Severity = "warning",
                PayloadJson = "{\"expected\":\"close_power\"}"
            });
        }

        private sealed class LessonContextProvider : IContextProvider
        {
            public string ProviderId { get { return "lesson"; } }
            public int Priority { get { return 100; } }

            public Task<System.Collections.Generic.IReadOnlyList<ContextItem>> CollectAsync(
                ContextRequest request,
                System.Threading.CancellationToken cancellationToken)
            {
                return Task.FromResult<System.Collections.Generic.IReadOnlyList<ContextItem>>(new[]
                {
                    new ContextItem
                    {
                        Key = "current_activity",
                        Type = ContextType.Task,
                        Json = "{\"activity\":\"acid-base titration\",\"step\":\"add indicator\",\"progress\":0.4}"
                    }
                });
            }
        }
    }
}
