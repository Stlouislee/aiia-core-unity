using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Scripting;

namespace LiveLink.Tools
{
    /// <summary>
    /// Runtime entry point used by build-time generated tool registrations.
    /// </summary>
    /// <remarks>
    /// This type lives in the LiveLink assembly because generated source is compiled into the
    /// project's Assembly-CSharp assembly and cannot be referenced directly by LiveLink. The
    /// generated bootstrap registers itself before the first scene loads; the tool registry then
    /// consumes a snapshot without scanning assemblies or resolving MethodInfo objects.
    /// </remarks>
    [Preserve]
    public static class LiveLinkGeneratedToolRegistration
    {
        private static readonly object SyncRoot = new object();
        private static readonly Dictionary<string, List<LiveLinkToolDescriptor>> Registrations =
            new Dictionary<string, List<LiveLinkToolDescriptor>>(StringComparer.Ordinal);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRegistrations()
        {
            lock (SyncRoot)
            {
                Registrations.Clear();
            }
        }

        /// <summary>
        /// Adds or replaces one generated registration. Replacing by key makes a repeated
        /// bootstrap idempotent while allowing multiple generated source units to coexist.
        /// </summary>
        [Preserve]
        public static void Register(string registrationKey, IEnumerable<LiveLinkToolDescriptor> descriptors)
        {
            if (string.IsNullOrEmpty(registrationKey))
            {
                throw new ArgumentException("A generated registration key is required.", nameof(registrationKey));
            }

            var copy = new List<LiveLinkToolDescriptor>();
            if (descriptors != null)
            {
                foreach (LiveLinkToolDescriptor descriptor in descriptors)
                {
                    copy.Add(descriptor);
                }
            }

            lock (SyncRoot)
            {
                Registrations[registrationKey] = copy;
            }
        }

        /// <summary>
        /// Returns the currently registered generated descriptors in registration order.
        /// The returned list is a snapshot; descriptor instances are owned by their generators.
        /// </summary>
        [Preserve]
        public static List<LiveLinkToolDescriptor> GetRegisteredTools()
        {
            lock (SyncRoot)
            {
                var snapshot = new List<LiveLinkToolDescriptor>();
                foreach (List<LiveLinkToolDescriptor> registration in Registrations.Values)
                {
                    snapshot.AddRange(registration);
                }

                return snapshot;
            }
        }
    }
}
