# #27 TargetInstance

Option B: keep `LiveLinkToolDescriptor.TargetInstance`. Do not delete it, and do not use it as the instance-action discovery path.

`LiveLinkToolInvoker` still passes the field to `MethodInfo.Invoke` when a reflected tool has no generated direct invoker. That is why the field remains.

These discovery paths leave it null:

- Attribute scanning rejects non-static methods and tells the caller to use `LiveLinkManager.InstanceActions`.
- Manifest resolution sets `TargetInstance = null`.
- Cache loading sets `TargetInstance = null`.
- Generated tools emit `TargetInstance = null`.

Instance actions are `InstanceActionCatalog` registrations. Their capability id is `{instanceId}__{actionId}`. Two NPCs can register the same action name without sharing a reflected target.

This decision does not claim an IL2CPP runtime execution of those instance actions.
