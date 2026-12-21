// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Save;
using Nobara.Storage.Records;

namespace Nobara.Storage;

/// <summary>
/// The only place where the module uses nSave, its optional dependency: the
/// counter of unique identities is a section of the world.
/// </summary>
[UsesOptionalDependency(StorageModule.SaveModuleId)]
internal static class SavedIdentities
{
    /// <summary>The name of the section.</summary>
    public const string Name = "identities";

    /// <summary>Registers the participant. Call it during initialization, only when nSave is active.</summary>
    public static void Add(ModuleContext context, ItemStacks stacks)
    {
        SaveParticipant participant = context.Resolve<ISaveParticipants>().Add(context, SaveDomainKind.World, Name, new Participant(stacks));
        stacks.IdentitiesChanged = () => participant.MarkChanged(SaveDomain.World);
    }

    private sealed class Participant(ItemStacks stacks) : ISaveParticipant<ulong, ItemIdentitiesRecord>
    {
        public ulong Capture(SaveDomain domain) => stacks.NextIdentity;

        public ItemIdentitiesRecord Serialize(ulong state) => new() { Next = state };

        public void Load(SaveDomain domain, ItemIdentitiesRecord message, uint version) => stacks.LoadIdentities(message.Next);
    }
}
