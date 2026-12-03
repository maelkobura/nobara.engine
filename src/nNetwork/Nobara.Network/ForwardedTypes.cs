// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.CompilerServices;
using Nobara.Network;

// The reason a connection closed moved to the contract assembly of nNetwork,
// with the same name: modules built against an earlier version find it there.
[assembly: TypeForwardedTo(typeof(DisconnectReason))]
