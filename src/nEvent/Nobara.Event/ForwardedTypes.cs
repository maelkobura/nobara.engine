// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.CompilerServices;
using Nobara.Event;

// The marker of cancellable events moved to the contract assembly of nEvent,
// with the same name, so that contract assemblies declare cancellable events
// without depending on the bus: modules built against an earlier version find
// it there.
[assembly: TypeForwardedTo(typeof(ICancellable))]
